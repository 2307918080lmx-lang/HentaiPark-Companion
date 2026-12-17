package com.hentaipark.hentai_park

import androidx.compose.material3.ColorScheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.compositeOver
import androidx.compose.ui.graphics.toArgb
import androidx.core.graphics.ColorUtils

internal fun parkColors(dark: Boolean, accent: Color): ColorScheme {
    fun tone(night: Long, day: Long) = Color(if (dark) night else day)
    val surface = tone(0xFF11100F, 0xFFF5F3EF)
    val ink = tone(0xFFECE9E3, 0xFF1F1E1C)
    val contrastSurface = tone(0xFF34322E, 0xFFDCD8D0)
    val hsl = FloatArray(3)
    var primary = accent.copy(alpha = 1f)
    fun adjust(color: Color, lightness: Float): Color {
        ColorUtils.colorToHSL(color.toArgb(), hsl)
        hsl[2] = (hsl[2] + lightness).coerceIn(0f, 1f)
        return Color(ColorUtils.HSLToColor(hsl))
    }
    if (dark) primary = if (accent.toArgb()==0xFFC96442.toInt()) Color(0xFFD97757) else adjust(primary,.08f)
    fun contrast(a: Color, b: Color) = ColorUtils.calculateContrast(a.toArgb(), b.toArgb())
    while (contrast(primary, contrastSurface) < 4.5) primary = adjust(primary,if (dark) 0.01f else -0.01f)
    val deep = Color(0xFF1A1714)
    val onPrimary = if (contrast(primary, Color.White) >= contrast(primary, deep)) Color.White else deep
    while (contrast(primary, onPrimary) < 4.5) primary = adjust(primary,if (onPrimary == deep) 0.02f else -0.02f)
    val selected = primary.copy(alpha = if (dark) 0.16f else 0.12f).compositeOver(tone(0xFF1C1B19,0xFFF5F3EF))
    val base = if (dark) darkColorScheme() else lightColorScheme()
    return base.copy(
        primary = primary, onPrimary = onPrimary,
        primaryContainer = primary.copy(alpha=if (dark) .18f else .12f).compositeOver(surface),
        onPrimaryContainer = adjust(primary,if(dark) .18f else -.16f),
        secondary = tone(0xFFBFB9AE,0xFF5E5A53), onSecondary = tone(0xFF1C1B19,0xFFFFFFFF),
        secondaryContainer = selected, onSecondaryContainer = adjust(primary,if(dark) .16f else -.14f),
        background = surface, onBackground = ink, surface = surface, onSurface = ink,
        surfaceVariant = tone(0xFF312F2B,0xFFE4E1DA), onSurfaceVariant = tone(0xFFA39E94,0xFF625E57),
        surfaceTint = Color.Transparent, outline = Color(0xFF827C72), outlineVariant = tone(0xFF34322E,0xFFE0DCD4),
        surfaceContainerLowest = tone(0xFF0B0A09,0xFFFFFFFF), surfaceContainerLow = tone(0xFF181715,0xFFEFEDE8),
        surfaceContainer = tone(0xFF1E1D1A,0xFFEAE7E1), surfaceContainerHigh = tone(0xFF272522,0xFFE4E1DA),
        surfaceContainerHighest = tone(0xFF312F2B,0xFFDCD8D0), surfaceDim = tone(0xFF0D0C0B,0xFFDCD8D0),
        surfaceBright = tone(0xFF34322E,0xFFFFFFFF),
    )
}
