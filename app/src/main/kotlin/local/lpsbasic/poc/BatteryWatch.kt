package local.lpsbasic.poc

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.BatteryManager
import android.os.SystemClock

/**
 * The battery of the phone (Battery.kt): the last reading from Android's battery broadcast, sent at every change,
 * and the time left estimated from it. Started once for the app; read by the screen (MainActivity) and the settings
 * page (SettingsServer).
 */
object BatteryWatch {
    @Volatile var reading: BatteryReading? = null
        private set
    private val estimate = BatteryEstimate()
    private var started = false

    private val receiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) = update(intent)
    }

    @Synchronized
    fun start(context: Context) {
        if (started) return
        started = true
        // a sticky broadcast: the current state comes back at once, then every change
        context.applicationContext.registerReceiver(receiver, IntentFilter(Intent.ACTION_BATTERY_CHANGED))?.let { update(it) }
    }

    fun minutesLeft(): Int? = estimate.minutesLeft(SystemClock.elapsedRealtime())

    private fun update(i: Intent) {
        val level = i.getIntExtra(BatteryManager.EXTRA_LEVEL, -1)
        val scale = i.getIntExtra(BatteryManager.EXTRA_SCALE, 100).takeIf { it > 0 } ?: 100
        if (level < 0) return
        val status = i.getIntExtra(BatteryManager.EXTRA_STATUS, BatteryManager.BATTERY_STATUS_UNKNOWN)
        val r = BatteryReading(
            level = (level * 100 / scale).coerceIn(0, 100),
            plugged = i.getIntExtra(BatteryManager.EXTRA_PLUGGED, 0) != 0,
            charging = status == BatteryManager.BATTERY_STATUS_CHARGING,
            full = status == BatteryManager.BATTERY_STATUS_FULL,
            hot = i.getIntExtra(BatteryManager.EXTRA_HEALTH, 0) == BatteryManager.BATTERY_HEALTH_OVERHEAT ||
                i.getIntExtra(BatteryManager.EXTRA_TEMPERATURE, 0) >= 450,     // tenths of a degree: 45 °C
        )
        reading = r
        estimate.add(r, SystemClock.elapsedRealtime())
    }
}
