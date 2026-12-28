package local.lpsbasic.poc

import java.io.File
import java.io.IOException
import java.net.ConnectException
import java.net.NoRouteToHostException
import java.net.SocketTimeoutException
import java.net.UnknownHostException
import java.util.Calendar
import java.util.Locale
import java.util.TimeZone
import java.util.UUID

/**
 * Photos from another FTP server (folder = ftp://host/path), for example a NAS that receives the camera's uploads.
 * One thread logs in, lists the folder every poll_interval_seconds and downloads only the newest new or changed
 * photo into a local cache folder. The photo is checked (complete JPEG/HEIC) before it gets its real name there,
 * so the watcher, which shows it from the cache with a [FolderSource], never sees a partial download. Same rules as
 * the folder watcher: no queue, only the newest photo counts, photos already on the server at start are ignored
 * unless show_existing_at_start = true. Nothing is changed or deleted on the server.
 * Same logic as windows/src/RemoteSource.cs and linux/lpsbasic/remote.py.
 */
class RemoteSource(
    private val cfg: Config,
    val cache: File,
    private val onDownloaded: (File) -> Unit = {},
    private val onChanged: () -> Unit = {},
    private val log: (String) -> Unit = {}
) {
    class RemoteFile(val path: String, val name: String, val size: Long, val stamp: Long) {
        val key: String get() = "$size/$stamp"      // stamp: seconds, only compared with stamps of the same server
    }

    class Entry(val name: String, val isDir: Boolean, val size: Long, val stamp: Long)

    private class LoginRefusedException(m: String) : IOException(m)
    private class FolderNotFoundException(m: String) : IOException(m)

    private val gate = Any()
    @Suppress("PLATFORM_CLASS_MAPPED_TO_KOTLIN")
    private val waiter = Object()
    @Volatile private var stopping = false
    private val seen = HashMap<String, String>()    // path -> key handled
    private val tried = HashMap<String, String>()   // path -> key not complete yet
    @Volatile private var thread: Thread? = null
    @Volatile var client: FtpClient? = null         // visible for tests
        private set
    private var baselineDone = cfg.showExistingAtStart
    private var connected = false
    private var problem = ""
    private var count = 0
    private var shownCount = -1

    val url: String get() = cfg.remoteUrl
    private val userText: String get() = cfg.remoteUser.ifEmpty { "anonymous" }

    /** Creates the cache folder and empties it (a new run starts without old photos). */
    fun prepareCache() {
        cache.mkdirs()
        cache.listFiles()?.forEach { if (it.isFile) it.delete() }
    }

    fun start() {
        stopping = false
        val t = Thread({ run() }, "LPS-Remote")
        t.isDaemon = true
        thread = t
        t.start()
    }

    fun stop() {
        stopping = true
        synchronized(waiter) { waiter.notifyAll() }
        client?.abort()          // wakes a thread that waits for the server (no network write: may be the main thread)
        val t = thread
        if (t != null && t.isAlive && Thread.currentThread() !== t) t.join(3000)
        thread = null
        client?.abort()
        client = null
    }

    private fun sleep(ms: Long): Boolean {
        val end = System.nanoTime() + ms * 1_000_000
        synchronized(waiter) {
            while (!stopping) {
                val left = (end - System.nanoTime()) / 1_000_000
                if (left <= 0) break
                waiter.wait(left)
            }
        }
        return stopping
    }

    private fun run() {
        log("Photos from the FTP server $url (user $userText), cache $cache")
        // a thread left over from an earlier stop() (still waiting for the server) ends when it sees a newer one
        while (!stopping && thread === Thread.currentThread()) {
            var wait = (cfg.pollIntervalSeconds * 1000).toLong()
            try {
                if (client == null) connect()
                poll()
            } catch (e: Exception) {
                closeClient()
                if (stopping) break
                if (e !is IOException) log("FTP server $url: $e")
                setState(false, "FTP server $url: ${describe(e)}", -1)
                wait = maxOf(wait, if (e is LoginRefusedException) LOGIN_RETRY_MS else RETRY_MS)
            }
            if (sleep(wait)) break
        }
        closeClient()
    }

    @Synchronized
    fun connect() {
        val f = FtpClient()
        try {
            f.connect(cfg.remoteHost, cfg.remotePort, TIMEOUT_MS)
            val answer = f.login(userText, if (cfg.remoteUser.isNotEmpty()) cfg.remotePassword else "anonymous@")
            if (answer != null)
                throw LoginRefusedException("login refused for user '$userText' (${answer.trim()}): check remote_user and remote_password in [Source]")
            if (!f.changeFolder(cfg.remotePath))
                throw FolderNotFoundException("folder ${cfg.remotePath} not found (or not allowed) on the server")
        } catch (e: Exception) {
            f.close()
            throw e
        }
        client = f
        log("FTP server $url: logged in (${if (f.mlsd) "MLSD" else "LIST"})")
    }

    private fun closeClient() {
        val f = client
        client = null
        f?.close()
    }

    // ------------------------------------------------------------------ one pass (public for tests)

    /** Lists the folder and downloads the newest new photo. Returns its local file, or null. */
    @Synchronized
    fun poll(): File? {
        val ftp = client ?: throw IOException("not connected")
        val files = listAll(ftp)
        setState(true, "", files.size)
        if (!baselineDone) {
            for (f in files) seen[f.path] = f.key
            baselineDone = true
            log("FTP server $url: ${files.size} existing photo(s) ignored.")
            return null
        }
        val present = files.map { it.path }.toHashSet()
        seen.keys.retainAll(present)
        tried.keys.retainAll(present)

        val fresh = files.filter { it.size > 0 && seen[it.path] != it.key }
            .sortedWith(compareByDescending<RemoteFile> { it.stamp }.thenByDescending { it.name.lowercase(Locale.ROOT) })

        for ((i, f) in fresh.withIndex()) {
            if (i >= MAX_TRIES_PER_POLL || stopping) return null
            if (f.size > MAX_FILE_BYTES) {
                seen[f.path] = f.key
                log("FTP server: ${f.path} is too large (${f.size / (1024 * 1024)} MB), skipped")
                continue
            }
            val t0 = System.nanoTime()
            val data = ftp.download(f.path, MAX_FILE_BYTES)
            val r = ImageValidation.validate(data)
            if (r.verdict == Verdict.OK) {
                for (j in i until fresh.size) seen[fresh[j].path] = fresh[j].key
                val stored = store(f.name, data)
                log("FTP server: downloaded ${f.path} (${data.size / 1024} KB, ${(System.nanoTime() - t0) / 1_000_000} ms)")
                onDownloaded(stored)
                return stored
            }
            if (r.verdict == Verdict.INVALID) {
                seen[f.path] = f.key
                log("FTP server: ${f.path} is not a photo that can be shown: ${r.reason}")
            } else if (tried[f.path] == f.key) {
                // the same size and time twice, still not complete: a broken file; tried again if it changes
                seen[f.path] = f.key
                log("FTP server: ${f.path} is incomplete (${r.reason}); waiting for a new version")
            } else {
                tried[f.path] = f.key
                log("FTP server: ${f.path} not complete yet (${r.reason}); will retry")
            }
        }
        return null
    }

    private fun listAll(ftp: FtpClient): List<RemoteFile> {
        val result = ArrayList<RemoteFile>()
        val stack = ArrayDeque<Pair<String, Int>>()
        stack.addLast(cfg.remotePath to 0)
        while (stack.isNotEmpty()) {
            val (folder, depth) = stack.removeLast()
            for (e in list(ftp, folder)) {
                val path = folder.trimEnd('/') + "/" + e.name
                if (e.isDir) {
                    if (cfg.includeSubfolders && depth < MAX_DEPTH && !skippedFolder(e.name)) stack.addLast(path to depth + 1)
                    continue
                }
                if (e.name.startsWith(".")) continue   // hidden files, often uploads in progress
                val dot = e.name.lastIndexOf('.')
                if (dot < 0 || e.name.substring(dot + 1).lowercase(Locale.ROOT) !in cfg.extensions) continue
                result.add(RemoteFile(path, e.name, e.size, e.stamp))
            }
        }
        return result
    }

    private fun list(ftp: FtpClient, folder: String): List<Entry> {
        if (ftp.mlsd) return ftp.listLines("MLSD $folder").mapNotNull { parseMlsdLine(it) }
        if (!ftp.changeFolder(folder)) {
            if (folder == cfg.remotePath) throw FolderNotFoundException("folder $folder not found (or not allowed) on the server")
            return emptyList()
        }
        val now = Calendar.getInstance()
        return ftp.listLines("LIST").mapNotNull { parseListLine(it, now) }.filter { it.name != "." && it.name != ".." }
    }

    // ------------------------------------------------------------------ cache

    /** Writes a checked photo into the cache: temporary name, then its real name. */
    private fun store(remoteName: String, data: ByteArray): File {
        var name = remoteName.substringAfterLast('/').substringAfterLast('\\')
        if (name.isEmpty() || name.startsWith(".") || name.any { it < ' ' || it in "<>:\"|?*" }) name = "photo.jpg"
        cache.mkdirs()
        val target = File(cache, name)
        val temp = File(cache, "." + name + "." + UUID.randomUUID().toString().replace("-", "").substring(0, 8) + TEMP_SUFFIX)
        temp.writeBytes(data)
        if (target.isFile) target.delete()
        if (!temp.renameTo(target)) { temp.delete(); throw IOException("cannot write into the cache folder $cache") }
        pruneCache()
        return target
    }

    private fun pruneCache() {
        val files = cache.listFiles()?.filter { it.isFile && !it.name.startsWith(".") } ?: return
        for (f in files.sortedByDescending { it.lastModified() }.drop(KEEP_IN_CACHE)) f.delete()
    }

    // ------------------------------------------------------------------ start screen

    private fun setState(isConnected: Boolean, newProblem: String, newCount: Int) {
        val changed: Boolean
        synchronized(gate) {
            changed = isConnected != connected || newProblem != problem || (newCount >= 0 && newCount != shownCount)
            connected = isConnected
            problem = newProblem
            if (newCount >= 0) { count = newCount; shownCount = newCount }
        }
        if (changed) {
            if (newProblem.isNotEmpty()) log(newProblem)
            onChanged()
        }
    }

    fun statusLine(): String = synchronized(gate) {
        when {
            problem.isNotEmpty() -> problem
            !connected -> "Connecting to the FTP server $url ..."
            else -> "Photos from the FTP server $url (user $userText): connected, $count photo${if (count == 1) "" else "s"} in the folder"
        }
    }

    companion object {
        private const val RETRY_MS = 5_000L
        private const val LOGIN_RETRY_MS = 60_000L   // NAS systems block an address after repeated wrong passwords
        private const val TIMEOUT_MS = 15_000
        private const val MAX_DEPTH = 8
        private const val MAX_TRIES_PER_POLL = 3
        private const val MAX_FILE_BYTES = 400L * 1024 * 1024
        const val TEMP_SUFFIX = ".lps-part"
        const val KEEP_IN_CACHE = 10                  // downloaded photos kept in the cache folder (the newest ones)

        fun describe(e: Exception): String = when (e) {
            is LoginRefusedException, is FolderNotFoundException -> e.message ?: ""
            is ConnectException -> "connection refused (is the FTP service of that device switched on? check the port)"
            is UnknownHostException -> "unknown server name (check the address in [Source] location)"
            is SocketTimeoutException -> "no answer (check the address in [Source] location and that this phone is on the same network)"
            is NoRouteToHostException -> "not reachable from this phone's network"
            is FtpReplyException -> "the server answered: ${e.message?.trim()}"
            else -> e.message ?: e.toString()
        }

        private val MONTHS = listOf("jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec")
        private val UNIX_LIST = Regex(
            "^([-dlcbps])\\S{9}\\S*\\s+\\d+\\s+(?:\\S+\\s+){1,2}?(\\d+)\\s+([A-Za-z]{3})\\s+(\\d{1,2})\\s+(\\d{1,2}:\\d{2}|\\d{4})\\s+(.+)$")
        private val DOS_LIST = Regex(
            "^(\\d{2})-(\\d{2})-(\\d{2}|\\d{4})\\s+(\\d{1,2}):(\\d{2})\\s*([AaPp][Mm])?\\s+(<DIR>|\\d+)\\s+(.+)$")

        /** Seconds since 1970 of a date and time written without a time zone (compared only with each other). */
        private fun seconds(year: Int, month: Int, day: Int, hour: Int, minute: Int, second: Int): Long? {
            if (month !in 1..12 || day !in 1..31 || hour !in 0..23 || minute !in 0..59 || second !in 0..59) return null
            val c = Calendar.getInstance(TimeZone.getTimeZone("UTC"))
            c.isLenient = false
            c.clear()
            c.set(year, month - 1, day, hour, minute, second)
            return try { c.timeInMillis / 1000 } catch (e: IllegalArgumentException) { null }
        }

        /** One MLSD line ("type=file;size=123;modify=20261206001539; name"), or null (folders . and .., links). */
        fun parseMlsdLine(line: String): Entry? {
            val sp = line.indexOf(' ')
            if (sp < 0) return null
            val name = line.substring(sp + 1)
            var type = ""
            var size = "0"
            var modify = ""
            for (fact in line.substring(0, sp).split(';')) {
                val eq = fact.indexOf('=')
                if (eq < 0) continue
                val k = fact.substring(0, eq).lowercase(Locale.ROOT)
                val v = fact.substring(eq + 1)
                when (k) { "type" -> type = v.lowercase(Locale.ROOT); "size" -> size = v; "modify" -> modify = v }
            }
            if ((type != "file" && type != "dir") || name.contains('/')) return null
            val n = if (size.isNotEmpty() && size.all { it in '0'..'9' }) size.toLongOrNull() ?: 0 else 0
            var stamp = 0L
            if (modify.length >= 14 && modify.substring(0, 14).all { it in '0'..'9' }) {
                val m = modify
                stamp = seconds(m.substring(0, 4).toInt(), m.substring(4, 6).toInt(), m.substring(6, 8).toInt(),
                    m.substring(8, 10).toInt(), m.substring(10, 12).toInt(), m.substring(12, 14).toInt()) ?: 0
            }
            return Entry(name, type == "dir", n, stamp)
        }

        /** One line of a LIST answer (Unix or DOS style), or null. Minute resolution, server's local time. */
        fun parseListLine(line: String, now: Calendar): Entry? {
            UNIX_LIST.matchEntire(line)?.let { m ->
                val g = m.groupValues
                val kind = g[1]
                val month = MONTHS.indexOf(g[3].lowercase(Locale.ROOT)) + 1
                if ((kind != "-" && kind != "d") || month == 0) return null
                val day = g[4].toInt()
                val tod = g[5]
                val stamp: Long
                if (tod.contains(':')) {
                    val hm = tod.split(':')
                    val year = now.get(Calendar.YEAR)
                    var s = seconds(year, month, day, hm[0].toInt(), hm[1].toInt(), 0) ?: return null
                    val nowS = seconds(year, now.get(Calendar.MONTH) + 1, now.get(Calendar.DAY_OF_MONTH),
                        now.get(Calendar.HOUR_OF_DAY), now.get(Calendar.MINUTE), 0) ?: 0
                    if (s > nowS + 86_400) s = seconds(year - 1, month, day, hm[0].toInt(), hm[1].toInt(), 0) ?: return null  // "Dec 31 23:59" seen in January
                    stamp = s
                } else stamp = seconds(tod.toInt(), month, day, 0, 0, 0) ?: return null
                return Entry(g[6], kind == "d", g[2].toLong(), stamp)
            }
            DOS_LIST.matchEntire(line)?.let { m ->
                val g = m.groupValues
                var year = g[3].toInt()
                if (year < 100) year += if (year < 70) 2000 else 1900
                var hour = g[4].toInt()
                val ampm = g[6].lowercase(Locale.ROOT)
                if (ampm.isNotEmpty()) hour = hour % 12 + if (ampm == "pm") 12 else 0
                val stamp = seconds(year, g[1].toInt(), g[2].toInt(), hour, g[5].toInt(), 0) ?: return null
                val dir = g[7] == "<DIR>"
                return Entry(g[8], dir, if (dir) 0 else g[7].toLong(), stamp)
            }
            return null
        }

        /** Hidden folders and the recycle bins of NAS systems (QNAP @Recycle, Synology #recycle, @eaDir). */
        fun skippedFolder(name: String): Boolean {
            if (name.startsWith(".") || name.startsWith("@") || name.startsWith("#")) return true
            val n = name.lowercase(Locale.ROOT)
            return n == "\$recycle.bin" || n == "lost+found"
        }
    }
}
