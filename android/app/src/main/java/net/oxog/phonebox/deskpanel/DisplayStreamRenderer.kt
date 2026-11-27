package net.oxog.phonebox.deskpanel

import android.graphics.BitmapFactory
import android.widget.ImageView

/**
 * Prototype renderer: decodes PNG frames from DisplayStreamClient into an ImageView.
 */
class DisplayStreamRenderer(private val view: ImageView) {
    fun render(png: ByteArray) {
        val bmp = BitmapFactory.decodeByteArray(png, 0, png.size)
        view.setImageBitmap(bmp)
    }
}
