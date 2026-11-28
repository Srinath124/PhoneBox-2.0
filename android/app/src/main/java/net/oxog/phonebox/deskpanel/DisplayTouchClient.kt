package net.oxog.phonebox.deskpanel

import java.io.OutputStream
import java.net.InetSocketAddress
import java.net.Socket

class DisplayTouchClient(private val host: String, private val port: Int = 9002) {
    private var socket: Socket? = null
    private var out: OutputStream? = null

    @Synchronized
    private fun ensureConnected() {
        val s = socket
        if (s != null && s.isConnected && !s.isClosed) return
        close()
        val newSocket = Socket()
        newSocket.connect(InetSocketAddress(host, port), 5000)
        socket = newSocket
        out = newSocket.getOutputStream()
    }

    fun send(x: Float, y: Float, action: String, rotation: Int = 0) {
        try {
            ensureConnected()
            val json = TouchForwarder().toJson(x, y, action, rotation)
            out?.write((json + "\n").toByteArray())
            out?.flush()
        } catch (_: Exception) {
            close()
        }
    }

    @Synchronized
    fun close() {
        try { out?.close() } catch (_: Exception) { }
        try { socket?.close() } catch (_: Exception) { }
        out = null
        socket = null
    }
}