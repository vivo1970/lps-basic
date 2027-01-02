package local.lpsbasic.poc

import android.Manifest
import android.annotation.TargetApi
import android.content.ContentResolver
import android.content.ContentUris
import android.content.Context
import android.content.IntentSender
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.provider.MediaStore
import java.io.IOException

/**
 * "Delete photos" with ftp_server = external: the photos in a folder of the phone such as DCIM/CameraPort, where Camera
 * Port or another FTP app stores them. The files belong to the other app, so Android asks the user on the phone before
 * deleting them (MediaStore.createDeleteRequest, Android 11 and later; not before): only the settings page on the phone
 * (SettingsActivity) can delete them. The rules are PhotoCleaner's (mediaRefusal, mediaWanted).
 */
object MediaPhotos {
    /** At most this many photos in one question of Android; the page says how many are left. */
    const val MAX_PER_REQUEST = 2000

    class Item(val uri: Uri, val size: Long)

    private val collection: Uri = MediaStore.Images.Media.EXTERNAL_CONTENT_URI

    /** Why nothing can be deleted, or "". */
    fun refusal(context: Context, cfg: Config): String {
        PhotoCleaner.mediaRefusal(cfg.relativePath, Build.VERSION.SDK_INT).let { if (it.isNotEmpty()) return it }
        val permission = if (Build.VERSION.SDK_INT >= 33) Manifest.permission.READ_MEDIA_IMAGES else Manifest.permission.READ_EXTERNAL_STORAGE
        return if (Build.VERSION.SDK_INT < 23 || context.checkSelfPermission(permission) == PackageManager.PERMISSION_GRANTED) ""
        else "Live Photo Show Basic cannot see the photos in ${cfg.relativePath.trimEnd('/')} yet: start it and allow the access to the photos."
    }

    /** The photos in the folder and its sub-folders. */
    fun list(resolver: ContentResolver, cfg: Config): List<Item> {
        val base = cfg.relativePath
        val projection = arrayOf(MediaStore.MediaColumns._ID, MediaStore.MediaColumns.DISPLAY_NAME,
            MediaStore.MediaColumns.SIZE, MediaStore.MediaColumns.RELATIVE_PATH)
        val selection = "${MediaStore.MediaColumns.RELATIVE_PATH} LIKE ? ESCAPE '\\'"
        val args = arrayOf(base.replace("\\", "\\\\").replace("%", "\\%").replace("_", "\\_") + "%")
        val out = ArrayList<Item>()
        val cursor = resolver.query(collection, projection, selection, args, null) ?: throw IOException("the media library is not available")
        cursor.use {
            while (it.moveToNext()) {
                val name = it.getString(1) ?: continue
                if (!PhotoCleaner.mediaWanted(base, it.getString(3) ?: "", name, cfg.extensions)) continue
                out.add(Item(ContentUris.withAppendedId(collection, it.getLong(0)), it.getLong(2)))
            }
        }
        return out
    }

    /** Android's question to the user: delete these photos? (Android 11 and later: see PhotoCleaner.mediaRefusal) */
    @TargetApi(Build.VERSION_CODES.R)
    fun deleteRequest(resolver: ContentResolver, items: List<Item>): IntentSender =
        MediaStore.createDeleteRequest(resolver, items.map { it.uri }).intentSender
}
