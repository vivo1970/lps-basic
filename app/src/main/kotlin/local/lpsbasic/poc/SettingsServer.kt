package local.lpsbasic.poc

import android.content.Context
import android.net.wifi.WifiManager
import android.os.Handler
import android.os.Looper
import android.os.StatFs
import android.util.Log
import java.io.File
import java.net.Inet4Address
import java.net.NetworkInterface
import java.security.SecureRandom

/**
 * The settings page of this phone (docs/SETTINGS-DESIGN.md): the HTTP server of SettingsHttp with the settings file,
 * and the form and schema from the assets (copied at build time from linux/lpsbasic, the same files as on the
 * Raspberry Pi and Windows). It runs in the app's process: inside the phone always (a long-press opens it in a
 * WebView), on the network with the page password ([Web] password, livephotoshow until changed; editor = true).
 */
object SettingsServer {
    private const val TAG = "LPS"
    private const val CONTACT = "info@andreavivoda.com"
    private const val WEBSITE = "https://www.andreavivoda.com/"
    private var http: SettingsHttp? = null
    @Volatile private var access = SettingsHttp.Access(false, "")
    @Volatile private var wantedPort = 0
    private var responder: Discovery? = null           // answers the Devices list of the other programs
    private var multicastLock: WifiManager.MulticastLock? = null
    private var appContext: Context? = null
    private val main = Handler(Looper.getMainLooper())

    /** Starts the server (once) and applies the [Web] settings of the file. */
    @Synchronized
    fun ensure(context: Context) {
        val app = context.applicationContext
        appContext = app
        val h = http ?: try { create(app).also { http = it } } catch (e: Exception) { Log.e(TAG, "Settings page: $e"); return }
        try { h.startLocal() } catch (e: Exception) { Log.e(TAG, "Settings page: ${e.message}") }
        apply(readConfig(app))
    }

    /** The page in the app's WebView: address inside the phone with the token, null when the server cannot run. */
    fun localUrl(): String? = http?.takeIf { it.localPort > 0 }?.let { "http://127.0.0.1:${it.localPort}/#token=${it.token}" }

    /** The addresses of the page on the network (one per Wi-Fi or hotspot of the phone); empty when not allowed. */
    fun networkUrls(): List<String> {
        val port = http?.networkPort ?: 0
        if (port == 0) return emptyList()
        val list = ArrayList<String>()
        try {
            for (ni in NetworkInterface.getNetworkInterfaces()) {
                if (!ni.isUp || ni.isLoopback) continue
                for (a in ni.inetAddresses) if (a is Inet4Address && a.isSiteLocalAddress) list.add("http://${a.hostAddress}:$port/")
            }
        } catch (_: Exception) {}
        return list.distinct()
    }

    /** Why the page is not on the network on the [Web] port (another app uses it), or "". */
    fun portNote(): String {
        val port = http?.networkPort ?: 0
        return if (access.network && port == 0) "The settings page cannot open port $wantedPort or the next ones."
        else if (access.network && port != wantedPort) "Port $wantedPort is used by another app: the settings page uses $port."
        else ""
    }

    @Synchronized
    private fun apply(cfg: Config) {
        access = SettingsHttp.Access(cfg.webOnNetwork, cfg.webPassword)
        wantedPort = cfg.webPort
        try { http?.setNetwork(cfg.webOnNetwork, cfg.webPort) } catch (e: Exception) { Log.e(TAG, "Settings page on the network: ${e.message}") }
        answerDevices(http?.networkPort ?: 0)
    }

    /** This phone answers the Devices list of the other programs while its page is on the network (port > 0). */
    private fun answerDevices(port: Int) {
        if (port > 0 && responder == null) {
            val app = appContext ?: return
            val d = Discovery {
                val p = http?.networkPort ?: 0
                if (p == 0) null else mapOf("product" to "lps-basic", "name" to "Live Photo Show Basic", "version" to BuildConfigInfo.version(app),
                    "platform" to "android", "device_name" to MainActivity.deviceName(app, readConfig(app)), "port" to p)
            }
            try {
                d.start(Discovery.PORT)
                responder = d
                // Wi-Fi chips may drop broadcasts to save power: keep them while the page is on the network
                multicastLock = try {
                    (app.getSystemService(Context.WIFI_SERVICE) as WifiManager).createMulticastLock("LPS-Basic-devices").apply { setReferenceCounted(false); acquire() }
                } catch (e: Exception) { null }
            } catch (e: Exception) { Log.w(TAG, "Devices list: this phone cannot answer on UDP port ${Discovery.PORT}: ${e.message}") }
        } else if (port == 0 && responder != null) {
            responder?.stop()
            responder = null
            try { multicastLock?.release() } catch (_: Exception) {}
            multicastLock = null
        }
    }

    private fun readConfig(context: Context): Config =
        try { Config.check(MainActivity.configFile(context).readText()).let { (c, p) -> if (p.isEmpty()) c else Config() } } catch (e: Exception) { Config() }

    private fun asset(app: Context, name: String): ByteArray = app.assets.open(name).use { it.readBytes() }

    /** The folders of the photos stored by the app for these settings (built-in FTP server, other FTP server). */
    private fun photoFolders(context: Context, cfg: Config): List<File> = when (cfg.sourceMode) {
        SourceMode.BUILTIN_FTP -> listOf(MainActivity.receivedFolder(context))
        SourceMode.REMOTE_FTP -> listOf(MainActivity.remoteCache(context))
        SourceMode.MEDIA_FOLDER -> emptyList()
    }

    private fun create(app: Context): SettingsHttp {
        val file = MainActivity.configFile(app)
        val host = object : SettingsApi.Host {
            override fun read(): String = if (file.exists()) file.readText() else DEFAULT_INI

            override fun write(text: String) {
                if (file.exists()) try { file.copyTo(File(file.parentFile, file.name + ".previous"), overwrite = true) } catch (_: Exception) {}
                val tmp = File(file.parentFile, file.name + ".new")
                tmp.writeText(text)
                if (!tmp.renameTo(file)) { file.writeText(text); tmp.delete() }
            }

            override fun info(cfg: Config): Map<String, Any?> = mapOf(
                "name" to "Live Photo Show Basic", "version" to BuildConfigInfo.version(app),
                "logo" to "/logo.png", "website" to WEBSITE, "contact" to CONTACT,
                "here" to "on this phone",
                "restart_note" to "Live Photo Show Basic starts again with the saved settings: the screen shows the start screen until the next photo arrives.",
                "saved_note" to "Saved. Live Photo Show Basic starts again with the new settings (start screen).",
            )

            override fun photos(kind: String): Map<String, Any?> {
                val errors = ArrayList<String>()
                val cfg = Config.parse(read(), errors)
                if (errors.isNotEmpty()) return mapOf("error" to "the settings file has errors: correct them first")
                if (cfg.sourceMode == SourceMode.MEDIA_FOLDER) {
                    // the photos of the other FTP app (DCIM/CameraPort...): Android asks on the phone before deleting them,
                    // so the page on the phone deletes them (SettingsActivity, "phone": true), never a computer's page
                    val why = MediaPhotos.refusal(app, cfg)
                    if (why.isNotEmpty()) return mapOf("note" to why)
                    val where = listOf(cfg.relativePath.trimEnd('/'))
                    if (kind == "delete") return mapOf("note" to "These photos belong to the other FTP app: Android asks on the phone before " +
                        "deleting them. Open the settings on the phone and press Delete photos there.")
                    val items = MediaPhotos.list(app.contentResolver, cfg)
                    return mapOf("count" to items.size, "bytes" to items.sumOf { it.size }, "folders" to where, "phone" to true)
                }
                val folders = photoFolders(app, cfg)
                val where = folders.map { it.path }
                return if (kind == "delete") {
                    val r = PhotoCleaner.delete(folders, cfg.extensions)
                    Log.i(TAG, "Delete photos in $where: ${r.count} deleted, ${r.failed} failed")
                    mapOf("deleted" to r.count, "bytes" to r.bytes, "failed" to r.failed, "folders" to where)
                } else PhotoCleaner.count(folders, cfg.extensions).let { mapOf("count" to it.count, "bytes" to it.bytes, "folders" to where) }
            }

            override fun space(cfg: Config): Map<String, Any?> {
                val folder = when (cfg.sourceMode) {
                    SourceMode.BUILTIN_FTP -> MainActivity.receivedFolder(app)
                    SourceMode.REMOTE_FTP -> MainActivity.remoteCache(app)
                    SourceMode.MEDIA_FOLDER -> app.getExternalFilesDir(null) ?: app.filesDir   // the same storage as DCIM
                }
                var probe: File? = folder
                while (probe != null && !probe.exists()) probe = probe.parentFile
                val st = StatFs((probe ?: app.filesDir).path)
                val shown = if (cfg.sourceMode == SourceMode.MEDIA_FOLDER) cfg.relativePath.trimEnd('/')
                            else folder.path.removePrefix("/storage/emulated/0/")    // as in the Files app
                return mapOf("free" to st.availableBytes, "total" to st.totalBytes, "folder" to shown)
            }

            override fun restart(): Boolean { main.post { MainActivity.restartPlayer() }; return true }

            override fun exportFolder(): File = File(file.parentFile, "lps-basic-exports")

            override fun deviceName(cfg: Config): String = MainActivity.deviceName(app, cfg)

            override fun battery(): Pair<BatteryReading?, Int?> { BatteryWatch.start(app); return BatteryWatch.reading to BatteryWatch.minutesLeft() }

            override fun devices(): List<Map<String, Any?>> = Discovery.find(null, Discovery.WAIT_MS, http?.networkPort ?: 0)

            override fun onSaved(before: Config, after: Config) {
                main.post { MainActivity.restartPlayer() }
                if (before.webOnNetwork != after.webOnNetwork || before.webPort != after.webPort || before.webPassword != after.webPassword) {
                    main.postDelayed({ Thread { apply(after) }.start() }, 500)   // after the answer to the page is sent
                }
            }

            override fun log(msg: String) { Log.i(TAG, msg) }
        }
        val api = SettingsApi(asset(app, "settings-schema.json").toString(Charsets.UTF_8), host)
        val files = mapOf(
            "/logo.png" to ("image/png" to asset(app, "logo.png")),
            "/favicon.ico" to ("image/x-icon" to asset(app, "favicon.ico")),
        )
        val token = ByteArray(16).also { SecureRandom().nextBytes(it) }.joinToString("") { "%02x".format(it) }
        return SettingsHttp({ m, p, b -> api.handle(m, p, b) }, asset(app, "settings-form.html"), files, token) { access }
    }
}
