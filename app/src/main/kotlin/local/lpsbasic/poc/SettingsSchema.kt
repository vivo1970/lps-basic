package local.lpsbasic.poc

import java.security.MessageDigest
import java.util.Locale

/**
 * The settings schema (assets/settings-schema.json, the same file as linux/lpsbasic/settings-schema.json; see
 * docs/SETTINGS-DESIGN.md): every setting with its type, range, default, explanation and examples, and the rules
 * between settings. The same code as settings_schema.py (Raspberry Pi, Linux) and SettingsSchema.cs (Windows).
 * Config.check stays the authority on errors; the host checks keep the two in agreement. No Android classes.
 */
object SettingsSchema {
    const val PLATFORM = "android"

    class ChangeError(msg: String) : Exception(msg)

    @Suppress("UNCHECKED_CAST")
    private fun Any?.obj(): MutableMap<String, Any?> = this as? MutableMap<String, Any?> ?: LinkedHashMap()
    private fun Any?.list(): List<Any?> = this as? List<Any?> ?: emptyList()

    private fun here(item: Map<String, Any?>, platform: String): Boolean =
        item["platforms"]?.let { platform in it.list() } ?: true

    /** The attributes of one platform written over the common ones ("overrides": {"android": {...}}). */
    private fun resolve(item: MutableMap<String, Any?>, platform: String) {
        val o = item.remove("overrides")?.obj()?.get(platform)?.obj() ?: return
        item.putAll(o)
    }

    /**
     * The schema of one platform: sections, settings and rules of other platforms removed, the "overrides" of that
     * platform applied, "defaults" resolved to "default" (as settings_schema.for_platform).
     */
    fun forPlatform(fullJson: String, platform: String = PLATFORM): Map<String, Any?> {
        val full = Json.parse(fullJson).obj()                       // a new copy at each call
        val sections = ArrayList<Any?>()
        for (so in full["sections"].list()) {
            val sec = so.obj()
            if (!here(sec, platform)) continue
            resolve(sec, platform)
            val list = ArrayList<Any?>()
            for (xo in sec["settings"].list()) {
                val x = xo.obj()
                if (!here(x, platform)) continue
                resolve(x, platform)
                x["defaults"]?.obj()?.let { d -> if (d.containsKey(platform)) x["default"] = d[platform] }
                x.remove("defaults")
                x.remove("platforms")
                list.add(x)
            }
            sec.remove("platforms")
            sec["settings"] = list
            if (list.isNotEmpty()) sections.add(sec)
        }
        val ids = HashSet<String>()
        for (sec in sections) for (x in sec.obj()["settings"].list()) ids.add(sectionOf(sec.obj(), x.obj()) + "." + x.obj()["key"])
        val rules = ArrayList<Any?>()
        for (ro in full["rules"].list()) {
            val r = ro.obj()
            if (!here(r, platform)) continue
            r.remove("platforms")
            r["fields"] = r["fields"].list().filter { it in ids }
            rules.add(r)
        }
        full.remove("platforms")
        full["platform"] = platform
        full["sections"] = sections
        full["rules"] = rules
        return full
    }

    private fun sectionOf(sec: Map<String, Any?>, x: Map<String, Any?>): String = (x["section"] ?: sec["name"]).toString()

    /** One setting of the schema: the section of the file it belongs to, and its attributes. */
    class Setting(val section: String, val attrs: Map<String, Any?>) {
        val key: String get() = attrs["key"].toString()
        val id: String get() = "$section.$key"
        val type: String get() = attrs["type"]?.toString() ?: ""
        val default: String get() = attrs["default"]?.toString() ?: ""
        operator fun get(name: String): Any? = attrs[name]
    }

    /** Every setting in schema order (a setting shown in the card of another section names its own section). */
    fun settings(schema: Map<String, Any?>): List<Setting> =
        schema["sections"].list().flatMap { so -> val sec = so.obj(); sec["settings"].list().map { Setting(sectionOf(sec, it.obj()), it.obj()) } }

    fun setting(schema: Map<String, Any?>, section: String?, key: String?): Setting? {
        if (section.isNullOrEmpty() || key.isNullOrEmpty()) return null
        return settings(schema).firstOrNull { it.section.equals(section, true) && it.key.equals(key, true) }
    }

    private fun num(v: Any?): String {
        val d = (v as? Number)?.toDouble() ?: return v.toString()
        return if (d == Math.floor(d) && !d.isInfinite()) d.toLong().toString() else d.toString()
    }

    /** What can be written, shown with every problem of a setting (the same sentences as settings_schema.hint). */
    fun hint(x: Setting): String {
        val t = x.type
        val unit = (x["unit"] as? String)?.takeIf { it.isNotEmpty() }?.let { " $it" } ?: ""
        val ex = x["examples"].list().map { it.toString() }.filter { it.isNotEmpty() }
        val values = x["options"].list().joinToString(", ") { it.obj()["value"].toString() }
        val base = when (t) {
            "bool" -> "Write true or false."
            "int", "number" -> "Write a ${if (t == "int") "whole " else ""}number from ${num(x["min"])} to ${num(x["max"])}$unit."
            "port" -> "Write a port number from 1 to 65535."
            "choice" -> "Write one of: $values."
            "multichoice" -> "Write ${(x["min_count"] as? Number)?.let { "at least ${it.toLong()} of" } ?: "any of"}: $values, separated by commas."
            "host" -> "Write an IPv4 address such as ${ex.firstOrNull() ?: "192.168.50.1"}, or a name."
            "ipv4" -> "Write an IPv4 address such as ${ex.firstOrNull() ?: "192.168.50.1"}."
            "path" -> if (ex.isNotEmpty()) "Write a full path such as ${ex[0]}." else "Write a full path."
            "color" -> "Write a colour as #RRGGBB, for example #000000."
            "text" -> (x["pattern_help"] as? String)?.takeIf { it.isNotEmpty() }?.let { "Write $it." }
                ?: (x["max_len"] as? Number)?.let { "Write at most ${it.toLong()} characters." } ?: "Write a text."
            "password" -> (x["min_len"] as? Number)?.let { "Write a password of ${it.toLong()} to ${(x["max_len"] as? Number)?.toLong() ?: 64} characters." }
                ?: "Write the password."
            else -> ""
        }
        val emptyMeans = x["empty_means"] as? String
        val empty = if (x["allow_empty"] == true && !emptyMeans.isNullOrEmpty()) " Empty = $emptyMeans." else ""
        val more = if (t in setOf("text", "host", "port") && ex.size > 1) " Examples: ${ex.joinToString(", ")}." else ""
        return base + empty + more
    }

    /** A short hash of the file: two people saving the same phone cannot overwrite each other without seeing it. */
    fun revision(text: String): String =
        MessageDigest.getInstance("SHA-256").digest(text.toByteArray(Charsets.UTF_8)).joinToString("") { "%02x".format(it) }.substring(0, 24)

    /** {"Section.key": value as written, or the default when the file has no such line} of every setting. */
    fun values(text: String, schema: Map<String, Any?>): Map<String, String> {
        val ini = IniFile.parse(text)
        val m = LinkedHashMap<String, String>()
        for (x in settings(schema)) m[x.id] = ini.get(x.section, x.key) ?: x.default
        return m
    }

    /** The text with the changed values written into it (comments and the other lines kept). */
    fun apply(text: String, changes: Any?, schema: Map<String, Any?>): String {
        val m = changes as? Map<*, *> ?: throw ChangeError("changes must be an object")
        var t = text
        for ((k, v) in m) {
            val ident = k.toString()
            val dot = ident.lastIndexOf('.')
            val found = (if (dot > 0) setting(schema, ident.substring(0, dot), ident.substring(dot + 1)) else null)
                ?: throw ChangeError("unknown setting: $ident")
            if (v !is String || v.contains('\n') || v.contains('\r')) throw ChangeError("the value of $ident must be one line of text")
            t = setValue(t, found.section, found.key, v)
        }
        return t
    }

    /**
     * Replaces 'key = ...' inside [section] (also a line with the old name of the setting, such as [Source] folder),
     * or adds it after the last setting of the section, or adds the section at the end. Values with outer spaces or
     * outer quotes are written in quotes, so that they read back the same.
     */
    fun setValue(text: String, section: String, key: String, value: String): String {
        val nl = if (text.contains("\r\n")) "\r\n" else "\n"
        val lines = text.replace("\r\n", "\n").split('\n').toMutableList()
        val v = if (value != value.trim() || (value.length >= 2 && value.first() == '"' && value.last() == '"')) "\"$value\"" else value
        val newLine = if (v.isEmpty()) "$key =" else "$key = $v"
        val names = setOf(key.lowercase(Locale.ROOT)) + IniFile.OLD_KEY_NAMES
            .filter { (old, new) -> old.startsWith(section.lowercase(Locale.ROOT) + ".") && new.equals(key, true) }
            .map { it.key.substringAfter('.') }
        var inSection = false
        var lastSetting = -1
        var sectionLine = -1
        for ((i, raw) in lines.withIndex()) {
            val line = raw.trim().removePrefix("\uFEFF")
            if (line.startsWith("[")) {
                if (inSection) break
                inSection = line.removePrefix("[").removeSuffix("]").trim().equals(section, ignoreCase = true)
                if (inSection) { sectionLine = i; lastSetting = i }
                continue
            }
            if (!inSection || line.isEmpty() || line[0] == ';' || line[0] == '#') continue
            val eq = line.indexOf('=')
            if (eq > 0 && line.substring(0, eq).trim().lowercase(Locale.ROOT) in names) {
                lines[i] = newLine
                return lines.joinToString(nl)
            }
            lastSetting = i
        }
        if (sectionLine >= 0) {
            lines.add(lastSetting + 1, newLine)
        } else {
            while (lines.isNotEmpty() && lines.last().isBlank()) lines.removeAt(lines.size - 1)
            if (lines.isNotEmpty()) lines.add("")
            lines.add("[$section]")
            lines.add(newLine)
            lines.add("")
        }
        return lines.joinToString(nl)
    }

    /** {"errors": [...], "warnings": [...]}: the problems of Config.check, each with its "field" and "hint". */
    fun report(problems: List<Problem>, schema: Map<String, Any?>): LinkedHashMap<String, Any?> {
        val errors = problems.map { p ->
            val found = setting(schema, p.section, p.key)
            linkedMapOf<String, Any?>(
                "section" to p.section, "key" to p.key, "line" to p.line, "level" to p.level, "code" to p.code,
                "message" to p.message, "text" to p.fullText, "field" to found?.id, "hint" to (found?.let { hint(it) } ?: ""),
            )
        }
        return linkedMapOf("errors" to errors, "warnings" to emptyList<Any?>())
    }
}
