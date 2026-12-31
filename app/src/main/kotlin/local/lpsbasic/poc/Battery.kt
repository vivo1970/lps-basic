package local.lpsbasic.poc

/**
 * The battery of the phone while it shows the photos (no Android classes: checked on the host, see LogicChecks).
 * While it charges (or is full) all is well. While it runs down, two levels of [Battery] warn in time to connect the
 * charger: page_warning on the settings page (like the low free space), screen_warning also on the screen, in a
 * blinking box (BatteryAlertSchedule) with the state of the battery and what to do. BatteryWatch (Android) reads it.
 */
data class BatteryReading(
    val level: Int,           // percent, 0 - 100
    val plugged: Boolean,     // a charger or a USB port is connected
    val charging: Boolean,    // Android says: charging
    val full: Boolean,        // Android says: full
    val hot: Boolean,         // too hot (charging may stop)
) {
    /** Running down: not charging and not full, with or without a charger connected. */
    val discharging: Boolean get() = !charging && !full
}

object BatteryAdvice {
    /** Warning on the settings page: running down at page_warning percent or below. */
    fun pageLow(r: BatteryReading, cfg: Config) = r.discharging && cfg.batteryPageWarning > 0 && r.level <= cfg.batteryPageWarning

    /** Warning on the screen too: running down at screen_warning percent or below. */
    fun screenLow(r: BatteryReading, cfg: Config) = r.discharging && cfg.batteryScreenWarning > 0 && r.level <= cfg.batteryScreenWarning

    /** One line: the level and what the battery does, for example "Battery 14%, running down: about 40 minutes left." */
    fun state(r: BatteryReading, minutesLeft: Int?): String {
        val left = minutesLeft?.let { if (it >= 90) " about ${(it + 30) / 60} hours left" else if (it <= 1) " about 1 minute left" else " about $it minutes left" }
        return when {
            r.full -> "Battery ${r.level}%, full."
            r.charging -> "Battery ${r.level}%, charging."
            r.plugged -> "Battery ${r.level}%, running down although a charger is connected: it gives less power than the phone uses." +
                (left?.let { "\nAt this pace:$it." } ?: "")
            else -> "Battery ${r.level}%, running down" + (left?.let { ":$it." } ?: ".")
        }
    }

    /** What to do, one advice per line (empty while it charges). */
    fun advice(r: BatteryReading): List<String> {
        if (!r.discharging) return emptyList()
        val list = ArrayList<String>()
        if (!r.plugged) {
            list += "Connect the charger to the phone (a wall charger of at least 15 W, 2 A, with its own cable)."
        } else {
            list += "Use a stronger charger: a wall charger of at least 15 W (2 A), not a computer's USB port or a weak power bank."
            list += "Use a short, good cable, and check that the plug is fully in."
        }
        if (r.hot) list += "The phone is hot, and a hot battery charges slowly or not at all: keep it out of the sun, away from lamps and heat, without a cover."
        list += "Lower the screen brightness: the screen uses most of the power."
        list += "When the battery is empty, the phone turns off and the photos stop."
        return list
    }

    /** /api/battery: the reading, the warning levels and the texts of the settings page. */
    fun report(r: BatteryReading?, minutesLeft: Int?, cfg: Config): Map<String, Any?> {
        if (r == null) return mapOf("error" to "the battery cannot be read", "page_warning" to cfg.batteryPageWarning, "screen_warning" to cfg.batteryScreenWarning)
        return linkedMapOf(
            "level" to r.level, "plugged" to r.plugged, "charging" to r.charging, "full" to r.full, "hot" to r.hot,
            "discharging" to r.discharging, "minutes_left" to minutesLeft,
            "page_warning" to cfg.batteryPageWarning, "screen_warning" to cfg.batteryScreenWarning,
            "low" to pageLow(r, cfg), "screen_low" to screenLow(r, cfg),
            "state" to state(r, minutesLeft), "advice" to advice(r),
        )
    }
}

/**
 * The time left, from how fast the level went down in the last hour (the level only changes 1% at a time, so it needs
 * a fall of at least 2% over at least 5 minutes). Starts again whenever the battery charges.
 */
class BatteryEstimate {
    private val samples = ArrayDeque<Pair<Long, Int>>()     // (time ms, level) while running down

    @Synchronized
    fun add(r: BatteryReading, nowMs: Long) {
        if (!r.discharging) { samples.clear(); return }
        if (samples.isNotEmpty() && samples.last().second < r.level) samples.clear()     // went up: charged meanwhile
        if (samples.isEmpty() || samples.last().second != r.level) samples.addLast(nowMs to r.level)
        while (samples.size > 2 && nowMs - samples.first().first > WINDOW_MS) samples.removeFirst()
    }

    @Synchronized
    fun minutesLeft(nowMs: Long): Int? {
        if (samples.size < 2) return null
        val (t0, l0) = samples.first()
        val (t1, l1) = samples.last()
        val drop = l0 - l1
        val ms = maxOf(nowMs, t1) - t0
        if (drop < 2 || ms < 5 * 60_000L) return null
        return (l1 * ms / drop / 60_000L).toInt()
    }

    companion object { const val WINDOW_MS = 60 * 60_000L }
}

/**
 * When the box on the screen shows: for SHOW_MS (time to notice it, come closer and read), then hidden for HIDE_MS so
 * that the photos are seen again, and so on while the battery stays low. It shows again at once when the level falls
 * another 5%, and stays on at 5% or below. Inside SHOW_MS it blinks (blinkOn), the text always readable.
 */
class BatteryAlertSchedule {
    private var since = -1L
    private var levelAtStart = 0

    fun visible(low: Boolean, level: Int, nowMs: Long): Boolean {
        if (!low) { since = -1L; return false }
        if (since < 0 || level <= levelAtStart - 5) { since = nowMs; levelAtStart = level }
        if (level <= CRITICAL) return true
        return (nowMs - since) % (SHOW_MS + HIDE_MS) < SHOW_MS
    }

    companion object {
        const val SHOW_MS = 60_000L
        const val HIDE_MS = 120_000L
        const val BLINK_MS = 700L
        const val CRITICAL = 5

        /** The strong colour of the blink, or the dark one. */
        fun blinkOn(nowMs: Long) = (nowMs / BLINK_MS) % 2 == 0L
    }
}
