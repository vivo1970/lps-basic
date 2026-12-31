package local.lpsbasic.poc

/**
 * QR codes of the start screen in coloured cards: Wi-Fi (the standard WIFI:T:WPA;S:name;P:password;; text, with
 * [Hotspot] ssid and password) and LPS Send (the built-in FTP server as ftp://user:password@address:port/ for the
 * Live Photo Show Send app) and Settings (the address of the settings page, when it answers to the network).
 * Same texts as linux/lpsbasic/startqr.py and windows/src/StartQr.cs.
 */
object StartQr {
    const val WIFI = "wifi"
    const val SEND = "send"
    const val SETTINGS = "settings"

    fun title(kind: String) = when (kind) { WIFI -> "Wi-Fi"; SETTINGS -> "Settings"; else -> "LPS Send" }

    /** Wi-Fi QR text as phone cameras read it; \ ; , : and " are escaped with a backslash. */
    fun wifiText(ssid: String, password: String): String {
        fun esc(s: String) = buildString { for (c in s) { if (c in "\\;,:\"") append('\\'); append(c) } }
        return if (password.isNotEmpty()) "WIFI:T:WPA;S:${esc(ssid)};P:${esc(password)};;" else "WIFI:T:nopass;S:${esc(ssid)};;"
    }

    /** ftp://user:password@host[:port]/ with user and password percent-encoded (RFC 3986, UTF-8). */
    fun ftpText(host: String, port: Int, user: String, password: String): String {
        var auth = percent(user)
        if (password.isNotEmpty()) auth += ":" + percent(password)
        return "ftp://$auth@$host${if (port == 21) "" else ":$port"}/"
    }

    fun percent(s: String): String = buildString {
        for (b in s.toByteArray(Charsets.UTF_8)) {
            val c = b.toInt() and 0xFF
            val ch = c.toChar()
            if (ch in 'A'..'Z' || ch in 'a'..'z' || ch in '0'..'9' || ch in "-._~") append(ch)
            else append('%').append("0123456789ABCDEF"[c shr 4]).append("0123456789ABCDEF"[c and 15])
        }
    }

    class Entry(val modules: Array<BooleanArray>, val caption: String)
    class Card(val kind: String, val title: String, val entries: List<Entry>)

    /** The card with the entries (text, caption) that fit in a QR code, or null when none fits. */
    fun card(kind: String, entries: List<Pair<String, String>>): Card? {
        val out = entries.mapNotNull { (text, caption) ->
            try { Entry(QrCode.encode(text), caption) } catch (e: IllegalArgumentException) { null }
        }
        return if (out.isEmpty()) null else Card(kind, title(kind), out)
    }
}
