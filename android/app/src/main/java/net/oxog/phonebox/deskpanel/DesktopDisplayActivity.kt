package net.oxog.phonebox.deskpanel

import android.app.Activity
import android.os.Bundle
import android.view.View
import android.widget.FrameLayout

/**
 * Desktop Display mode (prototype): full-screen surface for the streamed Windows desktop.
 * Not a real extended monitor; renders streamed frames from the agent.
 */
class DesktopDisplayActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val root = FrameLayout(this)
        root.systemUiVisibility = (View.SYSTEM_UI_FLAG_FULLSCREEN
            or View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
            or View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY)
        setContentView(root)
    }
}
