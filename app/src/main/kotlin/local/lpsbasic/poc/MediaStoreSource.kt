package local.lpsbasic.poc

import android.content.ContentResolver
import android.content.ContentUris
import android.net.Uri
import android.provider.MediaStore
import java.io.IOException
import java.util.Locale

/**
 * Image files in one MediaStore folder (default DCIM/CameraPort, where Camera Port stores the FTP uploads).
 * Camera Port publishes a file through MediaStore when it is complete, and MediaStore hides files that are
 * still pending; the stability and structure checks of the [Watcher] remain as a safety net. Read-only.
 */
class MediaStoreSource(private val resolver: ContentResolver, private val cfg: Config) : CandidateSource {
    private val collection: Uri = MediaStore.Images.Media.EXTERNAL_CONTENT_URI

    override fun list(): List<Candidate> {
        val path = cfg.relativePath
        val selection: String
        val args: Array<String>
        if (cfg.includeSubfolders) {
            selection = "${MediaStore.MediaColumns.RELATIVE_PATH} LIKE ? ESCAPE '\\'"
            args = arrayOf(escapeLike(path) + "%")
        } else {
            selection = "${MediaStore.MediaColumns.RELATIVE_PATH} = ?"
            args = arrayOf(path)
        }
        val projection = arrayOf(
            MediaStore.MediaColumns._ID, MediaStore.MediaColumns.DISPLAY_NAME,
            MediaStore.MediaColumns.SIZE, MediaStore.MediaColumns.DATE_MODIFIED, MediaStore.MediaColumns.RELATIVE_PATH
        )
        val result = ArrayList<Candidate>()
        val cursor = resolver.query(collection, projection, selection, args, null)
            ?: throw IOException("the media library is not available")
        cursor.use {
            while (it.moveToNext()) {
                val name = it.getString(1) ?: continue
                val dot = name.lastIndexOf('.')
                if (dot < 0 || name.substring(dot + 1).lowercase(Locale.ROOT) !in cfg.extensions) continue
                if (cfg.includeSubfolders && !Subfolders.mediaPathAllowed(path, it.getString(4) ?: "")) continue
                val id = it.getLong(0)
                result.add(Candidate(id, name, it.getLong(2), it.getLong(3), ContentUris.withAppendedId(collection, id)))
            }
        }
        return result
    }

    override fun read(c: Candidate): ByteArray {
        val uri = c.handle as Uri
        val stream = resolver.openInputStream(uri) ?: throw IOException("cannot open ${c.name}")
        return stream.use { it.readBytes() }
    }

    override fun revisionOf(c: Candidate): String? {
        val uri = c.handle as Uri
        val projection = arrayOf(MediaStore.MediaColumns.SIZE, MediaStore.MediaColumns.DATE_MODIFIED)
        val cursor = try { resolver.query(uri, projection, null, null, null) } catch (e: Exception) { null } ?: return null
        cursor.use { return if (it.moveToFirst()) "${it.getLong(0)}|${it.getLong(1)}" else null }
    }

    private fun escapeLike(s: String) = s.replace("\\", "\\\\").replace("%", "\\%").replace("_", "\\_")
}
