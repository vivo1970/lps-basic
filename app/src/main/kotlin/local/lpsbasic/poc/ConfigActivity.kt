package local.lpsbasic.poc

import android.app.Activity
import android.app.AlertDialog
import android.graphics.Typeface
import android.os.Bundle
import android.text.InputType
import android.view.Gravity
import android.view.ViewGroup
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout

/**
 * Plain-text editor for lps-basic.ini. The same file can be edited from a PC over USB.
 * A file with errors is never saved: the errors are listed and the cursor goes to the first one.
 */
class ConfigActivity : Activity() {
    private lateinit var editor: EditText

    companion object {
        /** Errors found in the file on disk, shown when the editor opens. */
        const val EXTRA_ERRORS = "local.lpsbasic.poc.CONFIG_ERRORS"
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
            setOnClickListener { action() }
            layoutParams = LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f)
        }
        buttons.addView(button("Save") { save() })
        buttons.addView(button("Defaults") { editor.setText(DEFAULT_INI) })
        buttons.addView(button("Cancel") { finish() })
        root.addView(editor)
        root.addView(buttons)
        setContentView(root)
        title = "Live Photo Show Basic configuration  -  " + (NetworkAddresses.ipv4(this).joinToString(" ") { it.address }.ifEmpty { "no network" })
        if (savedInstanceState == null) {
            intent.getStringArrayListExtra(EXTRA_ERRORS)?.takeIf { it.isNotEmpty() }?.let {
                showErrors("The settings file has errors", "Photos are not shown until these are corrected:", it)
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
