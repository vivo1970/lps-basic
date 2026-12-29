package local.lpsbasic.poc

import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min

/**
 * QR code generator (ISO/IEC 18004), only what the start screen needs: byte mode, error correction level M,
 * versions 1 to 10 (up to 213 bytes). Same algorithm as windows/src/QrCode.cs and linux/lpsbasic/qr.py: all choose
 * the mask with the standard penalty rules, so they draw the same symbol for the same text.
 */
object QrCode {
    private val ECC_PER_BLOCK = intArrayOf(10, 16, 26, 18, 24, 16, 18, 22, 22, 26)
    private val BLOCKS = intArrayOf(1, 1, 1, 2, 2, 4, 4, 4, 5, 5)
    private val ALIGN = arrayOf(
        intArrayOf(), intArrayOf(6, 18), intArrayOf(6, 22), intArrayOf(6, 26), intArrayOf(6, 30), intArrayOf(6, 34),
        intArrayOf(6, 22, 38), intArrayOf(6, 24, 42), intArrayOf(6, 26, 46), intArrayOf(6, 28, 50)
    )
    const val MAX_VERSION = 10

    private fun rawModules(ver: Int): Int {
        var result = (16 * ver + 128) * ver + 64
        if (ver >= 2) {
            val n = ver / 7 + 2
            result -= (25 * n - 10) * n - 55
            if (ver >= 7) result -= 36
        }
        return result
    }

    private fun dataCodewords(ver: Int) = rawModules(ver) / 8 - ECC_PER_BLOCK[ver - 1] * BLOCKS[ver - 1]

    private fun gfMul(x: Int, y: Int): Int {
        var z = 0
        for (i in 7 downTo 0) {
            z = (z shl 1) xor ((z shr 7) * 0x11D)
            z = z xor (((y shr i) and 1) * x)
        }
        return z
    }

    private fun rsDivisor(degree: Int): IntArray {
        val result = IntArray(degree)
        result[degree - 1] = 1
        var root = 1
        for (k in 0 until degree) {
            for (j in 0 until degree) {
                result[j] = gfMul(result[j], root)
                if (j + 1 < degree) result[j] = result[j] xor result[j + 1]
            }
            root = gfMul(root, 0x02)
        }
        return result
    }

    private fun rsRemainder(data: List<Int>, divisor: IntArray): IntArray {
        val result = IntArray(divisor.size)
        for (b in data) {
            val factor = b xor result[0]
            System.arraycopy(result, 1, result, 0, result.size - 1)
            result[result.size - 1] = 0
            for (i in divisor.indices) result[i] = result[i] xor gfMul(divisor[i], factor)
        }
        return result
    }

    private fun codewords(data: ByteArray, ver: Int): List<Int> {
        val cap = dataCodewords(ver)
        val bits = ArrayList<Int>()
        fun put(value: Int, n: Int) { for (i in n - 1 downTo 0) bits.add((value shr i) and 1) }
        put(4, 4)
        put(data.size, if (ver <= 9) 8 else 16)
        for (b in data) put(b.toInt() and 0xFF, 8)
        put(0, min(4, cap * 8 - bits.size))
        put(0, (8 - bits.size % 8) % 8)
        val words = ArrayList<Int>()
        var i = 0
        while (i < bits.size) {
            var w = 0
            for (j in 0 until 8) w = (w shl 1) or bits[i + j]
            words.add(w)
            i += 8
        }
        var pad = 0xEC
        while (words.size < cap) { words.add(pad); pad = pad xor 0xEC xor 0x11 }

        val nblocks = BLOCKS[ver - 1]
        val eccLen = ECC_PER_BLOCK[ver - 1]
        val raw = rawModules(ver) / 8
        val nshort = nblocks - raw % nblocks
        val shortLen = raw / nblocks
        val divisor = rsDivisor(eccLen)
        val blocks = ArrayList<MutableList<Int>>()
        var k = 0
        for (b in 0 until nblocks) {
            val len = shortLen - eccLen + (if (b < nshort) 0 else 1)
            val dat = words.subList(k, k + len).toMutableList()
            k += len
            val ecc = rsRemainder(dat, divisor)
            if (b < nshort) dat.add(0)
            dat.addAll(ecc.toList())
            blocks.add(dat)
        }
        val result = ArrayList<Int>()
        for (c in 0 until blocks[0].size)
            for (j in blocks.indices)
                if (c != shortLen - eccLen || j >= nshort) result.add(blocks[j][c])
        return result
    }

    private class Symbol(val ver: Int) {
        val size = ver * 4 + 17
        val m = Array(size) { BooleanArray(size) }       // [y][x]
        val fn = Array(size) { BooleanArray(size) }

        private fun setFn(x: Int, y: Int, dark: Boolean) { m[y][x] = dark; fn[y][x] = true }

        fun functionPatterns() {
            val n = size
            for (i in 0 until n) { setFn(6, i, i % 2 == 0); setFn(i, 6, i % 2 == 0) }
            val centres = arrayOf(intArrayOf(3, 3), intArrayOf(n - 4, 3), intArrayOf(3, n - 4))
            for (c in centres)
                for (dy in -4..4) for (dx in -4..4) {
                    val x = c[0] + dx
                    val y = c[1] + dy
                    val d = max(abs(dx), abs(dy))
                    if (x in 0 until n && y in 0 until n) setFn(x, y, d != 2 && d != 4)
                }
            val pos = ALIGN[ver - 1]
            val last = pos.size - 1
            for (i in pos.indices) for (j in pos.indices) {
                if ((i == 0 && j == 0) || (i == 0 && j == last) || (i == last && j == 0)) continue
                for (dy in -2..2) for (dx in -2..2) setFn(pos[i] + dx, pos[j] + dy, max(abs(dx), abs(dy)) != 1)
            }
            formatBits(0)
            if (ver >= 7) {
                var rem = ver
                for (i in 0 until 12) rem = (rem shl 1) xor ((rem shr 11) * 0x1F25)
                val bits = (ver shl 12) or rem
                for (i in 0 until 18) {
                    val bit = ((bits shr i) and 1) == 1
                    val a = n - 11 + i % 3
                    val b = i / 3
                    setFn(a, b, bit)
                    setFn(b, a, bit)
                }
            }
        }

        fun formatBits(mask: Int) {
            val data = (0 shl 3) or mask      // level M = 00
            var rem = data
            for (i in 0 until 10) rem = (rem shl 1) xor ((rem shr 9) * 0x537)
            val bits = ((data shl 10) or rem) xor 0x5412
            val n = size
            fun bit(i: Int) = ((bits shr i) and 1) == 1
            for (i in 0 until 6) setFn(8, i, bit(i))
            setFn(8, 7, bit(6))
            setFn(8, 8, bit(7))
            setFn(7, 8, bit(8))
            for (i in 9 until 15) setFn(14 - i, 8, bit(i))
            for (i in 0 until 8) setFn(n - 1 - i, 8, bit(i))
            for (i in 8 until 15) setFn(8, n - 15 + i, bit(i))
            setFn(8, n - 8, true)
        }

        fun place(words: List<Int>) {
            val n = size
            var i = 0
            val total = words.size * 8
            var right = n - 1
            while (right >= 1) {
                if (right == 6) right = 5
                for (vert in 0 until n) for (j in 0 until 2) {
                    val x = right - j
                    val upward = ((right + 1) and 2) == 0
                    val y = if (upward) n - 1 - vert else vert
                    if (!fn[y][x] && i < total) {
                        m[y][x] = ((words[i shr 3] shr (7 - (i and 7))) and 1) == 1
                        i++
                    }
                }
                right -= 2
            }
        }

        fun applyMask(mask: Int) {
            for (y in 0 until size) for (x in 0 until size) {
                if (fn[y][x]) continue
                val inv = when (mask) {
                    0 -> (x + y) % 2 == 0
                    1 -> y % 2 == 0
                    2 -> x % 3 == 0
                    3 -> (x + y) % 3 == 0
                    4 -> (x / 3 + y / 2) % 2 == 0
                    5 -> x * y % 2 + x * y % 3 == 0
                    6 -> (x * y % 2 + x * y % 3) % 2 == 0
                    else -> ((x + y) % 2 + x * y % 3) % 2 == 0
                }
                if (inv) m[y][x] = !m[y][x]
            }
        }

        fun penalty(): Int {
            val n = size
            var score = 0
            val a = booleanArrayOf(true, false, true, true, true, false, true, false, false, false, false)
            for (pass in 0 until 2) for (k in 0 until n) {
                val at: (Int) -> Boolean = if (pass == 0) { i -> m[k][i] } else { i -> m[i][k] }
                var run = 1
                for (i in 1..n) {
                    if (i < n && at(i) == at(i - 1)) run++
                    else {
                        if (run >= 5) score += 3 + run - 5
                        run = 1
                    }
                }
                for (i in 0 until n - 10) {
                    var fwd = true
                    var back = true
                    for (j in 0 until 11) {
                        val v = at(i + j)
                        if (v != a[j]) fwd = false
                        if (v != a[10 - j]) back = false
                    }
                    if (fwd) score += 40
                    if (back) score += 40
                }
            }
            for (y in 0 until n - 1) for (x in 0 until n - 1) {
                val c = m[y][x]
                if (c == m[y][x + 1] && c == m[y + 1][x] && c == m[y + 1][x + 1]) score += 3
            }
            var dark = 0
            for (row in m) for (v in row) if (v) dark++
            score += abs(dark * 20 - n * n * 10) / (n * n) * 10
            return score
        }
    }

    /** The symbol of the text ([y][x], true = dark), without the quiet zone. mask -1 = the best of the 8. */
    fun encode(text: String, mask: Int = -1): Array<BooleanArray> {
        val data = text.toByteArray(Charsets.UTF_8)
        var ver = 1
        while (4 + (if (ver <= 9) 8 else 16) + 8 * data.size > dataCodewords(ver) * 8) {
            if (++ver > MAX_VERSION) throw IllegalArgumentException("text too long for a QR code up to version $MAX_VERSION")
        }
        val words = codewords(data, ver)
        var best: Symbol? = null
        var bestScore = 0
        val masks = if (mask < 0) 0..7 else mask..mask
        for (mk in masks) {
            val s = Symbol(ver)
            s.functionPatterns()
            s.place(words)
            s.applyMask(mk)
            s.formatBits(mk)
            val score = s.penalty()
            if (best == null || score < bestScore) { best = s; bestScore = score }
        }
        return best!!.m
    }
}
