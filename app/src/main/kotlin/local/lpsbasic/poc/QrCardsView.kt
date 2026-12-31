package local.lpsbasic.poc

import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Path
import android.graphics.RectF
import android.graphics.Typeface
import android.view.View
import kotlin.math.floor
import kotlin.math.max

/**
 * The QR cards of the start screen (StartQr) in a row, centred, on more lines when they do not fit: each card has
 * its title on a band of its colour (Wi-Fi blue, LPS Send green), the QR codes side by side (black on white with the
 * 4-module quiet zone that phones need), the caption of each below it, a frame around. Same look as the Raspberry Pi
 * and Windows editions.
 */
class QrCardsView(context: Context) : View(context) {
    var cards: List<StartQr.Card> = emptyList()
        private set
    private var side = 0f                  // QR code side in pixels (with the quiet zone)
    private var textPx = 40f               // the size the card titles and captions are made from, in pixels
    private var sideScale = 1f
    private var maxW = 0f
    private val titlePaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        color = Color.WHITE; typeface = Typeface.DEFAULT_BOLD; textAlign = Paint.Align.CENTER
    }
    private val captionPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply { textAlign = Paint.Align.CENTER }
    private val fill = Paint()
    private val stroke = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE }

    private class Placed(val card: StartQr.Card, val x: Float, val y: Float, val w: Float, val h: Float)
    private var placed: List<Placed> = emptyList()
    private var rowW = 0f
    private var rowH = 0f

    val gap: Float get() = max(12f, side / 6)

    /** Width and height of the cards as laid out by [show]. */
    val rowWidth: Float get() = rowW
    val rowHeight: Float get() = rowH

    /**
     * Shows the cards with the largest QR codes from [maxSide] down to [minSide] that fit in maxWidth and maxHeight;
     * below that the text scrolls in its band. [cardTextPx]: the size the titles and captions are made from, clamped
     * by the QR side divided by [fontSideScale] (the QR codes smaller than on the Raspberry Pi, the card text as there).
     */
    fun show(list: List<StartQr.Card>, cardTextPx: Float, maxWidth: Float, maxHeight: Float, minSide: Float, maxSide: Float,
             fontSideScale: Float = 1f) {
        cards = list
        textPx = cardTextPx
        sideScale = fontSideScale
        maxW = maxWidth
        if (list.isEmpty()) { placed = emptyList(); rowW = 0f; rowH = 0f; requestLayout(); invalidate(); return }
        val nMax = list.maxOf { c -> c.entries.maxOf { it.modules.size + 8 } }
        val lo = max(2f * nMax, minSide)
        var s = max(lo, maxSide)
        while (true) {
            side = s
            arrange()
            if ((rowH <= maxHeight && rowW <= maxW) || s <= lo) break
            s = max(lo, floor(s * 0.93f))
        }
        requestLayout()
        invalidate()
    }

    private fun pad() = max(6f, floor(side / 14))

    /** Title and captions: larger than the text, but in proportion to the QR codes (phones have large text). */
    private fun fonts() {
        titlePaint.textSize = minOf(textPx * 1.6f, side / sideScale * 0.2f)
        captionPaint.textSize = minOf(textPx * 1.15f, side / sideScale * 0.13f)
    }

    private fun cardSize(c: StartQr.Card): Pair<Float, Float> {
        val pad = pad()
        fonts()
        val cols = c.entries.map { max(side, captionPaint.measureText(it.caption)) }
        val inner = cols.sum() + pad * (cols.size - 1)
        val w = max(inner, titlePaint.measureText(c.title)) + 2 * pad
        val headH = titlePaint.fontSpacing + pad / 2
        val capH = if (c.entries.any { it.caption.isNotEmpty() }) pad / 2 + captionPaint.fontSpacing else 0f
        return w to headH + pad + side + capH + pad
    }

    private fun arrange() {
        val sizes = cards.map { cardSize(it) }
        val lines = ArrayList<MutableList<Int>>()
        var cur = ArrayList<Int>()
        var curW = 0f
        for ((i, s) in sizes.withIndex()) {
            if (cur.isNotEmpty() && curW + gap + s.first > maxW) { lines.add(cur); cur = ArrayList(); curW = 0f }
            curW += (if (cur.isEmpty()) 0f else gap) + s.first
            cur.add(i)
        }
        lines.add(cur)
        val out = ArrayList<Placed>()
        var y = 0f
        rowW = 0f
        val widths = lines.map { ln -> ln.sumOf { sizes[it].first.toDouble() }.toFloat() + gap * (ln.size - 1) }
        val totalW = widths.maxOrNull() ?: 0f
        for ((li, ln) in lines.withIndex()) {
            val lh = ln.maxOf { sizes[it].second }
            var x = (totalW - widths[li]) / 2
            for (i in ln) {
                out.add(Placed(cards[i], x, y + (lh - sizes[i].second) / 2, sizes[i].first, sizes[i].second))
                x += sizes[i].first + gap
            }
            y += lh + gap
        }
        placed = out
        rowW = totalW
        rowH = y - gap
    }

    override fun onMeasure(widthMeasureSpec: Int, heightMeasureSpec: Int) {
        setMeasuredDimension(MeasureSpec.getSize(widthMeasureSpec), rowH.toInt() + 1)
    }

    override fun onDraw(canvas: Canvas) {
        val ox = (width - rowW) / 2
        val pad = pad()
        fonts()
        stroke.strokeWidth = max(2f, side / 60)
        for (p in placed) {
            val color = when (p.card.kind) {
                StartQr.WIFI -> Color.rgb(47, 128, 237)
                StartQr.SETTINGS -> Color.rgb(242, 153, 74)
                else -> Color.rgb(39, 174, 96)
            }
            val x = ox + p.x
            val headH = titlePaint.fontSpacing + pad / 2
            fill.color = color
            val head = Path().apply {
                addRoundRect(RectF(x, p.y, x + p.w, p.y + headH), floatArrayOf(pad, pad, pad, pad, 0f, 0f, 0f, 0f), Path.Direction.CW)
            }
            canvas.drawPath(head, fill)
            stroke.color = color
            val half = stroke.strokeWidth / 2
            canvas.drawRoundRect(RectF(x + half, p.y + half, x + p.w - half, p.y + p.h - half), pad, pad, stroke)
            canvas.drawText(p.card.title, x + p.w / 2, p.y + pad / 4 - titlePaint.ascent(), titlePaint)
            captionPaint.color = color
            val cols = p.card.entries.map { max(side, captionPaint.measureText(it.caption)) }
            val inner = cols.sum() + pad * (cols.size - 1)
            var cx = x + (p.w - inner) / 2
            val qy = p.y + headH + pad
            for ((e, cw) in p.card.entries.zip(cols)) {
                val n = e.modules.size + 8
                val scale = max(1f, floor(side / n))
                val q = n * scale
                val qx = cx + (cw - q) / 2
                val qTop = qy + (side - q) / 2
                fill.color = Color.WHITE
                canvas.drawRect(qx, qTop, qx + q, qTop + q, fill)
                fill.color = Color.BLACK
                for ((ry, row) in e.modules.withIndex()) for ((rx, dark) in row.withIndex())
                    if (dark) canvas.drawRect(qx + (rx + 4) * scale, qTop + (ry + 4) * scale, qx + (rx + 5) * scale, qTop + (ry + 5) * scale, fill)
                if (e.caption.isNotEmpty())
                    canvas.drawText(e.caption, cx + cw / 2, qy + side + pad / 2 - captionPaint.ascent(), captionPaint)
                cx += cw + pad
            }
        }
    }
}
