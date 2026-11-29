package net.oxog.phonebox.deskpanel

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import java.io.BufferedInputStream
import java.io.ByteArrayOutputStream
import java.io.EOFException
import java.io.InputStream
import java.util.concurrent.atomic.AtomicInteger
import javax.net.ssl.HttpsURLConnection

/**
 * Reads an HTTP multipart/x-mixed-replace MJPEG stream from the PhoneBox Windows agent over the
 * pinned ADB reverse USB tunnel (127.0.0.1:8765) and emits decoded [Bitmap] frames alongside live
 * FPS, bandwidth, and resolution diagnostics.
 */
class FrameStreamClient(
    private val link: AgentLink,
    private val onFrame: (Bitmap, Stats) -> Unit,
    private val onState: (State) -> Unit,
) {
    data class Stats(
        val fps: Double,
        val kbps: Long,
        val width: Int,
        val height: Int,
        val latencyMs: Long,
        val sequence: Long,
    )

    data class State(
        val status: String,
        val message: String,
        val width: Int = 0,
        val height: Int = 0,
        val fps: Double = 0.0,
        val kbps: Long = 0,
        val latencyMs: Long = 0,
    )

    private val generation = AtomicInteger(0)
    @Volatile private var testMode = false
    @Volatile private var thread: Thread? = null
    @Volatile private var currentConnection: HttpsURLConnection? = null

    fun setTestMode(enabled: Boolean) {
        if (testMode == enabled) return
        testMode = enabled
        if (generation.get() > 0 && thread?.isAlive == true) {
            stop()
            start(testMode)
        }
    }

    fun start(useTestPattern: Boolean = testMode) {
        testMode = useTestPattern
        val gen = generation.incrementAndGet()
        thread?.interrupt()
        disconnectQuietly()
        val t = Thread({ runLoop(gen) }, "pb-display-stream-$gen")
        thread = t
        t.start()
    }

    fun stop() {
        generation.incrementAndGet()
        disconnectQuietly()
        thread?.interrupt()
        thread = null
    }

    private fun disconnectQuietly() {
        try {
            currentConnection?.disconnect()
        } catch (_: Exception) {
        }
        currentConnection = null
    }

    private fun runLoop(gen: Int) {
        var backoffMs = 500L
        while (generation.get() == gen) {
            onState(State("connecting", "Connecting over USB..."))
            var conn: HttpsURLConnection? = null
            try {
                val path = if (testMode) "/api/display/stream?test=true" else "/api/display/stream"
                conn = link.usbDisplayConnection(path)
                if (conn == null) {
                    onState(State("no_usb", "USB ADB tunnel not ready. Plug USB cable in with USB debugging on."))
                    sleepQuiet(gen, backoffMs)
                    backoffMs = (backoffMs * 2).coerceAtMost(4000L)
                    continue
                }
                currentConnection = conn
                conn.connectTimeout = 2000
                conn.readTimeout = 10000
                conn.useCaches = false
                conn.requestMethod = "GET"

                val code = conn.responseCode
                if (code != 200) {
                    val msg = if (code == 401 || code == 403) "USB key authenticating ($code)..." else "HTTP $code from agent"
                    onState(State("error", msg))
                    try { (if (code >= 400) conn.errorStream else conn.inputStream)?.close() } catch (_: Exception) {}
                    conn.disconnect()
                    currentConnection = null
                    sleepQuiet(gen, backoffMs)
                    backoffMs = (backoffMs * 2).coerceAtMost(4000L)
                    continue
                }

                backoffMs = 500L
                onState(State("connected", if (testMode) "Streaming test pattern..." else "Connected to Windows display"))
                BufferedInputStream(conn.inputStream, 65_536).use { input ->
                    readMultipartLoop(gen, input)
                }
            } catch (e: InterruptedException) {
                break
            } catch (e: Exception) {
                if (generation.get() != gen) break
                onState(State("reconnecting", "Stream interrupted: ${e.message ?: "retrying"}"))
            } finally {
                try { conn?.disconnect() } catch (_: Exception) {}
                if (currentConnection === conn) currentConnection = null
            }

            if (generation.get() == gen) {
                sleepQuiet(gen, backoffMs)
                backoffMs = (backoffMs * 2).coerceAtMost(4000L)
            }
        }
    }

    private fun readMultipartLoop(gen: Int, input: BufferedInputStream) {
        var windowStart = System.currentTimeMillis()
        var framesInWindow = 0
        var bytesInWindow = 0L
        var currentFps = 0.0
        var currentKbps = 0L

        while (generation.get() == gen) {
            // Skip any leading blank lines before boundary.
            var line = readAsciiLine(input) ?: throw EOFException("Stream closed")
            while (line.isEmpty() || !line.startsWith("--")) {
                if (generation.get() != gen) return
                line = readAsciiLine(input) ?: throw EOFException("Stream closed")
            }

            var contentLength = -1
            var headerWidth = 0
            var headerHeight = 0
            var seq = 0L
            var captureTs = 0L

            while (generation.get() == gen) {
                val hdr = readAsciiLine(input) ?: throw EOFException("Unexpected EOF in frame headers")
                if (hdr.isEmpty()) break
                val colon = hdr.indexOf(':')
                if (colon <= 0) continue
                val key = hdr.substring(0, colon).trim().lowercase()
                val valStr = hdr.substring(colon + 1).trim()
                when (key) {
                    "content-length" -> contentLength = valStr.toIntOrNull() ?: -1
                    "x-frame-width" -> headerWidth = valStr.toIntOrNull() ?: 0
                    "x-frame-height" -> headerHeight = valStr.toIntOrNull() ?: 0
                    "x-frame-seq" -> seq = valStr.toLongOrNull() ?: 0L
                    "x-capture-ts" -> captureTs = valStr.toLongOrNull() ?: 0L
                }
            }

            val jpegBytes = if (contentLength > 0 && contentLength <= MAX_FRAME_BYTES) {
                readExactly(input, contentLength)
            } else if (contentLength == 0) {
                continue
            } else {
                // Fallback EOI marker scan if server omitted Content-Length.
                readUntilJpegEnd(input)
            }

            if (generation.get() != gen) return

            val opts = BitmapFactory.Options().apply {
                inPreferredConfig = Bitmap.Config.RGB_565
            }
            val bitmap = BitmapFactory.decodeByteArray(jpegBytes, 0, jpegBytes.size, opts) ?: continue

            val now = System.currentTimeMillis()
            val w = if (headerWidth > 0) headerWidth else bitmap.width
            val h = if (headerHeight > 0) headerHeight else bitmap.height
            val latencyMs = if (captureTs > 0 && now >= captureTs) (now - captureTs).coerceAtMost(9999L) else 0L

            framesInWindow++
            bytesInWindow += jpegBytes.size
            val elapsed = now - windowStart
            if (elapsed >= 1000L) {
                currentFps = (framesInWindow * 1000.0) / elapsed
                currentKbps = (bytesInWindow / 1024L) * 1000L / elapsed
                framesInWindow = 0
                bytesInWindow = 0L
                windowStart = now
            }

            onFrame(
                bitmap,
                Stats(
                    fps = currentFps,
                    kbps = currentKbps,
                    width = w,
                    height = h,
                    latencyMs = latencyMs,
                    sequence = seq,
                ),
            )
        }
    }

    private fun readAsciiLine(input: InputStream): String? {
        val sb = StringBuilder(64)
        var prevCr = false
        while (true) {
            val b = input.read()
            if (b == -1) return if (sb.isEmpty()) null else sb.toString()
            if (b == '\n'.code) {
                if (prevCr && sb.isNotEmpty()) sb.setLength(sb.length - 1)
                return sb.toString()
            }
            sb.append(b.toChar())
            prevCr = b == '\r'.code
            if (sb.length > 4096) throw IllegalStateException("Header line too long")
        }
    }

    private fun readExactly(input: InputStream, length: Int): ByteArray {
        val buf = ByteArray(length)
        var offset = 0
        while (offset < length) {
            val read = input.read(buf, offset, length - offset)
            if (read < 0) throw EOFException("Incomplete MJPEG frame ($offset/$length bytes)")
            offset += read
        }
        return buf
    }

    private fun readUntilJpegEnd(input: InputStream): ByteArray {
        val out = ByteArrayOutputStream(65_536)
        var prev = -1
        while (out.size() < MAX_FRAME_BYTES) {
            val cur = input.read()
            if (cur < 0) throw EOFException("Unexpected EOF during EOI scan")
            out.write(cur)
            if (prev == 0xFF && cur == 0xD9) return out.toByteArray()
            prev = cur
        }
        throw IllegalStateException("Frame exceeds max size")
    }

    private fun sleepQuiet(gen: Int, ms: Long) {
        if (generation.get() != gen) return
        try {
            Thread.sleep(ms)
        } catch (_: InterruptedException) {
        }
    }

    companion object {
        private const val MAX_FRAME_BYTES = 16 * 1024 * 1024
    }
}
