package local.lpsbasic.poc

import android.annotation.SuppressLint
import android.app.Activity
import android.app.AlertDialog
import android.content.ClipData
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.util.Log
import android.view.View
import android.view.WindowInsets
import android.webkit.JavascriptInterface
import android.webkit.JsResult
import android.webkit.ValueCallback
import android.webkit.WebChromeClient
import android.webkit.WebResourceRequest
import android.webkit.WebSettings
import android.webkit.WebView
import android.webkit.WebViewClient
import android.window.OnBackInvokedDispatcher
import android.widget.Toast

/**
 * The settings form (assets/settings-form.html, the same page as on the Raspberry Pi and Windows) in a WebView,
 * served by SettingsServer inside the phone. The same page opens from a computer on the network, with the page
 * password. When the page cannot run (no settings server, a WebView too old: WebViewCheck), the plain text editor
 * (ConfigActivity) opens instead.
 */
class SettingsActivity : Activity() {
    private var web: WebView? = null
    private var fileCallback: ValueCallback<Array<Uri>>? = null   // Import: the file chosen for the page
    private var pendingDelete: Pair<Config, List<MediaPhotos.Item>>? = null   // Delete photos: waiting for Android's question

    @SuppressLint("SetJavaScriptEnabled", "JavascriptInterface")
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        SettingsServer.ensure(this)
        val url = SettingsServer.localUrl()
        val agent = try { WebSettings.getDefaultUserAgent(this) } catch (e: Throwable) { null }   // no WebView: it throws
        val why = WebViewCheck.refusal(agent)
        val w = if (url == null || why.isNotEmpty()) null else try { WebView(this) } catch (e: Throwable) { null }
        if (w == null || url == null) {
            if (why.isNotEmpty()) Log.i("LPS", "Settings as text: $why ($agent)")
            startActivity(Intent(this, ConfigActivity::class.java).putExtra(ConfigActivity.EXTRA_NOTE, why))
            finish()
            return
        }
        w.settings.javaScriptEnabled = true
        w.settings.domStorageEnabled = false
        w.settings.allowFileAccess = false
        w.settings.allowContentAccess = false
        // The passwords of the form are settings of this app, not logins of the user: without this, Android offers to
        // save them in the user's password manager, with the server address as the user name.
        if (Build.VERSION.SDK_INT >= 26) w.importantForAutofill = View.IMPORTANT_FOR_AUTOFILL_NO_EXCLUDE_DESCENDANTS
        w.webViewClient = object : WebViewClient() {
            override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
                val u = request.url
                if (u.host == "127.0.0.1") return false
                try { startActivity(Intent(Intent.ACTION_VIEW, u)) } catch (_: Exception) {}
                return true                                // other addresses (the website): the browser, never here
            }
        }
        w.webChromeClient = object : WebChromeClient() {
            // the questions of the page (confirm, alert) as the app's own dialogs, without the page address above them
            override fun onJsConfirm(view: WebView, url: String, message: String, result: JsResult): Boolean {
                AlertDialog.Builder(this@SettingsActivity).setMessage(message)
                    .setPositiveButton("OK") { _, _ -> result.confirm() }
                    .setNegativeButton("Cancel") { _, _ -> result.cancel() }
                    .setOnCancelListener { result.cancel() }
                    .show()
                return true
            }
            override fun onJsAlert(view: WebView, url: String, message: String, result: JsResult): Boolean {
                AlertDialog.Builder(this@SettingsActivity).setMessage(message)
                    .setPositiveButton("OK") { _, _ -> result.confirm() }
                    .setOnCancelListener { result.confirm() }
                    .show()
                return true
            }
            override fun onShowFileChooser(view: WebView, callback: ValueCallback<Array<Uri>>, params: FileChooserParams): Boolean {
                fileCallback?.onReceiveValue(null)
                fileCallback = callback
                return try {
                    startActivityForResult(Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("*/*"), REQUEST_IMPORT)
                    true
                } catch (e: Exception) { fileCallback = null; false }
            }
        }
        w.addJavascriptInterface(Native(), "LPSNative")
        // Android 15 and later draw the app behind the status bar, the navigation bar and the keyboard: keep the page clear
        // (these insets exist from Android 11; before, the window stays clear of the bars by itself)
        if (Build.VERSION.SDK_INT >= 30) w.setOnApplyWindowInsetsListener { v, insets ->
            val b = insets.getInsets(WindowInsets.Type.systemBars() or WindowInsets.Type.displayCutout() or WindowInsets.Type.ime())
            v.setPadding(b.left, b.top, b.right, b.bottom)
            WindowInsets.CONSUMED
        }
        setContentView(w)
        web = w
        // Android 13 and later: the back button and gesture (enableOnBackInvokedCallback in the manifest)
        if (Build.VERSION.SDK_INT >= 33)
            onBackInvokedDispatcher.registerOnBackInvokedCallback(OnBackInvokedDispatcher.PRIORITY_DEFAULT) { leave() }
        title = "Live Photo Show Basic settings"
        w.loadUrl(url)                                     // the token changes at each start of the app: never a saved page
    }

    /** window.LPSNative of the page: Export > "Send to another device" with the Android share sheet (e-mail, Google
     *  Drive, another cloud, Bluetooth...); the file is handed over by ShareProvider. Delete photos of another FTP app. */
    inner class Native {
        /** Delete photos with ftp_server = external (DCIM/CameraPort...): the photos of the other FTP app, after Android's
         *  question (the page asked first). The result goes to photosDeleted() of the page. */
        @JavascriptInterface
        fun deletePhotos() {
            Thread {
                try {
                    val errors = ArrayList<String>()
                    val cfg = Config.parse(MainActivity.configFile(this@SettingsActivity).readText(), errors)
                    val why = if (errors.isNotEmpty()) "the settings file has errors: correct them first" else MediaPhotos.refusal(this@SettingsActivity, cfg)
                    if (why.isNotEmpty()) { photosDeleted(mapOf("error" to why)); return@Thread }
                    val items = MediaPhotos.list(contentResolver, cfg).take(MediaPhotos.MAX_PER_REQUEST)
                    if (items.isEmpty()) { photosDeleted(mapOf("deleted" to 0, "bytes" to 0, "failed" to 0, "left" to 0)); return@Thread }
                    runOnUiThread {
                        if (isFinishing || isDestroyed) return@runOnUiThread
                        try {
                            pendingDelete = cfg to items
                            @Suppress("DEPRECATION")
                            startIntentSenderForResult(MediaPhotos.deleteRequest(contentResolver, items), REQUEST_DELETE, null, 0, 0, 0)
                        } catch (e: Exception) {
                            pendingDelete = null
                            photosDeleted(mapOf("error" to e.toString()))
                        }
                    }
                } catch (e: Exception) { photosDeleted(mapOf("error" to e.toString())) }
            }.start()
        }


        /** The Home button of the page: back to the main screen of the app (the page asked first about changes). */
        @JavascriptInterface
        fun close() {
            runOnUiThread { finish() }
        }

        @JavascriptInterface
        fun shareFile(name: String, text: String) {
            runOnUiThread {
                try {
                    val uri = ShareProvider.put(this@SettingsActivity, name, text)
                    val send = Intent(Intent.ACTION_SEND).setType("text/plain")
                        .putExtra(Intent.EXTRA_STREAM, uri)
                        .putExtra(Intent.EXTRA_SUBJECT, name)
                        .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
                    send.clipData = ClipData.newRawUri(name, uri)
                    startActivity(Intent.createChooser(send, "Send the settings file to another device"))
                } catch (e: Exception) {
                    Log.w("LPS", "share: $e")
                    Toast.makeText(this@SettingsActivity, "Not sent: ${e.message}", Toast.LENGTH_LONG).show()
                }
            }
        }
    }

    @Deprecated("Deprecated in Java")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        @Suppress("DEPRECATION") super.onActivityResult(requestCode, resultCode, data)
        when (requestCode) {
            REQUEST_IMPORT -> {
                val uri = if (resultCode == RESULT_OK) data?.data else null
                fileCallback?.onReceiveValue(uri?.let { arrayOf(it) })
                fileCallback = null
            }
            REQUEST_DELETE -> {
                val (cfg, items) = pendingDelete ?: return
                pendingDelete = null
                val asked = resultCode == RESULT_OK
                Thread {
                    // what is gone now: the user may have said no, or some photos could not be deleted
                    val r = try {
                        val left = MediaPhotos.list(contentResolver, cfg)
                        val leftUris = left.mapTo(HashSet()) { it.uri }
                        val gone = items.filter { it.uri !in leftUris }
                        mapOf("deleted" to gone.size, "bytes" to gone.sumOf { it.size }, "failed" to (if (asked) items.size - gone.size else 0),
                            "left" to left.size, "cancelled" to (!asked && gone.isEmpty()))
                    } catch (e: Exception) { mapOf("error" to e.toString()) }
                    Log.i("LPS", "Delete photos in ${cfg.relativePath}: $r")
                    photosDeleted(r)
                }.start()
            }
        }
    }

    /** The result of Delete photos for the page. */
    private fun photosDeleted(r: Map<String, Any?>) {
        runOnUiThread { web?.evaluateJavascript("photosDeleted(${Json.write(r)})", null) }
    }

    /** Back before Android 13; from Android 13 the callback registered in onCreate calls leave(). */
    @Deprecated("Deprecated in Java")
    @SuppressLint("GestureBackNavigation")
    override fun onBackPressed() {
        if (web == null) { @Suppress("DEPRECATION") super.onBackPressed(); return }
        leave()
    }

    /** Back: leave the settings, asking first when there are changes not saved yet. */
    private fun leave() {
        val w = web ?: run { finish(); return }
        // changes not saved yet: ask first (the page knows: the form, or the text in expert mode)
        w.evaluateJavascript("(function(){try{return expert ? document.getElementById('text').value !== savedText : dirty();}catch(e){return false;}})()") { r ->
            if (r != "true") { finish(); return@evaluateJavascript }
            AlertDialog.Builder(this)
                .setTitle("Changes not saved")
                .setMessage("Leave the settings without saving your changes?")
                .setPositiveButton("Leave") { _, _ -> finish() }
                .setNegativeButton("Stay", null)
                .show()
        }
    }

    override fun onDestroy() {
        fileCallback?.onReceiveValue(null)
        fileCallback = null
        web?.destroy()
        web = null
        super.onDestroy()
    }

    companion object {
        private const val REQUEST_IMPORT = 11
        private const val REQUEST_DELETE = 12
    }
}
