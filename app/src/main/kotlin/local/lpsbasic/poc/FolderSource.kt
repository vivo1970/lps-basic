package local.lpsbasic.poc

import java.io.File
import java.io.IOException
import java.util.Locale

/**
 * Image files in a folder of the app's own storage: the photos received by the built-in FTP server, or the cache of
 * photos downloaded from another FTP server. Names starting with "." are skipped (uploads and downloads in
 * progress use hidden temporary names). Each new path gets the next id, in the order of the files' modification
 * times, so the newest arrival has the highest id. Plain Java file API: no permission needed.
 */
class FolderSource(private val root: File, private val cfg: Config) : CandidateSource {
    private val ids = HashMap<String, Long>()
    private var nextId = 1L

    @Synchronized
    override fun list(): List<Candidate> {
        if (!root.isDirectory) throw IOException("folder ${root.path} not found")
        val files = ArrayList<File>()
        collect(root, 0, files)
        val result = ArrayList<Candidate>()
        val present = HashSet<String>()
        // new files get their ids oldest first, so the receive order is kept
        val newOnes = files.filter { it.path !in ids }.sortedWith(compareBy<File>({ it.lastModified() }, { it.name }))
        for (f in newOnes) ids[f.path] = nextId++
        for (f in files) {
            present.add(f.path)
            result.add(Candidate(ids[f.path]!!, f.name, f.length(), f.lastModified(), f))
        }
        ids.keys.retainAll(present)
        return result
    }

    private fun collect(dir: File, depth: Int, out: MutableList<File>) {
        val entries = dir.listFiles() ?: throw IOException("folder ${dir.path} cannot be read")
        for (f in entries) {
            if (f.name.startsWith(".")) continue
            if (f.isDirectory) {
                if (cfg.includeSubfolders && depth < Subfolders.MAX_DEPTH) {
                    try { collect(f, depth + 1, out) } catch (e: IOException) { }   // a sub-folder that cannot be read
                }
                continue
            }
            val dot = f.name.lastIndexOf('.')
            if (dot < 0 || f.name.substring(dot + 1).lowercase(Locale.ROOT) !in cfg.extensions) continue
            out.add(f)
        }
    }

    override fun read(c: Candidate): ByteArray = (c.handle as File).readBytes()

    override fun revisionOf(c: Candidate): String? {
        val f = c.handle as File
        return if (f.isFile) "${f.length()}|${f.lastModified()}" else null
    }
}

/** include_subfolders: the same limits for every photo source (as on Windows and Linux). */
object Subfolders {
    /** How many levels below the photo folder are watched. */
    const val MAX_DEPTH = 8

    /** MediaStore: is a file in [relativePath] (for example "DCIM/CameraPort/2026-12-28/") inside [base]
     *  ("DCIM/CameraPort/"), at most [MAX_DEPTH] levels down and not in a folder whose name starts with "."? */
    fun mediaPathAllowed(base: String, relativePath: String): Boolean {
        if (!relativePath.startsWith(base, ignoreCase = true)) return false
        val rest = relativePath.substring(base.length).trim('/')
        if (rest.isEmpty()) return true
        val parts = rest.split('/')
        return parts.size <= MAX_DEPTH && parts.none { it.startsWith(".") }
    }

    /** Before Android 10 there is no RELATIVE_PATH column: the same value from the file path [data] under the shared storage [root]
     *  ("/storage/emulated/0/DCIM/CameraPort/a.jpg" -> "DCIM/CameraPort/"), or null when the file is not under it. */
    fun relativePathOf(data: String, root: String): String? {
        val r = root.trimEnd('/') + "/"
        if (!data.startsWith(r)) return null
        val rest = data.substring(r.length)
        val slash = rest.lastIndexOf('/')
        return if (slash < 0) "" else rest.substring(0, slash + 1)
    }
}
