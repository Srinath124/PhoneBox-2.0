package net.oxog.phonebox.deskpanel

import android.app.Activity
import android.content.Intent
import android.graphics.Matrix
import android.os.Bundle
import android.view.MotionEvent
import android.view.View
import android.widget.ImageView

class DesktopDisplayActivity : Activity() {
    companion object {
        const val EXTRA_HOST = "host"
        const val EXTRA_PORT = "port"
        const val EXTRA_INPUT_PORT = "inputPort"
    }

    private lateinit var controller: DesktopDisplayController
    private lateinit var touchClient: DisplayTouchClient
    private var streamThread: Thread? = null

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val host = intent.getStringExtra(EXTRA_HOST) ?: "127.0.0.1"
        val port = intent.getIntExtra(EXTRA_PORT, 9001)
        val inputPort = intent.getIntExtra(EXTRA_INPUT_PORT, 9002)

        val view = ImageView(this).apply {
            scaleType = ImageView.ScaleType.FIT_CENTER
            systemUiVisibility = (View.SYSTEM_UI_FLAG_FULLSCREEN
                or View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                or View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY)
        }
        setContentView(view)

        controller = DesktopDisplayController(host, port, view)
        touchClient = DisplayTouchClient(host, inputPort)

        view.setOnTouchListener { v, event ->
            val (nx, ny) = normalizeTouch(view, event.x, event.y) ?: return@setOnTouchListener false
            val action = when (event.actionMasked) {
                MotionEvent.ACTION_DOWN -> "down"
                MotionEvent.ACTION_UP -> "up"
                MotionEvent.ACTION_MOVE -> "move"
                MotionEvent.ACTION_CANCEL -> "up"
                else -> null
            }
            if (action != null) {
                try { touchClient.send(nx, ny, action, 0) } catch (_: Exception) { }
            }
            true
        }

        controller.start()
        streamThread = Thread { controller.run() }.also { it.start() }
    }

    override fun onDestroy() {
        controller.stop()
        streamThread?.interrupt()
        try { touchClient.close() } catch (_: Exception) { }
        super.onDestroy()
    }

    private fun normalizeTouch(view: ImageView, x: Float, y: Float): Pair<Float, Float>? {
        val drawable = view.drawable ?: return null
        val inverse = Matrix()
        if (!view.imageMatrix.invert(inverse)) return null
        val pts = floatArrayOf(x, y)
        inverse.mapPoints(pts)
        val w = drawable.intrinsicWidth.toFloat().coerceAtLeast(1f)
        val h = drawable.intrinsicHeight.toFloat().coerceAtLeast(1f)
        val nx = (pts[0] / w).coerceIn(0f, 1f)
        val ny = (pts[1] / h).coerceIn(0f, 1f)
        return nx to ny
    }
}