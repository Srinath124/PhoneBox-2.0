package net.oxog.phonebox.deskpanel

import android.app.Activity
import android.content.Context
import android.content.Intent
import android.content.pm.ActivityInfo
import android.graphics.Bitmap
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Rect
import android.graphics.RectF
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.view.Gravity
import android.view.KeyEvent
import android.view.MotionEvent
import android.view.SurfaceHolder
import android.view.SurfaceView
import android.view.View
import android.view.ViewGroup
import android.view.WindowInsets
import android.view.WindowInsetsController
import android.view.WindowManager
import android.widget.Button
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import org.json.JSONObject
import java.util.Locale
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean

/**
 * Full-screen Windows Secondary Extended Display renderer and touch controller over USB ADB.
 * A deliberate swipe down from the top handle (or up from the bottom edge) reveals the control
 * overlay and PhoneBox dashboard shortcut without closing the display session.
 */
class SecondaryDisplayActivity : Activity() {

    private lateinit var link: AgentLink
    private lateinit var streamClient: FrameStreamClient
    private lateinit var touchSender: TouchEventSender

    private lateinit var imageView: ImageView
    private lateinit var drawerOverlay: View
    private lateinit var handlePill: TextView
    private lateinit var emptyBanner: LinearLayout
    private lateinit var emptyTitle: TextView
    private lateinit var emptyHint: TextView

    // Drawer metrics & control views
    private lateinit var drawerStatusText: TextView
    private lateinit var drawerMetricsText: TextView
    private lateinit var drawerResText: TextView
    private lateinit var drawerDriverText: TextView
    private lateinit var btnStartStop: Button
    private lateinit var btnTestMode: Button
    private lateinit var btnInputMode: Button
    private lateinit var btnRotate: Button

    private val uiHandler = Handler(Looper.getMainLooper())
    private val infoExecutor = Executors.newSingleThreadExecutor()
    private val renderLock = Any()
    private val surfaceReady = AtomicBoolean(false)
    private val renderRect = RectF()
    private val paint = Paint(Paint.FILTER_BITMAP_FLAG)

    @Volatile private var lastBitmap: Bitmap? = null
    @Volatile private var streamEnabled = true
    @Volatile private var testMode = false
    @Volatile private var orientationMode = 0 // 0=Auto, 1=Portrait (720x1280), 2=Landscape (1280x720)
    @Volatile private var destroyed = false
    @Volatile private var serverStatus = "connecting"
    @Volatile private var serverWidth = 0
    @Volatile private var serverHeight = 0
    @Volatile private var driverInstalled = false

    // Edge-swipe gesture detection to summon drawer/dashboard cleanly without interrupting drag gestures inside Windows
    private var trackingDrawerSwipe = false
    private var swipeFromTop = false
    private var swipeStartX = 0f
    private var swipeStartY = 0f

    private val infoPoller = object : Runnable {
        override fun run() {
            if (destroyed) return
            pollServerInfo()
            uiHandler.postDelayed(this, 1500L)
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
        orientationMode = 2

        link = AgentLink(this)
        touchSender = TouchEventSender(link)
        streamClient = FrameStreamClient(
            link = link,
            onFrame = { bmp, stats ->
                renderFrame(bmp)
                uiHandler.post { updateStatsUi(stats) }
            },
            onState = { st ->
                uiHandler.post { updateConnectionStateUi(st) }
            },
        )

        val root = FrameLayout(this).apply {
            setBackgroundColor(Color.BLACK)
        }

        imageView = ImageView(this).apply {
            scaleType = ImageView.ScaleType.FIT_CENTER
            setBackgroundColor(Color.BLACK)
        }
        imageView.setOnTouchListener { view, event ->
            handleSurfaceTouch(view, event)
        }
        root.addView(
            imageView,
            FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT),
        )

        // Centered notice when Windows has no virtual display driver active yet
        emptyBanner = buildEmptyBanner()
        root.addView(
            emptyBanner,
            FrameLayout.LayoutParams(dp(320), ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.CENTER),
        )

        // Subtle top-center handle pill so user always sees how to pull down controls or reach dashboard
        handlePill = TextView(this).apply {
            text = "—  Secondary Display · Swipe down  —"
            textSize = 11f
            setTextColor(0xCCEEF2F6.toInt())
            background = pillDrawable(0x880B1018.toInt(), 0x44FFFFFF.toInt())
            setPadding(dp(12), dp(4), dp(12), dp(4))
            setOnClickListener { showDrawer(true) }
        }
        root.addView(
            handlePill,
            FrameLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.TOP or Gravity.CENTER_HORIZONTAL).apply {
                topMargin = dp(8)
            },
        )

        drawerOverlay = buildDrawerOverlay()
        drawerOverlay.visibility = View.GONE
        root.addView(
            drawerOverlay,
            FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT),
        )

        setContentView(root)
        hideSystemUi()
        enableAndStartStream()
    }

    override fun dispatchKeyEvent(event: KeyEvent): Boolean {
        if (event.action == KeyEvent.ACTION_DOWN) {
            val ch = event.unicodeChar
            if (ch != 0) {
                touchSender.sendText(String(charArrayOf(ch.toChar())))
            } else {
                when (event.keyCode) {
                    KeyEvent.KEYCODE_ENTER -> touchSender.sendKey("enter")
                    KeyEvent.KEYCODE_DEL -> touchSender.sendKey("backspace")
                    KeyEvent.KEYCODE_TAB -> touchSender.sendKey("tab")
                    KeyEvent.KEYCODE_ESCAPE -> touchSender.sendKey("escape")
                }
            }
        }
        if (event.keyCode == KeyEvent.KEYCODE_BACK) return super.dispatchKeyEvent(event)
        return true
    }

    override fun onResume() {
        super.onResume()
        hideSystemUi()
        uiHandler.post(infoPoller)
        if (streamEnabled || testMode) {
            streamClient.start(testMode)
        }
    }

    override fun onPause() {
        uiHandler.removeCallbacks(infoPoller)
        streamClient.stop()
        super.onPause()
    }

    override fun onDestroy() {
        destroyed = true
        uiHandler.removeCallbacks(infoPoller)
        streamClient.stop()
        touchSender.close()
        infoExecutor.shutdownNow()
        synchronized(renderLock) {
            lastBitmap?.recycle()
            lastBitmap = null
        }
        super.onDestroy()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) hideSystemUi()
    }

    @Deprecated("Deprecated in Java")
    override fun onBackPressed() {
        if (drawerOverlay.visibility == View.VISIBLE) {
            showDrawer(false)
            return
        }
        @Suppress("DEPRECATION")
        super.onBackPressed()
    }

    private fun renderFrame(bmp: Bitmap) {
        synchronized(renderLock) {
            val prev = lastBitmap
            lastBitmap = bmp
            if (prev != null && prev !== bmp && !prev.isRecycled) prev.recycle()
            val viewW = imageView.width.toFloat().coerceAtLeast(1f)
            val viewH = imageView.height.toFloat().coerceAtLeast(1f)
            val bmpW = bmp.width.toFloat().coerceAtLeast(1f)
            val bmpH = bmp.height.toFloat().coerceAtLeast(1f)
            val scale = minOf(viewW / bmpW, viewH / bmpH)
            val dw = bmpW * scale
            val dh = bmpH * scale
            val left = (viewW - dw) / 2f
            val top = (viewH - dh) / 2f
            renderRect.set(left, top, left + dw, top + dh)
            imageView.post { imageView.setImageBitmap(bmp) }
        }
    }

    private fun drawBitmapLocked(holder: SurfaceHolder, bmp: Bitmap) {
        if (!surfaceReady.get() || bmp.isRecycled) return
        val canvas = try { holder.lockCanvas() } catch (_: Exception) { null } ?: return
        try {
            val cw = canvas.width.toFloat()
            val ch = canvas.height.toFloat()
            val bw = bmp.width.toFloat().coerceAtLeast(1f)
            val bh = bmp.height.toFloat().coerceAtLeast(1f)

            val scale = minOf(cw / bw, ch / bh)
            val dw = bw * scale
            val dh = bh * scale
            val left = (cw - dw) / 2f
            val top = (ch - dh) / 2f
            renderRect.set(left, top, left + dw, top + dh)

            canvas.drawColor(Color.BLACK)
            canvas.drawBitmap(bmp, Rect(0, 0, bmp.width, bmp.height), renderRect, paint)
        } finally {
            try { holder.unlockCanvasAndPost(canvas) } catch (_: Exception) {}
        }
    }

    private fun handleSurfaceTouch(view: View, event: MotionEvent): Boolean {
        val action = event.actionMasked
        val h = view.height.toFloat().coerceAtLeast(1f)
        val topZone = dp(28).toFloat()
        val bottomZone = h - dp(24).toFloat()

        if (action == MotionEvent.ACTION_DOWN) {
            swipeStartX = event.x
            swipeStartY = event.y
            trackingDrawerSwipe = (event.y <= topZone) || (event.y >= bottomZone)
            swipeFromTop = event.y <= topZone
        }

        if (trackingDrawerSwipe && action == MotionEvent.ACTION_MOVE) {
            val dy = event.y - swipeStartY
            val dx = kotlin.math.abs(event.x - swipeStartX)
            val pulled = if (swipeFromTop) dy > dp(56) else dy < -dp(56)
            if (pulled && dx < dp(80)) {
                trackingDrawerSwipe = false
                val cancel = MotionEvent.obtain(event).apply { setAction(MotionEvent.ACTION_CANCEL) }
                touchSender.handleTouchEvent(cancel, renderRect, view.width, view.height)
                cancel.recycle()
                showDrawer(true)
                return true
            }
        }

        if (action == MotionEvent.ACTION_UP || action == MotionEvent.ACTION_CANCEL) {
            trackingDrawerSwipe = false
        }

        val currentRect = synchronized(renderLock) { RectF(renderRect) }
        return touchSender.handleTouchEvent(event, currentRect, view.width, view.height)
    }

    private fun enableAndStartStream() {
        infoExecutor.execute {
            try {
                val r = link.request("POST", "/api/display/enable?enabled=true")
                r.body.close()
            } catch (_: Exception) {
            }
            pollServerInfo()
        }
        streamClient.start(testMode)
    }

    private fun pollServerInfo() {
        if (destroyed) return
        try {
            infoExecutor.execute {
                try {
                    val reply = link.request("GET", "/api/display/info")
                    val text = reply.body.bufferedReader().use { it.readText() }
                    if (reply.code == 200) {
                        val j = JSONObject(text)
                        val status = j.optString("status", "unknown")
                        val w = j.optInt("width", 0)
                        val h = j.optInt("height", 0)
                        val drv = j.optBoolean("driverInstalled", false)
                        val err = j.optString("error", "")
                        val dev = j.optString("deviceName", "")
                        val adapter = j.optString("adapterName", "")
                        uiHandler.post {
                            if (destroyed) return@post
                            serverStatus = status
                            serverWidth = w
                            serverHeight = h
                            driverInstalled = drv
                            applyServerInfoUi(status, w, h, drv, dev, adapter, err)
                        }
                    } else {
                        uiHandler.post {
                            if (!destroyed) drawerStatusText.text = "USB: ${link.route.name} · HTTP ${reply.code}"
                        }
                    }
                } catch (_: Exception) {
                }
            }
        } catch (_: Exception) {
        }
    }

    private fun updateStatsUi(stats: FrameStreamClient.Stats) {
        emptyBanner.visibility = View.GONE
        val fpsText = String.format(Locale.US, "%.1f", stats.fps)
        drawerMetricsText.text = "Rate: $fpsText FPS · ${stats.latencyMs} ms · ${stats.kbps} KB/s"
        drawerResText.text = "Resolution: ${stats.width} × ${stats.height} px"
        handlePill.text = String.format(Locale.US, "—  %dx%d · %.0f FPS · Swipe  —", stats.width, stats.height, stats.fps)
    }

    private fun updateConnectionStateUi(st: FrameStreamClient.State) {
        drawerStatusText.text = "Stream: ${st.message}"
        if (st.status == "no_usb" || st.status == "error") {
            if (lastBitmap == null) {
                emptyTitle.text = "Waiting for USB Connection"
                emptyHint.text = st.message + "\n\nEnsure USB debugging is enabled and PhoneBox desktop agent is running."
                emptyBanner.visibility = View.VISIBLE
            }
        }
    }

    private fun applyServerInfoUi(
        status: String,
        w: Int,
        h: Int,
        drv: Boolean,
        dev: String,
        adapter: String,
        err: String,
    ) {
        val routeName = when (link.route) {
            AgentLink.Route.USB -> "USB (ADB)"
            AgentLink.Route.WIFI -> "Wi-Fi"
            AgentLink.Route.NONE -> "Disconnected"
        }
        drawerDriverText.text = when {
            drv -> "Virtual monitor: $dev ($adapter)"
            status == "test" -> "Diagnostic test card active (virtual driver not required)"
            else -> "Virtual display driver: Not detected"
        }
        if (w > 0 && h > 0) {
            drawerResText.text = "Resolution: $w × $h px"
        }
        drawerStatusText.text = "Link: $routeName · Display state: $status"

        val waitingForMonitor = !testMode && (status == "no_display" || status == "disabled") && lastBitmap == null
        emptyBanner.visibility = if (waitingForMonitor) View.VISIBLE else View.GONE
        if (waitingForMonitor) {
            emptyTitle.text = if (status == "disabled") "Secondary Display Paused" else "No Extended Display Found"
            emptyHint.text = if (err.isNotEmpty()) {
                "$err\n\nOnce installed, open Windows Display Settings and select 'Extend these displays'. Use Test Stream below to verify USB streaming now."
            } else {
                "Waiting for a Windows extended display. Tap 'Run Test Stream' below to test USB streaming & touch right away."
            }
        }
    }

    private fun showDrawer(show: Boolean) {
        drawerOverlay.visibility = if (show) View.VISIBLE else View.GONE
        if (!show) hideSystemUi()
    }

    private fun buildEmptyBanner(): LinearLayout = LinearLayout(this).apply {
        orientation = LinearLayout.VERTICAL
        background = pillDrawable(0xEE101622.toInt(), 0x442DD4BF.toInt(), radiusDp = 18)
        setPadding(dp(20), dp(18), dp(20), dp(18))

        emptyTitle = TextView(context).apply {
            text = "Connecting..."
            textSize = 18f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(0xFFEEF2F6.toInt())
        }
        emptyHint = TextView(context).apply {
            text = "Opening USB stream..."
            textSize = 13f
            setTextColor(0xFF94A3B8.toInt())
            setPadding(0, dp(8), 0, dp(14))
        }
        val testBtn = actionButton("Run Test Stream", accent = true) {
            testMode = true
            btnTestMode.text = "Test Pattern: ON"
            emptyBanner.visibility = View.GONE
            streamClient.start(true)
        }
        val dashBtn = actionButton("Back to PhoneBox Dashboard", accent = false) {
            openDashboard()
        }
        addView(emptyTitle)
        addView(emptyHint)
        addView(testBtn, lpFull(0))
        addView(dashBtn, lpFull(dp(8)))
    }

    private fun buildDrawerOverlay(): View {
        val backdrop = FrameLayout(this).apply {
            setBackgroundColor(0xBB04070C.toInt())
            setOnClickListener { showDrawer(false) }
        }
        val card = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            background = pillDrawable(0xF5111824.toInt(), 0x33FFFFFF.toInt(), radiusDp = 18)
            setPadding(dp(18), dp(16), dp(18), dp(18))
            setOnClickListener { /* consume */ }
        }

        val header = TextView(this).apply {
            text = "Secondary Display Controls"
            textSize = 18f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(0xFFEEF2F6.toInt())
        }
        drawerStatusText = infoLine("Link: Connecting...")
        drawerResText = infoLine("Resolution: 1280 x 720 target")
        drawerMetricsText = infoLine("Rate: -- FPS · -- ms · -- KB/s")
        drawerDriverText = infoLine("Virtual monitor: Checking...")

        card.addView(header)
        card.addView(drawerStatusText, lpFull(dp(8)))
        card.addView(drawerResText, lpFull(dp(4)))
        card.addView(drawerMetricsText, lpFull(dp(4)))
        card.addView(drawerDriverText, lpFull(dp(4)))

        btnStartStop = actionButton("Pause Stream", accent = true) {
            streamEnabled = !streamEnabled
            if (streamEnabled) {
                btnStartStop.text = "Pause Stream"
                enableAndStartStream()
            } else {
                btnStartStop.text = "Resume Stream"
                testMode = false
                btnTestMode.text = "Test Pattern: OFF"
                streamClient.stop()
                infoExecutor.execute {
                    try { link.request("POST", "/api/display/enable?enabled=false").body.close() } catch (_: Exception) {}
                }
            }
        }

        btnTestMode = actionButton("Test Pattern: OFF", accent = false) {
            testMode = !testMode
            btnTestMode.text = if (testMode) "Test Pattern: ON" else "Test Pattern: OFF"
            streamClient.start(testMode)
        }

        btnInputMode = actionButton("Input: Touchscreen (Windows Touch)", accent = false) {
            if (touchSender.mode == TouchEventSender.InputMode.TOUCH) {
                touchSender.mode = TouchEventSender.InputMode.MOUSE
                btnInputMode.text = "Input: Mouse Cursor (Drag / Scroll)"
            } else {
                touchSender.mode = TouchEventSender.InputMode.TOUCH
                btnInputMode.text = "Input: Touchscreen (Windows Touch)"
            }
        }

        btnRotate = actionButton("Rotation: Auto", accent = false) {
            orientationMode = (orientationMode + 1) % 3
            when (orientationMode) {
                0 -> {
                    requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_FULL_SENSOR
                    btnRotate.text = "Rotation: Auto"
                }
                1 -> {
                    requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_SENSOR_PORTRAIT
                    btnRotate.text = "Rotation: Portrait"
                }
                else -> {
                    requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
                    btnRotate.text = "Rotation: Landscape"
                }
            }
        }

        val btnDash = actionButton("Open PhoneBox Dashboard (Keep Display)", accent = false) {
            openDashboard()
        }

        val btnCloseDrawer = actionButton("Return to Windows Desktop", accent = false) {
            showDrawer(false)
        }

        card.addView(btnStartStop, lpFull(dp(14)))
        card.addView(btnTestMode, lpFull(dp(8)))
        card.addView(btnInputMode, lpFull(dp(8)))
        card.addView(btnRotate, lpFull(dp(8)))
        card.addView(btnDash, lpFull(dp(8)))
        card.addView(btnCloseDrawer, lpFull(dp(8)))

        val scroll = ScrollView(this).apply {
            isFillViewport = false
            addView(card)
        }
        backdrop.addView(
            scroll,
            FrameLayout.LayoutParams(dp(340), ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.TOP or Gravity.CENTER_HORIZONTAL).apply {
                topMargin = dp(24)
                bottomMargin = dp(24)
            },
        )
        return backdrop
    }

    private fun openDashboard() {
        startActivity(
            Intent(this, MainActivity::class.java)
                .addFlags(Intent.FLAG_ACTIVITY_REORDER_TO_FRONT or Intent.FLAG_ACTIVITY_SINGLE_TOP),
        )
    }

    private fun infoLine(initial: String) = TextView(this).apply {
        text = initial
        textSize = 13f
        setTextColor(0xFFB5C2D3.toInt())
    }

    private fun actionButton(label: String, accent: Boolean, onClick: () -> Unit) = Button(this).apply {
        text = label
        isAllCaps = false
        textSize = 14f
        minimumHeight = dp(44)
        stateListAnimator = null
        setTextColor(if (accent) 0xFF041311.toInt() else 0xFFEEF2F6.toInt())
        background = pillDrawable(if (accent) 0xFF2DD4BF.toInt() else 0xFF1E293B.toInt(), if (accent) 0xFF2DD4BF.toInt() else 0x33FFFFFF.toInt(), radiusDp = 12)
        setOnClickListener { onClick() }
    }

    private fun pillDrawable(fill: Int, stroke: Int, radiusDp: Int = 99) = GradientDrawable().apply {
        setColor(fill)
        cornerRadius = dp(radiusDp).toFloat()
        setStroke(dp(1), stroke)
    }

    private fun lpFull(topMarginPx: Int) = LinearLayout.LayoutParams(
        ViewGroup.LayoutParams.MATCH_PARENT,
        ViewGroup.LayoutParams.WRAP_CONTENT,
    ).apply {
        topMargin = topMarginPx
    }

    private fun dp(v: Int): Int = (v * resources.displayMetrics.density).toInt()

    @Suppress("DEPRECATION")
    private fun hideSystemUi() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            window.setDecorFitsSystemWindows(false)
            window.insetsController?.let {
                it.hide(WindowInsets.Type.systemBars())
                it.systemBarsBehavior = WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            }
        } else {
            window.decorView.systemUiVisibility =
                View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY or
                    View.SYSTEM_UI_FLAG_LAYOUT_STABLE or
                    View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION or
                    View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN or
                    View.SYSTEM_UI_FLAG_HIDE_NAVIGATION or
                    View.SYSTEM_UI_FLAG_FULLSCREEN
        }
    }

    companion object {
        fun launch(context: Context) {
            context.startActivity(Intent(context, SecondaryDisplayActivity::class.java))
        }
    }
}
