package net.oxog.phonebox.deskpanel

import android.widget.ImageView

/**
 * Coordinates stream client, renderer, reconnect and rotation.
 */
class DesktopDisplayController(host: String, port: Int, view: ImageView) {
    private val reconnect = DisplayStreamReconnect(host, port)
    private val renderer = DisplayStreamRenderer(view)
    private var running = false

    fun start() { running = true }
    fun stop() { running = false; try { reconnect.connect().close() } catch (_: Exception) {} }
    fun tick() {
        if (!running) return
        try { renderer.render(reconnect.readFrame()) } catch (_: Exception) { reconnect.connect() }
    }
}
