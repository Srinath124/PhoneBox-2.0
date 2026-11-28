package net.oxog.phonebox.deskpanel

class DisplayStreamReconnect(private val host: String, private val port: Int) {
    private var client: DisplayStreamClient? = null

    @Synchronized
    fun connect(): DisplayStreamClient {
        client?.let { try { it.close() } catch (_: Exception) { } }
        client = DisplayStreamClient(host, port)
        return client!!
    }

    fun readFrame(): Pair<ByteArray, Long> = client!!.readFrame()

    @Synchronized
    fun disconnect() {
        client?.let { try { it.close() } catch (_: Exception) { } }
        client = null
    }
}