package local.lpsbasic.poc

import java.io.File
import java.util.Locale

/**
 * "Delete photos": deletes the photo files in the app's own folders (the photos received by the built-in FTP server,
 * the cache of the photos downloaded from another FTP server). Same rules as linux/lpsbasic/photos.py and
 * windows/src/Photos.cs: only photo files (the extensions of [Source] plus common photo and RAW types, and temporary
 * files of uploads that ended long ago), also in sub-folders; empty sub-folders are removed afterwards; other files
 * are kept. Plain Java file API (no Android classes).
 */
object PhotoCleaner {
    val PHOTO_EXTENSIONS = setOf(
        "jpg", "jpeg", "jpe", "heic", "heif", "hif", "png", "tif", "tiff", "webp",
        // RAW files that cameras often send together with the JPEG
        "nef", "nrw", "cr2", "cr3", "crw", "arw", "srf", "sr2", "raf", "rw2", "rwl", "orf", "dng", "pef", "srw",
        "x3f", "3fr", "iiq", "erf", "mos", "mrw", "kdc"
    )
    private val TEMP_SUFFIXES = listOf(RemoteSource.TEMP_SUFFIX, FtpServer.TEMP_SUFFIX)
    private const val TEMP_MIN_AGE_MS = 120_000L    // a temporary file this recent may still be an upload in progress
    private const val MAX_DEPTH = 8

    /** count = photos found (count) or deleted (delete); failed = photos that could not be deleted. */
    class Result(val count: Int, val bytes: Long, val failed: Int)

    fun count(folders: List<File>, extensions: List<String>): Result {
        val files = folders.flatMap { photoFiles(it, extensions) }
        return Result(files.size, files.sumOf { it.length() }, 0)
    }

    fun delete(folders: List<File>, extensions: List<String>): Result {
        var deleted = 0
        var bytes = 0L
        var failed = 0
        for (folder in folders) {
            for (f in photoFiles(folder, extensions)) {
                val size = f.length()
                if (f.delete()) { deleted++; bytes += size } else failed++
            }
            removeEmptySubfolders(folder, true)
        }
        return Result(deleted, bytes, failed)
    }

    private fun photoFiles(folder: File, extensions: List<String>): List<File> {
        val exts = PHOTO_EXTENSIONS + extensions.map { it.lowercase(Locale.ROOT) }
        val now = System.currentTimeMillis()
        val out = ArrayList<File>()
        fun walk(dir: File, depth: Int) {
            for (f in dir.listFiles() ?: return) {
                if (isLink(f)) continue
                if (f.isDirectory) { if (depth < MAX_DEPTH) walk(f, depth + 1); continue }
                if (!f.isFile) continue
                val name = f.name.lowercase(Locale.ROOT)
                val photo = if (TEMP_SUFFIXES.any { name.endsWith(it) }) now - f.lastModified() >= TEMP_MIN_AGE_MS
                            else name.substringAfterLast('.', "").let { it.isNotEmpty() && it in exts }
                if (photo) out.add(f)
            }
        }
        if (folder.isDirectory) walk(folder, 0)
        return out
    }

    private fun isLink(f: File): Boolean = try { java.nio.file.Files.isSymbolicLink(f.toPath()) } catch (e: Exception) { false }

    private fun removeEmptySubfolders(dir: File, isRoot: Boolean) {
        for (d in dir.listFiles() ?: return) if (d.isDirectory && !isLink(d)) removeEmptySubfolders(d, false)
        if (!isRoot && (dir.list()?.isEmpty() == true)) dir.delete()
    }

    fun sizeText(n: Long): String = when {
        n >= 1024L * 1024 * 1024 -> String.format(Locale.ROOT, "%.1f GB", n / (1024.0 * 1024 * 1024))
        n >= 1024L * 1024 -> String.format(Locale.ROOT, "%.1f MB", n / (1024.0 * 1024))
        else -> "${(n + 1023) / 1024} KB"
    }
}
