package net.oxog.phonebox.deskpanel

import java.io.OutputStream
import java.net.Socket

class DisplayTouchClient(host: String, port: Int = 9002) {
    private val socket = Socket(host, port)
    private val out: OutputStream = socket.getOutputStream()

    fun send(x: Float, y: Float, action: String, rotation: Int = 0) {
        val json = TouchForwarder().toJson(x, y, action, rotation)
        out.write(json.toByteArray())
        out.flush()
    }

    fun close() = socket.close()
}
