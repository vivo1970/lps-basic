package local.lpsbasic.poc

import java.io.BufferedReader
import java.io.File
import java.io.IOException
import java.io.InputStreamReader
import java.io.OutputStream
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketTimeoutException
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.TimeZone
import java.util.UUID

/**
 * Minimal FTP server for cameras (RFC 959 subset, passive and active mode, one user, plain FTP). Same behaviour as
 * windows/src/FtpServer.cs. Files are written to a hidden temporary name and renamed when the transfer has finished,
 * so the watcher never sees a half-written photo under its final name. Pure Java networking: runs on the host JVM
 * for the checks too.
 */
class FtpServer(
    private val port: Int,
    private val user: String,
    private val password: String,
    private val passiveFirst: Int,
    private val passiveLast: Int,
    root: File,
    maxConnections: Int = 8,
    private val onUploaded: (File, InetAddress) -> Unit = { _, _ -> },
    private val onEvent: (String) -> Unit = {},
    private val log: (String) -> Unit = {},
    private val bindAddress: InetAddress? = null       // null = every network of the phone
) {
    private val maxSessions = maxOf(1, maxConnections)
    private val rootDir: File = root.canonicalFile
    private val gate = Any()
    private val sessions = ArrayList<Session>()
    private var listener: ServerSocket? = null
    @Volatile private var stopping = false
    private var nextPassive = passiveFirst

    /** The port really used (useful with port 0 in tests). */
    val localPort: Int get() = listener?.localPort ?: port

    /** Starts listening. Throws IOException (java.net.BindException) if the port cannot be opened. */
    fun start() {
        rootDir.mkdirs()
        val s = ServerSocket()
        try {
            s.reuseAddress = true    // a restart right after stop() must get the port again
            s.bind(InetSocketAddress(bindAddress, port), 16)
        } catch (e: IOException) {
            try { s.close() } catch (_: IOException) { }
            throw e
        }
        listener = s
        stopping = false
        val t = Thread({ acceptLoop(s) }, "LPS-FTP")
        t.isDaemon = true
        t.start()
        log("FTP server listening on port ${s.localPort}, folder $rootDir")
    }

    fun stop() {
        stopping = true
        try { listener?.close() } catch (_: IOException) { }
        val copy = synchronized(gate) { ArrayList(sessions) }
        for (s in copy) s.close()
    }

    private fun acceptLoop(l: ServerSocket) {
        while (!stopping) {
            val client = try { l.accept() } catch (e: IOException) {
                if (stopping || l.isClosed) return
                Thread.sleep(200)
                continue
            }
            val s = Session(client)
            val count: Int
            val full: Boolean
            synchronized(gate) {
                count = sessions.size
                full = count >= maxSessions
                if (!full) sessions.add(s)
            }
            if (full) {
                val from = plain(client.inetAddress).hostAddress
                log("FTP: connection from $from refused: already $count connected ([FTP server] max_connections = $maxSessions)")
                onEvent("FTP connection from $from refused: already $count connected (max_connections)")
                try {
                    client.getOutputStream().write("421 Too many connections (at most $maxSessions). Try again later.\r\n".toByteArray(Charsets.US_ASCII))
                } catch (_: IOException) { }
                try { client.close() } catch (_: IOException) { }
                continue
            }
            val t = Thread({ s.run() }, "LPS-FTP-session")
            t.isDaemon = true
            t.start()
        }
    }

    private fun remove(s: Session) { synchronized(gate) { sessions.remove(s) } }

    private fun nextPassivePort(): Int = synchronized(gate) {
        val p = nextPassive
        nextPassive = if (p >= passiveLast) passiveFirst else p + 1
        p
    }

    /** Maps a normalised virtual path to a file inside the root, or null. */
    fun toLocal(virtualPath: String?): File? {
        if (virtualPath == null) return null
        val rel = virtualPath.trimStart('/')
        val f = try { (if (rel.isEmpty()) rootDir else File(rootDir, rel)).canonicalFile } catch (e: IOException) { return null }
        if (f == rootDir) return f
        if (!f.path.startsWith(rootDir.path + File.separator)) return null
        return f
    }

    // ------------------------------------------------------------------ one control connection

    private inner class Session(private val ctrl: Socket) {
        private val clientIp: InetAddress = plain(ctrl.inetAddress)
        private val localIp: InetAddress = plain(ctrl.localAddress)
        private lateinit var out: OutputStream
        private var cwd = "/"
        private var pendingUser: String? = null
        private var loggedIn = false
        private var failedLogins = 0
        @Volatile private var passive: ServerSocket? = null
        private var active: InetSocketAddress? = null
        private var renameFrom: File? = null

        fun close() {
            closePassive()
            try { ctrl.close() } catch (_: IOException) { }
        }

        fun run() {
            try {
                ctrl.soTimeout = 600_000       // 10 minutes without commands
                ctrl.tcpNoDelay = true
                out = ctrl.getOutputStream()
                val reader = BufferedReader(InputStreamReader(ctrl.getInputStream(), Charsets.UTF_8), 1024)
                log("FTP: connection from ${clientIp.hostAddress}")
                reply(220, "Live Photo Show Basic FTP server ready.")
                while (!stopping) {
                    val line = reader.readLine() ?: break
                    if (!handle(line)) break
                }
            } catch (e: Exception) {
                if (!stopping) log("FTP: connection from ${clientIp.hostAddress} ended (${e.message})")
            } finally {
                close()
                remove(this)
            }
        }

        private fun reply(code: Int, text: String) = replyRaw("$code $text\r\n")

        private fun replyRaw(text: String) {
            out.write(text.toByteArray(Charsets.UTF_8))
            out.flush()
        }

        /** Handles one command line; false closes the session. */
        private fun handle(line: String): Boolean {
            val sp = line.indexOf(' ')
            val cmd = (if (sp >= 0) line.substring(0, sp) else line).trim().uppercase(Locale.ROOT)
            val arg = if (sp >= 0) line.substring(sp + 1) else ""

            when (cmd) {
                "USER" -> { pendingUser = arg.trim(); loggedIn = false; reply(331, "Password required."); return true }
                "PASS" -> {
                    if (pendingUser != null && pendingUser == user && arg == password) {
                        loggedIn = true
                        log("FTP: ${clientIp.hostAddress} logged in as $pendingUser")
                        onEvent("Camera ${clientIp.hostAddress} connected to FTP")
                        reply(230, "Logged in.")
                        return true
                    }
                    failedLogins++
                    log("FTP: wrong user or password from ${clientIp.hostAddress} (user '$pendingUser')")
                    onEvent("FTP login refused from ${clientIp.hostAddress} (check user and password)")
                    Thread.sleep(1000)
                    reply(530, "Login incorrect.")
                    return failedLogins < 5
                }
                "QUIT" -> { reply(221, "Goodbye."); return false }
                "NOOP", "OPTS", "CLNT" -> { reply(200, "OK."); return true }
                "SYST" -> { reply(215, "UNIX Type: L8"); return true }
                "FEAT" -> { replyRaw("211-Features:\r\n SIZE\r\n MDTM\r\n PASV\r\n EPSV\r\n UTF8\r\n211 End\r\n"); return true }
                "AUTH", "PBSZ", "PROT" -> { reply(502, "Encryption (FTPS) is not supported; use plain FTP."); return true }
                "HELP" -> { reply(214, "Live Photo Show Basic FTP server."); return true }
            }

            if (!loggedIn) { reply(530, "Please log in with USER and PASS."); return true }

            when (cmd) {
                "PWD", "XPWD" -> reply(257, "\"" + cwd.replace("\"", "\"\"") + "\" is the current directory.")
                "CWD", "XCWD" -> changeDir(arg)
                "CDUP", "XCUP" -> changeDir("..")
                "MKD", "XMKD" -> makeDir(arg)
                "RMD", "XRMD" -> reply(550, "Removing directories is not allowed.")
                "TYPE", "MODE", "STRU" -> reply(200, "OK.")
                "ALLO" -> reply(202, "No storage allocation necessary.")
                "PASV" -> enterPassive(false)
                "EPSV" -> if (arg.trim().uppercase(Locale.ROOT) == "ALL") reply(200, "OK.") else enterPassive(true)
                "PORT" -> setActive(parsePort(arg))
                "EPRT" -> setActive(parseEprt(arg))
                "LIST", "NLST" -> list(arg, cmd == "NLST")
                "STOR" -> store(arg)
                "RETR" -> retrieve(arg)
                "SIZE" -> {
                    val f = local(arg)
                    if (f != null && f.isFile) reply(213, f.length().toString()) else reply(550, "File not found.")
                }
                "MDTM" -> {
                    val f = local(arg)
                    if (f != null && f.isFile) reply(213, mdtm.get()!!.format(Date(f.lastModified()))) else reply(550, "File not found.")
                }
                "DELE" -> {
                    val f = local(arg)
                    if (f != null && f.isFile) { if (f.delete()) reply(250, "Deleted.") else reply(550, "Cannot delete.") }
                    else reply(550, "File not found.")
                }
                "RNFR" -> {
                    val f = local(arg)
                    if (f != null && f.exists()) { renameFrom = f; reply(350, "Ready for RNTO.") } else reply(550, "File not found.")
                }
                "RNTO" -> {
                    val f = local(arg)
                    val from = renameFrom
                    when {
                        from == null -> reply(503, "RNFR first.")
                        f == null || f == rootDir -> reply(553, "Name not allowed.")
                        else -> {
                            val wasFile = from.isFile
                            if (wasFile && f.isFile && f != from) f.delete()
                            if (from.renameTo(f)) {
                                reply(250, "Renamed.")
                                if (wasFile) onUploaded(f, clientIp)
                            } else reply(550, "Cannot rename.")
                        }
                    }
                    renameFrom = null
                }
                "ABOR" -> { closePassive(); reply(226, "No transfer in progress.") }
                "STAT" -> reply(211, "Live Photo Show Basic FTP server, logged in as $user.")
                "REST" -> reply(502, "Restart is not supported.")
                else -> reply(502, "Command not implemented.")
            }
            return true
        }

        private fun local(arg: String): File? = toLocal(combineVirtual(cwd, arg.trim()))

        private fun changeDir(arg: String) {
            val v = combineVirtual(cwd, arg.trim())
            val f = toLocal(v)
            if (v != null && f != null && f.isDirectory) { cwd = v; reply(250, "Directory changed to $v") }
            else reply(550, "Directory not found.")
        }

        private fun makeDir(arg: String) {
            val v = combineVirtual(cwd, arg.trim())
            val f = toLocal(v)
            if (v == null || f == null || v == "/") { reply(553, "Name not allowed."); return }
            // An existing directory is accepted too: cameras often create their folder before every upload.
            if (f.isDirectory || f.mkdirs()) reply(257, "\"" + v.replace("\"", "\"\"") + "\" created.")
            else reply(550, "Cannot create directory.")
        }

        // ---- data connections

        private fun closePassive() {
            val l = passive
            passive = null
            try { l?.close() } catch (_: IOException) { }
        }

        private fun enterPassive(extended: Boolean) {
            closePassive()
            active = null
            if (localIp !is Inet4Address && !extended) { reply(522, "Use EPSV."); return }
            val count = passiveLast - passiveFirst + 1
            for (i in 0 until count) {
                val p = nextPassivePort()
                val l = ServerSocket()
                try {
                    l.reuseAddress = true
                    l.bind(InetSocketAddress(localIp, p), 1)
                } catch (e: IOException) {
                    try { l.close() } catch (_: IOException) { }
                    continue
                }
                passive = l
                if (extended) reply(229, "Entering Extended Passive Mode (|||$p|)")
                else {
                    val a = localIp.address.map { it.toInt() and 255 }
                    reply(227, "Entering Passive Mode (${a[0]},${a[1]},${a[2]},${a[3]},${p shr 8},${p and 255})")
                }
                return
            }
            reply(425, "No free passive port.")
        }

        private fun setActive(ep: InetSocketAddress?) {
            closePassive()
            val a = ep?.address?.let { plain(it) }
            // only to the client itself (no "FTP bounce" to third parties)
            if (ep == null || a == null || a != clientIp || ep.port < 1024) {
                active = null
                reply(501, "Bad address.")
                return
            }
            active = InetSocketAddress(a, ep.port)
            reply(200, "PORT command successful.")
        }

        /** Opens the data connection prepared by PASV/EPSV or PORT/EPRT; null (and an error reply) on failure. */
        private fun openData(): Socket? {
            try {
                val l = passive
                if (l != null) {
                    passive = null
                    try {
                        l.soTimeout = 20_000
                        val d = try { l.accept() } catch (e: SocketTimeoutException) { reply(425, "No data connection."); return null }
                        if (plain(d.inetAddress) != clientIp) {
                            try { d.close() } catch (_: IOException) { }
                            reply(425, "Data connection from another address refused.")
                            return null
                        }
                        return d
                    } finally {
                        try { l.close() } catch (_: IOException) { }
                    }
                }
                val a = active
                if (a != null) {
                    val d = Socket()
                    try { d.connect(a, 15_000) } catch (e: IOException) {
                        try { d.close() } catch (_: IOException) { }
                        reply(425, "Cannot open data connection.")
                        return null
                    }
                    active = null
                    return d
                }
                reply(425, "Use PASV or PORT first.")
                return null
            } catch (e: IOException) {
                reply(425, "Cannot open data connection: ${e.message}")
                return null
            }
        }

        private fun list(arg: String, namesOnly: Boolean) {
            // ignore "ls" style options such as -la
            var a = arg.trim()
            while (a.startsWith("-")) {
                val sp = a.indexOf(' ')
                a = if (sp < 0) "" else a.substring(sp + 1).trim()
            }
            val f = local(a)
            if (f == null || !f.exists()) { reply(550, "Not found."); return }
            val sb = StringBuilder()
            if (f.isFile) appendEntry(sb, f, namesOnly)
            else {
                val entries = f.listFiles() ?: emptyArray()
                for (d in entries.filter { it.isDirectory }.sortedBy { it.name }) appendEntry(sb, d, namesOnly)
                for (x in entries.filter { it.isFile }.sortedBy { it.name })
                    if (!isTemp(x.name)) appendEntry(sb, x, namesOnly)
            }
            reply(150, "Here comes the listing.")
            val d = openData() ?: return
            try {
                d.getOutputStream().use { it.write(sb.toString().toByteArray(Charsets.UTF_8)) }
                reply(226, "Listing sent.")
            } catch (e: IOException) {
                reply(426, "Listing aborted: ${e.message}")
            } finally {
                try { d.close() } catch (_: IOException) { }
            }
        }

        private fun appendEntry(sb: StringBuilder, f: File, namesOnly: Boolean) {
            if (namesOnly) { sb.append(f.name).append("\r\n"); return }
            val dir = f.isDirectory
            val size = if (dir) 0L else f.length()
            val t = f.lastModified()
            val old = System.currentTimeMillis() - t > 180L * 24 * 3600 * 1000
            val date = SimpleDateFormat(if (old) "MMM dd  yyyy" else "MMM dd HH:mm", Locale.US).format(Date(t))
            sb.append(if (dir) "drwxr-xr-x" else "-rw-r--r--").append(" 1 lps lps ")
                .append(size.toString().padStart(12)).append(' ').append(date).append(' ').append(f.name).append("\r\n")
        }

        private fun store(arg: String) {
            val v = combineVirtual(cwd, arg.trim())
            val target = toLocal(v)
            if (v == null || target == null || v == "/" || isTemp(target.name)) { reply(553, "File name not allowed."); return }
            val dir = target.parentFile
            if (dir == null || !dir.isDirectory) { reply(550, "Directory not found."); return }
            val temp = File(dir, "." + target.name + "." + UUID.randomUUID().toString().replace("-", "").substring(0, 8) + TEMP_SUFFIX)

            reply(150, "Ready to receive ${target.name}.")
            val d = openData() ?: return
            var total = 0L
            val started = System.nanoTime()
            var ok = false
            try {
                d.soTimeout = 60_000     // a camera that disappears mid-transfer
                d.receiveBufferSize = 256 * 1024
                d.getInputStream().use { input ->
                    java.io.FileOutputStream(temp).use { fs ->
                        val buf = ByteArray(256 * 1024)
                        while (true) {
                            val n = input.read(buf)
                            if (n < 0) break
                            fs.write(buf, 0, n)
                            total += n
                            if (stopping) throw IOException("server stopping")
                        }
                        fs.fd.sync()
                    }
                }
                if (target.isFile) target.delete()
                if (!temp.renameTo(target)) throw IOException("cannot rename the received file")
                ok = true
            } catch (e: Exception) {
                log("FTP: upload of $v from ${clientIp.hostAddress} failed after $total bytes: ${e.message}")
                onEvent("Upload of ${target.name} failed")
            } finally {
                try { d.close() } catch (_: IOException) { }
                if (!ok) temp.delete()
            }
            if (!ok) { reply(426, "Transfer aborted."); return }
            val secs = maxOf(0.001, (System.nanoTime() - started) / 1e9)
            log(String.format(Locale.ROOT, "FTP: received %s (%.1f MB in %.1f s, %.1f MB/s) from %s",
                v, total / 1048576.0, secs, total / 1048576.0 / secs, clientIp.hostAddress))
            reply(226, "Transfer complete.")
            onUploaded(target, clientIp)
        }

        private fun retrieve(arg: String) {
            val f = local(arg)
            if (f == null || !f.isFile) { reply(550, "File not found."); return }
            reply(150, "Sending ${f.name}.")
            val d = openData() ?: return
            try {
                d.getOutputStream().use { os -> f.inputStream().use { it.copyTo(os, 256 * 1024) } }
                reply(226, "Transfer complete.")
            } catch (e: IOException) {
                reply(426, "Transfer aborted: ${e.message}")
            } finally {
                try { d.close() } catch (_: IOException) { }
            }
        }
    }

    companion object {
        const val TEMP_SUFFIX = ".lps-upload"
        private val INVALID_CHARS = "<>:\"/\\|?*".toCharArray()

        private val mdtm = object : ThreadLocal<SimpleDateFormat>() {
            override fun initialValue() = SimpleDateFormat("yyyyMMddHHmmss", Locale.ROOT).apply { timeZone = TimeZone.getTimeZone("UTC") }
        }

        fun isTemp(name: String) = name.lowercase(Locale.ROOT).endsWith(TEMP_SUFFIX)

        /** IPv4-mapped IPv6 addresses (::ffff:a.b.c.d) as plain IPv4. */
        fun plain(a: InetAddress): InetAddress {
            val b = a.address
            if (b.size == 16 && (0 until 10).all { b[it].toInt() == 0 } && b[10].toInt() == -1 && b[11].toInt() == -1)
                return InetAddress.getByAddress(b.copyOfRange(12, 16))
            return a
        }

        /**
         * Combines the current virtual directory with a client argument and returns the normalised virtual path
         * ("/" or "/a/b"), or null if the name is not allowed. ".." never leaves the root.
         */
        fun combineVirtual(cwd: String, arg: String?): String? {
            val a = arg ?: ""
            val combined = if (a.startsWith("/") || a.startsWith("\\")) a else "$cwd/$a"
            val parts = ArrayList<String>()
            for (raw in combined.split('/', '\\')) {
                if (raw.isEmpty() || raw == ".") continue
                if (raw == "..") { if (parts.isNotEmpty()) parts.removeAt(parts.size - 1); continue }
                if (raw.any { it < ' ' || it in INVALID_CHARS }) return null
                if (raw.isBlank() || raw.endsWith(".") || raw.endsWith(" ")) return null
                parts.add(raw)
            }
            return "/" + parts.joinToString("/")
        }

        /** PORT h1,h2,h3,h4,p1,p2 */
        fun parsePort(arg: String): InetSocketAddress? {
            val n = arg.trim().split(',')
            if (n.size != 6) return null
            val b = n.map { it.trim().toIntOrNull() ?: return null }
            if (b.any { it < 0 || it > 255 }) return null
            val ip = InetAddress.getByAddress(ByteArray(4) { b[it].toByte() })
            return InetSocketAddress(ip, b[4] * 256 + b[5])
        }

        /** EPRT |1|132.235.1.2|6275| (numeric addresses only, no name lookup). */
        fun parseEprt(arg: String): InetSocketAddress? {
            val a = arg.trim()
            if (a.length < 7) return null
            val f = a.split(a[0])
            if (f.size < 5) return null
            val port = f[3].toIntOrNull() ?: return null
            if (port < 1 || port > 65535) return null
            val ip = numericAddress(f[2]) ?: return null
            return InetSocketAddress(ip, port)
        }

        private fun numericAddress(s: String): InetAddress? {
            val v4 = Regex("^(\\d{1,3})\\.(\\d{1,3})\\.(\\d{1,3})\\.(\\d{1,3})$").matchEntire(s)
            if (v4 != null) {
                val b = v4.groupValues.drop(1).map { it.toInt() }
                if (b.any { it > 255 }) return null
                return InetAddress.getByAddress(ByteArray(4) { b[it].toByte() })
            }
            if (s.contains(':') && Regex("^[0-9A-Fa-f:.]+$").matches(s)) {
                return try { InetAddress.getByName(s) } catch (e: Exception) { null }   // literal: no DNS lookup
            }
            return null
        }
    }
}
