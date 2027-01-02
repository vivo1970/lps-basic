package local.lpsbasic.poc

import java.util.Locale

enum class Transition { CUT, FADE, SLIDE_LEFT, SLIDE_RIGHT, SLIDE_UP, SLIDE_DOWN, RANDOM }

enum class ScreenOrientation { AUTO, LANDSCAPE, PORTRAIT, LANDSCAPE_REVERSE, PORTRAIT_REVERSE }

/**
 * A problem of the settings file, attached to its setting when it has one (docs/SETTINGS-DESIGN.md), as on the
 * Raspberry Pi and Windows. Every problem is an error: the app does not play until the file is corrected.
 * [code] is a short stable word (bool, number, range, choice, invalid, empty, spaces, length, long, pi-only, syntax,
 * duplicate, unknown) or the id of a rule of settings-schema.json; [text] is "[Section] key ..." (without the line).
 */
class Problem(val line: Int, val section: String?, val key: String?, val code: String, val text: String) {
    val level: String get() = "error"

    /** The text without "[Section] key ", as shown next to the setting in the form. */
    val message: String
        get() {
            val prefix = "[$section] $key "
            return if (section != null && key != null && text.startsWith(prefix)) text.substring(prefix.length) else text
        }

    /** As on the start screen and in expert mode: "Line 12: [FTP server] port = 0 must be between 1024 and 65535." */
    val fullText: String get() = (if (line > 0) "Line $line: " else "") + text
}

/**
 * Minimal INI reader: [sections], key = value, full-line comments with ; or #.
 * Remembers line numbers and reports malformed lines, settings outside a section and repeated settings.
 */
class IniFile private constructor() {
    private val data = LinkedHashMap<String, LinkedHashMap<String, String>>()   // lower-case section -> lower-case key -> value
    private val keyLines = HashMap<String, Int>()
    private val keyNames = HashMap<String, String>()
    private val sectionLines = LinkedHashMap<String, Int>()
    private val sectionNames = HashMap<String, String>()
    private val used = HashSet<String>()
    private val known = LinkedHashMap<String, MutableList<String>>()             // everything the program asks for
    private val problems = ArrayList<Problem>()
    private val renamed = HashMap<String, String>()                              // id -> the old name it was written with

    fun get(section: String, key: String): String? {
        val s = section.lowercase(Locale.ROOT)
        val k = key.lowercase(Locale.ROOT)
        val keys = known.getOrPut(s) { ArrayList() }
        if (key !in keys) keys.add(key)
        if (!sectionNames.containsKey(s)) sectionNames[s] = section
        val v = data[s]?.get(k) ?: return null
        used.add("$s.$k")
        return v
    }

    fun line(section: String, key: String): Int = keyLines[section.lowercase(Locale.ROOT) + "." + key.lowercase(Locale.ROOT)] ?: 0

    /** Structural problems plus unknown sections and settings, with line numbers (codes syntax, duplicate, unknown). */
    fun problemDetails(): List<Problem> {
        val result = ArrayList(problems)
        for ((s, line) in sectionLines) {
            if (known.containsKey(s)) continue
            result.add(Problem(line, sectionNames[s], null, "unknown", "unknown section [${sectionNames[s]}]" +
                suggest(sectionNames[s]!!, known.keys.map { sectionNames[it] ?: it }, "[", "]") + "."))
        }
        for ((s, keys) in data) {
            val knownKeys = known[s] ?: continue
            for (k in keys.keys) {
                val id = "$s.$k"
                if (id in used) continue
                result.add(Problem(keyLines[id]!!, sectionNames[s], keyNames[id], "unknown",
                    "unknown setting '${keyNames[id]}' in [${sectionNames[s]}]" + suggest(keyNames[id]!!, knownKeys, "", "") + "."))
            }
        }
        return result.sortedBy { it.line }
    }

    /** The same problems as lines: (line, text). */
    fun problems(): List<Pair<Int, String>> = problemDetails().map { it.line to it.text }

    /** Every setting of the file as written: (section, key, value), in file order. */
    fun entries(): List<Triple<String, String, String>> =
        data.flatMap { (s, keys) -> keys.map { (k, v) -> Triple(sectionNames[s] ?: s, keyNames["$s.$k"] ?: k, v) } }

    companion object {
        private const val INVALID = "\u0000invalid"

        /** Settings renamed after 0.3.0 ("section.old key" -> new key): files of older versions keep working. */
        val OLD_KEY_NAMES = mapOf("source.folder" to "location")

        fun parse(text: String): IniFile {
            val ini = IniFile()
            var section: String? = null
            val lines = text.replace("\r\n", "\n").replace('\r', '\n').split('\n')
            for ((i, raw) in lines.withIndex()) {
                val no = i + 1
                var line = raw.trim()
                if (i == 0) line = line.removePrefix("\uFEFF").trim()
                if (line.isEmpty() || line[0] == ';' || line[0] == '#') continue
                if (line[0] == '[') {
                    if (line.last() != ']') {
                        ini.problems.add(Problem(no, null, null, "syntax", "'$line' is not a valid section name (expected [Name])."))
                        section = INVALID
                        continue
                    }
                    val name = line.substring(1, line.length - 1).trim()
                    val s = name.lowercase(Locale.ROOT)
                    if (ini.sectionLines.containsKey(s)) ini.problems.add(Problem(no, name, null, "duplicate", "section [$name] appears again (first on line ${ini.sectionLines[s]}); keep one."))
                    else { ini.sectionLines[s] = no; ini.sectionNames[s] = name }
                    section = s
                    continue
                }
                val eq = line.indexOf('=')
                if (eq <= 0) {
                    ini.problems.add(Problem(no, null, null, "syntax", "'${if (line.length > 40) line.substring(0, 40) + "..." else line}' is not a setting (expected name = value)."))
                    continue
                }
                var key = line.substring(0, eq).trim()
                var oldKey: String? = null
                if (section != null && section != INVALID) {
                    OLD_KEY_NAMES["$section.${key.lowercase(Locale.ROOT)}"]?.let { oldKey = key; key = it }
                }
                var value = line.substring(eq + 1).trim()
                if (value.length >= 2 && value.first() == '"' && value.last() == '"') value = value.substring(1, value.length - 1)
                if (section == null) { ini.problems.add(Problem(no, null, null, "syntax", "'$key' is before the first [section].")); continue }
                if (section == INVALID) continue
                val k = key.lowercase(Locale.ROOT)
                val sec = ini.data.getOrPut(section) { LinkedHashMap() }
                val id = "$section.$k"
                if (sec.containsKey(k)) {
                    val first = oldKey ?: ini.renamed[id]
                    ini.problems.add(Problem(no, ini.sectionNames[section], key, "duplicate", if (first != null)
                        "[${ini.sectionNames[section]}] $key and its old name $first are both set (lines ${ini.keyLines[id]} and $no); keep only $key."
                    else "[${ini.sectionNames[section]}] $key appears again (first on line ${ini.keyLines[id]}); keep one."))
                    continue
                }
                oldKey?.let { ini.renamed[id] = it }
                sec[k] = value
                ini.keyLines[id] = no
                ini.keyNames[id] = key
            }
            return ini
        }

        private fun suggest(wrong: String, candidates: Collection<String>, pre: String, post: String): String {
            val best = candidates.minByOrNull { distance(wrong.lowercase(Locale.ROOT), it.lowercase(Locale.ROOT)) } ?: return ""
            val d = distance(wrong.lowercase(Locale.ROOT), best.lowercase(Locale.ROOT))
            return if (d > maxOf(2, wrong.length / 3)) "" else " (did you mean $pre$best$post?)"
        }

        private fun distance(a: String, b: String): Int {
            val d = Array(a.length + 1) { IntArray(b.length + 1) }
            for (i in 0..a.length) d[i][0] = i
            for (j in 0..b.length) d[0][j] = j
            for (i in 1..a.length) for (j in 1..b.length)
                d[i][j] = minOf(d[i - 1][j] + 1, d[i][j - 1] + 1, d[i - 1][j - 1] + if (a[i - 1] == b[j - 1]) 0 else 1)
            return d[a.length][b.length]
        }
    }
}

/**
 * All settings of Live Photo Show Basic for Android. Every problem found while parsing is a blocking error ("Line n: ...");
 * the app does not play until the file is corrected.
 */
/** Where the photos come from (chosen by [Services] ftp_server and [Source] location). */
enum class SourceMode {
    /** ftp_server = builtin: the camera uploads to the app's own FTP server; photos in the app's folder. */
    BUILTIN_FTP,
    /** ftp_server = external, location = a phone folder such as DCIM/CameraPort (Camera Port or another FTP app). */
    MEDIA_FOLDER,
    /** ftp_server = external, location = ftp://host/path: the newest photo is downloaded from that FTP server. */
    REMOTE_FTP
}

class Config {
    // [Source]
    var folder = ""                         // empty (built-in FTP server), MediaStore relative path, or ftp://host/path
    var remoteHost = ""                     // location = ftp://host[:port]/path
    var remotePort = 21
    var remotePath = "/"
    var remoteUser = ""                     // "" = anonymous
    var remotePassword = ""
    var includeSubfolders = true
    var extensions: List<String> = listOf("jpg", "jpeg")
    var pollIntervalSeconds = 2.0
    var showExistingAtStart = false

    // [Validation]
    var stabilityMs = 500
    var maxMegapixels = 100.0

    // [Display]
    var screenOrientation = ScreenOrientation.AUTO
    var matchScreenOrientation = false
    var matchRotationClockwise = true
    var backgroundColor = 0xFF000000.toInt()
    var scaleToScreen = true
    var keepAwake = true
    var showStatusText = true
    var deviceName = ""                     // "" = the phone's name (MainActivity.deviceName)

    // [Transition]
    var transition = Transition.FADE
    var transitionMs = 800
    var randomSet: List<Transition> = listOf(
        Transition.FADE, Transition.SLIDE_LEFT, Transition.SLIDE_RIGHT, Transition.SLIDE_UP, Transition.SLIDE_DOWN
    )

    // [Services]: the Wi-Fi access point (the phone's hotspot) and DHCP are always external on Android
    var builtinApWifi = false
    var builtinFtpServer = false            // default: Camera Port (or another FTP app) on this phone
    var builtinDhcpServer = false

    // [FTP server] (ftp_server = builtin). Android apps cannot open ports below 1024.
    var ftpPort = 2121
    var ftpUser = "camera"
    var ftpPassword = "camera"
    var ftpPassiveFirst = 50000
    var ftpPassiveLast = 50100
    var ftpMaxConnections = 8

    // [Hotspot]: only for the Wi-Fi QR code of the start screen (Android does not let apps read the hotspot settings)
    var hotspotSsid = ""
    var hotspotPassword = ""

    // [Web]: the settings page; in the app always, from the network with the page password
    var webEditor = true
    var webPassword = DEFAULT_WEB_PASSWORD   // empty in the file = DEFAULT_WEB_PASSWORD
    var webPort = 8081                      // 8080 is the page of Live Photo Show Send, maybe on the same phone
    var lowSpaceWarningMb = 2048

    // [Battery]: warnings while the battery runs down (percent, 0 = never): on the settings page, and on the screen
    var batteryPageWarning = 30
    var batteryScreenWarning = 15

    /** The settings page answers to computers and phones on the network. */
    val webOnNetwork: Boolean get() = webEditor && webPassword.isNotEmpty()

    /** The settings page still has the password that every Live Photo Show device starts with. */
    val webDefaultPassword: Boolean get() = webPassword == DEFAULT_WEB_PASSWORD

    val sourceMode: SourceMode
        get() = when {
            builtinFtpServer -> SourceMode.BUILTIN_FTP
            remoteHost.isNotEmpty() -> SourceMode.REMOTE_FTP
            else -> SourceMode.MEDIA_FOLDER
        }

    /** location = ftp://... as written by the user, without user and password: ftp://host[:port]/path. */
    val remoteUrl: String
        get() = "ftp://" + remoteHost + (if (remotePort == 21) "" else ":$remotePort") + remotePath

    /** MediaStore RELATIVE_PATH value with trailing slash, e.g. "DCIM/CameraPort/". */
    val relativePath: String
        get() = folder.trim().replace('\\', '/').trim('/') + "/"

    companion object {
        const val FILE_NAME = "lps-basic.ini"
        /** location when it is empty with ftp_server = external: where Camera Port stores the photos. */
        const val CAMERA_PORT_FOLDER = "DCIM/CameraPort"
        const val MAX_DEVICE_NAME = 40
        /** [Web] password: the same on every Live Photo Show device until the user changes it; empty means it too. */
        const val DEFAULT_WEB_PASSWORD = "livephotoshow"
        const val MIN_WEB_PASSWORD = 4
        const val MAX_WEB_PASSWORD = 64

        /** Why a [Web] password cannot be used, or "": empty (= the default) or 4 to 64 characters of any kind
         *  (letters, accented letters, digits, symbols, spaces), but no control characters. */
        fun webPasswordProblem(pw: String): String {
            if (pw.isEmpty()) return ""
            val n = pw.codePointCount(0, pw.length)            // characters, as Python counts them
            if (n < MIN_WEB_PASSWORD || n > MAX_WEB_PASSWORD) return "must be $MIN_WEB_PASSWORD to $MAX_WEB_PASSWORD characters."
            if (pw.any { it < ' ' || it == '\u007f' }) return "must not contain control characters (letters, digits, symbols and spaces are all right)."
            return ""
        }

        /** Parses the text; every entry added to [errors] is a blocking error ("Line n: ..."), in file order. */
        fun parse(text: String, errors: MutableList<String>): Config {
            val (c, problems) = check(text)
            for (p in problems) errors.add(p.fullText)
            return c
        }

        /** The settings and every problem of the text, each with its setting and code (in file order). */
        fun check(text: String): Pair<Config, List<Problem>> {
            val ini = IniFile.parse(text)
            val c = Config()
            val p = ArrayList<Problem>()
            fun add(s: String, k: String, msg: String, code: String = "invalid") { p.add(Problem(ini.line(s, k), s, k, code, "[$s] $k $msg")) }

            ini.get("Source", "location")?.trim()?.let { c.folder = it }
            val schemed = Regex("^[a-z][a-z0-9+.-]*://", RegexOption.IGNORE_CASE).containsMatchIn(c.folder)
            if (schemed) parseRemote(c.folder, c, ini, p)
            ini.get("Source", "remote_user")?.let {
                if (it.trim().contains(' ')) add("Source", "remote_user", "must be one word without spaces.", "spaces") else c.remoteUser = it.trim()
            }
            ini.get("Source", "remote_password")?.let { c.remotePassword = it }
            c.includeSubfolders = bool(ini, "Source", "include_subfolders", c.includeSubfolders, p)
            ini.get("Source", "extensions")?.let { raw ->
                val list = raw.split(',', ';', ' ').map { it.trim().trimStart('.').lowercase(Locale.ROOT) }.filter { it.isNotEmpty() }.distinct()
                if (list.isNotEmpty()) c.extensions = list else add("Source", "extensions", "is empty (example: jpg, jpeg, heic).", "empty")
            }
            c.pollIntervalSeconds = dbl(ini, "Source", "poll_interval_seconds", c.pollIntervalSeconds, 0.5, 60.0, p)
            c.showExistingAtStart = bool(ini, "Source", "show_existing_at_start", c.showExistingAtStart, p)

            c.stabilityMs = int(ini, "Validation", "stability_ms", c.stabilityMs, 0, 10000, p)
            c.maxMegapixels = dbl(ini, "Validation", "max_megapixels", c.maxMegapixels, 1.0, 1000.0, p)

            c.screenOrientation = choice(
                ini, "Display", "screen_orientation", c.screenOrientation, p,
                mapOf(
                    "auto" to ScreenOrientation.AUTO, "landscape" to ScreenOrientation.LANDSCAPE,
                    "portrait" to ScreenOrientation.PORTRAIT,
                    "landscape_reverse" to ScreenOrientation.LANDSCAPE_REVERSE,
                    "portrait_reverse" to ScreenOrientation.PORTRAIT_REVERSE
                )
            )
            c.matchScreenOrientation = bool(ini, "Display", "match_screen_orientation", c.matchScreenOrientation, p)
            c.matchRotationClockwise = choice(ini, "Display", "match_rotation", c.matchRotationClockwise, p, mapOf("cw" to true, "ccw" to false))
            ini.get("Display", "background_color")?.let { raw ->
                val m = Regex("^#?([0-9a-fA-F]{6})$").matchEntire(raw.trim())
                if (m != null) c.backgroundColor = (0xFF000000 or m.groupValues[1].toLong(16)).toInt()
                else add("Display", "background_color", "= '$raw' is not a colour (use #RRGGBB, e.g. #000000).")
            }
            c.scaleToScreen = bool(ini, "Display", "scale_to_screen", c.scaleToScreen, p)
            c.keepAwake = bool(ini, "Display", "keep_awake", c.keepAwake, p)
            c.showStatusText = bool(ini, "Display", "show_status_text", c.showStatusText, p)
            ini.get("Display", "device_name")?.let { v ->
                c.deviceName = v.trim()
                if (c.deviceName.length > MAX_DEVICE_NAME || c.deviceName.any { it.isISOControl() })
                    add("Display", "device_name", "must be at most $MAX_DEVICE_NAME characters (letters, digits, spaces and symbols).", "long")
            }

            ini.get("Transition", "type")?.let { raw ->
                val t = parseTransition(raw)
                if (t != null) c.transition = t
                else add("Transition", "type", "= '$raw' is not valid (CUT, FADE, SLIDE_LEFT, SLIDE_RIGHT, SLIDE_UP, SLIDE_DOWN, RANDOM).", "choice")
            }
            c.transitionMs = int(ini, "Transition", "duration_ms", c.transitionMs, 0, 10000, p)
            ini.get("Transition", "random_set")?.let { raw ->
                val set = ArrayList<Transition>()
                for (part in raw.split(',', ';', ' ').filter { it.isNotBlank() }) {
                    val t = parseTransition(part)
                    if (t != null && t != Transition.RANDOM) { if (t !in set) set.add(t) }
                    else add("Transition", "random_set", "contains '$part' (allowed: CUT, FADE, SLIDE_LEFT, SLIDE_RIGHT, SLIDE_UP, SLIDE_DOWN).", "choice")
                }
                if (set.isNotEmpty()) c.randomSet = set else if (raw.isBlank()) add("Transition", "random_set", "is empty.", "empty")
            }

            c.builtinApWifi = service(ini, "ap_wifi", false, p)
            c.builtinFtpServer = service(ini, "ftp_server", c.builtinFtpServer, p)
            c.builtinDhcpServer = service(ini, "dhcp_server", false, p)
            ini.get("Services", "ntp_server") // removed from Live Photo Show Basic: ignored silently in older files
            if (c.builtinApWifi) add("Services", "ap_wifi", "= builtin is not available on Android: use the phone's hotspot (write external).", "pi-only")
            if (c.builtinDhcpServer) add("Services", "dhcp_server", "= builtin is not available on Android: the hotspot gives the addresses (write external).", "pi-only")

            c.ftpPort = int(ini, "FTP server", "port", c.ftpPort, 1024, 65535, p)
            ini.get("FTP server", "user")?.let {
                if (it.trim().isNotEmpty() && !it.trim().contains(' ')) c.ftpUser = it.trim()
                else add("FTP server", "user", "must be one word without spaces.", if (it.trim().isEmpty()) "empty" else "spaces")
            }
            ini.get("FTP server", "password")?.let { c.ftpPassword = it }
            ini.get("FTP server", "passive_ports")?.let { raw ->
                val parts = raw.split('-')
                val a = parts.getOrNull(0)?.trim()?.toIntOrNull()
                val b = parts.getOrNull(1)?.trim()?.toIntOrNull()
                if (parts.size == 2 && a != null && b != null && a >= 1024 && b <= 65535 && a <= b) { c.ftpPassiveFirst = a; c.ftpPassiveLast = b }
                else add("FTP server", "passive_ports", "= '$raw' must look like 50000-50100 (ports 1024-65535, first <= last).")
            }
            c.ftpMaxConnections = int(ini, "FTP server", "max_connections", c.ftpMaxConnections, 1, 50, p)

            ini.get("Hotspot", "ssid")?.let { v ->
                c.hotspotSsid = v.trim()
                if (c.hotspotSsid.toByteArray(Charsets.UTF_8).size > 32) add("Hotspot", "ssid", "must be at most 32 characters (as on the phone).", "length")
            }
            ini.get("Hotspot", "password")?.let { v ->
                c.hotspotPassword = v
                if (v.isNotEmpty() && (v.length < 8 || v.length > 63)) add("Hotspot", "password", "must be 8 to 63 characters (empty = open hotspot), as on the phone.", "length")
            }

            c.webEditor = bool(ini, "Web", "editor", c.webEditor, p)
            ini.get("Web", "password")?.let { v ->
                c.webPassword = v.ifEmpty { DEFAULT_WEB_PASSWORD }
                webPasswordProblem(v).takeIf { it.isNotEmpty() }?.let { add("Web", "password", it, "length") }
            }
            c.webPort = int(ini, "Web", "port", c.webPort, 1024, 65535, p)
            c.lowSpaceWarningMb = int(ini, "Web", "low_space_warning_mb", c.lowSpaceWarningMb, 0, 10000000, p)
            c.batteryPageWarning = int(ini, "Battery", "page_warning", c.batteryPageWarning, 0, 100, p)
            c.batteryScreenWarning = int(ini, "Battery", "screen_warning", c.batteryScreenWarning, 0, 100, p)

            // ---- combinations that cannot work (rules of settings-schema.json)
            if (c.hotspotPassword.isNotEmpty() && c.hotspotSsid.isEmpty())
                add("Hotspot", "password", "is set but ssid is empty: write the hotspot's name too.", "hotspot-needs-ssid")
            if (c.builtinFtpServer && c.folder.isNotEmpty())
                add("Source", "location", "= ${c.folder}: leave it empty with ftp_server = builtin (the photos received by the FTP server " +
                    "of this app are stored in its own folder). For Camera Port or an ftp:// address write ftp_server = external.", "builtin-location-empty")
            if (!c.builtinFtpServer && c.folder.isEmpty()) c.folder = CAMERA_PORT_FOLDER   // empty: Camera Port's folder
            if (c.builtinFtpServer && c.ftpPort >= c.ftpPassiveFirst && c.ftpPort <= c.ftpPassiveLast)
                add("FTP server", "port", "= ${c.ftpPort} is inside passive_ports ${c.ftpPassiveFirst}-${c.ftpPassiveLast}.", "ftp-port-passive")
            if (c.builtinFtpServer && c.webEditor && (c.webPort == c.ftpPort || c.webPort in c.ftpPassiveFirst..c.ftpPassiveLast))
                add("Web", "port", "= ${c.webPort} is already used by the FTP server ([FTP server] port / passive_ports).", "web-port-ftp")

            p.addAll(ini.problemDetails())
            return c to p.sortedBy { it.line }
        }

        fun parseTransition(text: String): Transition? =
            when (text.trim().uppercase(Locale.ROOT).replace('-', '_').replace(' ', '_')) {
                "CUT" -> Transition.CUT
                "FADE" -> Transition.FADE
                "SLIDE_LEFT" -> Transition.SLIDE_LEFT
                "SLIDE_RIGHT" -> Transition.SLIDE_RIGHT
                "SLIDE_UP" -> Transition.SLIDE_UP
                "SLIDE_DOWN" -> Transition.SLIDE_DOWN
                "RANDOM" -> Transition.RANDOM
                else -> null
            }

        private fun err(ini: IniFile, p: MutableList<Problem>, s: String, k: String, msg: String, code: String) {
            p.add(Problem(ini.line(s, k), s, k, code, "[$s] $k $msg"))
        }

        private fun service(ini: IniFile, key: String, def: Boolean, p: MutableList<Problem>): Boolean {
            val v = ini.get("Services", key)?.trim()?.lowercase(Locale.ROOT) ?: return def
            return when (v) {
                "", "external" -> false
                "builtin" -> true
                else -> { err(ini, p, "Services", key, "= '$v' must be 'external' or 'builtin'.", "choice"); def }
            }
        }

        /** location = ftp://host[:port][/path]: another FTP server (for example a NAS) that receives the photos. */
        private fun parseRemote(url: String, c: Config, ini: IniFile, p: MutableList<Problem>) {
            fun bad(msg: String) = err(ini, p, "Source", "location", "= '$url': $msg", "invalid")
            val m = Regex("^([a-z][a-z0-9+.-]*)://([^/]*)(/.*)?$", RegexOption.IGNORE_CASE).matchEntire(url)
                ?: return bad("write the FTP server's address, for example ftp://192.168.1.10/photos.")
            val scheme = m.groupValues[1].lowercase(Locale.ROOT)
            val hostPort = m.groupValues[2]
            val path = m.groupValues[3].ifEmpty { "/" }
            if (scheme != "ftp") return bad("only ftp:// addresses are supported (plain FTP, as used by cameras and NAS FTP services), or a folder of this phone such as DCIM/CameraPort.")
            if (hostPort.contains('@')) return bad("write the user and the password in remote_user and remote_password, not in the address (ftp://192.168.1.10/folder).")
            var host = hostPort
            var port = 21
            val colon = hostPort.lastIndexOf(':')
            if (colon >= 0) {
                host = hostPort.substring(0, colon)
                val pt = hostPort.substring(colon + 1)
                val n = if (Regex("^[0-9]{1,5}$").matches(pt)) pt.toInt() else -1
                if (n < 1 || n > 65535) return bad("the port after ':' must be a number 1-65535.")
                port = n
            }
            if (!Regex("^[A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?$").matches(host))
                return bad("write the FTP server's address, for example ftp://192.168.1.10/photos.")
            if (Regex("^[0-9.]+$").matches(host)) {
                val parts = host.split('.')
                if (parts.size != 4 || parts.any { it.isEmpty() || it.length > 3 || it.toInt() > 255 })
                    return bad("'$host' is not a valid IPv4 address.")
                host = parts.joinToString(".") { it.toInt().toString() }
            }
            c.remoteHost = host
            c.remotePort = port
            c.remotePath = "/" + path.split('/').filter { it.isNotEmpty() }.joinToString("/")
        }

        private fun bool(ini: IniFile, s: String, k: String, def: Boolean, p: MutableList<Problem>): Boolean {
            val v = ini.get(s, k) ?: return def
            return when (v.trim().lowercase(Locale.ROOT)) {
                "true", "yes", "on", "1" -> true
                "false", "no", "off", "0" -> false
                else -> { err(ini, p, s, k, "= '$v' must be true or false.", "bool"); def }
            }
        }

        private fun int(ini: IniFile, s: String, k: String, def: Int, min: Int, max: Int, p: MutableList<Problem>): Int {
            val v = ini.get(s, k) ?: return def
            val n = v.trim().toIntOrNull() ?: run { err(ini, p, s, k, "= '$v' is not a whole number.", "number"); return def }
            if (n < min || n > max) { err(ini, p, s, k, "= $n must be between $min and $max.", "range"); return n.coerceIn(min, max) }
            return n
        }

        private fun dbl(ini: IniFile, s: String, k: String, def: Double, min: Double, max: Double, p: MutableList<Problem>): Double {
            val v = ini.get(s, k) ?: return def
            val n = v.trim().replace(',', '.').toDoubleOrNull() ?: run { err(ini, p, s, k, "= '$v' is not a number.", "number"); return def }
            if (n < min || n > max) {
                err(ini, p, s, k, "= ${v.trim()} must be between ${fmt(min)} and ${fmt(max)}.", "range")
                return n.coerceIn(min, max)
            }
            return n
        }

        private fun fmt(d: Double) = if (d == Math.floor(d)) d.toLong().toString() else d.toString()

        private fun <T> choice(ini: IniFile, s: String, k: String, def: T, p: MutableList<Problem>, map: Map<String, T>): T {
            val v = ini.get(s, k) ?: return def
            return map[v.trim().lowercase(Locale.ROOT)]
                ?: run { err(ini, p, s, k, "= '$v' is not valid (${map.keys.joinToString(", ")}).", "choice"); def }
        }
    }
}

/** Text written to lps-basic.ini on first run. */
const val DEFAULT_INI = """; Live Photo Show Basic for Android - configuration file
;
; Lines starting with ; or # are comments. Usually the settings are changed in the settings page: long-press the
; screen during playback (or open the page from a computer, see [Web]); Expert mode there shows this file.
; The file is checked: a misspelt name, a wrong value or a setting that appears twice is an error,
; and photos are not shown until it is corrected (the errors are listed with their line numbers).
; Booleans: true / false.

[Source]
; Where the photos come from. Three cases (ftp_server is set in [Services]):
;  1. ftp_server = builtin: the camera uploads to the FTP server of this app ([FTP server] section).
;     Leave location empty: the received photos are stored in the app's own folder
;     (Android/data/com.andreavivoda.lps.basic/files/Received; removed if the app is uninstalled).
;  2. ftp_server = external (the default), and another FTP app on this phone (for example Camera Port) receives
;     the photos: location = the folder where that app stores them, as seen by the Android media library.
;     Empty = DCIM/CameraPort, the folder of Camera Port. The app asks for photo access in this case only.
;  3. ftp_server = external, and the FTP server is another device, for example a NAS that receives the
;     camera's uploads: location = ftp:// + its address + its folder, for example
;         location = ftp://192.168.1.10/photos      (other port: ftp://192.168.1.10:2121/photos)
;     with its user and password in remote_user and remote_password below. The newest photo is downloaded every
;     poll_interval_seconds (the last ones are kept in the app's cache; nothing is changed on the server).
; (Files of version 0.3.0 and earlier call this setting "folder": it is still read.)
location =
; Case 3 only: user and password of the FTP server written in location (empty user = anonymous login).
remote_user =
remote_password =
; true = also the photos in sub-folders (up to 8 levels down; folders whose name starts with "." are skipped),
;        for cameras that create folders, for example one per day or DCIM/100XXXXX;
; false = only the photos directly in the location above.
include_subfolders = true
; File types to show (comma separated, not case sensitive). Also possible: heic, heif, hif (HEIC/HEIF photos).
; RAW files such as NEF are never shown.
extensions = jpg, jpeg
; How often the folder is checked, in seconds (0.5 - 60).
poll_interval_seconds = 2
; false = photos already in the folder when the app starts are ignored;
;         only photos that arrive afterwards are shown.
; true  = the newest photo already in the folder is shown at start.
show_existing_at_start = false

[Validation]
; A file must keep the same size for this long (milliseconds, 0 - 10000) before it is read.
stability_ms = 500
; Photos larger than this are refused (megapixels, 1 - 1000).
max_megapixels = 100

[Display]
; Name of this device, to tell several devices apart: shown on the start screen. At most 40 characters.
; Empty = the name of the phone (Settings > About phone).
device_name =
; auto (follow the phone), landscape, portrait, landscape_reverse, portrait_reverse.
screen_orientation = auto
; Photos are always shown upright according to their EXIF orientation, fitted to the screen
; with the original aspect ratio.
; true = additionally turn photos by 90 degrees when their orientation (portrait/landscape)
;        differs from the screen's, so that they fill more of the screen.
match_screen_orientation = false
; Direction used by match_screen_orientation: cw (clockwise) or ccw (counter-clockwise).
match_rotation = cw
; Color of the unused screen areas around the photo (#RRGGBB).
background_color = #000000
; true = large photos are reduced to roughly screen resolution when loaded (much less memory).
scale_to_screen = true
; Keep the display on while Live Photo Show Basic is in the foreground.
keep_awake = true
; Show the status text (waiting / problems) on the start screen.
show_status_text = true

[Transition]
; CUT, FADE, SLIDE_LEFT, SLIDE_RIGHT, SLIDE_UP, SLIDE_DOWN or RANDOM.
; SLIDE_LEFT: the new photo comes in from the right and the old one leaves to the left (and so on).
type = FADE
; Duration in milliseconds (0 - 10000). Not used by CUT.
duration_ms = 800
; Effects that RANDOM chooses from (comma separated).
random_set = FADE, SLIDE_LEFT, SLIDE_RIGHT, SLIDE_UP, SLIDE_DOWN

[Services]
; Who provides the network services for the camera:
;   builtin  = Live Photo Show Basic runs the service itself on this phone
;   external = another app or device provides it
; The Wi-Fi access point is the phone's hotspot (or a router) and the hotspot gives the addresses (DHCP):
; both are always external on Android.
ap_wifi = external
; builtin  = the FTP server of this app receives the photos ([FTP server] section). It runs while the app is
;            on the screen.
; external = Camera Port (or another FTP app) on this phone, or another FTP server such as a NAS: see [Source] location.
ftp_server = external
dhcp_server = external

[FTP server]
; Used when ftp_server = builtin. Enter the same values in the camera's FTP profile, with the phone's address
; shown on the start screen as the server. Plain FTP (no SSL/TLS), passive mode recommended.
; Android apps cannot use ports below 1024: the port is 2121 (or another one from 1024 to 65535), not 21.
port = 2121
user = camera
password = camera
; TCP ports used for passive-mode data connections.
passive_ports = 50000-50100
; How many FTP clients may be connected at the same time (1 - 50). A camera uses one connection, sometimes two;
; more are refused ("421 Too many connections") until one of them disconnects.
max_connections = 8

[Hotspot]
; Only for the Wi-Fi QR code on the start screen: the name and password of this phone's hotspot, as set in the
; phone's settings (Samsung: Settings > Connections > Mobile Hotspot and Tethering > Mobile Hotspot). Android does
; not let apps read them. A camera or a phone (Live Photo Show Send) joins the hotspot by scanning the code.
; Empty ssid = no Wi-Fi QR code.
ssid =
password =

[Web]
; The settings page. In this app it always opens (long-press the screen). From a computer or another phone on the
; same network (http://<phone address>:<port>/, shown on the start screen) with the page password below.
; false = the page does not answer from the network.
editor = true
; Asked by the browser (any user name): 4 to 64 characters of any kind. Every Live Photo Show device starts with
; livephotoshow (empty = livephotoshow too): change it, everyone can know it.
password = livephotoshow
; Android apps cannot use ports below 1024 (8080 is the page of Live Photo Show Send). If another app uses it,
; the next free port is used.
port = 8081
; The settings page warns when the free space where the photos are stored is below this (MB; 0 = never).
low_space_warning_mb = 2048

[Battery]
; Warnings while the battery runs down (not while it charges), so that there is time to connect the charger.
; The settings page warns at this level or below (percent; 0 = never).
page_warning = 30
; The screen (photos or start screen) also shows a blinking box at this level or below, with what to do
; (percent; 0 = never).
screen_warning = 15
"""
