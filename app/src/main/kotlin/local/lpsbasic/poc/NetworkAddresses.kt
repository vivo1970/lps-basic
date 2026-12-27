package local.lpsbasic.poc

import android.content.Context
import android.net.ConnectivityManager
import android.util.Log
import java.net.Inet4Address
import java.net.NetworkInterface

/** IPv4 addresses of this phone, so the camera can be pointed at the FTP server (Camera Port). */
object NetworkAddresses {
    private const val TAG = "LPS"

    class Entry(val label: String, val address: String)

    /**
     * Addresses of the networks the phone is connected to (ConnectivityManager, supported on Android 11+),
     * plus any interface the system lets us enumerate directly (e.g. the hotspot interface when the phone is the access point).
     */
    @Suppress("DEPRECATION")
    fun ipv4(context: Context): List<Entry> {
        val result = LinkedHashMap<String, Entry>()
        val connected = HashSet<String>() // interfaces of networks the phone is a client of
        try {
            val cm = context.getSystemService(Context.CONNECTIVITY_SERVICE) as ConnectivityManager
            for (network in cm.allNetworks) {
                val lp = cm.getLinkProperties(network) ?: continue
                val name = (lp.interfaceName ?: "").lowercase()
                if (skip(name)) continue
                connected.add(name)
                for (la in lp.linkAddresses) {
                    val a = la.address
                    if (a is Inet4Address && !a.isLoopbackAddress && !a.isLinkLocalAddress)
                        a.hostAddress?.let { result[it] = Entry(label(name), it) }
                }
            }
        } catch (e: Exception) {
            Log.w(TAG, "ConnectivityManager addresses unavailable: $e")
        }
        val seen = StringBuilder()
        try {
            val interfaces = NetworkInterface.getNetworkInterfaces()
            if (interfaces == null) seen.append("null")
            else for (nif in interfaces.toList()) {
                val name = nif.name.lowercase()
                val addrs = nif.inetAddresses.toList()
                seen.append(name).append(addrs.map { it.hostAddress }).append(' ')
                if (nif.isLoopback || skip(name)) continue
                for (addr in addrs)
                    if (addr is Inet4Address && !addr.isLoopbackAddress && !addr.isLinkLocalAddress)
                        addr.hostAddress?.let {
                            // a Wi-Fi interface that is not a connected network is the phone's own access point
                            val l = if (name !in connected && (name.startsWith("wlan") || name.startsWith("softap"))) "hotspot" else label(name)
                            if (it !in result) result[it] = Entry(l, it)
                        }
            }
        } catch (e: Exception) {
            seen.append("error: $e")
        }
        val summary = "addresses ${result.values.map { it.address + "/" + it.label }}; interfaces: $seen"
        if (summary != lastSummary) { lastSummary = summary; Log.i(TAG, summary) }
        return result.values.toList()
    }

    @Volatile private var lastSummary = ""

    private fun skip(name: String) = name.startsWith("rmnet") || name.startsWith("ccmni") || name.startsWith("tun") ||
        name.startsWith("dummy") || name.startsWith("p2p") || name.startsWith("v4-") || name == "lo"

    private fun label(name: String) = when {
        name.startsWith("ap") || name.startsWith("swlan") || name.startsWith("softap") -> "hotspot"
        name.startsWith("wlan") -> "Wi-Fi"
        name.startsWith("eth") -> "Ethernet"
        name.startsWith("rndis") || name.startsWith("usb") -> "USB"
        name.isEmpty() -> "network"
        else -> name
    }

    /** Text block for the start screen. Port and credentials are fixed in the FTP server and not shown. */
    fun describe(context: Context): String {
        val list = ipv4(context)
        if (list.isEmpty()) return "No network address. Turn on Wi-Fi or the hotspot."
        return "Phone address (FTP server):\n" + list.joinToString("\n") { "${it.address}   (${it.label})" }
    }
}
