package net.oxog.phonebox.deskpanel

import android.graphics.BitmapFactory
import android.widget.ImageView

class DesktopDisplayController(
    private val host: String,
    private val port: Int,
    private val view: ImageView,
    private val onMetrics: (Float, Int, Int, Long, String) -> Unit
) {
    private val reconnect = DisplayStreamReconnect(host, port)
    @Volatile private var running = false

    fun start() { running = true }

    fun run() {
        var frames = 0
        var fpsStart = System.currentTimeMillis()
        var fps = 0f
        while (running) {
            try {
                val client = reconnect.connect()
                view.post { onMetrics(fps, 0, 0, 0L, "Connected") }
                while (running) {
                    val (frame, timestamp) = client.readFrame()
                    val bmp = BitmapFactory.decodeByteArray(frame, 0, frame.size)
                        ?: throw IllegalStateException("invalid JPEG frame")
                    val now = System.currentTimeMillis()
                    frames++
                    val elapsed = now - fpsStart
                    if (elapsed >= 1000) {
                        fps = frames * 1000f / elapsed
                        frames = 0
                        fpsStart = now
                    }
                    val latency = now - timestamp
                    view.post {
                        view.setImageBitmap(bmp)
                        onMetrics(fps, bmp.width, bmp.height, latency, "Connected")
                    }
                }
            } catch (_: Exception) {
                reconnect.disconnect()
                view.post { onMetrics(fps, 0, 0, 0L, "Reconnecting") }
                try { Thread.sleep(1000) } catch (_: InterruptedException) { break }
            }
        }
    }

    fun stop() {
        running = false
        reconnect.disconnect()
    }
}