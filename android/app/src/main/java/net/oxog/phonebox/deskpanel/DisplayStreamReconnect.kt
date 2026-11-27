package net.oxog.phonebox.deskpanel

/**
 * Reconnect wrapper around DisplayStreamClient.
 */
class DisplayStreamReconnect(private val host: String, private val port: Int) {
    private var client: DisplayStreamClient? = null

    fun connect(): DisplayStreamClient {
        client?.let { try { it.close() } catch (_: Exception) {} }
        client = DisplayStreamClient(host, port)
        return client!!
    }

    fun readFrame(): ByteArray = client!!.readFrame()
}
