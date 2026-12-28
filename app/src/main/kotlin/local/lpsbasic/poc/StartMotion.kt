package local.lpsbasic.poc

import kotlin.math.floor

/**
 * Movement of the start screen, against burn-in of screens that show it for a long time (OLED phones especially).
 * The logo scrolls without stopping through the band at the top: it leaves on the right and comes back on the left.
 * Below it the text moves up and down in steps (a pause, then a slow move), from one end of its space to the other
 * and back. The same numbers on Windows and the Raspberry Pi (there the QR code moves the other way).
 */
object StartMotion {
    const val LOGO_CROSS_S = 40.0   // for the logo to cross the band
    const val PAUSE_S = 8.0         // still between two moves
    const val MOVE_S = 4.0          // one move
    const val STEPS = 4             // moves from one end to the other
    private const val SEGMENT_S = PAUSE_S + MOVE_S

    /** Left edge of the logo at [t] seconds: from the middle to the right, then in again from the left. */
    fun logoX(t: Double, bandWidth: Double, logoWidth: Double): Double {
        val span = bandWidth + logoWidth
        if (span <= 0) return 0.0
        val phase = frac(0.5 + t / LOGO_CROSS_S)   // 0.5 = in the middle at the start
        return -logoWidth + phase * span
    }

    /** 0 = the text at the top of its space, 1 = at the bottom; 0.5 at the start. */
    fun verticalFraction(t: Double): Double {
        val u = t / SEGMENT_S + STEPS / 2.0        // starts in the middle, with a pause
        val k = (floor(u) % (2 * STEPS)).toInt()
        val within = frac(u) * SEGMENT_S
        val progress = if (within < PAUSE_S) 0.0 else smooth((within - PAUSE_S) / MOVE_S)
        return if (k < STEPS) (k + progress) / STEPS else 1 - (k - STEPS + progress) / STEPS
    }

    /** Top of an element of [size] in its [space]: 0 .. space - size. Taller than its space (negative range): it
     *  scrolls, so that its hidden part shows too. */
    fun offset(fraction: Double, space: Double, size: Double): Double = fraction * (space - size)

    private fun frac(x: Double) = x - floor(x)

    private fun smooth(x: Double): Double {
        val c = x.coerceIn(0.0, 1.0)
        return c * c * (3 - 2 * c)
    }
}
