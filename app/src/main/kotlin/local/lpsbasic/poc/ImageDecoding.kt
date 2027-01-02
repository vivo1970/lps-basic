package local.lpsbasic.poc

import android.annotation.TargetApi
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.ImageDecoder
import android.graphics.Matrix
import android.os.Build
import java.nio.ByteBuffer
import kotlin.math.max

object ImageDecoding {
    /**
     * Decodes validated JPEG/HEIC bytes into an upright bitmap (the EXIF orientation applied, never to be rotated
     * again). Partial images are rejected, never shown. With [Config.scaleToScreen], large photos are subsampled
     * (power of two) to no less than the screen size. Android 9 and later: ImageDecoder; before: BitmapFactory.
     */
    fun decode(data: ByteArray, cfg: Config, screenLongSide: Int): Bitmap =
        if (Build.VERSION.SDK_INT >= 28) decodeModern(data, cfg, screenLongSide) else decodeLegacy(data, cfg, screenLongSide)

    private fun checkSize(w: Int, h: Int, cfg: Config) {
        if (w <= 0 || h <= 0) throw RejectedException("invalid image dimensions")
        if (w.toDouble() * h > cfg.maxMegapixels * 1_000_000.0)
            throw RejectedException("image has %.1f Mpx, limit is %.0f Mpx".format(w.toDouble() * h / 1e6, cfg.maxMegapixels))
    }

    private fun sampleSize(w: Int, h: Int, cfg: Config, screenLongSide: Int): Int {
        var sample = 1
        if (cfg.scaleToScreen && screenLongSide >= 64) while (max(w, h) / (sample * 2) >= screenLongSide) sample *= 2
        return sample
    }

    @TargetApi(28)
    private fun decodeModern(data: ByteArray, cfg: Config, screenLongSide: Int): Bitmap {
        val source = ImageDecoder.createSource(ByteBuffer.wrap(data))
        return ImageDecoder.decodeBitmap(source) { decoder, info, _ ->
            val w = info.size.width
            val h = info.size.height
            checkSize(w, h, cfg)
            decoder.setOnPartialImageListener { false }
            val sample = sampleSize(w, h, cfg, screenLongSide)
            if (sample > 1) decoder.setTargetSampleSize(sample)
        }
    }

    /** Android 5 to 8: BitmapFactory, which does not apply the EXIF orientation and does not read HEIC. The file is
     *  complete (ImageValidation). With little memory (old tablets), the photo is decoded smaller. */
    private fun decodeLegacy(data: ByteArray, cfg: Config, screenLongSide: Int): Bitmap {
        if (ImageValidation.validate(data).kind == ImageKind.HEIC)
            throw RejectedException("HEIC photos are shown from Android 9 (this device has Android ${Build.VERSION.RELEASE}): set the camera to JPEG")
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(data, 0, data.size, bounds)
        checkSize(bounds.outWidth, bounds.outHeight, cfg)
        var sample = sampleSize(bounds.outWidth, bounds.outHeight, cfg, screenLongSide)
        while (true) {
            try {
                val opts = BitmapFactory.Options().apply { inSampleSize = sample }
                val bmp = BitmapFactory.decodeByteArray(data, 0, data.size, opts) ?: throw RejectedException("the image cannot be decoded")
                return upright(bmp, ImageValidation.jpegOrientation(data))
            } catch (e: OutOfMemoryError) {
                if (sample >= 16) throw RejectedException("not enough memory for this image")
                sample *= 2
            }
        }
    }

    /** [bitmap] turned as the EXIF [orientation] (1-8) says. */
    private fun upright(bitmap: Bitmap, orientation: Int): Bitmap {
        val m = Matrix()
        when (orientation) {
            2 -> m.setScale(-1f, 1f)
            3 -> m.setRotate(180f)
            4 -> { m.setRotate(180f); m.postScale(-1f, 1f) }
            5 -> { m.setRotate(90f); m.postScale(-1f, 1f) }
            6 -> m.setRotate(90f)
            7 -> { m.setRotate(-90f); m.postScale(-1f, 1f) }
            8 -> m.setRotate(-90f)
            else -> return bitmap
        }
        val turned = Bitmap.createBitmap(bitmap, 0, 0, bitmap.width, bitmap.height, m, true)
        if (turned !== bitmap) bitmap.recycle()
        return turned
    }
}
