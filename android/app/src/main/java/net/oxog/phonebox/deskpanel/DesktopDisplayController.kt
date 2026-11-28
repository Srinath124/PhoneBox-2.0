package net.oxog.phonebox.deskpanel

import android.widget.ImageView

class DesktopDisplayController(
    private val host: String,
    private val port: Int,
    private val view: ImageView
) {
    private val reconnect = DisplayStreamReconnect(host, port)
    private val renderer = DisplayStreamRenderer(view)
    @Volatile private var running = false

    fun start() { running = true }

    fun run() {
        while (running) {
            try {
                val client = reconnect.connect()
                while (running) {
                    val frame = client.readFrame()
                    view.post { renderer.render(frame) }
                }
            } catch (_: Exception) {
                reconnect.disconnect()
                try { Thread.sleep(1000) } catch (_: InterruptedException) { break }
            }
        }
    }

    fun stop() {
        running = false
        reconnect.disconnect()
    }
}