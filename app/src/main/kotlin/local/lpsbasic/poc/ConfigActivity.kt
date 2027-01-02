package local.lpsbasic.poc

import android.app.Activity
import android.app.AlertDialog
import android.graphics.Typeface
import android.os.Bundle
import android.text.InputType
import android.util.Log
import android.view.Gravity
import android.view.ViewGroup
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import java.io.File

/**
 * Plain-text editor for lps-basic.ini. The same file can be edited from a PC over USB.
 * A file with errors is never saved: the errors are listed and the cursor goes to the first one.
 * "Save & Restart" saves and returns to the player, which starts again with the new settings (start screen).
 * "Delete photos" deletes the photos stored by the app (PhotoCleaner) after a confirmation.
 */
class ConfigActivity : Activity() {
    private lateinit var editor: EditText

    companion object {
        /** Errors found in the file on disk, shown when the editor opens. */
        const val EXTRA_ERRORS = "local.lpsbasic.poc.CONFIG_ERRORS"
        /** Why the settings page did not open (WebViewCheck), shown when the editor opens. */
        const val EXTRA_NOTE = "local.lpsbasic.poc.CONFIG_NOTE"
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val file = MainActivity.configFile(this)
        val root = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        editor = EditText(this).apply {
            typeface = Typeface.MONOSPACE
            textSize = 12f
            gravity = Gravity.TOP or Gravity.START
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_MULTI_LINE or InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS
            setHorizontallyScrolling(true)
            setText(try { file.readText() } catch (e: Exception) { DEFAULT_INI })
            layoutParams = LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f)
        }
        val buttons = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL }
        fun button(label: String, action: () -> Unit) = Button(this).apply {
            text = label
            isAllCaps = false          // capitals made the labels break inside words on narrow phones
            textSize = 14f
            setPadding(4, paddingTop, 4, paddingBottom)
            setOnClickListener { action() }
            layoutParams = LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f)
        }
        buttons.addView(button("Save & Restart") { save() })
        buttons.addView(button("Defaults") { editor.setText(DEFAULT_INI) })
        buttons.addView(button("Delete photos") { deletePhotos() })
        buttons.addView(button("Cancel") { finish() })
        root.addView(editor)
        root.addView(buttons)
        setContentView(root)
        title = "Live Photo Show Basic configuration  -  " + (NetworkAddresses.ipv4(this).joinToString(" ") { it.address }.ifEmpty { "no network" })
        if (savedInstanceState == null) {
            intent.getStringArrayListExtra(EXTRA_ERRORS)?.takeIf { it.isNotEmpty() }?.let {
                showErrors("The settings file has errors", "Photos are not shown until these are corrected:", it)
            }
            intent.getStringExtra(EXTRA_NOTE)?.takeIf { it.isNotEmpty() }?.let {
                message("Settings as text", it + "\n\nTo use the settings page, update Android System WebView (on Android 7 to 9: Chrome) in Google Play. " +
                    "Until then change the settings here, or open the settings page from a computer on the same network " +
                    "(its address is on the start screen).")
            }
        }
    }

    private fun showErrors(title: String, intro: String, errors: List<String>) {
        goToLine(errors.firstNotNullOfOrNull { Regex("^Line (\\d+):").find(it)?.groupValues?.get(1)?.toIntOrNull() } ?: 0)
        AlertDialog.Builder(this)
            .setTitle(title)
            .setMessage(intro + "\n\n" + errors.joinToString("\n\n"))
            .setPositiveButton("Correct", null)
            .show()
    }

    /** Puts the cursor at the start of the given 1-based line. */
    private fun goToLine(line: Int) {
        if (line <= 0) return
        val text = editor.text
        var pos = 0
        var n = 1
        while (n < line && pos < text.length) { if (text[pos] == '\n') n++; pos++ }
        editor.requestFocus()
        editor.setSelection(pos.coerceAtMost(text.length))
    }

    private fun message(title: String, text: String) {
        AlertDialog.Builder(this).setTitle(title).setMessage(text).setPositiveButton("OK", null).show()
    }

    /** The app's photo folders for the saved settings, or the reason why there is nothing to delete. */
    private fun photoFolders(): Pair<List<File>, String> {
        val errors = ArrayList<String>()
        val cfg = try { Config.parse(MainActivity.configFile(this).readText(), errors) } catch (e: Exception) { null }
        if (cfg == null || errors.isNotEmpty()) return emptyList<File>() to "The saved settings file has errors: correct them and save first."
        return when (cfg.sourceMode) {
            SourceMode.BUILTIN_FTP -> listOf(MainActivity.receivedFolder(this)) to ""
            SourceMode.REMOTE_FTP -> listOf(MainActivity.remoteCache(this)) to ""
            SourceMode.MEDIA_FOLDER -> emptyList<File>() to "The photos are in ${cfg.relativePath.trimEnd('/')}, the folder of the other " +
                "FTP app (ftp_server = external, for example Camera Port): the settings page deletes them, after Android's question. " +
                "Here, delete them with that app or in the Gallery."
        }
    }

    private fun deletePhotos() {
        val extensions = try {
            Config.parse(MainActivity.configFile(this).readText(), ArrayList()).extensions
        } catch (e: Exception) { Config().extensions }
        Thread {
            val (folders, note) = photoFolders()
            val found = PhotoCleaner.count(folders, extensions)
            runOnUiThread {
                if (isFinishing) return@runOnUiThread
                val where = folders.joinToString(", ") { it.path }
                when {
                    note.isNotEmpty() -> message("Delete photos", note)
                    found.count == 0 -> message("Delete photos", "No photos to delete in $where.")
                    else -> AlertDialog.Builder(this)
                        .setTitle("Delete photos")
                        .setMessage("Delete ${found.count} photo${if (found.count == 1) "" else "s"} (${PhotoCleaner.sizeText(found.bytes)}) " +
                            "in $where?\n\nThey cannot be recovered. The photo on the display stays until the next one arrives.")
                        .setPositiveButton("Delete") { _, _ ->
                            Thread {
                                val text = try {
                                    val r = PhotoCleaner.delete(folders, extensions)
                                    val failed = if (r.failed > 0) " ${r.failed} could not be deleted." else ""
                                    "${r.count} photo${if (r.count == 1) "" else "s"} deleted, ${PhotoCleaner.sizeText(r.bytes)} freed.$failed"
                                } catch (e: Exception) { "Photos not deleted: $e" }
                                Log.i("LPS", "Delete photos in $where: $text")
                                runOnUiThread { if (!isFinishing && !isDestroyed) message("Delete photos", text) }
                            }.start()
                        }
                        .setNegativeButton("Cancel", null)
                        .show()
                }
            }
        }.start()
    }

    private fun save() {
        val text = editor.text.toString()
        val errors = ArrayList<String>()
        Config.parse(text, errors)
        if (errors.isNotEmpty()) {
            showErrors("Not saved", "Correct ${if (errors.size == 1) "this error" else "these ${errors.size} errors"} first:", errors)
            return
        }
        try {
            MainActivity.configFile(this).writeText(text)
        } catch (e: Exception) {
            AlertDialog.Builder(this).setTitle("Cannot save").setMessage(e.toString()).setPositiveButton("OK", null).show()
            return
        }
        finish()
    }
}
