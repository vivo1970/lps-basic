package local.lpsbasic.poc

import java.util.Locale

enum class Transition { CUT, FADE, SLIDE_LEFT, SLIDE_RIGHT, SLIDE_UP, SLIDE_DOWN, RANDOM }

enum class ScreenOrientation { AUTO, LANDSCAPE, PORTRAIT, LANDSCAPE_REVERSE, PORTRAIT_REVERSE }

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
    private val problems = ArrayList<Pair<Int, String>>()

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

    /** Structural problems plus unknown sections and settings, with line numbers. */
    fun problems(): List<Pair<Int, String>> {
        val result = ArrayList(problems)
        for ((s, line) in sectionLines) {
            if (known.containsKey(s)) continue
            result.add(line to "unknown section [${sectionNames[s]}]" + suggest(sectionNames[s]!!, known.keys.map { sectionNames[it] ?: it }, "[", "]") + ".")
        }
        for ((s, keys) in data) {
            val knownKeys = known[s] ?: continue
            for (k in keys.keys) {
                val id = "$s.$k"
                if (id in used) continue
                result.add(keyLines[id]!! to "unknown setting '${keyNames[id]}' in [${sectionNames[s]}]" + suggest(keyNames[id]!!, knownKeys, "", "") + ".")
            }
        }
        return result.sortedBy { it.first }
    }

    companion object {
        private const val INVALID = "\u0000invalid"

        fun parse(text: String): IniFile {
            val ini = IniFile()
            var section: String? = null
            val lines = text.replace("\r\n", "\n").replace('\r', '\n').split('\n')
            for ((i, raw) in lines.withIndex()) {
                val no = i + 1
                var line = raw.trim()
                if (i == 0) line = line.removePrefix("﻿").trim()
                if (line.isEmpty() || line[0] == ';' || line[0] == '#') continue
                if (line[0] == '[') {
                    if (line.last() != ']') {
                        ini.problems.add(no to "'$line' is not a valid section name (expected [Name]).")
                        section = INVALID
                        continue
                    }
                    val name = line.substring(1, line.length - 1).trim()
                    val s = name.lowercase(Locale.ROOT)
                    if (ini.sectionLines.containsKey(s)) ini.problems.add(no to "section [$name] appears again (first on line ${ini.sectionLines[s]}); keep one.")
                    else { ini.sectionLines[s] = no; ini.sectionNames[s] = name }
                    section = s
                    continue
                }
                val eq = line.indexOf('=')
                if (eq <= 0) {
                    ini.problems.add(no to "'${if (line.length > 40) line.substring(0, 40) + "..." else line}' is not a setting (expected name = value).")
                    continue
                }
                val key = line.substring(0, eq).trim()
                var value = line.substring(eq + 1).trim()
                if (value.length >= 2 && value.first() == '"' && value.last() == '"') value = value.substring(1, value.length - 1)
                if (section == null) { ini.problems.add(no to "'$key' is before the first [section]."); continue }
                if (section == INVALID) continue
                val k = key.lowercase(Locale.ROOT)
                val sec = ini.data.getOrPut(section) { LinkedHashMap() }
                val id = "$section.$k"
                if (sec.containsKey(k)) {
                    ini.problems.add(no to "[${ini.sectionNames[section]}] $key appears again (first on line ${ini.keyLines[id]}); keep one.")
                    continue
                }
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
class Config {
    // [Source]
    var folder = "DCIM/CameraPort"          // MediaStore relative path
    var includeSubfolders = false
    var extensions: List<String> = listOf("jpg", "jpeg", "heic", "heif", "hif")
    var pollIntervalSeconds = 2.0
    var showExistingAtStart = false

    // [Validation]
    var stabilityMs = 300
    var maxMegapixels = 100.0

    // [Display]
    var screenOrientation = ScreenOrientation.AUTO
    var matchScreenOrientation = false
    var matchRotationClockwise = true
    var backgroundColor = 0xFF000000.toInt()
    var scaleToScreen = true
    var keepAwake = true
    var showStatusText = true

    // [Transition]
    var transition = Transition.FADE
    var transitionMs = 800
    var randomSet: List<Transition> = listOf(
        Transition.FADE, Transition.SLIDE_LEFT, Transition.SLIDE_RIGHT, Transition.SLIDE_UP, Transition.SLIDE_DOWN
    )

    // [Services]: on Android all of them are external in this version (phone hotspot, Camera Port)
    var builtinApWifi = false
    var builtinFtpServer = false
    var builtinDhcpServer = false

    /** MediaStore RELATIVE_PATH value with trailing slash, e.g. "DCIM/CameraPort/". */
    val relativePath: String
        get() = folder.trim().replace('\\', '/').trim('/') + "/"

    companion object {
        const val FILE_NAME = "lps-basic.ini"

        /** Parses the text; every entry added to [errors] is a blocking error, in file order. */
        fun parse(text: String, errors: MutableList<String>): Config {
            val ini = IniFile.parse(text)
            val c = Config()
            val p = ArrayList<Pair<Int, String>>()
            fun add(s: String, k: String, msg: String) { p.add(ini.line(s, k) to "[$s] $k $msg") }

            ini.get("Source", "folder")?.trim()?.let { if (it.isNotEmpty()) c.folder = it else add("Source", "folder", "is empty (example: DCIM/CameraPort).") }
            c.includeSubfolders = bool(ini, "Source", "include_subfolders", c.includeSubfolders, p)
            ini.get("Source", "extensions")?.let { raw ->
                val list = raw.split(',', ';', ' ').map { it.trim().trimStart('.').lowercase(Locale.ROOT) }.filter { it.isNotEmpty() }.distinct()
                if (list.isNotEmpty()) c.extensions = list else add("Source", "extensions", "is empty (example: jpg, jpeg, heic).")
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

            ini.get("Transition", "type")?.let { raw ->
                val t = parseTransition(raw)
                if (t != null) c.transition = t
                else add("Transition", "type", "= '$raw' is not valid (CUT, FADE, SLIDE_LEFT, SLIDE_RIGHT, SLIDE_UP, SLIDE_DOWN, RANDOM).")
            }
            c.transitionMs = int(ini, "Transition", "duration_ms", c.transitionMs, 0, 5000, p)
            ini.get("Transition", "random_set")?.let { raw ->
                val set = ArrayList<Transition>()
                for (part in raw.split(',', ';', ' ').filter { it.isNotBlank() }) {
                    val t = parseTransition(part)
                    if (t != null && t != Transition.RANDOM) { if (t !in set) set.add(t) }
                    else add("Transition", "random_set", "contains '$part' (allowed: CUT, FADE, SLIDE_LEFT, SLIDE_RIGHT, SLIDE_UP, SLIDE_DOWN).")
                }
                if (set.isNotEmpty()) c.randomSet = set else if (raw.isBlank()) add("Transition", "random_set", "is empty.")
            }

            c.builtinApWifi = service(ini, "ap_wifi", p)
            c.builtinFtpServer = service(ini, "ftp_server", p)
            c.builtinDhcpServer = service(ini, "dhcp_server", p)
            ini.get("Services", "ntp_server") // removed from Live Photo Show Basic: ignored silently in older files
            if (c.builtinApWifi) add("Services", "ap_wifi", "= builtin is not available on Android in this version: use the phone's hotspot (write external).")
            if (c.builtinFtpServer) add("Services", "ftp_server", "= builtin is not available on Android in this version: Camera Port is the FTP server (write external).")
            if (c.builtinDhcpServer) add("Services", "dhcp_server", "= builtin is not available on Android in this version: the hotspot gives the addresses (write external).")

            p.addAll(ini.problems())
            for ((line, msg) in p.sortedBy { it.first }) errors.add((if (line > 0) "Line $line: " else "") + msg)
            return c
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

        private fun err(ini: IniFile, p: MutableList<Pair<Int, String>>, s: String, k: String, msg: String) {
            p.add(ini.line(s, k) to "[$s] $k $msg")
        }

        private fun service(ini: IniFile, key: String, p: MutableList<Pair<Int, String>>): Boolean {
            val v = ini.get("Services", key)?.trim()?.lowercase(Locale.ROOT) ?: return false
            return when (v) {
                "", "external" -> false
                "builtin" -> true
                else -> { err(ini, p, "Services", key, "= '$v' must be 'external' or 'builtin'."); false }
            }
        }

        private fun bool(ini: IniFile, s: String, k: String, def: Boolean, p: MutableList<Pair<Int, String>>): Boolean {
            val v = ini.get(s, k) ?: return def
            return when (v.trim().lowercase(Locale.ROOT)) {
                "true", "yes", "on", "1" -> true
                "false", "no", "off", "0" -> false
                else -> { err(ini, p, s, k, "= '$v' must be true or false."); def }
            }
        }

        private fun int(ini: IniFile, s: String, k: String, def: Int, min: Int, max: Int, p: MutableList<Pair<Int, String>>): Int {
            val v = ini.get(s, k) ?: return def
            val n = v.trim().toIntOrNull() ?: run { err(ini, p, s, k, "= '$v' is not a whole number."); return def }
            if (n < min || n > max) { err(ini, p, s, k, "= $n must be between $min and $max."); return n.coerceIn(min, max) }
            return n
        }

        private fun dbl(ini: IniFile, s: String, k: String, def: Double, min: Double, max: Double, p: MutableList<Pair<Int, String>>): Double {
            val v = ini.get(s, k) ?: return def
            val n = v.trim().replace(',', '.').toDoubleOrNull() ?: run { err(ini, p, s, k, "= '$v' is not a number."); return def }
            if (n < min || n > max) {
                err(ini, p, s, k, "= ${v.trim()} must be between ${fmt(min)} and ${fmt(max)}.")
                return n.coerceIn(min, max)
            }
            return n
        }

        private fun fmt(d: Double) = if (d == Math.floor(d)) d.toLong().toString() else d.toString()

        private fun <T> choice(ini: IniFile, s: String, k: String, def: T, p: MutableList<Pair<Int, String>>, map: Map<String, T>): T {
            val v = ini.get(s, k) ?: return def
            return map[v.trim().lowercase(Locale.ROOT)]
                ?: run { err(ini, p, s, k, "= '$v' is not valid (${map.keys.joinToString(", ")})."); def }
        }
    }
}

/** Text written to lps-basic.ini on first run. */
const val DEFAULT_INI = """; Live Photo Show Basic for Android - configuration file
;
; Lines starting with ; or # are comments. Changes apply when you save in the app
; (long-press the screen during playback to open this file for editing) or restart the app.
; The file is checked: a misspelt name, a wrong value or a setting that appears twice is an error,
; and photos are not shown until it is corrected (the errors are listed with their line numbers).
; Booleans: true / false.

[Source]
; Folder (as seen by the Android media library) where Camera Port stores the incoming photos.
folder = DCIM/CameraPort
; Also look into sub-folders of that folder.
include_subfolders = false
; File types to show (comma separated, not case sensitive). RAW files such as NEF are never shown.
extensions = jpg, jpeg, heic, heif, hif
; How often the folder is checked, in seconds (0.5 - 60).
poll_interval_seconds = 2
; false = photos already in the folder when the app starts are ignored;
;         only photos that arrive afterwards are shown.
; true  = the newest photo already in the folder is shown at start.
show_existing_at_start = false

[Validation]
; A file must keep the same size for this long (milliseconds, 0 - 10000) before it is read.
stability_ms = 300
; Photos larger than this are refused (megapixels, 1 - 1000).
max_megapixels = 100

[Display]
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
; Duration in milliseconds (0 - 5000). Not used by CUT.
duration_ms = 800
; Effects that RANDOM chooses from (comma separated).
random_set = FADE, SLIDE_LEFT, SLIDE_RIGHT, SLIDE_UP, SLIDE_DOWN

[Services]
; In this version the Wi-Fi access point (the phone's hotspot), the FTP server (Camera Port) and DHCP are
; provided externally: all three must be "external" ("builtin" is reserved for a future version).
ap_wifi = external
ftp_server = external
dhcp_server = external
"""
