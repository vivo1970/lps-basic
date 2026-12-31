package local.lpsbasic.poc

import java.awt.Color
import java.awt.image.BufferedImage
import java.io.BufferedReader
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.IOException
import java.io.InputStreamReader
import java.net.InetAddress
import java.net.Socket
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

/** A bare FTP control connection for the server checks (one command, one reply). */
private class RawFtp(port: Int) {
    val sock = Socket(InetAddress.getLoopbackAddress(), port).also { it.soTimeout = 10_000 }
    private val reader = BufferedReader(InputStreamReader(sock.getInputStream(), Charsets.UTF_8))
    val greeting = reply()

    fun reply(): String {
        val first = reader.readLine() ?: return "(closed)"
        if (first.length > 3 && first[3] == '-') {
            val end = first.substring(0, 3) + " "
            while (true) { val l = reader.readLine() ?: break; if (l.startsWith(end)) return first + "\n" + l }
        }
        return first
    }

    fun cmd(line: String): String {
        sock.getOutputStream().write((line + "\r\n").toByteArray(Charsets.UTF_8))
        return reply()
    }

    fun pasv(): Socket {
        val r = cmd("PASV")
        val m = Regex("(\\d+),(\\d+),(\\d+),(\\d+),(\\d+),(\\d+)").find(r) ?: throw IOException("PASV: $r")
        return Socket(InetAddress.getLoopbackAddress(), m.groupValues[5].toInt() * 256 + m.groupValues[6].toInt())
    }

    /** LIST or NLST: the lines of the listing. */
    fun listing(command: String): List<String> {
        val d = pasv()
        val r = cmd(command)
        if (!r.startsWith("150")) return listOf("ERROR $r")
        val text = d.getInputStream().readBytes().toString(Charsets.UTF_8)
        d.close()
        reply()
        return text.split("\r\n").filter { it.isNotEmpty() }
    }

    fun close() { try { sock.close() } catch (_: IOException) { } }
}

private fun tempDir(name: String): File =
    java.nio.file.Files.createTempDirectory("lps-host-$name").toFile()

private fun waitFor(ms: Long, ok: () -> Boolean): Boolean {
    val end = System.currentTimeMillis() + ms
    while (System.currentTimeMillis() < end) { if (ok()) return true; Thread.sleep(20) }
    return ok()
}

fun main() {
    section("Config") {
        val w = ArrayList<String>()
        val c = Config.parse(DEFAULT_INI, w)
        check(w.isEmpty(), "default ini parses without errors: $w")
        check(c.sourceMode == SourceMode.MEDIA_FOLDER && c.relativePath == "DCIM/CameraPort/" && !c.builtinFtpServer,
            "default: Camera Port, location empty = DCIM/CameraPort (${c.sourceMode} '${c.folder}')")
        check(Regex("(?m)^ftp_server = external$").containsMatchIn(DEFAULT_INI) && Regex("(?m)^location =$").containsMatchIn(DEFAULT_INI),
            "default file: ftp_server = external, location empty")
        check(c.ftpPort == 2121 && c.ftpUser == "camera" && c.ftpPassword == "camera" && c.ftpMaxConnections == 8, "FTP server defaults")
        check(c.transition == Transition.FADE && c.transitionMs == 800, "default transition")
        check(!c.showExistingAtStart && c.extensions == listOf("jpg", "jpeg"), "defaults (extensions jpg, jpeg)")
        check(c.stabilityMs == 500 && c.includeSubfolders, "stability_ms 500 and include_subfolders true (${c.stabilityMs} ${c.includeSubfolders})")
        check(Config().stabilityMs == 500 && Config().includeSubfolders, "the same defaults without a file")
        check(c.deviceName == "", "device_name empty by default (the phone's name)")
        val wd = ArrayList<String>()
        check(Config.parse("[Display]\ndevice_name =  Studio 1 \n", wd).deviceName == "Studio 1" && wd.isEmpty(), "device_name read: $wd")
        Config.parse("[Display]\ndevice_name = ${"x".repeat(41)}\n", wd)
        check(wd.size == 1 && wd[0].contains("[Display] device_name must be at most 40 characters"), "device_name too long: $wd")

        val w2 = ArrayList<String>()
        val c2 = Config.parse(
            "[Source]\nlocation = \\DCIM\\My_Folder\\\npoll_interval_seconds = 0,1\nextensions = .JPG; HEIC\n" +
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
        check(c2.transition == Transition.SLIDE_LEFT && c2.transitionMs == 10000, "transition parsed/clamped")
        check(c2.randomSet.size == 2, "random_set keeps valid entries")
        check(c2.builtinFtpServer, "builtin flag recorded")
        check(w2.all { it.startsWith("Line ") }, "every error has a line number: $w2")
        check(w2.any { it.startsWith("Line 3: [Source] poll_interval_seconds") }, "poll range error on line 3: $w2")
        check(w2.any { it.startsWith("Line 6: [Display] screen_orientation") }, "orientation error on line 6")
        check(w2.any { it.startsWith("Line 11: [Transition] duration_ms") }, "duration error on line 11")
        check(w2.any { it.startsWith("Line 12:") && it.contains("nonsense") }, "random_set error on line 12")
        check(w2.any { it.startsWith("Line 2: [Source] location") && it.contains("leave it empty") }, "location with builtin FTP refused: $w2")
        check(w2.any { it.startsWith("Line 15:") && it.contains("unknown setting 'foo'") }, "unknown key reported")
        check(w2.any { it.startsWith("Line 16:") && it.contains("unknown section [Nope]") }, "unknown section reported")
        check(w2.none { it.startsWith("Line 17") }, "keys of an unknown section are not reported again: $w2")
        check(w2.map { it.substringAfter("Line ").substringBefore(':').toInt() }.let { it == it.sorted() }, "errors in file order")
        check(w2.size == 7, "7 errors expected, got ${w2.size}: $w2")
        check(Config.parse("", ArrayList()).sourceMode == SourceMode.MEDIA_FOLDER, "empty config uses defaults (Camera Port)")

        val w3 = ArrayList<String>()
        Config.parse("[Transition]\ntipe = CUT\n[Displey]\nkeep_awake = true\n", w3)
        check(w3.any { it == "Line 2: unknown setting 'tipe' in [Transition] (did you mean type?)." }, "label typo suggested: $w3")
        check(w3.any { it == "Line 3: unknown section [Displey] (did you mean [Display]?)." }, "section typo suggested: $w3")

        val w4 = ArrayList<String>()
        Config.parse("folder = x\n[Source]\nextensions = jpg\nExtensions = heic\njunk line\n[Source]\n[Bad\n", w4)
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
        // Ultra HDR / MPO: an MPF segment, then the gain map as a second JPEG after the EOI (whole, or still uploading)
        val map = jpeg(60, 40)
        val mpf = byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0xFF.toByte(), 0xE2.toByte(), 0, 10, 'M'.code.toByte(), 'P'.code.toByte(),
            'F'.code.toByte(), 0, 0, 0, 0, 0)
        val ultra = mpf + j.copyOfRange(2, j.size) + map
        check(ImageValidation.validate(ultra).verdict == Verdict.OK, "JPEG with gain map is OK")
        check(ImageValidation.validate(ultra, ultra.size - map.size / 2).verdict == Verdict.OK, "JPEG with gain map still uploading is OK")
        check(ImageValidation.validate(ultra, mpf.size + j.size - 4).verdict == Verdict.INCOMPLETE, "its primary image cut is INCOMPLETE")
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

    section("Photo sources (config)") {
        fun parse(text: String): Pair<Config, List<String>> { val e = ArrayList<String>(); return Config.parse(text, e) to e }

        val (cp, ecp) = parse("[Source]\nfolder = DCIM/CameraPort\n[Services]\nap_wifi = external\nftp_server = external\ndhcp_server = external\n")
        check(ecp.isEmpty() && cp.sourceMode == SourceMode.MEDIA_FOLDER && cp.relativePath == "DCIM/CameraPort/", "0.2.0 file: Camera Port ($ecp)")

        val (r, er) = parse("[Source]\nlocation = ftp://192.168.001.10:2121/photos//camera/\nremote_user = nas\nremote_password = se cret\n" +
            "[Services]\nftp_server = external\n")
        check(er.isEmpty() && r.sourceMode == SourceMode.REMOTE_FTP, "ftp:// source: ${r.sourceMode} $er")
        check(r.remoteHost == "192.168.1.10" && r.remotePort == 2121 && r.remotePath == "/photos/camera", "remote parts ${r.remoteHost} ${r.remotePort} ${r.remotePath}")
        check(r.remoteUser == "nas" && r.remotePassword == "se cret", "remote user and password")
        check(r.remoteUrl == "ftp://192.168.1.10:2121/photos/camera", "remote url ${r.remoteUrl}")
        check(parse("[Source]\nlocation = FTP://nas.local\n[Services]\nftp_server = external\n").first.let { it.remotePath == "/" && it.remotePort == 21 && it.remoteUrl == "ftp://nas.local/" }, "ftp:// without path and port")

        fun error(text: String, contains: String, what: String) {
            val (_, e) = parse(text)
            check(e.size == 1 && e[0].contains(contains), "$what: $e")
        }
        val ext = "[Services]\nftp_server = external\n"
        parse(ext).let { (c, e) -> check(e.isEmpty() && c.relativePath == "DCIM/CameraPort/", "external without location = Camera Port's folder: $e") }
        // [Source] folder: the name used up to 0.3.0
        val (old, eold) = parse("[Source]\nfolder = ftp://10.0.0.1/x\n$ext")
        check(eold.isEmpty() && old.sourceMode == SourceMode.REMOTE_FTP, "old name folder still read: $eold")
        error("[Source]\nfolder = ftp://1.2.3/x\n$ext", "Line 2: [Source] location", "errors of the old name point to its line")
        for (t in listOf("[Source]\nlocation = DCIM/A\nfolder = DCIM/B\n$ext", "[Source]\nfolder = DCIM/B\nlocation = DCIM/A\n$ext"))
            error(t, "Line 3: [Source] location and its old name folder are both set (lines 2 and 3); keep only location.", "location and folder together")
        error("[Source]\nlocation = ftp://user:pw@10.0.0.1/x\n$ext", "remote_user and remote_password", "credentials in the address")
        error("[Source]\nlocation = sftp://10.0.0.1/x\n$ext", "only ftp://", "other scheme")
        error("[Source]\nlocation = ftp://10.0.0.1:99999/x\n$ext", "port after", "bad port")
        error("[Source]\nlocation = ftp://300.1.1.1/x\n$ext", "not a valid IPv4", "bad address")
        error("[Source]\nlocation = ftp://10.0.0.1/x\n[Services]\nftp_server = builtin\n", "leave it empty", "ftp:// with the built-in server")
        error("[Source]\nremote_user = a b\n", "one word", "remote_user with a space")
        error("[FTP server]\nport = 21\n", "between 1024 and 65535", "port below 1024")
        error("[FTP server]\npassive_ports = 10-20\n", "50000-50100", "bad passive ports")
        error("[FTP server]\nport = 50010\n[Services]\nftp_server = builtin\n", "inside passive_ports", "port inside the passive range")
        error("[FTP server]\nuser = two words\n", "one word", "user with a space")
        error("[FTP server]\nmax_connections = 0\n", "between 1 and 50", "max_connections")
        error("[Services]\ndhcp_server = builtin\n", "not available on Android", "builtin DHCP refused")
        val (f, ef) = parse("[FTP server]\nport = 2221\nuser = nikon\npassword = \npassive_ports = 51000 - 51010\nmax_connections = 2\n")
        check(ef.isEmpty() && f.ftpPort == 2221 && f.ftpUser == "nikon" && f.ftpPassword == "" && f.ftpPassiveFirst == 51000 &&
            f.ftpPassiveLast == 51010 && f.ftpMaxConnections == 2, "FTP server settings read: $ef")
    }

    section("FTP server helpers") {
        check(FtpServer.combineVirtual("/", "../a") == "/a", "'..' stays inside the root")
        check(FtpServer.combineVirtual("/a", "b/../c") == "/a/c", "relative path")
        check(FtpServer.combineVirtual("/a", "/x\\y") == "/x/y", "absolute path with backslash")
        check(FtpServer.combineVirtual("/", "a:b") == null && FtpServer.combineVirtual("/", "x.") == null &&
            FtpServer.combineVirtual("/", "a\u0001") == null, "bad names refused")
        check(FtpServer.parsePort("127,0,0,1,4,1")?.port == 1025, "PORT parsed")
        check(FtpServer.parsePort("127,0,0,1,4") == null && FtpServer.parsePort("300,0,0,1,4,1") == null, "bad PORT refused")
        check(FtpServer.parseEprt("|1|10.0.0.2|6275|")?.let { it.port == 6275 && it.address.hostAddress == "10.0.0.2" } == true, "EPRT parsed")
        check(FtpServer.parseEprt("|1|evil.example|6275|") == null, "EPRT with a name refused (no lookup)")
    }

    section("FTP server") {
        val root = tempDir("ftp")
        val uploaded = ArrayList<String>()
        val events = ArrayList<String>()
        val srv = FtpServer(0, "camera", "pw", 50500, 50520, root, 2,
            onUploaded = { f, _ -> synchronized(uploaded) { uploaded.add(f.name) } },
            onEvent = { synchronized(events) { events.add(it) } },
            bindAddress = InetAddress.getLoopbackAddress())
        srv.start()
        val port = srv.localPort
        try {
            val c = RawFtp(port)
            check(c.greeting.startsWith("220"), "greeting ${c.greeting}")
            check(c.cmd("PWD").startsWith("530"), "commands need a login")
            check(c.cmd("AUTH TLS").startsWith("502"), "no FTPS")
            c.cmd("USER camera")
            check(c.cmd("PASS wrong").startsWith("530"), "wrong password refused")
            check(synchronized(events) { events.any { it.contains("login refused") } }, "refused login reported: $events")
            c.cmd("USER camera")
            check(c.cmd("PASS pw").startsWith("230"), "login")
            check(synchronized(events) { events.any { it.contains("connected to FTP") } }, "login reported")
            check(c.cmd("MKD DCIM").startsWith("257") && c.cmd("MKD DCIM").startsWith("257"), "MKD, also for an existing folder")
            check(c.cmd("CWD DCIM").startsWith("250") && c.cmd("PWD").contains("\"/DCIM\""), "CWD and PWD")
            check(c.cmd("RMD /DCIM").startsWith("550"), "RMD refused")
            check(c.cmd("PORT 10,0,0,1,200,10").startsWith("501"), "active mode to another address refused (no FTP bounce)")
            check(c.cmd("PORT 127,0,0,1,0,80").startsWith("501"), "active mode to a port below 1024 refused")

            // upload in two halves: while it runs only the hidden temporary file exists
            val photo = jpeg(320, 240)
            val d = c.pasv()
            check(c.cmd("STOR photo1.jpg").startsWith("150"), "STOR accepted")
            d.getOutputStream().write(photo, 0, photo.size / 2)
            d.getOutputStream().flush()
            val dcim = File(root, "DCIM")
            check(waitFor(2000) { dcim.listFiles()!!.any { FtpServer.isTemp(it.name) } }, "temporary file during the upload")
            check(dcim.listFiles()!!.none { it.name == "photo1.jpg" }, "no final name during the upload")
            check(dcim.listFiles()!!.all { it.name.startsWith(".") }, "temporary file is hidden (dot name)")
            val cfgSub = Config().also { it.includeSubfolders = true }
            check(FolderSource(root, cfgSub).list().isEmpty(), "watcher source does not see the upload in progress")
            val other = RawFtp(port)   // the first connection is busy with the upload
            other.cmd("USER camera"); other.cmd("PASS pw"); other.cmd("CWD /DCIM")
            check(other.listing("NLST").isEmpty(), "listing hides the upload in progress")
            other.cmd("QUIT"); other.close()
            Thread.sleep(200)
            d.getOutputStream().write(photo, photo.size / 2, photo.size - photo.size / 2)
            d.close()
            check(c.reply().startsWith("226"), "upload complete")
            val got = File(dcim, "photo1.jpg")
            check(got.isFile && got.readBytes().contentEquals(photo), "uploaded file complete under its name")
            check(dcim.listFiles()!!.size == 1, "temporary file gone")
            check(waitFor(1000) { synchronized(uploaded) { uploaded == listOf("photo1.jpg") } }, "upload reported: $uploaded")
            check(c.cmd("SIZE photo1.jpg") == "213 ${photo.size}", "SIZE")
            check(c.cmd("MDTM photo1.jpg").matches(Regex("213 \\d{14}")), "MDTM")
            val list = c.listing("LIST -la")
            check(list.size == 1 && list[0].startsWith("-rw-r--r--") && list[0].endsWith(" photo1.jpg"), "LIST: $list")

            // a path outside the root lands inside it
            val d2 = c.pasv()
            check(c.cmd("STOR ../../../outside.jpg").startsWith("150"), "STOR with ..")
            d2.getOutputStream().write(photo); d2.close()
            check(c.reply().startsWith("226") && File(root, "outside.jpg").isFile && !File(root.parentFile, "outside.jpg").exists(),
                "'..' cannot leave the folder")

            // rename
            check(c.cmd("RNFR /outside.jpg").startsWith("350") && c.cmd("RNTO /DCIM/renamed.jpg").startsWith("250") &&
                File(dcim, "renamed.jpg").isFile, "rename")

            // connection limit (2): the third connection is refused
            val c2 = RawFtp(port)
            val c3 = RawFtp(port)
            check(c2.greeting.startsWith("220") && c3.greeting.startsWith("421"), "max_connections: ${c2.greeting} / ${c3.greeting}")
            c3.close()
            check(c2.cmd("QUIT").startsWith("221"), "QUIT")
            c2.close()
            c.close()
            Thread.sleep(200)
            val c4 = RawFtp(port)
            check(c4.greeting.startsWith("220"), "a new connection after the others closed: ${c4.greeting}")
            c4.close()
        } finally {
            srv.stop()
        }
        // restart on the same port right after stop (the app restarts the server after every settings change)
        val again = FtpServer(port, "camera", "pw", 50500, 50520, root, 2, bindAddress = InetAddress.getLoopbackAddress())
        try {
            again.start()
            check(RawFtp(port).let { val g = it.greeting; it.close(); g.startsWith("220") }, "restart on the same port")
        } finally { again.stop() }
        var refused = false
        val blocker = java.net.ServerSocket(0, 1, InetAddress.getLoopbackAddress())
        try { FtpServer(blocker.localPort, "u", "p", 50500, 50520, root, 2, bindAddress = InetAddress.getLoopbackAddress()).start() }
        catch (e: java.net.BindException) { refused = true }
        blocker.close()
        check(refused, "port already in use: BindException")
        root.deleteRecursively()
    }

    section("Remote FTP source") {
        check(RemoteSource.parseMlsdLine("type=file;size=123;modify=20261206001539; a b.jpg")?.let { it.name == "a b.jpg" && !it.isDir && it.size == 123L && it.stamp == 1796516139L } == true, "MLSD file line")
        check(RemoteSource.parseMlsdLine("type=cdir;modify=20261206001539; .") == null && RemoteSource.parseMlsdLine("type=dir; sub")?.isDir == true, "MLSD folders")
        val now = java.util.Calendar.getInstance().also { it.set(2026, 0, 5, 10, 0) }
        val u = RemoteSource.parseListLine("-rw-r--r--    1 lps lps   4567 Dec 31 23:59 DSC_0001.JPG", now)
        val u2 = RemoteSource.parseListLine("-rw-r--r--    1 lps lps   4567 Jan 05 09:59 DSC_0002.JPG", now)
        check(u != null && u.name == "DSC_0001.JPG" && u.size == 4567L && u2 != null && u.stamp < u2.stamp, "Unix LIST, last year's December before January")
        check(RemoteSource.parseListLine("drwxr-xr-x 2 lps lps 0 Jun 01  2025 Folder name", now)?.let { it.isDir && it.name == "Folder name" } == true, "Unix LIST folder with year")
        check(RemoteSource.parseListLine("lrwxrwxrwx 1 a b 7 Jun 01  2025 link", now) == null, "links skipped")
        check(RemoteSource.parseListLine("12-06-26  12:15AM       12345 DSC.JPG", now)?.let { it.size == 12345L && !it.isDir } == true, "DOS LIST file")
        check(RemoteSource.parseListLine("12-06-26  01:15PM       <DIR>          Photos", now)?.isDir == true, "DOS LIST folder")
        check(RemoteSource.skippedFolder("@Recycle") && RemoteSource.skippedFolder("#recycle") && RemoteSource.skippedFolder("\$RECYCLE.BIN") && !RemoteSource.skippedFolder("2026"), "recycle bins skipped")

        val root = tempDir("nas")
        val photos = File(root, "photos").also { it.mkdirs() }
        val photo = jpeg(320, 240)
        File(photos, "old.jpg").writeBytes(photo)
        val srv = FtpServer(0, "nas", "secret", 50600, 50620, root, 4, bindAddress = InetAddress.getLoopbackAddress())
        srv.start()
        val cache = tempDir("cache")
        try {
            fun cfg(user: String, pw: String, path: String = "/photos") = Config().also {
                it.builtinFtpServer = false; it.remoteHost = "127.0.0.1"; it.remotePort = srv.localPort; it.remotePath = path
                it.remoteUser = user; it.remotePassword = pw
            }
            val downloaded = ArrayList<String>()
            val r = RemoteSource(cfg("nas", "secret"), cache, onDownloaded = { downloaded.add(it.name) })
            r.prepareCache()
            r.connect()
            check(r.client?.mlsd == false, "server without MLSD: LIST is used")
            check(r.poll() == null && downloaded.isEmpty(), "photos already on the server ignored at start")
            check(r.statusLine().contains("connected, 1 photo in the folder"), "status: ${r.statusLine()}")
            File(photos, "new.jpg").writeBytes(photo)
            val got = r.poll()
            check(got != null && got.name == "new.jpg" && got.readBytes().contentEquals(photo) && got.parentFile == cache, "new photo downloaded into the cache")
            check(r.poll() == null, "same photo not downloaded again")
            val half = File(photos, "zzz-partial.jpg").also { it.writeBytes(photo.copyOf(photo.size / 2)) }
            check(r.poll() == null && r.poll() == null, "incomplete photo not stored")
            check(cache.listFiles()!!.map { it.name } == listOf("new.jpg"), "cache holds only complete photos: ${cache.listFiles()!!.map { it.name }}")
            half.writeBytes(jpeg(330, 250))
            check(r.poll()?.name == "zzz-partial.jpg", "completed photo downloaded later")
            check(downloaded == listOf("new.jpg", "zzz-partial.jpg"), "downloads reported: $downloaded")
            r.stop()

            val wrong = RemoteSource(cfg("nas", "nope"), tempDir("cache2"))
            val e1 = try { wrong.connect(); null } catch (e: Exception) { RemoteSource.describe(e) }
            check(e1 != null && e1.contains("login refused for user 'nas'"), "wrong password: $e1")
            val e2 = try { RemoteSource(cfg("nas", "secret", "/missing"), tempDir("cache3")).connect(); null } catch (e: Exception) { RemoteSource.describe(e) }
            check(e2 != null && e2.contains("/missing not found"), "missing folder: $e2")
        } finally {
            srv.stop()
        }
        val closedPort = java.net.ServerSocket(0).let { val p = it.localPort; it.close(); p }
        val e3 = try {
            RemoteSource(Config().also { it.remoteHost = "127.0.0.1"; it.remotePort = closedPort; it.remotePath = "/" }, tempDir("cache4")).connect(); null
        } catch (e: Exception) { RemoteSource.describe(e) }
        check(e3 != null && e3.startsWith("connection refused"), "no FTP server on that port: $e3")
        root.deleteRecursively(); cache.deleteRecursively()
    }

    section("Folder source") {
        val root = tempDir("folder")
        val j = jpeg(200, 150)
        File(root, "a.jpg").also { it.writeBytes(j); it.setLastModified(1_700_000_000_000) }
        File(root, "b.JPG").also { it.writeBytes(j); it.setLastModified(1_700_000_100_000) }
        File(root, ".b.JPG.1234abcd.lps-upload").writeBytes(j)
        File(root, "raw.nef").writeBytes(j)
        File(root, "sub").mkdirs(); File(root, "sub/c.jpg").writeBytes(j)
        val cfg = Config().also { it.stabilityMs = 0; it.includeSubfolders = false }
        val src = FolderSource(root, cfg)
        val l1 = src.list()
        check(l1.map { it.name }.sorted() == listOf("a.jpg", "b.JPG"), "only visible photos of the folder: ${l1.map { it.name }}")
        check(l1.first { it.name == "a.jpg" }.id < l1.first { it.name == "b.JPG" }.id, "ids follow the modification time")
        check(FolderSource(root, Config().also { it.includeSubfolders = true }).list().any { it.name == "c.jpg" }, "sub-folders with include_subfolders")
        File(root, "1/2/3/4/5/6/7/8/9").mkdirs(); File(root, ".hidden").mkdirs()
        File(root, "1/2/3/4/5/6/7/8/d8.jpg").writeBytes(j); File(root, "1/2/3/4/5/6/7/8/9/d9.jpg").writeBytes(j); File(root, ".hidden/h.jpg").writeBytes(j)
        val deep = FolderSource(root, Config()).list().map { it.name }
        check("d8.jpg" in deep && "d9.jpg" !in deep && "h.jpg" !in deep, "8 levels down shown, 9 levels and hidden folders not: $deep")
        File(root, "1").deleteRecursively(); File(root, ".hidden").deleteRecursively()
        val base = "DCIM/CameraPort/"
        check(Subfolders.mediaPathAllowed(base, "DCIM/CameraPort/") && Subfolders.mediaPathAllowed(base, "dcim/cameraport/2026-12-28/"),
            "MediaStore: the folder itself and a sub-folder")
        check(Subfolders.mediaPathAllowed(base, base + "1/2/3/4/5/6/7/8/") && !Subfolders.mediaPathAllowed(base, base + "1/2/3/4/5/6/7/8/9/"),
            "MediaStore: 8 levels down, not 9")
        check(!Subfolders.mediaPathAllowed(base, base + ".thumbnails/") && !Subfolders.mediaPathAllowed(base, "DCIM/Camera/"),
            "MediaStore: hidden folders and other folders refused")
        val shown = ArrayList<String>()
        lateinit var w: Watcher<String>
        cfg.pollIntervalSeconds = 30.0
        w = Watcher(cfg, src, decode = { c, _ -> c.name }, onItem = { _, n -> synchronized(shown) { shown.add(n) }; w.signalIdle() }, onStatus = {})
        w.start()
        Thread.sleep(300)    // first scan: the files already there are the baseline
        File(root, "new.jpg").writeBytes(j)
        w.wake()
        check(waitFor(3000) { synchronized(shown) { shown == listOf("new.jpg") } }, "wake() shows a new photo before the poll interval: $shown")
        w.stop()
        root.deleteRecursively()
    }

    section("Start screen movement") {
        fun near(a: Double, b: Double) = kotlin.math.abs(a - b) < 1e-6
        val seg = StartMotion.PAUSE_S + StartMotion.MOVE_S
        val sweep = seg * StartMotion.STEPS
        check(near(StartMotion.logoX(0.0, 1000.0, 200.0), 400.0), "logo in the middle at the start")
        check(near(StartMotion.logoX(StartMotion.LOGO_CROSS_S, 1000.0, 200.0), 400.0), "logo round again after one crossing")
        val xs = (0 until (StartMotion.LOGO_CROSS_S * 10).toInt()).map { StartMotion.logoX(it / 10.0, 1000.0, 200.0) }
        val jumps = xs.zipWithNext { a, b -> b - a }
        check(jumps.count { it < 0 } == 1 && jumps.none { it == 0.0 }, "logo moves right without stopping, comes back on the left once")
        check(xs.min() >= -200.0 && xs.max() <= 1000.0, "logo within its band")
        check(near(StartMotion.verticalFraction(0.0), 0.5), "text in the middle at the start")
        check(near(StartMotion.verticalFraction(StartMotion.PAUSE_S - 0.1), 0.5), "first a pause")
        check(near(StartMotion.verticalFraction(seg), 0.75), "one step on")
        check(near(StartMotion.verticalFraction(seg + StartMotion.PAUSE_S / 2), 0.75), "still between moves")
        check(near(StartMotion.verticalFraction(2 * seg), 1.0), "the end of its space")
        check(near(StartMotion.verticalFraction(2 * seg + sweep), 0.0), "then the other end")
        check(near(StartMotion.verticalFraction(2 * sweep), 0.5), "and round again")
        val vs = (0 until (2 * sweep * 4).toInt()).map { StartMotion.verticalFraction(it / 4.0) }
        check(vs.all { it in 0.0..1.0 } && vs.zipWithNext { a, b -> kotlin.math.abs(b - a) }.max() < 0.1, "between 0 and 1, no jumps")
        check(near(StartMotion.offset(1.0, 500.0, 200.0), 300.0) && near(StartMotion.offset(0.0, 500.0, 200.0), 0.0), "offset within the space")
        check(near(StartMotion.offset(1.0, 500.0, 700.0), -200.0), "taller than its space: it scrolls")
    }

    section("Delete photos") {
        val root = tempDir("delete")
        File(root, "100NZ6").mkdirs()
        File(root, "keep").mkdirs()
        File(root, "a.jpg").writeBytes(ByteArray(1000))
        File(root, "b.NEF").writeBytes(ByteArray(3000))
        File(root, "c.xyz").writeBytes(ByteArray(7))
        File(root, "notes.txt").writeBytes(ByteArray(10))
        File(root, "keep/readme.md").writeBytes(ByteArray(5))
        File(root, "100NZ6/c.JPG").writeBytes(ByteArray(500))
        File(root, ".d.jpg.1234abcd.lps-upload").writeBytes(ByteArray(50))                                // upload in progress
        File(root, ".e.jpg.1234abcd.lps-part").also { it.writeBytes(ByteArray(70)); it.setLastModified(1_000_000_000L) }  // ended long ago
        val exts = listOf("jpg", "xyz")
        val n = PhotoCleaner.count(listOf(root, File(root, "missing")), exts)
        check(n.count == 5 && n.bytes == 4577L, "photos counted: ${n.count} ${n.bytes}")
        val d = PhotoCleaner.delete(listOf(root), exts)
        check(d.count == 5 && d.bytes == 4577L && d.failed == 0, "photos deleted: ${d.count} ${d.bytes} ${d.failed}")
        val left = root.list()!!.sorted()
        check(left == listOf(".d.jpg.1234abcd.lps-upload", "keep", "notes.txt"), "other files, the upload in progress and non-empty folders kept: $left")
        check(PhotoCleaner.count(listOf(root), exts).count == 0, "nothing left to delete")
        check(PhotoCleaner.sizeText(5L * 1024 * 1024) == "5.0 MB" && PhotoCleaner.sizeText(1) == "1 KB", "size text")
        root.deleteRecursively()
    }

    section("Start screen sizes") {
        val a = StartLayout.sizes(720f)
        val b = StartLayout.sizes(1080f)
        check(a.text == 20f && b.text == 30f && StartLayout.sizes(2160f).text == 60f, "text in proportion to the short side (Windows, Pi)")
        check(b.logo == 154f && b.edge == 36f && b.room == 54f, "logo, edge, room")
        check(StartLayout.sizes(1080f, 31.5f).text == 31.5f, "not smaller than 12 dp on a phone")
        check(StartLayout.qrSides(1080f) == (162f to 270f), "QR codes a quarter smaller than on the Raspberry Pi")
        check(StartLayout.TEXT_SCALE == 1.5f, "text half again as large")
        check(StartLayout.screenNotice(1080, 2340) == "" && StartLayout.screenNotice(720, 1280) == "" && StartLayout.screenNotice(0, 0) == "", "no notice from 720 up")
        check(StartLayout.screenNotice(600, 1024).let { it.contains("600 x 1024") && it.contains("at least 720 pixels on the short side") }, "notice below 720")
    }

    section("Start screen QR codes") {
        // the same reference as windows/tests/Tests.cs and linux/tests/test_qr.py
        val reference = listOf("1111111001001100001111111", "1000001000101111001000001", "1011101011111001001011101", "1011101011000101101011101", "1011101010000010001011101", "1000001010010001101000001", "1111111010101010101111111", "0000000011000011100000000", "1011111001110101101111100", "1000010110111110010000010", "1110101100101101001101011", "0010110011000000100010001", "0111111011010100001110111", "1000100011001110000001010", "1011011001000001010101011", "1010000101101001000001001", "1010111011001100111110100", "0000000010100010100011100", "1111111001011000101011111", "1000001011110011100011000", "1011101011110001111111111", "1011101010101101101110111", "1011101011000110010000101", "1000001001001100101111001", "1111111010001011011111111",)
        val m = QrCode.encode("http://192.168.50.1:81")
        check(m.size == reference.size && m.indices.all { y -> m[y].indices.all { x -> m[y][x] == (reference[y][x] == '1') } },
            "QR symbol identical to the reference (Windows and Python encoders)")
        check(QrCode.encode("http://192.168.50.1").size == 25 && QrCode.encode("x".repeat(100)).size == 41 && QrCode.encode("x".repeat(213)).size == 57, "QR sizes")
        check(try { QrCode.encode("x".repeat(214)); false } catch (e: IllegalArgumentException) { true }, "text too long for version 10 refused")
        check(StartQr.wifiText("LPS-Basic", "password1") == "WIFI:T:WPA;S:LPS-Basic;P:password1;;", "Wi-Fi QR text")
        check(StartQr.wifiText("a;b,c:d\"e\\f", "p;w") == "WIFI:T:WPA;S:a\\;b\\,c\\:d\\\"e\\\\f;P:p\\;w;;", "Wi-Fi QR text escaped")
        check(StartQr.wifiText("Open", "") == "WIFI:T:nopass;S:Open;;", "open Wi-Fi QR text")
        check(StartQr.ftpText("192.168.43.1", 2121, "camera", "camera") == "ftp://camera:camera@192.168.43.1:2121/", "LPS Send QR text")
        check(StartQr.ftpText("192.168.1.5", 2121, "a b", "p@ss:w/rd%") == "ftp://a%20b:p%40ss%3Aw%2Frd%25@192.168.1.5:2121/", "LPS Send QR text encoded")
        check(StartQr.ftpText("10.0.0.1", 21, "anonymous", "") == "ftp://anonymous@10.0.0.1/" && StartQr.percent("è") == "%C3%A8", "no password; UTF-8")
        val card = StartQr.card(StartQr.SEND, listOf("ftp://camera:camera@192.168.43.1:2121/" to "192.168.43.1:2121"))
        check(card != null && card.title == "LPS Send" && card.entries.size == 1, "LPS Send card")
        check(StartQr.card(StartQr.WIFI, listOf("x".repeat(400) to "too long")) == null, "card without codes")
        val e = ArrayList<String>()
        val c = Config.parse("[Hotspot]\nssid = Galaxy A50\npassword = secret123\n", e)
        check(e.isEmpty() && c.hotspotSsid == "Galaxy A50" && c.hotspotPassword == "secret123", "[Hotspot] read: $e")
        check(Config().hotspotSsid.isEmpty() && Regex("(?m)^\\[Hotspot]\nssid =\npassword =").containsMatchIn(DEFAULT_INI.replace(Regex("(?m)^;.*\n"), "")), "[Hotspot] empty by default")
        e.clear(); Config.parse("[Hotspot]\nssid = A\npassword = short\n", e)
        check(e.size == 1 && e[0].contains("[Hotspot] password must be 8 to 63"), "short hotspot password: $e")
        e.clear(); Config.parse("[Hotspot]\npassword = secret123\n", e)
        check(e.size == 1 && e[0].contains("ssid is empty"), "hotspot password without name: $e")
    }

    println()
    println("$checks checks, $failures failed")
    exitProcess(if (failures == 0) 0 else 1)
}
