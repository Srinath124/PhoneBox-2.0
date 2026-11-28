package net.oxog.phonebox.deskpanel

import java.io.BufferedInputStream
import java.io.DataInputStream
import java.net.InetSocketAddress
import java.net.Socket

class DisplayStreamClient(host: String, port: Int) {
    private val socket = Socket()
    private val input: DataInputStream

    init {
        socket.connect(InetSocketAddress(host, port), 5000)
        socket.soTimeout = 10000
        input = DataInputStream(BufferedInputStream(socket.getInputStream()))
    }

    fun readFrame(): ByteArray {
        val len = input.readInt() // big-endian, matches Windows side
        if (len <= 0 || len > 16 * 1024 * 1024) throw java.io.IOException("invalid frame length: $len")
        val buf = ByteArray(len)
        input.readFully(buf)
        return buf
    }

    fun close() {
        try { input.close() } catch (_: Exception) { }
        try { socket.close() } catch (_: Exception) { }
    }
}