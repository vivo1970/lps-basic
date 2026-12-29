package local.lpsbasic.poc

import kotlin.math.floor
import kotlin.math.max

/**
 * The sizes of the start screen, in proportion to the short side of the screen as on Windows and the Raspberry Pi:
 * the same look from 1280 x 720 up, also turned. [MIN_SCREEN_SIDE] is the smallest screen for a photo show.
 */
object StartLayout {
    /** 720 pixels on the short side (1280 x 720, or 720 x 1280 turned); a smaller screen still works, with a notice. */
    const val MIN_SCREEN_SIDE = 720

    /** The start screen of a phone or tablet: the text half again as large as on the Raspberry Pi (it is read in the
     *  hand or on a small screen), the QR codes a quarter smaller (the card titles and captions as there). */
    const val TEXT_SCALE = 1.5f
    const val QR_SCALE = 0.75f

    /** The smallest and the largest QR code side (with the quiet zone) in pixels: a fifth and a third of the short side
     *  as on the Raspberry Pi, times [QR_SCALE]. */
    fun qrSides(screenMin: Float): Pair<Float, Float> =
        floor(screenMin / 5 * QR_SCALE) to floor(screenMin / 3 * QR_SCALE)

    /** In pixels: text size, logo height, edge (space around the logo and the contact line), side margin of the text
     *  and of the cards, room kept free for the up and down movement, and the height of the logo band. */
    class Sizes(val text: Float, val logo: Float, val edge: Float, val margin: Float, val room: Float) {
        val logoBand: Float get() = logo + edge * 1.5f
    }

    fun sizes(screenMin: Float, minTextPx: Float = 14f): Sizes {
        val edge = max(16f, floor(screenMin / 30))
        return Sizes(
            text = max(minTextPx, floor(screenMin / 36)),
            logo = max(48f, floor(screenMin / 7)),
            edge = edge,
            margin = max(20f, floor(screenMin / 30)),
            room = floor(screenMin / 20),
        )
    }

    /** The notice for a screen smaller than [MIN_SCREEN_SIDE] pixels; "" when it is large enough (or not known yet). */
    fun screenNotice(width: Int, height: Int): String {
        if (width <= 0 || height <= 0 || minOf(width, height) >= MIN_SCREEN_SIDE) return ""
        return "The screen is $width x $height: Live Photo Show Basic needs at least $MIN_SCREEN_SIDE pixels on the short side " +
            "(1280 x 720 or larger); the start screen may not fit."
    }
}
