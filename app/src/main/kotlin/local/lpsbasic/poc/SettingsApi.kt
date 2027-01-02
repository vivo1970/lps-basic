package local.lpsbasic.poc

import java.io.File
import java.net.URLDecoder
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/**
 * The settings API of docs/SETTINGS-DESIGN.md, the same as on the Raspberry Pi (webedit.py) and Windows
 * (WebSettings.cs), without Android classes: the form page and the expert mode talk to it as JSON. Config.check is the
 * only judge of errors; nothing with an error is ever written. The caller (SettingsHttp) has already checked who is
 * asking.
 */
class SettingsApi(schemaJson: String, private val host: Host) {
    /** What the API needs from the app. */
    interface Host {
        /** The settings file (the default file when there is none yet). */
        fun read(): String
        fun write(text: String)
        /** /api/info without "features" and the texts (the app adds name, version, device name, here...). */
        fun info(cfg: Config): Map<String, Any?>
        /** "count" or "delete": {count / deleted, bytes, folders, failed} or {note} or {error}. */
        fun photos(kind: String): Map<String, Any?>
        /** {free, total, folder} of where the photos are stored (free = -1 when unknown). */
        fun space(cfg: Config): Map<String, Any?>
        /** The player starts again with the saved settings; false when it cannot now. */
        fun restart(): Boolean
        fun exportFolder(): File
        fun deviceName(cfg: Config): String
        /** The battery now and the minutes left (null when unknown), for /api/battery. */
        fun battery(): Pair<BatteryReading?, Int?>
        /** The Live Photo Show programs on the network (Discovery.find), this phone first. */
        fun devices(): List<Map<String, Any?>>
        fun onSaved(before: Config, after: Config)
        fun log(msg: String)
    }

    val schema: Map<String, Any?> = SettingsSchema.forPlatform(schemaJson)
    private val schemaText: String = Json.write(schema)
    private val lock = Any()

    /** How /api/copy reaches the other devices (the host checks give a fake one). */
    var copyCall: SettingsCopy.Call = SettingsCopy.http

    private class BadRequest(msg: String) : Exception(msg)

    fun handle(method: String, path: String, body: String): SettingsHttp.Reply = try {
        when {
            method == "GET" -> get(path)
            method == "POST" -> post(path, body)
            else -> json(405, mapOf("error" to "method not allowed"))
        }
    } catch (e: BadRequest) {
        json(400, mapOf("error" to e.message))
    } catch (e: SettingsSchema.ChangeError) {
        json(400, mapOf("error" to e.message))
    } catch (e: Exception) {
        host.log("Settings page: $path: $e")
        json(500, mapOf("error" to e.toString()))
    }

    private fun json(code: Int, v: Any?) =
        SettingsHttp.Reply(code, "application/json; charset=utf-8", Json.write(v).toByteArray(Charsets.UTF_8))

    private fun ok(v: Any?) = json(200, v)

    private fun current(): String = try { host.read().removePrefix("\uFEFF") } catch (e: Exception) { DEFAULT_INI }

    private fun cfgOf(text: String): Config = Config.check(text).let { (c, p) -> if (p.isEmpty()) c else Config() }

    fun report(text: String): LinkedHashMap<String, Any?> = SettingsSchema.report(Config.check(text).second, schema)

    /** {revision, values, errors, warnings} of a text (the file on disk when null). */
    fun valuesOf(text: String = current()): Map<String, Any?> =
        linkedMapOf<String, Any?>("revision" to SettingsSchema.revision(text), "values" to SettingsSchema.values(text, schema)) + report(text)

    private fun get(path: String): SettingsHttp.Reply = when {
        path == "/api/info" -> ok(info())
        path == "/api/schema" -> SettingsHttp.Reply(200, "application/json; charset=utf-8", schemaText.toByteArray(Charsets.UTF_8))
        path == "/api/values" -> ok(valuesOf())
        path == "/api/text" -> current().let { ok(mapOf("text" to it, "revision" to SettingsSchema.revision(it))) }
        path == "/api/settings" -> current().let { t -> ok(mapOf("text" to t, "errors" to Config.check(t).second.map { it.fullText })) }
        path == "/api/defaults" -> defaults().let { ok(mapOf("text" to it, "values" to SettingsSchema.values(it, schema))) }
        path == "/api/battery" -> host.battery().let { (r, m) -> ok(BatteryAdvice.report(r, m, cfgOf(current()))) }
        path == "/api/photos" -> host.photos("count").let { json(if (it.containsKey("error")) 500 else 200, it) }
        path == "/api/space" -> space()
        path == "/api/devices" -> ok(mapOf("devices" to host.devices()))
        path == "/api/download" -> current().let { t ->
            SettingsHttp.Reply(200, "application/octet-stream", t.toByteArray(Charsets.UTF_8),
                mapOf("Content-Disposition" to "attachment; filename=\"${exportFileName(host.deviceName(cfgOf(t)), Date())}\""))
        }
        path == "/api/exports" -> ok(mapOf("folder" to host.exportFolder().path, "files" to exports().map {
            mapOf("name" to it.name, "size" to it.length(), "time" to SimpleDateFormat("yyyy-MM-dd HH:mm:ss", Locale.ROOT).format(Date(it.lastModified())))
        }))
        path.startsWith("/api/exports/") -> {
            val name = try { URLDecoder.decode(path.removePrefix("/api/exports/"), "UTF-8") } catch (e: Exception) { "" }
            readExport(name)?.let { ok(mapOf("text" to it)) } ?: json(404, mapOf("error" to "no such copy"))
        }
        else -> json(404, mapOf("error" to "not found"))
    }

    private fun obj(body: String): Map<*, *> =
        (try { Json.parse(body) } catch (e: Json.Error) { throw BadRequest("not JSON: ${e.message}") }) as? Map<*, *>
            ?: throw BadRequest("a JSON object is expected")

    private fun post(path: String, body: String): SettingsHttp.Reply = when (path) {
        "/api/validate", "/api/save", "/api/check", "/api/save-text" -> {
            val o = obj(body)
            if (o.containsKey("changes") && (path == "/api/validate" || path == "/api/save")) form(path, o)
            else text(path, o["text"] as? String ?: throw BadRequest("bad request"), o)
        }
        "/api/restart" -> {
            host.log("Settings page: restart asked")
            if (host.restart()) ok(mapOf("ok" to true)) else json(500, mapOf("error" to "cannot restart now"))
        }
        "/api/export" -> synchronized(lock) {
            val name = exportCopy(current())
            host.log("Settings page: copy of the settings saved as $name")
            ok(mapOf("name" to name, "folder" to host.exportFolder().path))
        }
        "/api/copy" -> {
            // Copy the settings to other devices: this phone sends them to the page of each one
            val r = SettingsCopy.copyAll(obj(body), "lps-basic", SettingsSchema.PLATFORM, copyCall) ?: throw BadRequest("bad request")
            host.log("Settings page: settings copied to other devices: " +
                (r["results"] as List<*>).joinToString(", ") { (it as Map<*, *>).let { m -> "${m["url"]} ${m["status"]}" } })
            ok(r)
        }
        "/api/delete-export" -> {
            val name = obj(body)["name"] as? String ?: throw BadRequest("bad request")
            if (!synchronized(lock) { deleteExport(name) }) json(404, mapOf("error" to "no such copy"))
            else { host.log("Settings page: copy of the settings $name deleted"); ok(mapOf("deleted" to name)) }
        }
        "/api/delete-photos" -> {
            host.log("Settings page: delete photos asked")
            host.photos("delete").let { json(if (it.containsKey("error")) 500 else 200, it) }
        }
        else -> json(404, mapOf("error" to "not found"))
    }

    /** /api/validate and /api/save: the changes of the form written into the current file and checked. */
    private fun form(path: String, o: Map<*, *>): SettingsHttp.Reply {
        val now = current()
        val text = SettingsSchema.apply(now, o["changes"], schema)
        val rep = report(text)
        if (path == "/api/validate") return ok(rep)
        synchronized(lock) {
            val onDisk = current()
            if (o["revision"] != SettingsSchema.revision(onDisk)) return json(409, valuesOf(onDisk) + mapOf("message" to
                "The settings were changed meanwhile (on the phone or another computer): they are shown again. Make your changes again, then Save."))
            if ((rep["errors"] as List<*>).isNotEmpty()) return json(422, rep)
            if (text == onDisk) return ok(valuesOf(onDisk) + mapOf("unchanged" to true))   // nothing changed: not written
            save(onDisk, text)
        }
        host.log("Settings page: saved (form: ${(o["changes"] as? Map<*, *>)?.keys?.joinToString(", ")})")
        return ok(valuesOf())
    }

    /** Expert mode: /api/check and /api/save-text of the whole file. A revision, when given, must be the file's. */
    private fun text(path: String, text: String, o: Map<*, *>): SettingsHttp.Reply {
        val t = text.removePrefix("\uFEFF")
        val rep = report(t)
        if (path == "/api/check") return ok(rep + mapOf("values" to SettingsSchema.values(t, schema)))
        synchronized(lock) {
            val onDisk = current()
            if (o.containsKey("revision") && o["revision"] != SettingsSchema.revision(onDisk)) return json(409, mapOf(
                "message" to "The settings file was changed meanwhile (on the phone or another computer): it is shown again. Make your changes again, then Save.",
                "revision" to SettingsSchema.revision(onDisk), "text" to onDisk))
            if ((rep["errors"] as List<*>).isNotEmpty()) return json(422, rep)
            if (normal(t) == normal(onDisk))
                return ok(linkedMapOf<String, Any?>("ok" to true, "unchanged" to true, "revision" to SettingsSchema.revision(onDisk)) + rep)
            save(onDisk, t)
        }
        host.log("Settings page: saved (whole file)")
        val saved = current()
        return ok(linkedMapOf<String, Any?>("ok" to true, "revision" to SettingsSchema.revision(saved)) + rep)
    }

    private fun normal(t: String) = t.replace("\r\n", "\n").replace('\r', '\n').trimEnd('\n')

    private fun save(before: String, after: String) {
        var t = after.replace("\r\n", "\n").replace('\r', '\n')
        if (!t.endsWith("\n")) t += "\n"
        host.write(t)
        try { host.onSaved(cfgOf(before), Config.check(t).first) } catch (e: Exception) { host.log("Settings page: after saving: $e") }
    }

    private fun info(): Map<String, Any?> {
        val cfg = cfgOf(current())
        return host.info(cfg) + mapOf(
            "product" to "lps-basic", "platform" to SettingsSchema.PLATFORM, "device_name" to host.deviceName(cfg),
            "features" to listOf("export", "import", "photos", "space", "battery", "devices", "copy", "restart"),
            "defaults_note" to "The phone name, the hotspot and the settings of this page are kept.",
            "wifi_adapters" to null,
        )
    }

    private fun space(): SettingsHttp.Reply {
        val cfg = cfgOf(current())
        val r = LinkedHashMap<String, Any?>(mapOf("free" to -1L, "total" to -1L, "folder" to ""))
        try { r.putAll(host.space(cfg)) } catch (e: Exception) { r["error"] = e.toString() }
        r["warn"] = cfg.lowSpaceWarningMb.toLong() * 1048576L
        return ok(r)
    }

    /** The default file, keeping the phone name, the hotspot and the settings of the page (nobody locks himself out). */
    fun defaults(): String {
        val now = SettingsSchema.values(current(), schema)
        var t = DEFAULT_INI
        for (id in KEEP_ON_DEFAULTS) {
            val x = schema.let { s -> SettingsSchema.settings(s).first { it.id == id } }
            val v = now[id] ?: continue
            if (v != x.default) t = SettingsSchema.setValue(t, x.section, x.key, v)
        }
        return t
    }

    // ---- copies of the settings file (Export / Import), kept in the app's folder

    private fun exports(): List<File> =
        (host.exportFolder().listFiles() ?: emptyArray()).filter { it.isFile && EXPORT_NAME.matches(it.name) }
            .sortedWith(compareByDescending<File> { it.lastModified() }.thenByDescending { it.name })

    private fun exportCopy(text: String): String {
        val folder = host.exportFolder()
        folder.mkdirs()
        val base = exportFileName(host.deviceName(cfgOf(text)), Date())
        var name = base
        var i = 2
        while (File(folder, name).exists()) name = base.removeSuffix(".ini") + "-${i++}.ini"
        File(folder, name).writeText(text)
        for (old in exports().drop(MAX_EXPORTS)) old.delete()
        return name
    }

    private fun deleteExport(name: String): Boolean {
        if (!EXPORT_NAME.matches(name) || name.contains("..")) return false
        val f = File(host.exportFolder(), name)
        return f.isFile && f.delete()
    }

    private fun readExport(name: String): String? {
        if (!EXPORT_NAME.matches(name) || name.contains("..")) return null
        return try { File(host.exportFolder(), name).readText().removePrefix("\uFEFF") } catch (e: Exception) { null }
    }

    companion object {
        val KEEP_ON_DEFAULTS = listOf("Display.device_name", "Hotspot.ssid", "Hotspot.password", "Web.editor", "Web.port", "Web.password")
        const val MAX_EXPORTS = 20
        private val EXPORT_NAME = Regex("^lps-basic-[A-Za-z0-9._-]+\\.ini$")

        /** lps-basic-<device>-<YYYYMMDD-HHMMSS>.ini, with only letters, digits, '_' and '-' (as on the Pi and Windows). */
        fun exportFileName(device: String, now: Date): String {
            val d = device.replace(Regex("[^A-Za-z0-9_]"), "-").replace(Regex("-+"), "-").trim('-').take(40).trim('-').ifEmpty { "device" }
            return "lps-basic-$d-${SimpleDateFormat("yyyyMMdd-HHmmss", Locale.ROOT).format(now)}.ini"
        }
    }
}
