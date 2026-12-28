package local.lpsbasic.poc

import java.io.IOException

/** One image file known to the source. [id] grows with every new arrival and is the receive order. */
class Candidate(val id: Long, val name: String, val size: Long, val modified: Long, val handle: Any?) {
    /** Changes whenever the source reports a new revision of the same file. */
    val revision: String get() = "$size|$modified"
}

interface CandidateSource {
    /** Lists all candidate image files. Throws if the source is not available. */
    @Throws(IOException::class)
    fun list(): List<Candidate>

    /** Reads the whole file. Throws [IOException] if it is not readable (yet). */
    @Throws(IOException::class)
    fun read(c: Candidate): ByteArray

    /** Current revision of the file, or null if it has disappeared. */
    fun revisionOf(c: Candidate): String?
}

/** Thrown by the decoder for a file that will never become displayable (corrupt, too large, unsupported). */
class RejectedException(message: String) : Exception(message)

enum class LoadStatus { OK, INCOMPLETE, REJECTED }

/**
 * One worker thread: scans the source periodically, picks the newest new/changed file, loads it only when it is
 * complete and valid, and hands it to the presenter. No queue: only the newest valid image counts.
 */
class Watcher<T : Any>(
    private val cfg: Config,
    private val source: CandidateSource,
    private val decode: (Candidate, ByteArray) -> T,
    private val onItem: (Candidate, T) -> Unit,
    private val onStatus: (String) -> Unit,
    private val log: (String) -> Unit = {}
) {
    @Suppress("PLATFORM_CLASS_MAPPED_TO_KOTLIN")
    private val lock = Object()
    @Volatile private var stopping = false
    private var idle = true
    private var woken = false
    private var thread: Thread? = null

    private val seen = HashMap<String, String>()                 // id -> revision already handled
    private val incompleteSince = HashMap<Long, Pair<String, Long>>() // id -> (revision, first time ms)
    private var baselineDone = cfg.showExistingAtStart
    private var lastStatus = ""
    private val startNanos = System.nanoTime()

    private fun nowMs() = (System.nanoTime() - startNanos) / 1_000_000

    fun start() {
        stopping = false
        val t = Thread({ run() }, "LPS-Watcher")
        t.isDaemon = true
        thread = t
        t.start()
    }

    fun stop() {
        stopping = true
        synchronized(lock) { lock.notifyAll() }
        val t = thread
        if (t != null && t !== Thread.currentThread()) t.join(3000)
        thread = null
    }

    /** Called by the presenter when the transition has finished and the next image may be prepared. */
    fun signalIdle() { synchronized(lock) { idle = true; lock.notifyAll() } }

    /** A new file has arrived (FTP upload or download finished): scan now instead of at the next poll interval. */
    fun wake() { synchronized(lock) { woken = true; lock.notifyAll() } }

    private fun waitInterval(ms: Long) {
        val end = System.nanoTime() + ms * 1_000_000
        synchronized(lock) {
            while (!stopping && !woken) {
                val left = (end - System.nanoTime()) / 1_000_000
                if (left <= 0) break
                lock.wait(left)
            }
            woken = false
        }
    }

    private fun waitMs(ms: Long) {
        val end = System.nanoTime() + ms * 1_000_000
        synchronized(lock) {
            while (!stopping) {
                val left = (end - System.nanoTime()) / 1_000_000
                if (left <= 0) return
                lock.wait(left)
            }
        }
    }

    private fun run() {
        log("watcher started")
        val interval = (cfg.pollIntervalSeconds * 1000).toLong()
        while (!stopping) {
            try { tick() } catch (e: Exception) { log("scan failed: $e") }
            waitInterval(interval)
        }
        log("watcher stopped")
    }

    private fun setStatus(s: String) {
        if (s == lastStatus) return
        lastStatus = s
        if (s.isNotEmpty()) log(s)
        onStatus(s)
    }

    /** One polling pass. Returns true if an image was presented. Visible for tests. */
    fun tick(): Boolean {
        val files = try {
            source.list().also { setStatus("") }
        } catch (e: Exception) {
            setStatus("Source not available: ${e.message}")
            return false
        }

        if (!baselineDone) {
            for (f in files) seen[f.id.toString()] = f.revision
            baselineDone = true
            log("baseline: ${files.size} existing file(s) ignored")
            return false
        }

        val present = files.map { it.id.toString() }.toHashSet()
        seen.keys.retainAll(present)
        incompleteSince.keys.retainAll(files.map { it.id }.toHashSet())

        val fresh = files.filter { seen[it.id.toString()] != it.revision }.sortedByDescending { it.id }
        if (fresh.isEmpty()) return false

        var tries = 0
        for ((i, c) in fresh.withIndex()) {
            if (tries >= MAX_TRIES_PER_TICK || stopping) break
            tries++
            // do not prepare the next frame while a transition is still running
            synchronized(lock) { while (!idle && !stopping) lock.wait(200) }
            if (stopping) return false

            val t0 = nowMs()
            val (status, reason, item) = load(c)
            if (stopping) return false

            when (status) {
                LoadStatus.OK -> {
                    for (j in i until fresh.size) seen[fresh[j].id.toString()] = fresh[j].revision // older ones are superseded
                    log("showing ${c.name} (loaded in ${nowMs() - t0} ms)")
                    synchronized(lock) { idle = false }
                    onItem(c, item!!)
                    return true
                }
                LoadStatus.REJECTED -> {
                    seen[c.id.toString()] = c.revision
                    log("rejected ${c.name}: $reason")
                }
                LoadStatus.INCOMPLETE -> {
                    val now = nowMs()
                    val info = incompleteSince[c.id]
                    val firstSighting = info == null || info.first != c.revision
                    val first = if (firstSighting) now.also { incompleteSince[c.id] = c.revision to now } else info.second
                    if (now - first > INCOMPLETE_GIVE_UP_MS) {
                        seen[c.id.toString()] = c.revision
                        log("giving up on ${c.name}: still incomplete after ${INCOMPLETE_GIVE_UP_MS / 1000} s ($reason)")
                    } else if (firstSighting) {
                        log("not ready: ${c.name} ($reason); will retry")
                    }
                }
            }
        }
        return false
    }

    private fun load(c: Candidate): Triple<LoadStatus, String, T?> {
        try {
            if (cfg.stabilityMs > 0) {
                waitMs(cfg.stabilityMs.toLong())
                if (stopping) return Triple(LoadStatus.INCOMPLETE, "stopping", null)
            }
            if (source.revisionOf(c) != c.revision) return Triple(LoadStatus.INCOMPLETE, "file is still changing", null)
            if (c.size <= 0) return Triple(LoadStatus.INCOMPLETE, "empty file", null)
            if (c.size > MAX_FILE_BYTES) return Triple(LoadStatus.REJECTED, "file larger than 400 MB", null)

            val data = try { source.read(c) } catch (e: IOException) {
                return Triple(LoadStatus.INCOMPLETE, "not readable yet (${e.message})", null)
            } catch (e: SecurityException) {
                return Triple(LoadStatus.INCOMPLETE, "access denied (${e.message})", null)
            }
            if (data.size.toLong() != c.size) return Triple(LoadStatus.INCOMPLETE, "size differs from the source (${data.size} of ${c.size})", null)
            if (source.revisionOf(c) != c.revision) return Triple(LoadStatus.INCOMPLETE, "file changed while reading", null)

            val v = ImageValidation.validate(data)
            if (v.verdict == Verdict.INCOMPLETE) return Triple(LoadStatus.INCOMPLETE, v.reason, null)
            if (v.verdict == Verdict.INVALID) return Triple(LoadStatus.REJECTED, v.reason, null)

            return Triple(LoadStatus.OK, "", decode(c, data))
        } catch (e: RejectedException) {
            return Triple(LoadStatus.REJECTED, e.message ?: "rejected", null)
        } catch (e: OutOfMemoryError) {
            return Triple(LoadStatus.REJECTED, "not enough memory to decode", null)
        } catch (e: Exception) {
            return Triple(LoadStatus.REJECTED, "decoding failed: $e", null)
        }
    }

    companion object {
        private const val MAX_TRIES_PER_TICK = 4
        private const val INCOMPLETE_GIVE_UP_MS = 60_000L
        private const val MAX_FILE_BYTES = 400L * 1024 * 1024
    }
}
