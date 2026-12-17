package com.hentaipark.hentai_park

import android.app.Activity
import android.content.res.Configuration
import android.graphics.Rect
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.absolutePadding
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.Surface
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.positionInWindow
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.round
import androidx.window.layout.FoldingFeature
import androidx.window.layout.WindowInfoTracker
import kotlin.math.roundToInt

private fun largestPane(window: Rect, folds: List<FoldingFeature>, rtl: Boolean): Rect {
    var panes = listOf(window)
    for (fold in folds) {
        if (!fold.isSeparating && fold.occlusionType != FoldingFeature.OcclusionType.FULL) continue
        val cut = fold.bounds
        panes = panes.flatMap { p ->
            when {
                cut.left > p.left && cut.right < p.right && cut.top <= p.top && cut.bottom >= p.bottom ->
                    listOf(Rect(p.left, p.top, cut.left, p.bottom), Rect(cut.right, p.top, p.right, p.bottom))
                cut.top > p.top && cut.bottom < p.bottom && cut.left <= p.left && cut.right >= p.right ->
                    listOf(Rect(p.left, p.top, p.right, cut.top), Rect(p.left, cut.bottom, p.right, p.bottom))
                else -> listOf(p)
            }
        }
    }
    return panes.maxWith(compareBy<Rect> { it.width().toLong() * it.height() }.thenBy { if (rtl) it.left else -it.left })
}

@Composable
internal fun FoldViewport(activity: Activity, content: @Composable () -> Unit) {
    val layouts = remember(activity) { WindowInfoTracker.getOrCreate(activity).windowLayoutInfo(activity) }
    val info by layouts.collectAsState(initial = null)
    val folds = remember(info) { info?.displayFeatures?.filterIsInstance<FoldingFeature>().orEmpty() }
    var origin by remember { mutableStateOf(IntOffset.Zero) }
    BoxWithConstraints(Modifier.fillMaxSize().onGloballyPositioned { origin = it.positionInWindow().round() }) {
        val window = Rect(origin.x, origin.y, origin.x + constraints.maxWidth, origin.y + constraints.maxHeight)
        val pane = largestPane(window, folds, LocalLayoutDirection.current == LayoutDirection.Rtl)
        val configuration = LocalConfiguration.current
        val density = LocalDensity.current
        val paneConfig = remember(configuration, pane, window, density) {
            if (pane == window) configuration else Configuration(configuration).apply {
                screenWidthDp = with(density) { pane.width().toDp().value.roundToInt() }
                screenHeightDp = with(density) { pane.height().toDp().value.roundToInt() }
                smallestScreenWidthDp = minOf(screenWidthDp, screenHeightDp)
                orientation = if (screenWidthDp > screenHeightDp) Configuration.ORIENTATION_LANDSCAPE else Configuration.ORIENTATION_PORTRAIT
            }
        }
        val left = with(density) { (pane.left - window.left).toDp() }
        val top = with(density) { (pane.top - window.top).toDp() }
        val right = with(density) { (window.right - pane.right).toDp() }
        val bottom = with(density) { (window.bottom - pane.bottom).toDp() }
        val insets = PaddingValues.Absolute(left, top, right, bottom)
        Surface(Modifier.fillMaxSize()) {
            Box(Modifier.fillMaxSize().absolutePadding(left, top, right, bottom).consumeWindowInsets(insets)) {
                CompositionLocalProvider(LocalConfiguration provides paneConfig, content = content)
            }
        }
    }
}
