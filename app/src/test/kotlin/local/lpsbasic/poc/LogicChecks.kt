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

fun main(args: Array<String>) {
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

    section("Delete photos in the folder of another FTP app") {
        // ftp_server = external: Android asks before the photos of the other app are deleted; never in a main folder
        check(PhotoCleaner.mediaRefusal("DCIM/CameraPort/", 30) == "", "DCIM/CameraPort on Android 11")
        check(PhotoCleaner.mediaRefusal("DCIM/CameraPort/", 29).contains("before Android 11"), "not on Android 10")
        check(PhotoCleaner.mediaRefusal("DCIM/CameraPort/", 21).contains("before Android 11"), "not on Android 5")
        check(PhotoCleaner.mediaRefusal("DCIM/", 34).contains("a main folder of the phone"), "never in DCIM itself")
        check(PhotoCleaner.mediaRefusal("Pictures/", 34).contains("a main folder"), "never in Pictures itself")
        check(PhotoCleaner.mediaRefusal("/", 34).contains("a main folder"), "never in the main folder")
        check(PhotoCleaner.mediaRefusal("dcim/camera/", 34).contains("the folder of the phone's camera"), "never in the camera's folder")
        check(PhotoCleaner.mediaRefusal("DCIM/Camera/Port/", 34) == "", "a folder inside it is allowed")
        val base = "DCIM/CameraPort/"
        check(PhotoCleaner.mediaWanted(base, "DCIM/CameraPort/", "a.JPG", listOf("jpg")), "photo in the folder")
        check(PhotoCleaner.mediaWanted(base, "DCIM/CameraPort/2026-12-28/", "b.heic", listOf("jpg")), "photo in a sub-folder, common type")
        check(PhotoCleaner.mediaWanted(base, "dcim/cameraport/", "c.xyz", listOf("jpg", "XYZ")), "an extension of [Source]")
        check(!PhotoCleaner.mediaWanted(base, "DCIM/Camera/", "d.jpg", listOf("jpg")), "not in another folder")
        check(!PhotoCleaner.mediaWanted(base, "DCIM/CameraPortOld/", "d.jpg", listOf("jpg")), "not in a folder with a longer name")
        check(!PhotoCleaner.mediaWanted(base, "DCIM/CameraPort/.thumbs/", "e.jpg", listOf("jpg")), "not in a hidden folder")
        check(!PhotoCleaner.mediaWanted(base, "DCIM/CameraPort/", "notes", listOf("jpg")), "not without an extension")
        // Android 9: the folder from the file path (no RELATIVE_PATH column)
        val root = "/storage/emulated/0"
        check(Subfolders.relativePathOf("$root/DCIM/CameraPort/a.jpg", root) == "DCIM/CameraPort/", "Android 9: folder of a photo")
        check(Subfolders.relativePathOf("$root/DCIM/CameraPort/2026-12-28/b.jpg", "$root/") == "DCIM/CameraPort/2026-12-28/", "Android 9: a sub-folder")
        check(Subfolders.relativePathOf("/storage/1234-ABCD/DCIM/CameraPort/a.jpg", root) == null, "Android 9: not on the shared storage")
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

        // [Web] password: livephotoshow by default (and when empty), then 4 to 64 characters of any kind
        val d = Config.parse(DEFAULT_INI, ArrayList())
        check(d.webPassword == "livephotoshow" && d.webDefaultPassword && d.webOnNetwork, "default page password livephotoshow, page on the network")
        check(Config().webPassword == "livephotoshow", "page password livephotoshow without a [Web] section")
        e.clear(); val empty = Config.parse("[Web]\npassword =\n", e)
        check(e.isEmpty() && empty.webPassword == "livephotoshow" && empty.webOnNetwork, "empty page password = livephotoshow: $e")
        e.clear(); val own = Config.parse("[Web]\npassword = own-pass\n", e)
        check(e.isEmpty() && own.webPassword == "own-pass" && !own.webDefaultPassword, "own page password")
        for ((w, want) in listOf("abcd" to "abcd", "x".repeat(64) to "x".repeat(64), "pàss wörd" to "pàss wörd", "a;b#c=d:e" to "a;b#c=d:e",
                "\" spaced \"" to " spaced ", "日本語\uD83D\uDE00" to "日本語\uD83D\uDE00")) {
            e.clear(); val c2 = Config.parse("[Web]\npassword = $w\n", e)
            check(e.isEmpty() && c2.webPassword == want, "page password of any kind: $want $e")
        }
        check(Config.webPasswordProblem("x".repeat(60) + "\uD83D\uDE00".repeat(4)).isEmpty(), "64 characters with emoji")
        for (w in listOf("abc", "x".repeat(65))) {
            e.clear(); Config.parse("[Web]\npassword = $w\n", e)
            check(e.size == 1 && e[0].contains("[Web] password must be 4 to 64 characters."), "page password length: $e")
        }
        e.clear(); Config.parse("[Web]\npassword = ab\tcd\n", e)
        check(e.size == 1 && e[0].contains("[Web] password must not contain control characters"), "control character in the page password: $e")
        e.clear(); val off = Config.parse("[Web]\neditor = false\n", e)
        check(e.isEmpty() && !off.webOnNetwork, "editor = false: not from the network")
    }

    section("Settings schema, parser and API") { settingsChecks(args.firstOrNull()) }
    section("Devices list (discovery)") { discoveryChecks() }
    section("Battery warnings") { batteryChecks() }
    section("Old Android (5 to 8)") { oldAndroidChecks() }

    println()
    println("$checks checks, $failures failed")
    exitProcess(if (failures == 0) 0 else 1)
}

/** The codes of the problems seen in these checks: each must be a word of one setting or a rule of the schema. */
private val seenCodes = HashSet<String>()

private fun problemsOf(text: String): List<Problem> = Config.check(text).second.also { ps -> ps.forEach { seenCodes.add(it.code) } }

private fun settingsChecks(schemaPath: String?) {
    val schemaFile = File(schemaPath ?: "linux/lpsbasic/settings-schema.json")
    check(schemaFile.isFile, "schema file found: $schemaFile")
    val full = schemaFile.readText()
    val schema = SettingsSchema.forPlatform(full)
    val dump = Json.write(schema)
    check(!dump.contains("\"platforms\"") && !dump.contains("\"overrides\""), "Android schema without platforms and overrides")
    val all = SettingsSchema.settings(schema)
    val ids = all.map { it.id }
    check("Display.screen_orientation" in ids && "Hotspot.ssid" in ids && "Display.fullscreen" !in ids && "Network.server_address" !in ids,
        "Android settings: orientation and hotspot, no window or computer network settings")
    fun withChanges(changes: Map<String, String>): String {
        var t = DEFAULT_INI
        for ((id, v) in changes) { val x = all.first { it.id == id }; t = SettingsSchema.setValue(t, x.section, x.key, v) }
        return t
    }

    // the defaults of the schema are the default file; the parser knows every setting
    val notInForm = setOf("Services.ap_wifi", "Services.dhcp_server")
    for ((sec, key, value) in IniFile.parse(DEFAULT_INI).entries()) {
        val x = SettingsSchema.setting(schema, sec, key)
        if (x == null) { check("$sec.$key" in notInForm, "$sec.$key is in the schema"); continue }
        check(x.default == value, "default of ${x.id}: schema '${x.default}', file '$value'")
    }
    var everything = DEFAULT_INI
    for (x in all) everything = SettingsSchema.setValue(everything, x.section, x.key, x.default)
    check(problemsOf(everything).none { it.code == "unknown" }, "the parser knows every setting of the schema: ${problemsOf(everything).map { it.fullText }}")
    check(problemsOf(DEFAULT_INI).isEmpty(), "default file without problems")

    // wrong values are errors on their setting; good values are not
    fun fmt(v: Double) = if (v == Math.floor(v)) v.toLong().toString() else v.toString()
    val rules = (Json.parse(full) as Map<*, *>)["rules"] as List<*>
    val ruleIds = rules.map { (it as Map<*, *>)["id"].toString() }.toSet()
    for (x in all) {
        val bad = ArrayList<String>()
        val mn = (x["min"] as? Number)?.toDouble(); val mx = (x["max"] as? Number)?.toDouble()
        when (x.type) {
            "int", "number" -> { val step = if (x.type == "int") 1.0 else 0.1; bad += listOf(fmt(mn!! - step), fmt(mx!! + step), "many") }
            "port" -> bad += listOf("0", "65536", "port")
            "bool" -> bad += "maybe"
            "choice", "multichoice" -> { if (x.id != "Source.extensions") bad += "nonsense"; if (x["min_count"] != null) bad += "" }
            "color" -> bad += "red-ish"
            "password" -> (x["min_len"] as? Number)?.let { bad += "x".repeat(it.toInt() - 1); bad += "x".repeat((x["max_len"] as Number).toInt() + 1) }
            "text" -> (x["max_len"] as? Number)?.let { bad += "x".repeat(it.toInt() + 1) }
        }
        for (b in bad) {
            val found = problemsOf(withChanges(mapOf(x.id to b))).filter { it.section == x.section && it.key == x.key }
            check(found.isNotEmpty(), "${x.id} = '$b' gives an error on that setting")
        }
        val good = when (x.type) {
            "choice" -> (x["options"] as List<*>).map { (it as Map<*, *>)["value"].toString() }
            "int", "number" -> listOf(fmt(mn!!), fmt(mx!!))
            "bool" -> listOf("true", "false")
            else -> emptyList()
        }
        for (g in good) {
            val own = problemsOf(withChanges(mapOf(x.id to g))).filter { it.section == x.section && it.key == x.key && it.code !in ruleIds }
            check(own.isEmpty(), "${x.id} = '$g' is good: ${own.map { it.fullText }}")
        }
    }

    // each rule of Android: a case that gives it, on one of its settings
    val cases = mapOf(
        "builtin-location-empty" to mapOf("Services.ftp_server" to "builtin", "Source.location" to "DCIM/Other"),
        "ftp-port-passive" to mapOf("Services.ftp_server" to "builtin", "FTP server.port" to "50010"),
        "web-port-ftp" to mapOf("Services.ftp_server" to "builtin", "Web.port" to "2121"),
        "hotspot-needs-ssid" to mapOf("Hotspot.password" to "secret123"),
    )
    val androidRules = (schema["rules"] as List<*>).map { it as Map<*, *> }
    check(androidRules.map { it["id"] }.toSet() == cases.keys, "every Android rule has a case: ${androidRules.map { it["id"] }}")
    for (r in androidRules) {
        val id = r["id"].toString()
        val got = problemsOf(withChanges(cases[id] ?: continue)).filter { it.code == id }
        check(got.isNotEmpty() && got.all { "${it.section}.${it.key}" in (r["fields"] as List<*>) }, "rule $id given on its settings: ${got.map { it.fullText }}")
    }
    val words = setOf("bool", "number", "range", "choice", "ipv4", "invalid", "empty", "spaces", "length", "long", "pi-only", "not-found", "syntax", "duplicate", "unknown")
    problemsOf("[Services]\nap_wifi = builtin\n[Bad\nx\n[Source]\nlocation = sftp://x\nlocation = y\n[Nope]\n[FTP server]\nuser = a b\npassive_ports = 9-1\n")

    // structured problems: setting, code, message, line
    val ps = problemsOf(DEFAULT_INI.replace("port = 2121", "port = 80").replace("type = FADE", "tipe = FADE"))
    val port = ps.firstOrNull { it.section == "FTP server" && it.key == "port" }
    check(port != null && port.code == "range" && port.message == "= 80 must be between 1024 and 65535." && port.fullText.startsWith("Line ${port.line}: [FTP server] port = 80"),
        "problem of a setting: ${port?.fullText}")
    val unknown = ps.firstOrNull { it.code == "unknown" }
    check(unknown != null && unknown.section == "Transition" && unknown.key == "tipe" && unknown.fullText.contains("did you mean type?"), "unknown setting: ${unknown?.fullText}")
    val syntax = problemsOf(DEFAULT_INI + "\nthis is not a setting\n").first { it.code == "syntax" }
    check(syntax.key == null && SettingsSchema.report(listOf(syntax), schema)["errors"].let { (it as List<*>)[0] as Map<*, *> }["field"] == null, "a syntax problem has no field")
    val rep = SettingsSchema.report(listOfNotNull(port), schema)["errors"].let { (it as List<*>)[0] as Map<*, *> }
    check(rep["field"] == "FTP server.port" && rep["hint"] == "Write a whole number from 1024 to 65535.", "report: field and hint: $rep")
    check(seenCodes.all { it in words || it in ruleIds }, "every code is a word or a rule: ${seenCodes - words - ruleIds}")

    // hints: the same sentences as on the Pi and Windows
    fun hint(id: String) = SettingsSchema.hint(all.first { it.id == id })
    check(hint("Source.poll_interval_seconds") == "Write a number from 0.5 to 60 seconds.", "hint of a number: ${hint("Source.poll_interval_seconds")}")
    check(hint("Display.match_screen_orientation") == "Write true or false.", "hint of a switch")
    check(hint("Web.password") == "Write a password of 4 to 64 characters. Empty = livephotoshow.", "hint of the page password: ${hint("Web.password")}")
    check(hint("Display.device_name").contains("Empty = the name of the phone"), "hint of the device name: ${hint("Display.device_name")}")
    check(SettingsSchema.revision("abc") == "ba7816bf8f01cfea414140de", "revision as on the Pi and Windows")

    // setValue: comments kept, a value with outer spaces quoted, the old name of a setting replaced
    val t1 = SettingsSchema.setValue("; c\n[Source]\nfolder = DCIM/Old\n", "Source", "location", "DCIM/New")
    check(t1 == "; c\n[Source]\nlocation = DCIM/New\n", "old name 'folder' replaced: $t1")
    check(SettingsSchema.setValue("[Display]\n", "Display", "device_name", " A ") == "[Display]\ndevice_name = \" A \"\n", "outer spaces quoted")
    check(SettingsSchema.setValue("[A]\nx = 1\n", "Web", "password", "secret123").endsWith("[Web]\npassword = secret123\n"), "a missing section added")
    check(try { SettingsSchema.apply(DEFAULT_INI, mapOf("Display.fullscreen" to "true"), schema); false } catch (e: SettingsSchema.ChangeError) { true },
        "a setting of other devices is refused")

    apiChecks(full)
    copyChecks(full)
}

private fun apiChecks(full: String) {
    val dir = File(System.getProperty("java.io.tmpdir"), "lps-api-" + System.nanoTime()).apply { mkdirs() }
    try {
        var file = DEFAULT_INI
        var saves = 0
        var restarts = 0
        var batteryNow: BatteryReading? = BatteryReading(25, false, false, false, false)
        val host = object : SettingsApi.Host {
            override fun read() = file
            override fun write(text: String) { file = text; saves++ }
            override fun info(cfg: Config) = mapOf<String, Any?>("name" to "Live Photo Show Basic", "version" to "test", "here" to "on this phone")
            override fun photos(kind: String) = mapOf<String, Any?>("note" to "not here")
            override fun space(cfg: Config) = mapOf<String, Any?>("free" to 5L * 1073741824, "total" to 64L * 1073741824, "folder" to "/x")
            override fun restart(): Boolean { restarts++; return true }
            override fun exportFolder() = File(dir, "exports")
            override fun deviceName(cfg: Config) = cfg.deviceName.ifEmpty { "Galaxy A12" }
            override fun devices() = listOf(mapOf<String, Any?>("device_name" to "Stage left", "self" to false))
            override fun battery() = batteryNow to 40
            override fun onSaved(before: Config, after: Config) {}
            override fun log(msg: String) {}
        }
        val api = SettingsApi(full, host)
        fun call(m: String, path: String, body: Any? = null): Pair<Int, Map<*, *>> {
            val r = api.handle(m, path, if (body == null) "" else if (body is String) body else Json.write(body))
            val text = String(r.body, Charsets.UTF_8)
            return r.code to ((try { Json.parse(text) } catch (e: Exception) { null }) as? Map<*, *> ?: mapOf("raw" to text))
        }
        val (ci, info) = call("GET", "/api/info")
        check(ci == 200 && info["platform"] == "android" && info["device_name"] == "Galaxy A12" && (info["features"] as List<*>).containsAll(listOf("export", "restart")),
            "info: $info")
        val (cs, sch) = call("GET", "/api/schema")
        check(cs == 200 && (sch["sections"] as List<*>).isNotEmpty() && sch["platform"] == "android", "schema")
        check((info["features"] as List<*>).contains("devices") &&
            ((call("GET", "/api/devices").second["devices"] as List<*>)[0] as Map<*, *>)["device_name"] == "Stage left", "devices")
        val (cv, v) = call("GET", "/api/values")
        val rev = v["revision"] as String
        check(cv == 200 && (v["values"] as Map<*, *>)["FTP server.port"] == "2121" && (v["errors"] as List<*>).isEmpty() && rev == SettingsSchema.revision(file), "values")

        val (cval, val1) = call("POST", "/api/validate", mapOf("changes" to mapOf("FTP server.port" to "80")))
        val e1 = (val1["errors"] as List<*>).map { it as Map<*, *> }
        check(cval == 200 && e1.size == 1 && e1[0]["field"] == "FTP server.port" && (e1[0]["hint"] as String).contains("1024"), "validate: $val1")
        check(call("POST", "/api/validate", mapOf("changes" to mapOf("Nope.x" to "1"))).first == 400, "unknown setting: 400")
        check(call("POST", "/api/validate", mapOf("changes" to mapOf("Display.device_name" to "a\nb"))).first == 400, "two lines: 400")
        check(call("POST", "/api/validate", "not json").first == 400, "bad JSON: 400")

        check(call("POST", "/api/save", mapOf("revision" to rev, "changes" to mapOf("FTP server.port" to "80"))).first == 422 && saves == 0, "save with an error: 422")
        check(call("POST", "/api/save", mapOf("revision" to "old", "changes" to mapOf("FTP server.port" to "2122"))).first == 409 && saves == 0, "save of an old revision: 409")
        val (cu, un) = call("POST", "/api/save", mapOf("revision" to rev, "changes" to mapOf("FTP server.port" to "2121")))
        check(cu == 200 && un["unchanged"] == true && saves == 0, "save without changes: not written")
        val (cok, saved) = call("POST", "/api/save", mapOf("revision" to rev, "changes" to mapOf("FTP server.port" to "2122", "Display.device_name" to "Hall")))
        check(cok == 200 && saves == 1 && file.contains("\nport = 2122\n") && file.contains("device_name = Hall") && file.contains("; Live Photo Show Basic for Android"),
            "save: written with comments kept")
        check(saved["revision"] == SettingsSchema.revision(file), "save answers the new revision")

        val (cc, chk) = call("POST", "/api/check", mapOf("text" to "[FTP server]\nport = 1\n"))
        check(cc == 200 && (chk["errors"] as List<*>).size == 1 && (chk["values"] as Map<*, *>)["FTP server.port"] == "1", "check: problems and values")
        val r2 = SettingsSchema.revision(file)
        check(call("POST", "/api/save-text", mapOf("revision" to r2, "text" to "[FTP server]\nport = 1\n")).first == 422, "save-text with an error: 422")
        check(call("POST", "/api/save-text", mapOf("revision" to "old", "text" to DEFAULT_INI)).first == 409, "save-text of an old revision: 409")
        check(call("POST", "/api/save-text", mapOf("revision" to r2, "text" to file.replace("\n", "\r\n"))).second["unchanged"] == true && saves == 1, "save-text without changes")
        val (ct, _) = call("POST", "/api/save-text", mapOf("revision" to r2, "text" to file.replace("port = 2122", "port = 2123")))
        check(ct == 200 && saves == 2 && file.contains("port = 2123"), "save-text written")

        file = SettingsSchema.setValue(file, "Web", "password", "page-pass-1")
        val (cd, d) = call("GET", "/api/defaults")
        check(cd == 200 && (d["text"] as String).contains("password = page-pass-1") && (d["values"] as Map<*, *>)["FTP server.port"] == "2121" &&
            (d["values"] as Map<*, *>)["Display.device_name"] == "Hall", "defaults keep the page password and the phone name")

        val (ce, ex) = call("POST", "/api/export")
        val name = ex["name"] as? String ?: ""
        check(ce == 200 && name.matches(Regex("lps-basic-Hall-\\d{8}-\\d{6}\\.ini")), "export copy: $ex")
        val (cl, list) = call("GET", "/api/exports")
        check(cl == 200 && (list["files"] as List<*>).map { (it as Map<*, *>)["name"] } == listOf(name), "copies listed")
        check(call("GET", "/api/exports/$name").second["text"] == file && call("GET", "/api/exports/..%2Fx.ini").first == 404, "copy read, unsafe name refused")
        check(listOf("lps-basic.ini", "lps-basic-x/../../y.ini", "../lps-basic-a.ini").all { call("POST", "/api/delete-export", mapOf("name" to it)).first == 404 } &&
            call("POST", "/api/delete-export", mapOf("name" to 5)).first == 400, "delete: only copies of the folder")
        check(call("POST", "/api/delete-export", mapOf("name" to name)).first == 200 && (call("GET", "/api/exports").second["files"] as List<*>).isEmpty() &&
            call("POST", "/api/delete-export", mapOf("name" to name)).first == 404, "copy deleted")
        val dl = api.handle("GET", "/api/download", "")
        check(dl.code == 200 && dl.headers["Content-Disposition"]?.contains("lps-basic-Hall-") == true && String(dl.body, Charsets.UTF_8) == file, "download")
        check(call("POST", "/api/restart").first == 200 && restarts == 1, "restart")
        val (cb, bat) = call("GET", "/api/battery")
        check(cb == 200 && bat["level"] == 25L && bat["low"] == true && bat["screen_low"] == false && bat["page_warning"] == 30L &&
            bat["screen_warning"] == 15L && bat["state"] == "Battery 25%, running down: about 40 minutes left." &&
            (bat["advice"] as List<*>).first().toString().startsWith("Connect the charger"), "battery: low on the page, not yet on the screen: $bat")
        check((call("GET", "/api/info").second["features"] as List<*>).contains("battery"), "battery listed in the features")
        batteryNow = BatteryReading(25, true, true, false, false)
        check(call("GET", "/api/battery").second.let { it["low"] == false && it["state"] == "Battery 25%, charging." && (it["advice"] as List<*>).isEmpty() }, "battery charging: no warning")
        batteryNow = null
        check(call("GET", "/api/battery").second.let { it["error"] != null && it["page_warning"] == 30L }, "battery unknown")
        val (csp, sp) = call("GET", "/api/space")
        check(csp == 200 && (sp["warn"] as Number).toLong() == 2048L * 1048576 && (sp["free"] as Number).toLong() > 0, "space with the warning: $sp")

        // the server: who may ask
        val http = SettingsHttp({ m, pth, b -> api.handle(m, pth, b) }, "<html>".toByteArray(), mapOf("/logo.png" to ("image/png" to byteArrayOf(1))), "tok") {
            SettingsHttp.Access(file.contains("password = page-pass-1"), "page-pass-1")
        }
        val lo = java.net.InetAddress.getByName("127.0.0.1")
        val lan = java.net.InetAddress.getByName("192.168.43.20")
        val wan = java.net.InetAddress.getByName("8.8.8.8")
        fun req(m: String, pth: String, from: java.net.InetAddress, h: Map<String, String> = emptyMap(), body: String = "") =
            http.respond(SettingsHttp.Request(m, pth, h, body, from)).code
        val auth = "Basic " + java.util.Base64.getEncoder().encodeToString("x:page-pass-1".toByteArray())
        check(req("GET", "/api/info", lo) == 401 && req("GET", "/api/info", lo, mapOf("x-lps-token" to "tok")) == 200, "in the app: the token (else the page password)")
        check(req("GET", "/", lo) == 200, "the page itself opens in the app")
        check(req("GET", "/api/info", lan) == 401 && req("GET", "/api/info", lan, mapOf("authorization" to auth)) == 200, "from the network: the password")
        check(req("GET", "/api/info", wan, mapOf("authorization" to auth)) == 403, "never from the Internet")
        check(req("POST", "/api/restart", lan, mapOf("authorization" to auth)) == 403 && req("POST", "/api/restart", lan, mapOf("authorization" to auth, "x-lps" to "1")) == 200,
            "POST needs X-LPS: 1")
        check(req("POST", "/api/check", lan, mapOf("authorization" to auth, "x-lps" to "1", "content-type" to "text/plain"), "{\"text\":\"\"}") == 403, "POST with a body needs JSON")
        check(req("GET", "/logo.png", lan) == 200 && req("GET", "/other", lan) == 404, "the logo without password; other paths not found")
        file = SettingsSchema.setValue(file, "Web", "password", "")
        check(req("GET", "/api/info", lan, mapOf("authorization" to auth)) == 403 && req("GET", "/api/info", lo) == 403, "page off from the network: not from the network, nor without the token")
    } finally {
        dir.deleteRecursively()
    }
}

/** Copy the settings to other devices: two settings APIs of two phones, then over real HTTP on this computer. */
private fun copyChecks(full: String) {
    check(SettingsCopy.targetBase("http://192.168.1.206/") == "http://192.168.1.206:80" && SettingsCopy.targetBase(" http://10.0.0.5:8080 ") == "http://10.0.0.5:8080",
        "targets on the local network")
    for (bad in listOf("http://8.8.8.8/", "https://192.168.1.2/", "http://192.168.1.2:0/", "http://192.168.1.2:70000/", "http://192.168.1.300/",
            "http://192.168.1.2/api/save", "http://host.local/", "", null, "http://192.168.1.2@8.8.8.8/"))
        check(SettingsCopy.targetBase(bad) == null, "not a target: $bad")

    class Phone(name: String, val password: String) {
        var file = SettingsSchema.setValue(SettingsSchema.setValue(DEFAULT_INI, "Display", "device_name", name), "Web", "password", password)
        val api = SettingsApi(full, object : SettingsApi.Host {
            override fun read() = file
            override fun write(text: String) { file = text }
            override fun info(cfg: Config) = mapOf<String, Any?>("name" to "Live Photo Show Basic", "version" to "test")
            override fun photos(kind: String) = mapOf<String, Any?>("note" to "not here")
            override fun space(cfg: Config) = mapOf<String, Any?>("free" to -1L)
            override fun restart() = true
            override fun exportFolder() = File(System.getProperty("java.io.tmpdir"), "lps-copy-none")
            override fun deviceName(cfg: Config) = cfg.deviceName
            override fun devices() = emptyList<Map<String, Any?>>()
            override fun battery() = null to null
            override fun onSaved(before: Config, after: Config) {}
            override fun log(msg: String) {}
        })
    }
    val a = Phone("Hall A", "pass-a")
    val b = Phone("Hall B", "pass-b")
    val pi = Phone("Pi", "pass-pi")
    // a fake network: 192.168.1.2 = b, 192.168.1.3 = a page of another kind, else nobody
    val net = SettingsCopy.Call { base, method, path, password, body ->
        val p = when (base) { "http://192.168.1.2:80" -> b; "http://192.168.1.3:80" -> pi; else -> null }
        if (p == null) 0 to emptyMap<String, Any?>()
        else if (password != p.password) 401 to emptyMap<String, Any?>()
        else p.api.handle(method, path, if (body == null) "" else Json.write(body)).let { r ->
            val m = Json.parse(String(r.body, Charsets.UTF_8)) as Map<*, *>
            r.code to (if (p === pi && path == "/api/info") m + mapOf("platform" to "pi") else m)
        }
    }
    a.api.copyCall = net
    fun copy(body: Any?): Pair<Int, Map<*, *>> {
        val r = a.api.handle("POST", "/api/copy", if (body is String) body else Json.write(body))
        return r.code to (Json.parse(String(r.body, Charsets.UTF_8)) as Map<*, *>)
    }
    fun first(r: Pair<Int, Map<*, *>>) = ((r.second["results"] as List<*>)[0] as Map<*, *>)
    check((a.api.handle("GET", "/api/info", "").let { Json.parse(String(it.body, Charsets.UTF_8)) as Map<*, *> }["features"] as List<*>).contains("copy"), "info lists copy")
    val values = mapOf("FTP server.port" to "2125", "Transition.duration_ms" to "1500", "Nope.x" to "1")
    val r1 = copy(mapOf("targets" to listOf("http://192.168.1.2/"), "password" to "pass-b", "values" to values))
    check(r1.first == 200 && first(r1)["status"] == "copied" && first(r1)["count"] == 2L && first(r1)["device_name"] == "Hall B" &&
        b.file.contains("\nport = 2125\n") && b.file.contains("duration_ms = 1500") && b.file.contains("password = pass-b") && b.file.contains("device_name = Hall B"),
        "copied: only the known settings, its name and password kept: ${r1.second}")
    check(first(copy(mapOf("targets" to listOf("http://192.168.1.2/"), "password" to "pass-b", "values" to values)))["status"] == "same", "a second time: the same")
    check(first(copy(mapOf("targets" to listOf("http://192.168.1.2/"), "password" to "", "values" to values)))["status"] == "password", "wrong password")
    val before = b.file
    val re = copy(mapOf("targets" to listOf("http://192.168.1.2/"), "password" to "pass-b", "values" to mapOf("FTP server.port" to "80")))
    check(first(re)["status"] == "errors" && (first(re)["message"] as String).startsWith("not saved: ") && b.file == before, "the other phone checks the settings: ${re.second}")
    val ro = copy(mapOf("targets" to listOf("http://192.168.1.3/", "http://192.168.1.4:8080/", "http://8.8.8.8/"), "password" to "pass-pi", "values" to values))
    check((ro.second["results"] as List<*>).map { (it as Map<*, *>)["status"] } == listOf("other", "unreachable", "invalid") && !pi.file.contains("2125"),
        "another kind of device, nobody there, not local: ${ro.second}")
    check(copy(mapOf("targets" to "x", "values" to values)).first == 400 && copy(mapOf("targets" to emptyList<String>(), "values" to values)).first == 400 &&
        copy(mapOf("targets" to listOf(1), "values" to values)).first == 400 && copy(mapOf("targets" to listOf("http://192.168.1.2/"), "password" to 5, "values" to values)).first == 400 &&
        copy(mapOf("targets" to List(SettingsCopy.MAX_TARGETS + 1) { "http://192.168.1.2/" }, "values" to values)).first == 400 && copy("nope").first == 400, "bad copy requests: 400")
    // saved there meanwhile: once more, then gives up
    var conflicts = 1
    var saves = 0
    val busy = SettingsCopy.Call { base, method, path, password, body ->
        if (path == "/api/save") { saves++; if (conflicts-- > 0) 409 to emptyMap<String, Any?>() else net.call(base, method, path, password, body) }
        else net.call(base, method, path, password, body)
    }
    check(SettingsCopy.copyTo("http://192.168.1.2/", mapOf("FTP server.port" to "2126"), "pass-b", "lps-basic", "android", busy)["status"] == "copied" && saves == 2, "409: once more")
    conflicts = 5; saves = 0
    check(SettingsCopy.copyTo("http://192.168.1.2/", mapOf("FTP server.port" to "2127"), "pass-b", "lps-basic", "android", busy)["status"] == "unreachable" && saves == 2, "409 twice: gives up")
    val pwSeen = SettingsCopy.Call { _, _, _, password, _ -> (if (password == "livephotoshow") 200 else 401) to mapOf("product" to "lps-basic", "platform" to "ios") }
    check(SettingsCopy.copyTo("http://192.168.1.2/", values, "", "lps-basic", "android", pwSeen)["status"] == "other", "empty password = livephotoshow")

    // over real HTTP on this computer (127.0.0.1)
    val server = SettingsHttp({ m, pth, body -> b.api.handle(m, pth, body) }, "<html>".toByteArray(), emptyMap(), "tok") { SettingsHttp.Access(true, b.password) }
    try {
        val port = server.startLocal()
        val rh = SettingsCopy.copyTo("http://127.0.0.1:$port/", mapOf("Transition.duration_ms" to "1700"), "pass-b", "lps-basic", "android")
        check(rh["status"] == "copied" && b.file.contains("duration_ms = 1700"), "over HTTP: copied: $rh")
        check(SettingsCopy.copyTo("http://127.0.0.1:$port/", mapOf("Transition.duration_ms" to "1800"), "wrong-pass", "lps-basic", "android")["status"] == "password",
            "over HTTP: wrong password")
        val closed = java.net.ServerSocket(0, 1, java.net.InetAddress.getByName("127.0.0.1")).let { s -> s.localPort.also { s.close() } }
        check(SettingsCopy.copyTo("http://127.0.0.1:$closed/", values, "pass-b", "lps-basic", "android")["status"] == "unreachable", "over HTTP: nobody there")
        // answers in pieces (chunked) and without a length (until the end)
        for (answer in listOf("HTTP/1.1 401 Unauthorized\r\nTransfer-Encoding: chunked\r\n\r\n4\r\n{\"a\"\r\n3\r\n:1}\r\n0\r\n\r\n",
                              "HTTP/1.0 401 Unauthorized\r\nContent-Type: application/json\r\n\r\n{\"a\":1}")) {
            val raw = java.net.ServerSocket(0, 1, java.net.InetAddress.getByName("127.0.0.1"))
            val seen = StringBuilder()
            val t = Thread {
                raw.accept().use { s ->
                    val inp = s.getInputStream().bufferedReader(Charsets.ISO_8859_1)
                    while (true) { val l = inp.readLine() ?: break; if (l.isEmpty()) break; seen.append(l).append('\n') }
                    s.getOutputStream().write(answer.toByteArray(Charsets.ISO_8859_1))
                }
            }.apply { start() }
            val (code, m) = SettingsCopy.http.call("http://127.0.0.1:${raw.localPort}", "GET", "/api/info", "p\u00e4ss", null)
            t.join(5000); raw.close()
            check(code == 401 && m["a"] == 1L && seen.startsWith("GET /api/info HTTP/1.1\n") &&
                seen.contains("Authorization: Basic " + java.util.Base64.getEncoder().encodeToString("lps:p\u00e4ss".toByteArray(Charsets.UTF_8))),
                "over HTTP: the answer read ($code $m), the request sent: $seen")
        }
    } finally {
        server.stop()
    }
}


private fun batteryChecks() {
    val cfg = Config()
    check(cfg.batteryPageWarning == 30 && cfg.batteryScreenWarning == 15, "[Battery] defaults 30% and 15%")
    val d = Config.parse(DEFAULT_INI, ArrayList())
    check(d.batteryPageWarning == 30 && d.batteryScreenWarning == 15, "[Battery] in the default file")
    val e = ArrayList<String>()
    val c2 = Config.parse("[Battery]\npage_warning = 40\nscreen_warning = 0\n", e)
    check(e.isEmpty() && c2.batteryPageWarning == 40 && c2.batteryScreenWarning == 0, "[Battery] read: $e")
    e.clear(); Config.parse("[Battery]\npage_warning = 101\n", e)
    check(e.size == 1 && e[0].contains("[Battery] page_warning = 101 must be between 0 and 100"), "[Battery] range: $e")

    fun r(level: Int, plugged: Boolean = false, charging: Boolean = false, full: Boolean = false, hot: Boolean = false) =
        BatteryReading(level, plugged, charging, full, hot)
    check(!BatteryAdvice.pageLow(r(31), cfg) && BatteryAdvice.pageLow(r(30), cfg) && !BatteryAdvice.screenLow(r(16), cfg) && BatteryAdvice.screenLow(r(15), cfg),
        "levels: at the warning level or below")
    check(!BatteryAdvice.pageLow(r(10, plugged = true, charging = true), cfg) && !BatteryAdvice.screenLow(r(10, plugged = true, full = true), cfg),
        "charging or full: no warning")
    check(BatteryAdvice.screenLow(r(10, plugged = true), cfg), "a charger connected but the battery running down: a warning")
    check(!BatteryAdvice.pageLow(r(1), c2.also { it.batteryPageWarning = 0 }) && !BatteryAdvice.screenLow(r(1), c2), "0 = never")
    check(BatteryAdvice.state(r(14), null) == "Battery 14%, running down.", "state without an estimate")
    check(BatteryAdvice.state(r(14), 0) == "Battery 14%, running down: about 1 minute left.", "at least a minute")
    check(BatteryAdvice.state(r(60), 150) == "Battery 60%, running down: about 3 hours left.", "hours: ${BatteryAdvice.state(r(60), 150)}")
    check(BatteryAdvice.state(r(14, plugged = true), 30).startsWith("Battery 14%, running down although a charger is connected") &&
        BatteryAdvice.state(r(14, plugged = true), 30).endsWith("At this pace: about 30 minutes left."), "weak charger")
    val unplugged = BatteryAdvice.advice(r(14))
    check(unplugged.first().startsWith("Connect the charger") && unplugged.any { it.contains("brightness") } && unplugged.none { it.contains("is hot") }, "advice: connect")
    val weak = BatteryAdvice.advice(r(14, plugged = true, hot = true))
    check(weak.first().startsWith("Use a stronger charger") && weak.any { it.contains("cable") } && weak.any { it.contains("is hot") }, "advice: stronger charger, heat")
    check(BatteryAdvice.advice(r(14, plugged = true, charging = true)).isEmpty(), "no advice while charging")

    // the time left: at least 2% down over at least 5 minutes, again from the start after charging
    val est = BatteryEstimate()
    val min = 60_000L
    est.add(r(50), 0); est.add(r(50), 2 * min)
    check(est.minutesLeft(3 * min) == null, "no estimate yet")
    est.add(r(49), 5 * min); est.add(r(48), 10 * min)
    check(est.minutesLeft(10 * min) == 240, "2% in 10 minutes, 48% left: 240 minutes, got ${est.minutesLeft(10 * min)}")
    est.add(r(48, plugged = true, charging = true), 11 * min)
    check(est.minutesLeft(11 * min) == null, "charging: starts again")
    est.add(r(60), 12 * min); est.add(r(58), 14 * min)
    check(est.minutesLeft(14 * min) == null, "2% in 2 minutes: too short to tell")

    // the box on the screen: a minute, then two minutes off; again at once 5% lower; always at 5% or below
    val s = BatteryAlertSchedule()
    check(!s.visible(false, 50, 0), "not low: hidden")
    check(s.visible(true, 15, 1000) && s.visible(true, 15, 1000 + 59_000) && !s.visible(true, 15, 1000 + 61_000) &&
        !s.visible(true, 15, 1000 + 179_000) && s.visible(true, 15, 1000 + 181_000), "a minute shown, two minutes hidden, again")
    check(s.visible(true, 10, 1000 + 100_000), "5% lower: shown again at once")
    check(s.visible(true, 9, 101_000 + 59_000) && !s.visible(true, 9, 101_000 + 61_000), "the new minute counts from there")
    check(s.visible(true, 5, 10_000_000) && s.visible(true, 4, 10_100_000), "at 5% or below: always shown")
    check(!s.visible(false, 4, 10_200_000) && s.visible(true, 14, 10_300_000), "charging hides it; low again: shown at once")
    check(BatteryAlertSchedule.blinkOn(0) && !BatteryAlertSchedule.blinkOn(700) && BatteryAlertSchedule.blinkOn(1400), "blinks every 0.7 s")
}

private fun discoveryChecks() {
    // this device answers once on each of its networks: one line only
    fun dev(a: String, me: Boolean) = mapOf<String, Any?>("address" to a, "self" to me)
    val many = listOf(dev("127.0.0.1", true), dev("192.168.56.1", true), dev("192.168.43.1", true), dev("192.168.43.20", false))
    check(Discovery.oneSelf(many, "192.168.43.1").map { it["address"] } == listOf("192.168.43.1", "192.168.43.20"), "this device once: its main network")
    check(Discovery.oneSelf(many, null).map { it["address"] } == listOf("192.168.56.1", "192.168.43.20"), "this device once: not 127.x without a main network")
    check(Discovery.oneSelf(listOf(dev("127.0.0.1", true), dev("169.254.3.4", true)), null).map { it["address"] } == listOf("127.0.0.1"), "this device once: else the first")
    check(Discovery.oneSelf(listOf(dev("192.168.1.5", false), dev("192.168.50.9", false)), null).size == 2, "other devices all stay")
    Discovery.primaryAddress().let { check(it == null || it.count { c -> c == '.' } == 3, "main network address: $it") }
    val ip = { a: String -> java.net.InetAddress.getByName(a) }
    for (a in listOf("10.1.2.3", "172.16.0.1", "172.31.255.255", "192.168.50.23", "169.254.1.1", "127.0.0.1")) check(Discovery.isPrivate(ip(a)), "private: $a")
    for (a in listOf("8.8.8.8", "172.32.0.1", "172.15.0.1", "100.64.0.1", "192.169.0.1", "::1", "fd00::1")) check(!Discovery.isPrivate(ip(a)), "not private: $a")

    fun fields(name: String, port: Int, product: String = "lps-basic") = mapOf<String, Any?>("product" to product, "name" to "Live Photo Show Basic",
        "version" to "0.3.4", "platform" to "pi", "device_name" to name, "port" to port)
    // the same bytes as linux/lpsbasic/discovery.py (tests/test_discovery.py) and windows/src/Discovery.cs
    val reply = Discovery.replyBytes(fields("Stage left", 8080))
    check(String(reply, Charsets.UTF_8) == "{\"lps_discovery\":1,\"product\":\"lps-basic\",\"name\":\"Live Photo Show Basic\",\"version\":\"0.3.4\"," +
        "\"platform\":\"pi\",\"device_name\":\"Stage left\",\"port\":8080}", "reply bytes: ${String(reply, Charsets.UTF_8)}")
    val d = Discovery.parseReply(reply, reply.size, ip("192.168.50.1"))
    check(d != null && d["url"] == "http://192.168.50.1:8080/" && d["device_name"] == "Stage left" && d["port"] == 8080, "reply read back: $d")
    val r80 = Discovery.replyBytes(fields("Pi", 80))
    check(Discovery.parseReply(r80, r80.size, ip("192.168.1.206"))?.get("url") == "http://192.168.1.206/", "port 80: no port in the link")
    val odd = Discovery.replyBytes(fields("B\u00fchne \"1\"\n" + "x".repeat(200), 8081))
    val od = Discovery.parseReply(odd, odd.size, ip("10.0.0.1"))
    check(od != null && (od["device_name"] as String).startsWith("B\u00fchne \"1\"\n") && (od["device_name"] as String).length == Discovery.MAX_TEXT, "quotes, accents, long names")
    for (bad in listOf("", "LPS-DISCOVER 1", "[1]", "{\"lps_discovery\":2,\"port\":8080}", "{\"lps_discovery\":1}", "{\"lps_discovery\":1,\"port\":0}",
            "{\"lps_discovery\":1,\"port\":70000}", "{\"lps_discovery\":1,\"port\":\"8080\"}", "{\"lps_discovery\":1,\"port\":true}", "{\"lps_discovery\":1,\"port\":80.5}")) {
        val b = bad.toByteArray()
        check(Discovery.parseReply(b, b.size, ip("127.0.0.1")) == null, "not a reply: $bad")
    }
    check(Discovery.parseReply(byteArrayOf(-1, -2), 2, ip("127.0.0.1")) == null, "not UTF-8")

    val r = Discovery { fields("Stage left", 8080) }
    val req = Discovery.REQUEST.toByteArray()
    val lan = ip("192.168.1.10")
    check(r.answer("HELLO".toByteArray(), 5, lan, 0.0) == null, "other datagrams: no answer")
    check(r.answer(req, req.size, ip("8.8.8.8"), 0.0) == null, "public address: no answer")
    check(r.answer((Discovery.REQUEST + "\n").toByteArray(), req.size + 1, lan, 0.0) != null, "request: answered")
    repeat(Discovery.MAX_REPLIES_PER_S - 1) { r.answer(req, req.size, lan, 0.1) }
    check(r.answer(req, req.size, lan, 0.2) == null && r.answer(req, req.size, lan, 1.5) != null, "at most 10 answers a second")
    check(Discovery { null }.answer(req, req.size, lan, 0.0) == null, "no fields: no answer")
    check(Discovery.broadcastAddresses().any { it.hostAddress == "255.255.255.255" }, "broadcast addresses include 255.255.255.255")

    // real sockets on this computer
    val a = Discovery { fields("Stage left", 8080) }
    val b = Discovery { fields("Another", 8081, "lps-send") }
    val pa = a.start(0)
    val pb = b.start(0)
    val found = try {
        Discovery.find(listOf(java.net.InetSocketAddress("127.0.0.1", pa), java.net.InetSocketAddress("127.0.0.1", pb)), 600, 8080)
    } finally { a.stop(); b.stop() }
    check(found.map { it["device_name"] } == listOf("Stage left", "Another") && found.map { it["self"] } == listOf(true, false) &&
        found[1]["url"] == "http://127.0.0.1:8081/" && found[1]["product"] == "lps-send", "two programs found, this device first: $found")
    java.net.DatagramSocket(0, ip("127.0.0.1")).use { quiet ->
        check(Discovery.find(listOf(java.net.InetSocketAddress("127.0.0.1", quiet.localPort)), 300, 0).isEmpty(), "nobody answers: empty list")
    }
    check(Discovery.find(listOf(java.net.InetSocketAddress("127.0.0.1", pa)), 300, 0).isEmpty(), "stopped: no more answers")
}

/** A JPEG whose APP1 Exif segment has the [orientation] tag (0: no tag), in Intel or Motorola byte order. */
private fun exifJpeg(orientation: Int, little: Boolean, xmpFirst: Boolean = false): ByteArray {
    val o = java.io.ByteArrayOutputStream()
    fun u16(v: Int) { if (little) { o.write(v and 0xFF); o.write(v shr 8) } else { o.write(v shr 8); o.write(v and 0xFF) } }
    fun u32(v: Int) { if (little) { u16(v and 0xFFFF); u16(v ushr 16) } else { u16(v ushr 16); u16(v and 0xFFFF) } }
    o.write(if (little) 'I'.code else 'M'.code); o.write(if (little) 'I'.code else 'M'.code); u16(42); u32(8)
    if (orientation == 0) { u16(1); u16(0x010F); u16(2); u32(4); o.write("LPS\u0000".toByteArray()) }   // Make only
    else { u16(2); u16(0x010F); u16(2); u32(4); o.write("LPS\u0000".toByteArray()); u16(0x0112); u16(3); u32(1); u16(orientation); u16(0) }
    u32(0)
    val tiff = o.toByteArray()
    val jpeg = java.io.ByteArrayOutputStream()
    fun segment(marker: Int, payload: ByteArray) {
        jpeg.write(0xFF); jpeg.write(marker); jpeg.write((payload.size + 2) shr 8); jpeg.write((payload.size + 2) and 0xFF); jpeg.write(payload)
    }
    jpeg.write(0xFF); jpeg.write(0xD8)
    segment(0xE0, "JFIF\u0000\u0001\u0001\u0000\u0000\u0001\u0000\u0001\u0000\u0000".toByteArray(Charsets.ISO_8859_1))
    if (xmpFirst) segment(0xE1, "http://ns.adobe.com/xap/1.0/\u0000<x/>".toByteArray(Charsets.ISO_8859_1))
    segment(0xE1, "Exif\u0000\u0000".toByteArray(Charsets.ISO_8859_1) + tiff)
    segment(0xC0, byteArrayOf(8, 0, 1, 0, 1, 1, 1, 0x11, 0))
    segment(0xDA, byteArrayOf(1, 1, 0, 0, 63, 0))
    jpeg.write(0x12); jpeg.write(0xFF); jpeg.write(0xD9)
    return jpeg.toByteArray()
}

private fun oldAndroidChecks() {
    // java.util.Base64 is missing before Android 8: Base64Text, the same results
    val rnd = java.util.Random(7)
    var same = true
    for (n in 0..40) {
        val bytes = ByteArray(n).also { rnd.nextBytes(it) }
        val std = java.util.Base64.getEncoder().encodeToString(bytes)
        if (Base64Text.encode(bytes) != std || !Base64Text.decode(std).contentEquals(bytes)) same = false
        if (!Base64Text.decode(std.trimEnd('=')).contentEquals(bytes)) same = false
    }
    check(same, "Base64Text = java.util.Base64, 0 to 40 bytes, with and without padding")
    check(Base64Text.encode("lps:livephotoshow".toByteArray()) == "bHBzOmxpdmVwaG90b3Nob3c=", "Basic login encoded")
    for (bad in listOf("a", "ab!c", "abc===", "ab=c", "a=bc", "abcde"))
        check(try { Base64Text.decode(bad); false } catch (e: IllegalArgumentException) { true }, "not Base64: $bad")
    check(SettingsHttp.passwordOk("Basic " + Base64Text.encode("lps:secret-1".toByteArray()), "secret-1") &&
        !SettingsHttp.passwordOk("Basic !!!", "secret-1"), "page password checked with Base64Text")

    // the settings page needs WebView 86 or later; older ones: the text editor
    val ua95 = "Mozilla/5.0 (Linux; Android 5.1.1; SM-T280 Build/LMY47V; wv) AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 Chrome/95.0.4638.74 Safari/537.36"
    val ua44 = "Mozilla/5.0 (Linux; Android 5.1.1; SM-T280 Build/LMY47V; wv) AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 Chrome/44.0.2403.119 Safari/537.36"
    check(WebViewCheck.chromeMajor(ua95) == 95 && WebViewCheck.refusal(ua95) == "", "WebView 95 (Android 5 updated): the page")
    check(WebViewCheck.chromeMajor(ua44) == 44 && WebViewCheck.refusal(ua44).contains("86 or later: this device has 44"), "WebView 44 (Android 5 as sold): the text editor")
    check(WebViewCheck.refusal("Mozilla/5.0 (Linux; Android 5.0.2; VF-1497 Build/LRX22G; wv) AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 Chrome/86.0.4240.75 Safari/537.36") == "", "WebView 86 (Vodafone Tab Prime 6): the page")
    check(WebViewCheck.refusal("Mozilla/5.0 (Linux; Android 7.0) Chrome/85.0.4183.127 Mobile Safari/537.36").isNotEmpty(), "WebView 85: the text editor")
    check(WebViewCheck.refusal(null).contains("does not work") && WebViewCheck.refusal("Mozilla/5.0 AppleWebKit/534.30 Version/4.0").contains("not Android System WebView"),
        "no WebView, or not a Chrome one: the text editor")

    // EXIF orientation, applied by hand before Android 9 (BitmapFactory ignores it)
    for (o in 1..8) check(ImageValidation.jpegOrientation(exifJpeg(o, true)) == o && ImageValidation.jpegOrientation(exifJpeg(o, false)) == o,
        "EXIF orientation $o, Intel and Motorola byte order")
    check(ImageValidation.validate(exifJpeg(6, true)).verdict == Verdict.OK, "the test JPEG is a complete JPEG")
    check(ImageValidation.jpegOrientation(exifJpeg(6, false, xmpFirst = true)) == 6, "XMP segment before the Exif one")
    check(ImageValidation.jpegOrientation(exifJpeg(0, true)) == 1, "no orientation tag: 1")
    check(ImageValidation.jpegOrientation(exifJpeg(9, true)) == 1, "orientation out of range: 1")
    val cut = exifJpeg(6, true)
    check((4 until cut.size).all { ImageValidation.jpegOrientation(cut, it) in 1..8 }, "cut anywhere: no crash")
    check(ImageValidation.jpegOrientation(byteArrayOf(0x89.toByte(), 'P'.code.toByte(), 'N'.code.toByte(), 'G'.code.toByte())) == 1, "not a JPEG: 1")
}
