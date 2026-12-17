package com.hentaipark.hentai_park

import android.animation.ValueAnimator
import android.os.Build
import androidx.activity.BackEventCompat
import androidx.activity.compose.PredictiveBackHandler
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.unit.dp

@Composable
internal fun ReaderBackPreview(back: () -> Unit, previous: @Composable () -> Unit, reader: @Composable () -> Unit) {
    var progress by remember { mutableFloatStateOf(0f) }
    var leftEdge by remember { mutableStateOf(true) }
    PredictiveBackHandler { events ->
        val animate = Build.VERSION.SDK_INT < 26 || ValueAnimator.areAnimatorsEnabled()
        try {
            events.collect { event ->
                leftEdge = event.swipeEdge == BackEventCompat.EDGE_LEFT
                if (animate) progress = event.progress.coerceIn(0f, 1f)
            }
            back()
        } finally {
            progress = 0f
        }
    }
    Box(Modifier.fillMaxSize()) {
        if (progress > 0f) {
            Box(Modifier.fillMaxSize()
                .clearAndSetSemantics { }
                .pointerInput(Unit) {
                    awaitPointerEventScope {
                        while (true) awaitPointerEvent(PointerEventPass.Initial).changes.forEach { it.consume() }
                    }
                }) { previous() }
        }
        Box(Modifier.fillMaxSize().graphicsLayer {
            val fraction = progress
            translationX = size.width * fraction * (if (leftEdge) 0.18f else -0.18f)
            scaleX = 1f - 0.08f * fraction
            scaleY = scaleX
            clip = fraction > 0f
            if (clip) shape = RoundedCornerShape((16 * fraction).dp)
        }) { reader() }
    }
}
