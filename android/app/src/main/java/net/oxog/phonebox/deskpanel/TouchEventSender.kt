package net.oxog.phonebox.deskpanel

import android.graphics.RectF
import android.os.Handler
import android.os.Looper
import android.view.MotionEvent
import org.json.JSONArray
import org.json.JSONObject
import java.io.BufferedReader
import java.io.BufferedWriter
import java.io.InputStreamReader
import java.io.OutputStream
import java.io.OutputStreamWriter
import java.net.InetSocketAddress
import java.security.MessageDigest
import java.util.Random
import java.util.concurrent.Executors
import javax.net.ssl.SSLSocket

/**
 * Translates Android [MotionEvent] touch, multi-touch drag, tap, long-press right click, and two-finger
 * scroll gestures within the rendered desktop bounds to the Windows agent over a persistent pinned TLS
 * WebSocket on the USB ADB tunnel, falling back cleanly to HTTP POST when reconnecting.
 */
class TouchEventSender(private val link: AgentLink) {
    enum class InputMode { TOUCH, MOUSE }

    @Volatile var mode: InputMode = InputMode.TOUCH
    private val sendExecutor = Executors.newSingleThreadExecutor()
    private val wsLock = Any()
    private val random = Random()

    @Volatile private var wsSocket: SSLSocket? = null
    @Volatile private var wsOut: OutputStream? = null
    @Volatile private var connecting = false
    @Volatile private var lastConnectAttempt = 0L
    @Volatile private var closed = false

    // Move coalescing while a non-WebSocket HTTP fallback is in flight
    @Volatile private var pendingHttpMove: String? = null
    @Volatile private var httpInFlight = false
    private val httpLock = Any()

    // Two-finger scroll + long-press detection for Mouse mode
    private val mainHandler = Handler(Looper.getMainLooper())
    private var longPressFired = false
    private var downStartX = 0f
    private var downStartY = 0f
    private var prevTwoFingerY = 0f
    private var prevTwoFingerX = 0f
    private var inTwoFingerScroll = false

    private val longPressRunnable = Runnable {
        if (mode == InputMode.MOUSE && !inTwoFingerScroll && !longPressFired) {
            longPressFired = true
            dispatchPayload(buildSingle("rightclick", downStartX, downStartY, 0), isMove = false)
        }
    }

    fun close() {
        closed = true
        mainHandler.removeCallbacks(longPressRunnable)
        closeSocket()
        sendExecutor.shutdownNow()
    }

    private fun closeSocket(target: SSLSocket? = null) {
        synchronized(wsLock) {
            val s = wsSocket
            if (target == null || s === target) {
                wsSocket = null
                wsOut = null
                try { s?.close() } catch (_: Exception) {}
            }
        }
    }

    fun sendText(text: String) {
        if (text.isEmpty() || closed) return
        val json = JSONObject()
            .put("mode", "keyboard")
            .put("action", "key")
            .put("text", text)
            .toString()
        dispatchPayload(json, false)
    }

    fun sendKey(key: String) {
        if (key.isEmpty() || closed) return
        val json = JSONObject()
            .put("mode", "keyboard")
            .put("action", "key")
            .put("key", key)
            .toString()
        dispatchPayload(json, false)
    }

    fun handleTouchEvent(event: MotionEvent, renderRect: RectF, viewWidth: Int, viewHeight: Int): Boolean {
        val action = event.actionMasked
        val idx = event.actionIndex

        if (renderRect.width() <= 1f || renderRect.height() <= 1f) {
            // No rendered image yet: still normalize to the full view for test feedback.
            renderRect.set(0f, 0f, viewWidth.coerceAtLeast(1).toFloat(), viewHeight.coerceAtLeast(1).toFloat())
        }

        if (mode == InputMode.MOUSE) {
            return handleMouseMode(event, renderRect)
        }

        mainHandler.removeCallbacks(longPressRunnable)

        val pointers = JSONArray()
        for (i in 0 until event.pointerCount) {
            val id = event.getPointerId(i)
            val (nx, ny) = normalize(event.getX(i), event.getY(i), renderRect)
            val ptrAction = when {
                action == MotionEvent.ACTION_CANCEL -> "cancel"
                (action == MotionEvent.ACTION_DOWN || action == MotionEvent.ACTION_POINTER_DOWN) && i == idx -> "down"
                (action == MotionEvent.ACTION_UP || action == MotionEvent.ACTION_POINTER_UP) && i == idx -> "up"
                else -> "move"
            }
            pointers.put(
                JSONObject()
                    .put("id", id)
                    .put("action", ptrAction)
                    .put("x", nx.toDouble())
                    .put("y", ny.toDouble()),
            )
        }

        val primaryIdx = if (action == MotionEvent.ACTION_POINTER_DOWN || action == MotionEvent.ACTION_POINTER_UP) idx else 0
        val (px, py) = normalize(event.getX(primaryIdx), event.getY(primaryIdx), renderRect)
        val topAction = when (action) {
            MotionEvent.ACTION_DOWN, MotionEvent.ACTION_POINTER_DOWN -> "down"
            MotionEvent.ACTION_UP, MotionEvent.ACTION_POINTER_UP -> "up"
            MotionEvent.ACTION_CANCEL -> "cancel"
            else -> "move"
        }

        val json = JSONObject()
            .put("mode", "touch")
            .put("action", topAction)
            .put("id", event.getPointerId(primaryIdx))
            .put("x", px.toDouble())
            .put("y", py.toDouble())
            .put("pointers", pointers)
            .toString()

        dispatchPayload(json, isMove = topAction == "move")
        return true
    }

    private fun handleMouseMode(event: MotionEvent, renderRect: RectF): Boolean {
        val action = event.actionMasked
        if (event.pointerCount >= 2) {
            mainHandler.removeCallbacks(longPressRunnable)
            val cx = (event.getX(0) + event.getX(1)) / 2f
            val cy = (event.getY(0) + event.getY(1)) / 2f
            when (action) {
                MotionEvent.ACTION_POINTER_DOWN -> {
                    inTwoFingerScroll = true
                    prevTwoFingerX = cx
                    prevTwoFingerY = cy
                    dispatchPayload(buildSingle("up", downStartX, downStartY, 0), isMove = false)
                }
                MotionEvent.ACTION_MOVE -> if (inTwoFingerScroll) {
                    val dy = ((cy - prevTwoFingerY) * 2.5f).toInt()
                    val dx = ((prevTwoFingerX - cx) * 2.5f).toInt()
                    prevTwoFingerX = cx
                    prevTwoFingerY = cy
                    if (dy != 0 || dx != 0) {
                        val (nx, ny) = normalize(cx, cy, renderRect)
                        val scrollJson = JSONObject()
                            .put("mode", "mouse")
                            .put("action", "scroll")
                            .put("x", nx.toDouble())
                            .put("y", ny.toDouble())
                            .put("dx", dx)
                            .put("dy", dy)
                            .toString()
                        dispatchPayload(scrollJson, isMove = true)
                    }
                }
                MotionEvent.ACTION_POINTER_UP, MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                    inTwoFingerScroll = false
                }
            }
            return true
        }

        val (nx, ny) = normalize(event.getX(0), event.getY(0), renderRect)
        when (action) {
            MotionEvent.ACTION_DOWN -> {
                inTwoFingerScroll = false
                longPressFired = false
                downStartX = nx
                downStartY = ny
                mainHandler.postDelayed(longPressRunnable, 550L)
                dispatchPayload(buildSingle("down", nx, ny, 0), isMove = false)
            }
            MotionEvent.ACTION_MOVE -> {
                if (!longPressFired) {
                    val distSq = (nx - downStartX) * (nx - downStartX) + (ny - downStartY) * (ny - downStartY)
                    if (distSq > 0.0004f) mainHandler.removeCallbacks(longPressRunnable)
                    dispatchPayload(buildSingle("move", nx, ny, 0), isMove = true)
                }
            }
            MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                mainHandler.removeCallbacks(longPressRunnable)
                if (!longPressFired) {
                    dispatchPayload(buildSingle("up", nx, ny, 0), isMove = false)
                }
            }
        }
        return true
    }

    private fun buildSingle(action: String, nx: Float, ny: Float, id: Int): String = JSONObject()
        .put("mode", "mouse")
        .put("action", action)
        .put("id", id)
        .put("x", nx.toDouble())
        .put("y", ny.toDouble())
        .toString()

    private fun normalize(vx: Float, vy: Float, rect: RectF): Pair<Float, Float> {
        val nx = ((vx - rect.left) / rect.width()).coerceIn(0f, 1f)
        val ny = ((vy - rect.top) / rect.height()).coerceIn(0f, 1f)
        return nx to ny
    }

    private fun dispatchPayload(json: String, isMove: Boolean) {
        if (closed) return
        if (trySendWebSocket(json)) return
        ensureWebSocketConnected()

        synchronized(httpLock) {
            if (httpInFlight) {
                if (isMove) pendingHttpMove = json
                return
            }
            httpInFlight = true
        }
        sendHttpAsync(json)
    }

    private fun sendHttpAsync(initialJson: String) {
        try {
            sendExecutor.execute {
                var current: String? = initialJson
                while (current != null && !closed) {
                    try {
                        val bytes = current.toByteArray(Charsets.UTF_8)
                        val reply = link.request("POST", "/api/display/touch", bytes, "application/json")
                        try { reply.body.close() } catch (_: Exception) {}
                    } catch (_: Exception) {
                    }
                    synchronized(httpLock) {
                        current = pendingHttpMove
                        pendingHttpMove = null
                        if (current == null) {
                            httpInFlight = false
                        }
                    }
                }
                if (closed) {
                    synchronized(httpLock) { httpInFlight = false }
                }
            }
        } catch (_: Exception) {
            synchronized(httpLock) { httpInFlight = false }
        }
    }

    private fun trySendWebSocket(text: String): Boolean {
        val payload = text.toByteArray(Charsets.UTF_8)
        synchronized(wsLock) {
            val s = wsSocket ?: return false
            val o = wsOut ?: return false
            if (s.isClosed) return false
            try {
                writeWebSocketTextFrame(o, payload)
                return true
            } catch (_: Exception) {
                closeSocket(s)
                return false
            }
        }
    }

    private fun writeWebSocketTextFrame(out: OutputStream, payload: ByteArray) {
        val len = payload.size
        val mask = ByteArray(4).also { random.nextBytes(it) }
        val headerSize = when {
            len <= 125 -> 2
            len <= 65535 -> 4
            else -> 10
        }
        val frame = ByteArray(headerSize + 4 + len)
        frame[0] = 0x81.toByte()
        when {
            len <= 125 -> frame[1] = (0x80 or len).toByte()
            len <= 65535 -> {
                frame[1] = (0x80 or 126).toByte()
                frame[2] = ((len ushr 8) and 0xFF).toByte()
                frame[3] = (len and 0xFF).toByte()
            }
            else -> {
                frame[1] = (0x80 or 127).toByte()
                val l = len.toLong()
                for (i in 0..7) {
                    frame[2 + i] = ((l ushr ((7 - i) * 8)) and 0xFF).toByte()
                }
            }
        }
        System.arraycopy(mask, 0, frame, headerSize, 4)
        for (i in 0 until len) {
            frame[headerSize + 4 + i] = (payload[i].toInt() xor mask[i % 4].toInt()).toByte()
        }
        out.write(frame)
        out.flush()
    }

    private fun ensureWebSocketConnected() {
        if (closed || connecting) return
        val now = System.currentTimeMillis()
        if (now - lastConnectAttempt < 2000L) return
        val pin = link.usbPinOrNull() ?: return
        connecting = true
        lastConnectAttempt = now

        Thread({
            var raw: SSLSocket? = null
            try {
                val f = link.getPinnedFactory(pin)
                raw = (f.createSocket() as SSLSocket).apply {
                    tcpNoDelay = true
                    soTimeout = 3000
                    connect(InetSocketAddress("127.0.0.1", 8765), 1000)
                    startHandshake()
                }

                val nonce = ByteArray(16).also { random.nextBytes(it) }
                val secKey = base64Encode(nonce)
                val sha = MessageDigest.getInstance("SHA-1")
                    .digest((secKey + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11").toByteArray(Charsets.US_ASCII))
                val expectedAccept = base64Encode(sha)

                val writer = BufferedWriter(OutputStreamWriter(raw.outputStream, Charsets.US_ASCII))
                writer.write("GET /api/display/touch HTTP/1.1\r\n")
                writer.write("Host: 127.0.0.1:8765\r\n")
                writer.write("Upgrade: websocket\r\n")
                writer.write("Connection: Upgrade\r\n")
                writer.write("Sec-WebSocket-Key: $secKey\r\n")
                writer.write("Sec-WebSocket-Version: 13\r\n")
                writer.write("Authorization: Bearer ${link.usbAuthToken()}\r\n\r\n")
                writer.flush()

                val reader = BufferedReader(InputStreamReader(raw.inputStream, Charsets.US_ASCII))
                val status = reader.readLine() ?: throw IllegalStateException("No HTTP status")
                if (!status.contains("101")) throw IllegalStateException("Upgrade rejected: $status")
                var accepted = false
                while (true) {
                    val line = reader.readLine() ?: break
                    if (line.isEmpty()) break
                    if (line.startsWith("Sec-WebSocket-Accept:", ignoreCase = true) &&
                        line.substringAfter(':').trim() == expectedAccept
                    ) {
                        accepted = true
                    }
                }
                if (!accepted) throw IllegalStateException("Sec-WebSocket-Accept mismatch")
                raw.soTimeout = 0

                synchronized(wsLock) {
                    if (closed) {
                        try { raw.close() } catch (_: Exception) {}
                        return@Thread
                    }
                    wsSocket = raw
                    wsOut = raw.outputStream
                }

                val socketRef = raw
                Thread({
                    try {
                        val buf = ByteArray(64)
                        while (socketRef.inputStream.read(buf) != -1 && !closed) {
                            // Server never sends display touch responses.
                        }
                    } catch (_: Exception) {
                    }
                    closeSocket(socketRef)
                }, "pb-touch-ws-in").start()
            } catch (_: Exception) {
                try { raw?.close() } catch (_: Exception) {}
            } finally {
                connecting = false
            }
        }, "pb-touch-ws").start()
    }

    private fun base64Encode(b: ByteArray): String {
        val t = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/"
        val sb = StringBuilder()
        var i = 0
        while (i < b.size) {
            val b0 = b[i++].toInt() and 0xFF
            if (i < b.size) {
                val b1 = b[i++].toInt() and 0xFF
                if (i < b.size) {
                    val b2 = b[i++].toInt() and 0xFF
                    sb.append(t[b0 ushr 2])
                    sb.append(t[((b0 and 3) shl 4) or (b1 ushr 4)])
                    sb.append(t[((b1 and 0xF) shl 2) or (b2 ushr 6)])
                    sb.append(t[b2 and 0x3F])
                } else {
                    sb.append(t[b0 ushr 2])
                    sb.append(t[((b0 and 3) shl 4) or (b1 ushr 4)])
                    sb.append(t[(b1 and 0xF) shl 2])
                    sb.append('=')
                }
            } else {
                sb.append(t[b0 ushr 2])
                sb.append(t[(b0 and 3) shl 4])
                sb.append("==")
            }
        }
        return sb.toString()
    }
}
