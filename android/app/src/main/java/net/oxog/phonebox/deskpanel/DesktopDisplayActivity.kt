package net.oxog.phonebox.deskpanel

import android.app.Activity
import android.content.Intent
import android.graphics.Matrix
import android.os.Bundle
import android.view.GestureDetector
import android.view.MotionEvent
import android.view.Surface
import android.view.View
import android.view.WindowManager
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.TextView

class DesktopDisplayActivity : Activity() {
    companion object {
        const val EXTRA_HOST = "host"
        const val EXTRA_PORT = "port"
        const val EXTRA_INPUT_PORT = "inputPort"
    }

    private lateinit var controller: DesktopDisplayController
    private lateinit var touchClient: DisplayTouchClient
    private lateinit var overlay: TextView
    private var streamThread: Thread? = null

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)

        val host = intent.getStringExtra(EXTRA_HOST) ?: "127.0.0.1"
        val port = intent.getIntExtra(EXTRA_PORT, 9001)
        val inputPort = intent.getIntExtra(EXTRA_INPUT_PORT, 9002)

        val imageView = ImageView(this).apply {
            scaleType = ImageView.ScaleType.FIT_CENTER
            systemUiVisibility = (View.SYSTEM_UI_FLAG_FULLSCREEN
                or View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                or View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY)
        }

        overlay = TextView(this).apply {
            setTextColor(0xFFFFFFFF.toInt())
            setBackgroundColor(0x66000000.toInt())
            textSize = 12f
            setPadding(16, 8, 16, 8)
            text = "Connecting..."
        }

        val root = FrameLayout(this)
        root.addView(imageView, FrameLayout.LayoutParams(
            FrameLayout.LayoutParams.MATCH_PARENT,
            FrameLayout.LayoutParams.MATCH_PARENT))
        root.addView(overlay, FrameLayout.LayoutParams(
            FrameLayout.LayoutParams.WRAP_CONTENT,
            FrameLayout.LayoutParams.WRAP_CONTENT))
        setContentView(root)

        controller = DesktopDisplayController(host, port, imageView) { fps, width, height, latency, status ->
            val resolution = if (width > 0 && height > 0) "$width x $height" else "--"
            overlay.text = "Status: $status | FPS: ${"%.1f".format(fps)} | $resolution | Latency: ${latency}ms"
        }
        touchClient = DisplayTouchClient(host, inputPort)

        val gestureDetector = GestureDetector(this, object : GestureDetector.SimpleOnGestureListener() {
            override fun onFling(e1: MotionEvent?, e2: MotionEvent?, velocityX: Float, velocityY: Float): Boolean {
                if (e1 == null || e2 == null) return false
                val swipeDown = e2.y - e1.y > 150f && velocityY > 200f
                val swipeFromLeft = e1.x < 80f && e2.x - e1.x > 150f
                if (swipeDown || swipeFromLeft) {
                    openDashboard()
                    return true
                }
                return false
            }
        })

        imageView.setOnTouchListener { _, event ->
            gestureDetector.onTouchEvent(event)
            val (nx, ny) = normalizeTouch(imageView, event.x, event.y) ?: return@setOnTouchListener false
            val action = when (event.actionMasked) {
                MotionEvent.ACTION_DOWN -> "down"
                MotionEvent.ACTION_UP -> "up"
                MotionEvent.ACTION_MOVE -> "move"
                MotionEvent.ACTION_CANCEL -> "up"
                else -> null
            }
            if (action != null) {
                try { touchClient.send(nx, ny, action, currentRotation()) } catch (_: Exception) { }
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

    private fun currentRotation(): Int = when (windowManager.defaultDisplay.rotation) {
        Surface.ROTATION_0 -> 0
        Surface.ROTATION_90 -> 90
        Surface.ROTATION_180 -> 180
        Surface.ROTATION_270 -> 270
        else -> 0
    }

    private fun openDashboard() {
        runOnUiThread { startActivity(Intent(this@DesktopDisplayActivity, MainActivity::class.java)) }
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