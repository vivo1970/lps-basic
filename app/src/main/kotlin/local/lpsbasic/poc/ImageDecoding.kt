package local.lpsbasic.poc

import android.graphics.Bitmap
import android.graphics.ImageDecoder
import java.nio.ByteBuffer
import kotlin.math.max

object ImageDecoding {
    /**
     * Decodes validated JPEG/HEIC bytes. ImageDecoder applies the EXIF orientation itself, so the returned
     * bitmap is upright and must not be rotated again. Partial images are rejected, never shown.
     * With [Config.scaleToScreen], large photos are subsampled (power of two) to no less than the screen size.
     */
    fun decode(data: ByteArray, cfg: Config, screenLongSide: Int): Bitmap {
        val source = ImageDecoder.createSource(ByteBuffer.wrap(data))
        return ImageDecoder.decodeBitmap(source) { decoder, info, _ ->
            val w = info.size.width
            val h = info.size.height
            if (w <= 0 || h <= 0) throw RejectedException("invalid image dimensions")
            if (w.toDouble() * h > cfg.maxMegapixels * 1_000_000.0)
                throw RejectedException("image has %.1f Mpx, limit is %.0f Mpx".format(w.toDouble() * h / 1e6, cfg.maxMegapixels))
            decoder.setOnPartialImageListener { false }
            if (cfg.scaleToScreen && screenLongSide >= 64) {
                var sample = 1
                while (max(w, h) / (sample * 2) >= screenLongSide) sample *= 2
                if (sample > 1) decoder.setTargetSampleSize(sample)
            }
        }
    }
}
