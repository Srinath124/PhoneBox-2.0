package net.oxog.phonebox.deskpanel

import android.app.Activity
import android.os.Bundle
import android.view.View
import android.widget.FrameLayout
import android.widget.ImageView

class DesktopDisplayActivity : Activity() {
    private lateinit var controller: DesktopDisplayController
    private var thread: Thread? = null

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val view = ImageView(this)
        view.systemUiVisibility = (View.SYSTEM_UI_FLAG_FULLSCREEN
            or View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
            or View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY)
        setContentView(view)
        controller = DesktopDisplayController("127.0.0.1", 9001, view)
        controller.start()
        thread = Thread {
            while (true) {
                try { controller.tick() } catch (_: InterruptedException) { break }
            }
        }.also { it.start() }
    }

    override fun onDestroy() {
        controller.stop()
        thread?.interrupt()
        super.onDestroy()
    }
}
