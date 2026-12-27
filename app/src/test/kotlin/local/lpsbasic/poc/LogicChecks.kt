package local.lpsbasic.poc

import java.awt.Color
import java.awt.image.BufferedImage
import java.io.ByteArrayOutputStream
import java.io.IOException
import javax.imageio.ImageIO
import kotlin.system.exitProcess

/**
 * Host-side checks for the platform-independent logic (no Android classes, no test library).
 * Run with scripts/run-host-checks.ps1.
 */
private var checks = 0
private var failures = 0

private fun check(ok: Boolean, what: String) {
    checks++
    if (!ok) { failures++; println("  FAIL: $what") }
}

private fun section(name: String, block: () -> Unit) {
    println(name)
    try { block() } catch (e: Throwable) { failures++; println("  EXCEPTION: $e"); e.printStackTrace() }
}

private fun jpeg(w: Int, h: Int): ByteArray {
    val img = BufferedImage(w, h, BufferedImage.TYPE_INT_RGB)
    val g = img.createGraphics()
    g.color = Color(40, 40, 90); g.fillRect(0, 0, w, h)
    g.color = Color.RED; g.fillRect(0, 0, w / 4, h / 4)
    g.color = Color.GREEN; g.fillRect(w * 3 / 4, h * 3 / 4, w / 4, h / 4)
    g.dispose()
    val out = ByteArrayOutputStream()
    ImageIO.write(img, "jpg", out)
    return out.toByteArray()
}

private fun heic(meta: Boolean, mdat: Boolean, brand: String): ByteArray {
    val out = ByteArrayOutputStream()
    fun box(type: String, payload: ByteArray) {
        val size = 8 + payload.size
        out.write(byteArrayOf((size shr 24).toByte(), (size shr 16).toByte(), (size shr 8).toByte(), size.toByte()))
        out.write(type.toByteArray(Charsets.ISO_8859_1)); out.write(payload)
    }
    val ftyp = ByteArrayOutputStream()
    ftyp.write(brand.toByteArray()); ftyp.write(ByteArray(4))
    if (brand == "isom") ftyp.write("iso2".toByteArray()) else { ftyp.write("mif1".toByteArray()); ftyp.write("heic".toByteArray()) }
    box("ftyp", ftyp.toByteArray())
    if (meta) box("meta", ByteArray(40))
    if (mdat) box("mdat", ByteArray(150))
    return out.toByteArray()
}

private class FakeSource : CandidateSource {
    class F(val id: Long, var name: String, var data: ByteArray, var modified: Long) { var locked = false }
    val files = ArrayList<F>()
    var available = true
    private var nextId = 100L
    fun add(name: String, data: ByteArray): F = F(nextId++, name, data, 1000 + nextId).also { files.add(it) }
    fun rewrite(f: F, data: ByteArray) { f.data = data; f.modified += 1 }
    override fun list(): List<Candidate> {
        if (!available) throw IOException("storage unmounted")
        return files.map { Candidate(it.id, it.name, it.data.size.toLong(), it.modified, it) }
    }
    override fun read(c: Candidate): ByteArray {
        val f = c.handle as F
        if (f.locked) throw IOException("file locked")
        return f.data.copyOf()
    }
    override fun revisionOf(c: Candidate): String? {
        val f = files.firstOrNull { it.id == c.id } ?: return null
        return "${f.data.size}|${f.modified}"
    }
}

private class Rig(showExisting: Boolean = false) {
    val src = FakeSource()
    val shown = ArrayList<String>()
    var status = ""
    val cfg = Config().also { it.stabilityMs = 0; it.showExistingAtStart = showExisting }
    lateinit var watcher: Watcher<String>
    fun create() {
        watcher = Watcher(cfg, src,
            decode = { c, _ -> if (c.name.startsWith("undecodable")) throw RejectedException("cannot decode") else c.name },
            onItem = { _, name -> shown.add(name); watcher.signalIdle() },
            onStatus = { status = it })
    }
}

fun main() {
    section("Config") {
        val w = ArrayList<String>()
        val c = Config.parse(DEFAULT_INI, w)
        check(w.isEmpty(), "default ini parses without errors: $w")
        check(c.relativePath == "DCIM/CameraPort/", "default folder ${c.relativePath}")
        check(c.transition == Transition.FADE && c.transitionMs == 800, "default transition")
        check(!c.showExistingAtStart && c.extensions.contains("heic") && !c.extensions.contains("nef"), "defaults")

        val w2 = ArrayList<String>()
        val c2 = Config.parse(
            "[Source]\nfolder = \\DCIM\\My_Folder\\\npoll_interval_seconds = 0,1\nextensions = .JPG; HEIC\n" +
                "[Display]\nscreen_orientation = sideways\nbackground_color = #102030\nmatch_screen_orientation = yes\n" +
                "[Transition]\ntype = slide-left\nduration_ms = 99999\nrandom_set = fade, cut, nonsense\n" +
                "[Services]\nftp_server = builtin\nfoo = bar\n[Nope]\nx=1\n", w2
        )
        check(c2.relativePath == "DCIM/My_Folder/", "folder normalised: ${c2.relativePath}")
        check(c2.pollIntervalSeconds == 0.5, "poll clamped")
        check(c2.extensions == listOf("jpg", "heic"), "extensions normalised: ${c2.extensions}")
        check(c2.screenOrientation == ScreenOrientation.AUTO, "bad orientation keeps default")
        check(c2.backgroundColor == 0xFF102030.toInt(), "background colour")
        check(c2.matchScreenOrientation, "yes accepted as true")
        check(c2.transition == Transition.SLIDE_LEFT && c2.transitionMs == 5000, "transition parsed/clamped")
        check(c2.randomSet.size == 2, "random_set keeps valid entries")
        check(c2.builtinFtpServer, "builtin flag recorded")
        check(w2.all { it.startsWith("Line ") }, "every error has a line number: $w2")
        check(w2.any { it.startsWith("Line 3: [Source] poll_interval_seconds") }, "poll range error on line 3: $w2")
        check(w2.any { it.startsWith("Line 6: [Display] screen_orientation") }, "orientation error on line 6")
        check(w2.any { it.startsWith("Line 11: [Transition] duration_ms") }, "duration error on line 11")
        check(w2.any { it.startsWith("Line 12:") && it.contains("nonsense") }, "random_set error on line 12")
        check(w2.any { it.startsWith("Line 14:") && it.contains("not available on Android") }, "builtin FTP refused")
        check(w2.any { it.startsWith("Line 15:") && it.contains("unknown setting 'foo'") }, "unknown key reported")
        check(w2.any { it.startsWith("Line 16:") && it.contains("unknown section [Nope]") }, "unknown section reported")
        check(w2.none { it.startsWith("Line 17") }, "keys of an unknown section are not reported again: $w2")
        check(w2.map { it.substringAfter("Line ").substringBefore(':').toInt() }.let { it == it.sorted() }, "errors in file order")
        check(w2.size == 7, "7 errors expected, got ${w2.size}: $w2")
        check(Config.parse("", ArrayList()).relativePath == "DCIM/CameraPort/", "empty config uses defaults")

        val w3 = ArrayList<String>()
        Config.parse("[Transition]\ntipe = CUT\n[Displey]\nkeep_awake = true\n", w3)
        check(w3.any { it == "Line 2: unknown setting 'tipe' in [Transition] (did you mean type?)." }, "label typo suggested: $w3")
        check(w3.any { it == "Line 3: unknown section [Displey] (did you mean [Display]?)." }, "section typo suggested: $w3")

        val w4 = ArrayList<String>()
        Config.parse("folder = x\n[Source]\nfolder = A\nFolder = B\njunk line\n[Source]\n[Bad\n", w4)
        check(w4.any { it.startsWith("Line 1:") && it.contains("before the first [section]") }, "setting before section: $w4")
        check(w4.any { it.startsWith("Line 4:") && it.contains("appears again (first on line 3)") }, "duplicate key (case-insensitive)")
        check(w4.any { it.startsWith("Line 5:") && it.contains("is not a setting") }, "malformed line")
        check(w4.any { it.startsWith("Line 6:") && it.contains("section [Source] appears again") }, "duplicate section")
        check(w4.any { it.startsWith("Line 7:") && it.contains("not a valid section name") }, "bad section header")

        val w5 = ArrayList<String>()
        Config.parse("[Services]\nntp_server = builtin\nap_wifi = external\n[Display]\nkeep_awake = maybe\nbackground_color = red\n", w5)
        check(w5.size == 2 && w5[0].startsWith("Line 5:") && w5[1].startsWith("Line 6:"), "old ntp_server silent, bad values reported: $w5")
        val w6 = ArrayList<String>()
        Config.parse(DEFAULT_INI.replace("\n", "\r\n"), w6)
        check(w6.isEmpty(), "CRLF file accepted: $w6")
    }

    section("JPEG validation") {
        val j = jpeg(400, 300)
        check(ImageValidation.validate(j).verdict == Verdict.OK, "complete JPEG is OK")
        var accepted = 0
        var cut = 12
        while (cut < j.size) { if (ImageValidation.validate(j, cut).verdict == Verdict.OK) accepted++; cut += maxOf(1, j.size / 300) }
        check(accepted == 0, "no truncated JPEG accepted ($accepted)")
        check(ImageValidation.validate(j, j.size - 1).verdict == Verdict.INCOMPLETE, "missing last EOI byte is INCOMPLETE")
        check(ImageValidation.validate(j.copyOf(j.size + 4000)).verdict == Verdict.OK, "data after EOI tolerated")
        val zeros = ByteArray(j.size).also { System.arraycopy(j, 0, it, 0, j.size / 2) }
        check(ImageValidation.validate(zeros).verdict != Verdict.OK, "zero-filled preallocated upload not accepted")
        val garbage = ByteArray(2000).also { java.util.Random(1).nextBytes(it); it[0] = 0xFF.toByte(); it[1] = 0xD8.toByte() }
        check(ImageValidation.validate(garbage).verdict != Verdict.OK, "random data not accepted")
        check(ImageValidation.validate("plain text, not an image".toByteArray()).verdict == Verdict.INVALID, "text is INVALID")
    }

    section("HEIC validation") {
        val h = heic(true, true, "heic")
        check(ImageValidation.validate(h).verdict == Verdict.OK, "synthetic HEIC OK")
        var accepted = 0
        for (cut in 12 until h.size) if (ImageValidation.validate(h, cut).verdict == Verdict.OK) accepted++
        check(accepted == 0, "no truncated HEIC accepted ($accepted)")
        check(ImageValidation.validate(heic(true, false, "heic")).verdict == Verdict.INCOMPLETE, "no mdat is INCOMPLETE")
        check(ImageValidation.validate(heic(true, true, "isom")).verdict == Verdict.INVALID, "non-HEIF brand INVALID")
    }

    section("Watcher") {
        val j = jpeg(300, 200)

        Rig(false).apply {
            src.add("old1.jpg", j); src.add("old2.jpg", j); create()
            check(!watcher.tick() && shown.isEmpty(), "existing files ignored at start")
            src.add("new1.jpg", j)
            check(watcher.tick() && shown == listOf("new1.jpg"), "new file shown")
            check(!watcher.tick() && shown.size == 1, "unchanged file not shown again")
            src.rewrite(src.files.last(), jpeg(200, 100))
            check(watcher.tick() && shown.size == 2, "rewritten file shown again")
        }

        Rig(true).apply {
            src.add("a.jpg", j); src.add("b.jpg", j); src.add("c.jpg", j); create()
            check(watcher.tick() && shown == listOf("c.jpg"), "newest existing shown")
            check(!watcher.tick() && shown.size == 1, "older files superseded")
        }

        Rig(false).apply {
            create(); watcher.tick()
            src.add("p1.jpg", j); src.add("p2.jpg", j); src.add("p3.jpg", j)
            check(watcher.tick() && shown == listOf("p3.jpg"), "burst: only the newest shown")
            check(!watcher.tick() && shown.size == 1, "burst: no backlog")
        }

        Rig(false).apply {
            create(); watcher.tick()
            val full = src.add("ready.jpg", j)
            val partial = src.add("partial.jpg", j.copyOf(j.size / 2))
            check(watcher.tick() && shown == listOf("ready.jpg"), "falls back to preceding complete file")
            src.rewrite(partial, j)
            check(watcher.tick() && shown == listOf("ready.jpg", "partial.jpg"), "completed file shown later")
            check(full.id < partial.id, "ids ordered")
        }

        Rig(false).apply {
            create(); watcher.tick()
            val locked = src.add("locked.jpg", j); locked.locked = true
            check(!watcher.tick() && shown.isEmpty(), "unreadable file not shown")
            locked.locked = false
            check(watcher.tick() && shown == listOf("locked.jpg"), "file shown once readable")
        }

        Rig(false).apply {
            create(); watcher.tick()
            val g = ByteArray(3000).also { java.util.Random(7).nextBytes(it); it[0] = 0xFF.toByte(); it[1] = 0xD8.toByte() }
            src.add("garbage.jpg", g)
            check(!watcher.tick() && shown.isEmpty(), "corrupt file not shown")
            src.add("undecodable.jpg", j)
            check(!watcher.tick() && shown.isEmpty(), "undecodable file not shown")
            src.add("good.jpg", j)
            check(watcher.tick() && shown == listOf("good.jpg"), "good file after bad ones shown")
        }

        Rig(false).apply {
            create(); watcher.tick()
            src.available = false
            check(!watcher.tick() && status.contains("not available"), "unavailable source reported: $status")
            src.available = true
            watcher.tick()
            check(status == "", "status cleared when source returns")
            src.add("back.jpg", j)
            check(watcher.tick() && shown == listOf("back.jpg"), "photo shown after the source returned")
        }
    }

    println()
    println("$checks checks, $failures failed")
    exitProcess(if (failures == 0) 0 else 1)
}
