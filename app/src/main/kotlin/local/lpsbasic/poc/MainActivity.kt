package local.lpsbasic.poc

import android.Manifest
import android.animation.TimeAnimator
import android.app.Activity
import android.content.Context
import android.content.Intent
import android.content.pm.ActivityInfo
import android.content.pm.PackageManager
import android.content.res.Configuration
import android.graphics.Bitmap
import android.graphics.Color
import android.graphics.Rect
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.os.Build
import android.os.Bundle
import android.os.SystemClock
import android.util.Log
import android.util.TypedValue
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.view.WindowInsets
import android.view.WindowInsetsController
import android.view.WindowManager
import android.view.animation.AccelerateDecelerateInterpolator
import android.view.animation.LinearInterpolator
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.TextView
import java.io.File
import java.io.IOException
import java.net.BindException
import java.lang.ref.WeakReference
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import kotlin.random.Random

/**
 * Full-screen player: shows the newest complete photo that arrives from the source chosen in the settings
 * (the built-in FTP server, a MediaStore folder such as DCIM/CameraPort, or another FTP server).
 */
class MainActivity : Activity() {
    private lateinit var cfg: Config
    private var configErrors: List<String> = emptyList()   // blocking: nothing is shown until the file is corrected
    private var loadedConfigStamp = -1L
    private var editorOpenedForStamp = -2L

    private lateinit var stage: FrameLayout
    private lateinit var imgA: ImageView
    private lateinit var imgB: ImageView
    private lateinit var status: TextView
    private lateinit var startPanel: LinearLayout     // logo band (top), the moving text below it
    private lateinit var logo: ImageView              // scrolls through logoBand
    private lateinit var logoBand: FrameLayout
    private lateinit var textArea: FrameLayout        // textBlock (status text, contact address) moves up and down in it
    private lateinit var textBlock: LinearLayout
    private lateinit var contact: TextView            // the website, below the status text
    private lateinit var cardsView: QrCardsView       // QR cards (StartQr) below the text, moving the other way
    private var cardsKey = ""
    private lateinit var batteryBox: LinearLayout     // the low battery warning over the photos (Battery.kt)
    private lateinit var batteryTitle: TextView
    private lateinit var batteryText: TextView
    private val batteryBack = GradientDrawable()
    private val batterySchedule = BatteryAlertSchedule()
    private var batteryShown = ""
    private var cardsBeside = false                   // the cards in a column beside the text (wide screen, long text)
    private var motion: TimeAnimator? = null          // runs while the start screen shows (StartMotion)
    private var current: ImageView? = null
    private var imageShown = false
    private var sourceStatus = ""
    private var lastRandom: Transition? = null

    private var watcher: Watcher<Bitmap>? = null
    private var finishTransition: (() -> Unit)? = null

    // built-in FTP server (ftp_server = builtin): runs while the app is on the screen
    @Volatile private var ftpGeneration = 0   // a start thread from an earlier start keeps going only while it is current
    private var ftpThread: Thread? = null
    @Volatile private var ftpServer: FtpServer? = null
    @Volatile private var ftpStatus = ""
    private val events = ArrayList<String>()   // the last FTP events, shown on the start screen

    // photos from another FTP server (location = ftp://...)
    private var remote: RemoteSource? = null

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        loadConfig()
        buildViews()
        applyWindowSettings()
        SettingsServer.ensure(this)   // the settings page: in the app, and on the network with the page password
        BatteryWatch.start(this)
    }

    override fun onStart() {
        super.onStart()
        started = WeakReference(this)
        startPlayback()
        stage.removeCallbacks(batteryTick)
        batteryTick.run()
    }

    override fun onStop() {
        super.onStop()
        if (started?.get() === this) started = null
        stage.removeCallbacks(batteryTick)
        stopPlayback()
    }

    // ---- low battery: a blinking box over the photos or the start screen ([Battery] screen_warning)

    private val batteryTick = object : Runnable {
        override fun run() {
            updateBatteryBox()
            stage.postDelayed(this, BatteryAlertSchedule.BLINK_MS)
        }
    }

    private fun updateBatteryBox() {
        val r = BatteryWatch.reading
        val now = SystemClock.elapsedRealtime()
        val low = r != null && BatteryAdvice.screenLow(r, cfg)
        if (r == null || !batterySchedule.visible(low, r.level, now)) {
            if (batteryBox.visibility != View.GONE) { batteryBox.visibility = View.GONE; batteryShown = "" }
            return
        }
        val title = "Low battery: ${r.level}%"
        val body = (listOf(BatteryAdvice.state(r, BatteryWatch.minutesLeft())) + BatteryAdvice.advice(r).map { "\u2022 $it" }).joinToString("\n")
        val w = stage.width.takeIf { it > 0 } ?: resources.displayMetrics.widthPixels
        val h = stage.height.takeIf { it > 0 } ?: resources.displayMetrics.heightPixels
        val key = "$title\n$body\n$w x $h"
        if (key != batteryShown) {
            batteryShown = key
            // large enough to read from a few steps away, on a phone or on a big screen
            val short = minOf(w, h).toFloat()
            batteryTitle.setTextSize(TypedValue.COMPLEX_UNIT_PX, short * 0.06f)
            batteryText.setTextSize(TypedValue.COMPLEX_UNIT_PX, short * 0.033f)
            batteryTitle.text = title
            batteryText.text = body
            val pad = (short * 0.03f).toInt()
            batteryBox.setPadding(pad, pad, pad, pad)
            batteryBack.cornerRadius = short * 0.02f
            batteryBack.setStroke(maxOf(4, (short * 0.006f).toInt()), Color.rgb(255, 82, 82))
            (batteryBox.layoutParams as FrameLayout.LayoutParams).apply {
                width = (w * if (w > h) 0.8f else 0.94f).toInt()
                bottomMargin = (h * 0.03f).toInt()
            }
            batteryBox.requestLayout()
        }
        batteryBack.setColor(if (BatteryAlertSchedule.blinkOn(now)) Color.rgb(198, 40, 40) else Color.rgb(26, 26, 26))
        batteryBox.visibility = View.VISIBLE
    }

    /** Plays with the settings of the file (read again when it was changed, or when a restart was asked). */
    private fun startPlayback() {
        if (configFile(this).lastModified() != loadedConfigStamp || restartAsked) { // edited meanwhile, or Restart
            restartAsked = false
            stopWatcher()
            watcher = null          // the next watcher and sources use the new settings
            remote = null
            sourceStatus = ""
            events.clear()
            loadConfig()
            SettingsServer.ensure(this)   // [Web] changed in the file (for example from a PC over USB)
            applyWindowSettings()
            resetStage()
        }
        status.removeCallbacks(refreshStatus)
        refreshStatus.run()
        if (configErrors.isNotEmpty()) {
            // Wrong file: do not play. Open the editor once for this version of the file; after Cancel the
            // errors stay on screen and a long-press opens the editor again.
            if (editorOpenedForStamp != loadedConfigStamp) {
                editorOpenedForStamp = loadedConfigStamp
                openEditor()
            }
            return
        }
        when (cfg.sourceMode) {
            SourceMode.BUILTIN_FTP -> { startFtpServer(); startWatcher() }
            SourceMode.REMOTE_FTP -> { startRemote(); startWatcher() }
            SourceMode.MEDIA_FOLDER ->
                if (hasPermission()) startWatcher()
                else requestPermissions(arrayOf(mediaPermission()), REQUEST_MEDIA)   // from Android 6 (before: hasPermission)
        }
    }

    private fun stopPlayback() {
        status.removeCallbacks(refreshStatus)
        stopMotion()
        finishTransitionNow()
        stopWatcher()
        remote?.stop()
        stopFtpServer()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) hideSystemBars()
    }

    override fun onConfigurationChanged(newConfig: Configuration) {
        super.onConfigurationChanged(newConfig)
        current?.let { v -> (v.tag as? Bitmap)?.let { layoutFor(v, it) } }
    }

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        if (requestCode != REQUEST_MEDIA) return
        if (hasPermission() && configErrors.isEmpty() && cfg.sourceMode == SourceMode.MEDIA_FOLDER) startWatcher() else updateStatus()
    }

    // ---- configuration

    private fun loadConfig() {
        val file = configFile(this)
        if (!file.exists()) {
            try { file.writeText(DEFAULT_INI) } catch (e: Exception) { Log.w(TAG, "cannot create $file: $e") }
        }
        val errors = ArrayList<String>()
        val parsed = try { Config.parse(file.readText(), errors) } catch (e: Exception) {
            errors.add("The file cannot be read: $e")
            null
        }
        cfg = if (errors.isEmpty() && parsed != null) parsed else Config() // with errors only the defaults are used for the screen
        configErrors = errors
        loadedConfigStamp = file.lastModified()
        errors.forEach { Log.w(TAG, "config error: $it") }
        if (errors.isEmpty()) Log.i(TAG, "config loaded from $file; source ${cfg.sourceMode} ${cfg.folder}")
        else Log.w(TAG, "config $file has ${errors.size} error(s): not playing")
    }

    /** The settings form (SettingsActivity); the plain text editor when the page cannot run. */
    private fun openEditor() {
        startActivity(Intent(this, SettingsActivity::class.java))
    }

    private fun applyWindowSettings() {
        requestedOrientation = when (cfg.screenOrientation) {
            ScreenOrientation.AUTO -> ActivityInfo.SCREEN_ORIENTATION_FULL_SENSOR
            ScreenOrientation.LANDSCAPE -> ActivityInfo.SCREEN_ORIENTATION_LANDSCAPE
            ScreenOrientation.PORTRAIT -> ActivityInfo.SCREEN_ORIENTATION_PORTRAIT
            ScreenOrientation.LANDSCAPE_REVERSE -> ActivityInfo.SCREEN_ORIENTATION_REVERSE_LANDSCAPE
            ScreenOrientation.PORTRAIT_REVERSE -> ActivityInfo.SCREEN_ORIENTATION_REVERSE_PORTRAIT
        }
        if (cfg.keepAwake) window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        else window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        if (Build.VERSION.SDK_INT >= 28) window.attributes = window.attributes.also {   // screens with a notch exist from Android 9
            it.layoutInDisplayCutoutMode = WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES
        }
        window.setBackgroundDrawable(android.graphics.drawable.ColorDrawable(cfg.backgroundColor))
        stage.setBackgroundColor(cfg.backgroundColor)
    }

    @Suppress("DEPRECATION")
    private fun hideSystemBars() {
        if (Build.VERSION.SDK_INT >= 30) {
            window.setDecorFitsSystemWindows(false)
            window.insetsController?.let {
                it.hide(WindowInsets.Type.statusBars() or WindowInsets.Type.navigationBars())
                it.systemBarsBehavior = WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            }
        } else {
            window.decorView.systemUiVisibility = (View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY or View.SYSTEM_UI_FLAG_FULLSCREEN or
                View.SYSTEM_UI_FLAG_HIDE_NAVIGATION or View.SYSTEM_UI_FLAG_LAYOUT_STABLE or
                View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN or View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION)
        }
    }

    // ---- views

    private fun buildViews() {
        stage = FrameLayout(this)
        stage.clipChildren = true
        fun newImage() = ImageView(this).apply {
            scaleType = ImageView.ScaleType.FIT_CENTER
            visibility = View.GONE
            layoutParams = FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT)
            setLayerType(View.LAYER_TYPE_HARDWARE, null)
        }
        imgA = newImage()
        imgB = newImage()
        status = TextView(this).apply {
            setTextColor(Color.rgb(150, 150, 150))
            textSize = 18f
            gravity = Gravity.CENTER
            setPadding(48, 0, 48, 0)
            layoutParams = LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT)
        }
        val dp = resources.displayMetrics.density
        logo = ImageView(this).apply {
            setImageResource(R.drawable.lps_logo)
            scaleType = ImageView.ScaleType.FIT_CENTER
            adjustViewBounds = true
            layoutParams = FrameLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, (72 * dp).toInt()).apply {
                gravity = Gravity.START or Gravity.TOP
                topMargin = (16 * dp).toInt()
                bottomMargin = (8 * dp).toInt()
            }
        }
        contact = TextView(this).apply {
            setTextColor(Color.rgb(150, 150, 150))
            textSize = 16f
            text = CONTACT
            // a link to the website (where one can also write an e-mail)
            paintFlags = paintFlags or android.graphics.Paint.UNDERLINE_TEXT_FLAG
            setOnClickListener {
                try { startActivity(Intent(Intent.ACTION_VIEW, android.net.Uri.parse(WEBSITE))) }
                catch (e: Exception) { Log.w(TAG, "cannot open $WEBSITE: $e") }
            }
            layoutParams = LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
                gravity = Gravity.CENTER_HORIZONTAL
                topMargin = (8 * dp).toInt()
                bottomMargin = (16 * dp).toInt()
            }
        }
        // Everything moves against burn-in (StartMotion): the logo through its band, the text block and the row of QR
        // cards up and down in opposite directions, each in its own band.
        logoBand = FrameLayout(this).apply {
            clipChildren = true
            layoutParams = LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT)
            addView(logo)
        }
        textBlock = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            layoutParams = FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT,
                Gravity.TOP)
            addView(status)
            addView(contact)
        }
        cardsView = QrCardsView(this).apply {
            layoutParams = FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.TOP)
        }
        textArea = FrameLayout(this).apply {
            clipChildren = true
            layoutParams = LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f)
            addView(textBlock)
            addView(cardsView)
        }
        startPanel = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            layoutParams = FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT)
            addView(logoBand)
            addView(textArea)
        }
        stage.addView(imgA)
        stage.addView(imgB)
        stage.addView(startPanel)
        batteryTitle = TextView(this).apply {
            setTextColor(Color.WHITE)
            typeface = Typeface.DEFAULT_BOLD
        }
        batteryText = TextView(this).apply {
            setTextColor(Color.WHITE)
            setLineSpacing(0f, 1.15f)
        }
        batteryBox = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            background = batteryBack
            visibility = View.GONE
            translationZ = 10f                         // above the photos and their transitions
            layoutParams = FrameLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT,
                Gravity.BOTTOM or Gravity.CENTER_HORIZONTAL)
            addView(batteryTitle)
            addView(batteryText)
        }
        stage.addView(batteryBox)
        stage.setOnLongClickListener {
            openEditor()
            true
        }
        setContentView(stage)
    }

    private fun resetStage() {
        for (v in listOf(imgA, imgB)) {
            v.animate().cancel()
            v.setImageDrawable(null)
            v.tag = null
            v.visibility = View.GONE
        }
        current = null
        imageShown = false
    }

    // The phone's address can change (Wi-Fi reconnects, hotspot starts): refresh the start screen every few seconds.
    private val refreshStatus = object : Runnable {
        override fun run() {
            updateStatus()
            if (!imageShown) status.postDelayed(this, 3000)
        }
    }

    private fun updateStatus() {
        if (configErrors.isNotEmpty()) {
            val lines = mutableListOf("Live Photo Show Basic ${BuildConfigInfo.version(this)}",
                "The settings file ${Config.FILE_NAME} has errors. Photos are not shown until it is corrected.")
            lines += configErrors.take(8)
            if (configErrors.size > 8) lines += "... and ${configErrors.size - 8} more"
            lines += "Long-press the screen to correct the settings."
            showStatus(lines)
            showCards(emptyList())
            return
        }
        if (imageShown || !cfg.showStatusText) { startPanel.visibility = View.GONE; stopMotion(); return }
        val lines = mutableListOf<String>()
        when (cfg.sourceMode) {
            SourceMode.BUILTIN_FTP -> {
                lines += sourceStatus.ifEmpty { "Waiting for the first photo from the camera" }
                lines += ftpLine()
                synchronized(events) { lines += events }
            }
            SourceMode.REMOTE_FTP -> {
                remote?.let { lines += it.statusLine() }
                if (sourceStatus.isNotEmpty()) lines += sourceStatus
            }
            SourceMode.MEDIA_FOLDER -> {
                when {
                    !hasPermission() -> lines += listOf("Photo access is needed to read ${cfg.relativePath}.",
                        "Allow it when asked, or in Settings > Apps > LPS Basic > Permissions (allow all photos).")
                    sourceStatus.isNotEmpty() -> lines += sourceStatus
                    else -> lines += "Waiting for the first photo in ${cfg.relativePath}"
                }
                lines += NetworkAddresses.describe(this)
            }
        }
        lines += "Long-press the screen to change the settings."
        SettingsServer.networkUrls().takeIf { it.isNotEmpty() }?.let {
            lines += "Settings page: " + it.joinToString("  or  ") +
                (if (cfg.webDefaultPassword) "   (password: ${Config.DEFAULT_WEB_PASSWORD}, still the default: change it in the settings)" else "")
        }
        SettingsServer.portNote().takeIf { it.isNotEmpty() }?.let { lines += it }
        StartLayout.screenNotice(stage.width, stage.height).takeIf { it.isNotEmpty() }?.let { lines += "! $it" }
        // The phone's name on its own line, right below the program name.
        showStatus(lines, "Live Photo Show Basic ${BuildConfigInfo.version(this)}\n${deviceName()}")
        showCards(startCards())
    }

    /** The QR cards of the start screen: Wi-Fi ([Hotspot] ssid and password) and LPS Send (the built-in FTP server). */
    private fun startCards(): List<StartQr.Card> {
        val list = ArrayList<StartQr.Card>()
        if (cfg.hotspotSsid.isNotEmpty())
            StartQr.card(StartQr.WIFI, listOf(StartQr.wifiText(cfg.hotspotSsid, cfg.hotspotPassword) to cfg.hotspotSsid))?.let { list.add(it) }
        if (cfg.sourceMode == SourceMode.BUILTIN_FTP && ftpServer != null) {
            val entries = NetworkAddresses.ipv4(this).take(2).map {
                StartQr.ftpText(it.address, cfg.ftpPort, cfg.ftpUser, cfg.ftpPassword) to "${it.address}:${cfg.ftpPort}"
            }
            StartQr.card(StartQr.SEND, entries)?.let { list.add(it) }
        }
        SettingsServer.networkUrls().take(2).map { it to it.removePrefix("http://").trimEnd('/') }.takeIf { it.isNotEmpty() }
            ?.let { StartQr.card(StartQr.SETTINGS, it) }?.let { list.add(it) }
        return list
    }

    /** Lays the cards out again when they or the text change (after the layout pass: the sizes are known then). */
    private fun showCards(list: List<StartQr.Card>) {
        val key = list.joinToString("|") { c -> c.kind + ":" + c.entries.joinToString(",") { it.caption } } +
            "|" + status.text.length + "|" + stage.width + "x" + stage.height
        if (key == cardsKey) return
        cardsKey = key
        textArea.post {
            val w = stage.width
            val screenMin = minOf(stage.width, stage.height).toFloat()
            if (w <= 0 || screenMin <= 0) { cardsKey = ""; return@post }
            val sizes = applyStartSizes(screenMin)
            // the height below the logo band (the band itself is laid out again with the new sizes after this)
            val h = stage.height - sizes.logoBand
            val (minSide, maxSide) = StartLayout.qrSides(screenMin)
            fun textHeight(width: Int): Int {
                textBlock.measure(View.MeasureSpec.makeMeasureSpec(width, View.MeasureSpec.EXACTLY), View.MeasureSpec.makeMeasureSpec(0, View.MeasureSpec.UNSPECIFIED))
                return textBlock.measuredHeight
            }
            setBeside(false, 0, 0)
            val textH = textHeight(w)
            cardsView.show(list, sizes.text, w - 2 * sizes.margin, h - textH - sizes.edge - sizes.room, minSide, maxSide, StartLayout.QR_SCALE)
            val overStacked = textH + cardsView.gap + cardsView.rowHeight + sizes.room - h
            if (list.isNotEmpty() && overStacked > 0 && stage.width > stage.height) {
                // a wide screen with a long text: the text on the left, the cards in a column on the right, each moving
                // up and down through the whole height (the other way)
                val colMax = (w - 3 * sizes.margin) * 0.45f
                cardsView.show(list, sizes.text, colMax, h - sizes.room, minSide, maxSide, StartLayout.QR_SCALE)
                val colW = cardsView.rowWidth.toInt() + 1
                val textW = (w - 3 * sizes.margin - colW).toInt()
                status.setPadding(0, 0, 0, 0)
                val besideH = textHeight(textW)
                if (maxOf(besideH.toFloat(), cardsView.rowHeight) + sizes.room - h < overStacked) setBeside(true, textW, colW, sizes.margin.toInt())
                else {
                    status.setPadding(sizes.margin.toInt(), 0, sizes.margin.toInt(), 0)
                    cardsView.show(list, sizes.text, w - 2 * sizes.margin, h - textH - sizes.edge - sizes.room, minSide, maxSide, StartLayout.QR_SCALE)
                }
            }
        }
    }

    /**
     * Everything of the start screen in proportion to the short side of the screen, as on Windows and the Raspberry
     * Pi (the same look from 1280 x 720 up, also turned); the text not smaller than 12 dp on a phone in the hand. The
     * start screen is a display: the phone's font size setting does not change it.
     */
    private fun applyStartSizes(screenMin: Float): StartLayout.Sizes {
        val z = StartLayout.sizes(screenMin, 12 * resources.displayMetrics.density)
        status.setTextSize(android.util.TypedValue.COMPLEX_UNIT_PX, z.text * StartLayout.TEXT_SCALE)
        contact.setTextSize(android.util.TypedValue.COMPLEX_UNIT_PX, z.text * StartLayout.TEXT_SCALE)
        status.setPadding(z.margin.toInt(), 0, z.margin.toInt(), 0)
        (logo.layoutParams as FrameLayout.LayoutParams).apply {
            height = z.logo.toInt()
            topMargin = z.edge.toInt()
            bottomMargin = (z.edge / 2).toInt()
            logo.layoutParams = this
        }
        (contact.layoutParams as LinearLayout.LayoutParams).apply {
            topMargin = (z.edge / 2).toInt()
            bottomMargin = z.edge.toInt()
            contact.layoutParams = this
        }
        return z
    }

    /** The text on the left (textWidth wide) and the cards on the right (cardsWidth), or the cards centred below the text. */
    private fun setBeside(on: Boolean, textWidth: Int, cardsWidth: Int, margin: Int = 0) {
        cardsBeside = on
        textBlock.layoutParams = FrameLayout.LayoutParams(if (on) textWidth else ViewGroup.LayoutParams.MATCH_PARENT,
            ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.TOP or Gravity.START).apply { leftMargin = if (on) margin else 0 }
        cardsView.layoutParams = FrameLayout.LayoutParams(if (on) cardsWidth else ViewGroup.LayoutParams.MATCH_PARENT,
            ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.TOP or Gravity.END).apply { rightMargin = if (on) margin else 0 }
    }

    private fun deviceName(): String = deviceName(this, cfg)

    /** The values to enter in the camera's FTP profile, or why the built-in FTP server is not running. */
    private fun ftpLine(): String {
        if (ftpServer == null) return ftpStatus.ifEmpty { "FTP server starting..." }
        val addrs = NetworkAddresses.ipv4(this)
        val server = if (addrs.isEmpty()) "(no network: turn on the hotspot or Wi-Fi)"
                     else addrs.joinToString("  or  ") { "${it.address} (${it.label})" }
        return "Camera FTP settings:  server $server   port ${cfg.ftpPort}   user ${cfg.ftpUser}   Password: ${cfg.ftpPassword}"
    }

    /** The start screen text with one empty line between its lines; [heading] goes on top as it is. */
    private fun showStatus(lines: List<String>, heading: String? = null) {
        val body = lines.flatMap { it.split("\n") }.filter { it.isNotBlank() }.joinToString("\n\n")
        val text = if (heading == null) body else heading + "\n\n" + body
        // the first line (program and version) in bold
        val end = text.indexOf('\n').let { if (it < 0) text.length else it }
        status.text = android.text.SpannableString(text).apply {
            setSpan(android.text.style.StyleSpan(android.graphics.Typeface.BOLD), 0, end, android.text.Spanned.SPAN_EXCLUSIVE_EXCLUSIVE)
        }
        startPanel.visibility = View.VISIBLE
        startMotion()
    }

    /** Moves the start screen for every frame while it shows; stopped while photos are shown (no work). */
    private fun startMotion() {
        if (motion != null) return
        motion = TimeAnimator().apply {
            setTimeListener { _, totalMs, _ ->
                val t = totalMs / 1000.0
                logo.translationX = Math.round(StartMotion.logoX(t, logoBand.width.toDouble(), logo.width.toDouble())).toFloat()
                val f = StartMotion.verticalFraction(t)
                val total = textArea.height.toDouble()
                val textH = textBlock.height.toDouble()
                val rowH = if (cardsView.cards.isNotEmpty()) cardsView.height.toDouble() else 0.0
                if (rowH > 0 && cardsBeside) {
                    // side by side: each through the whole height, the other way
                    textBlock.translationY = Math.round(StartMotion.offset(f, total, textH)).toFloat()
                    if (textBlock.clipBounds != null) textBlock.clipBounds = null
                    cardsView.translationY = Math.round(StartMotion.offset(1 - f, total, rowH)).toFloat()
                } else if (rowH <= 0) {
                    textBlock.translationY = Math.round(StartMotion.offset(f, total, textH)).toFloat()
                    if (textBlock.clipBounds != null) textBlock.clipBounds = null
                } else {
                    // the text in its band at the top, the row of cards in the band below it, the other way
                    val gap = cardsView.gap.toDouble()
                    val slack = total - textH - gap - rowH
                    val band = if (slack >= 0) textH + slack / 2 else maxOf(status.lineHeight * 1.4, total - gap - rowH)
                    val ty = Math.round(StartMotion.offset(f, band, textH)).toInt()
                    textBlock.translationY = ty.toFloat()
                    // taller than its band: it scrolls through it, only the part inside the band is drawn (never
                    // behind the QR codes)
                    textBlock.clipBounds = if (slack >= 0) null else Rect(0, -ty, textBlock.width, Math.round(band).toInt() - ty)
                    cardsView.translationY = Math.round(band + gap + StartMotion.offset(1 - f, total - band - gap, rowH)).toFloat()
                }
            }
            start()
        }
    }

    private fun stopMotion() {
        motion?.cancel()
        motion = null
    }

    // ---- watcher

    private fun mediaPermission() =
        if (Build.VERSION.SDK_INT >= 33) Manifest.permission.READ_MEDIA_IMAGES else Manifest.permission.READ_EXTERNAL_STORAGE

    /** Before Android 6 the permissions are given when the app is installed. */
    private fun hasPermission() = Build.VERSION.SDK_INT < 23 || checkSelfPermission(mediaPermission()) == PackageManager.PERMISSION_GRANTED

    private fun receivedFolder(): File = receivedFolder(this)

    private fun createSource(): CandidateSource = when (cfg.sourceMode) {
        SourceMode.BUILTIN_FTP -> FolderSource(receivedFolder().also { it.mkdirs() }, cfg)
        SourceMode.REMOTE_FTP -> FolderSource(remote!!.cache, cfg)
        SourceMode.MEDIA_FOLDER -> MediaStoreSource(contentResolver, cfg)
    }

    private fun startWatcher() {
        if (watcher == null) {
            watcher = Watcher(
                cfg, createSource(),
                decode = { _, data -> ImageDecoding.decode(data, cfg, screenLongSide()) },
                onItem = { c, bmp -> runOnUiThread { present(c.name, bmp) } },
                onStatus = { s -> runOnUiThread { sourceStatus = s; updateStatus() } },
                log = { Log.i(TAG, it) }
            )
        }
        watcher?.signalIdle()
        watcher?.start()
    }

    private fun stopWatcher() {
        watcher?.stop()
    }

    private fun startRemote() {
        val r = remote ?: RemoteSource(cfg, remoteCache(this),
            onDownloaded = { watcher?.wake() },
            onChanged = { runOnUiThread { updateStatus() } },
            log = { Log.i(TAG, it) }
        ).also { it.prepareCache(); remote = it }
        r.start()
    }

    // ---- built-in FTP server

    private fun startFtpServer() {
        if (ftpThread != null) return
        val gen = ++ftpGeneration
        val c = cfg
        val folder = receivedFolder()
        val t = Thread({
            try {
                while (gen == ftpGeneration) {
                    val s = FtpServer(c.ftpPort, c.ftpUser, c.ftpPassword, c.ftpPassiveFirst, c.ftpPassiveLast, folder,
                        c.ftpMaxConnections,
                        onUploaded = { _, _ -> watcher?.wake() },
                        onEvent = { addEvent(it) },
                        log = { Log.i(TAG, it) })
                    try {
                        s.start()
                    } catch (e: IOException) {
                        val why = if (e is BindException)
                            "port ${c.ftpPort} is already used by another app (Camera Port or another FTP app? stop it or change [FTP server] port)"
                        else e.message ?: e.toString()
                        setFtpStatus("FTP server not running: $why")
                        Thread.sleep(5000)   // tried again: the other app may be stopped meanwhile
                        continue
                    }
                    synchronized(this) {
                        if (gen == ftpGeneration) ftpServer = s else s.stop()
                    }
                    setFtpStatus("")
                    break
                }
            } catch (e: InterruptedException) {
                // stopped
            }
        }, "LPS-FTP-start")
        t.isDaemon = true
        ftpThread = t
        t.start()
    }

    private fun stopFtpServer() {
        ftpGeneration++
        ftpThread?.interrupt()
        ftpThread = null
        synchronized(this) {
            ftpServer?.stop()
            ftpServer = null
        }
        ftpStatus = ""
    }

    private fun setFtpStatus(s: String) {
        if (s == ftpStatus) return
        ftpStatus = s
        if (s.isNotEmpty()) Log.w(TAG, s)
        runOnUiThread { updateStatus() }
    }

    private fun addEvent(text: String) {
        synchronized(events) {
            events.add(SimpleDateFormat("HH:mm:ss", Locale.ROOT).format(Date()) + "  " + text)
            while (events.size > 3) events.removeAt(0)
        }
        runOnUiThread { updateStatus() }
    }

    private fun screenLongSide(): Int {
        val m = resources.displayMetrics
        return maxOf(m.widthPixels, m.heightPixels)
    }

    // ---- presentation

    private fun chooseTransition(): Transition {
        if (cfg.transition != Transition.RANDOM) return cfg.transition
        val set = cfg.randomSet
        if (set.size == 1) return set[0]
        var t: Transition
        do { t = set[Random.nextInt(set.size)] } while (t == lastRandom)
        lastRandom = t
        return t
    }

    /** Fits the view to the stage; turns it by 90 degrees when match_screen_orientation asks for it. */
    private fun layoutFor(v: ImageView, bmp: Bitmap) {
        val sw = stage.width
        val sh = stage.height
        var rotate = 0f
        if (cfg.matchScreenOrientation && sw > 0 && sh > 0) {
            val imagePortrait = bmp.height > bmp.width
            val imageLandscape = bmp.width > bmp.height
            val screenPortrait = sh > sw
            if ((imagePortrait && !screenPortrait) || (imageLandscape && screenPortrait))
                rotate = if (cfg.matchRotationClockwise) 90f else -90f
        }
        val lp = v.layoutParams as FrameLayout.LayoutParams
        if (rotate != 0f) { lp.width = sh; lp.height = sw } else { lp.width = ViewGroup.LayoutParams.MATCH_PARENT; lp.height = ViewGroup.LayoutParams.MATCH_PARENT }
        lp.gravity = Gravity.CENTER
        v.layoutParams = lp
        v.rotation = rotate
    }

    private fun reset(v: ImageView) {
        v.animate().cancel()
        v.translationX = 0f
        v.translationY = 0f
        v.alpha = 1f
    }

    private fun present(name: String, bmp: Bitmap) {
        val prev = current
        val next = if (prev === imgA) imgB else imgA
        val t = chooseTransition()

        reset(next)
        if (prev != null) reset(prev)
        next.setImageBitmap(bmp)
        next.tag = bmp
        layoutFor(next, bmp)
        next.visibility = View.VISIBLE
        next.bringToFront()
        current = next
        imageShown = true
        startPanel.visibility = View.GONE
        stopMotion()

        var done = false
        val finish = {
            if (!done) {
                done = true
                finishTransition = null
                reset(next)
                if (prev != null) {
                    reset(prev)
                    prev.setImageDrawable(null)
                    prev.tag = null
                    prev.visibility = View.GONE
                }
                watcher?.signalIdle()
            }
        }
        finishTransition = finish

        val ms = cfg.transitionMs.toLong()
        if (t == Transition.CUT || ms <= 0L) { finish(); return }
        val w = stage.width.toFloat()
        val h = stage.height.toFloat()
        val ease = AccelerateDecelerateInterpolator()
        when (t) {
            Transition.FADE -> {
                next.alpha = 0f
                next.animate().alpha(1f).setDuration(ms).setInterpolator(LinearInterpolator()).withEndAction(finish).start()
            }
            Transition.SLIDE_LEFT -> slide(next, prev, true, w, -w, ms, ease, finish)
            Transition.SLIDE_RIGHT -> slide(next, prev, true, -w, w, ms, ease, finish)
            Transition.SLIDE_UP -> slide(next, prev, false, h, -h, ms, ease, finish)
            Transition.SLIDE_DOWN -> slide(next, prev, false, -h, h, ms, ease, finish)
            else -> finish()
        }
        Log.i(TAG, "presented $name with $t")
    }

    // The new image enters from 'from' while the old one is pushed out to 'prevTo'.
    private fun slide(next: ImageView, prev: ImageView?, horizontal: Boolean, from: Float, prevTo: Float, ms: Long,
                      ease: android.view.animation.Interpolator, finish: () -> Unit) {
        if (horizontal) next.translationX = from else next.translationY = from
        val inAnim = next.animate().setDuration(ms).setInterpolator(ease).withEndAction(finish)
        if (horizontal) inAnim.translationX(0f) else inAnim.translationY(0f)
        inAnim.start()
        if (prev != null) {
            val outAnim = prev.animate().setDuration(ms).setInterpolator(ease)
            if (horizontal) outAnim.translationX(prevTo) else outAnim.translationY(prevTo)
            outAnim.start()
        }
    }

    private fun finishTransitionNow() {
        finishTransition?.invoke()
    }

    companion object {
        private const val TAG = "LPS"
        private const val REQUEST_MEDIA = 1
        private const val CONTACT = "info@andreavivoda.com"
        private const val WEBSITE = "https://www.andreavivoda.com/"

        /** Folder of the photos received by the built-in FTP server (readable over USB). */
        fun receivedFolder(context: Context): File = File(context.getExternalFilesDir(null) ?: context.filesDir, "Received")

        /** Cache of the photos downloaded from another FTP server (location = ftp://...). */
        fun remoteCache(context: Context): File = File(context.cacheDir, "remote-cache")

        /** lps-basic.ini in the app's external files folder (readable and editable over USB), else internal storage. */
        fun configFile(context: Context): File {
            val dir = context.getExternalFilesDir(null) ?: context.filesDir
            return File(dir, Config.FILE_NAME)
        }

        /** [Display] device_name, or the phone's name (Settings > About phone), or its model. */
        fun deviceName(context: Context, cfg: Config): String {
            if (cfg.deviceName.isNotEmpty()) return cfg.deviceName
            val name = if (Build.VERSION.SDK_INT < 25) null     // the phone's name is a setting from Android 7.1
                else try { android.provider.Settings.Global.getString(context.contentResolver, android.provider.Settings.Global.DEVICE_NAME) } catch (e: Exception) { null }
            return name?.takeIf { it.isNotBlank() } ?: Build.MODEL ?: "Android"
        }

        private var started: WeakReference<MainActivity>? = null
        @Volatile private var restartAsked = false

        /**
         * The player starts again with the saved settings (Save or Restart in the settings page): now when it is on the
         * screen, otherwise when it comes back (the settings page in front of it).
         */
        fun restartPlayer() {
            restartAsked = true
            val a = started?.get() ?: return
            a.stopPlayback()
            a.startPlayback()
        }
    }
}

object BuildConfigInfo {
    fun version(context: Context): String =
        try { context.packageManager.getPackageInfo(context.packageName, 0).versionName ?: "" } catch (e: Exception) { "" }
}
