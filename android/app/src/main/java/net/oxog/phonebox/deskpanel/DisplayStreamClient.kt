package net.oxog.phonebox.deskpanel

import java.io.DataInputStream
import java.net.Socket

/**
 * Prototype client for the desktop stream. Decodes PNG frames from the agent.
 * Not a real extended monitor.
 */
class DisplayStreamClient(host: String, port: Int) {
    private val socket = Socket(host, port)
    private val input = DataInputStream(socket.getInputStream())

    fun readFrame(): ByteArray {
        val len = input.readInt()
        val buf = ByteArray(len)
        input.readFully(buf)
        return buf
    }

    fun close() = socket.close()
}
