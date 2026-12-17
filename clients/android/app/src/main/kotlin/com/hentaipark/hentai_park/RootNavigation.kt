package com.hentaipark.hentai_park

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.ui.Alignment
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.foundation.text.BasicText
import androidx.compose.foundation.text.TextAutoSize
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

internal val rootLabels = listOf("发现", "收藏", "下载", "我的")
private val rootIcons = listOf(R.drawable.nav_discovery, R.drawable.nav_favorites, R.drawable.nav_downloads, R.drawable.nav_account)
private val activeIcons = listOf(R.drawable.discover_selected, R.drawable.favorites_selected, R.drawable.download_selected, R.drawable.account_selected)

@Composable
internal fun RootNavigation(selected: Int, prefs: ReaderPreferences, select: (Int) -> Unit,
                             badges: List<Int> = emptyList(), content: @Composable () -> Unit) {
    val window = LocalConfiguration.current
    val rail = window.screenWidthDp >= 840 && minOf(window.screenWidthDp, window.screenHeightDp) >= 600
    val icon: @Composable (Int) -> Unit = { i -> Icon(painterResource(if(i==selected) activeIcons[i] else rootIcons[i]), contentDescription = null) }
    if (rail) {
        Row(Modifier.fillMaxSize()) {
            NavigationRail(windowInsets = WindowInsets(0.dp), containerColor = MaterialTheme.colorScheme.surface) {
                rootLabels.forEachIndexed { i, label ->
                    NavigationRailItem(selected == i, { select(i) }, {
                        BadgedBox(badge = { if (badges.getOrNull(i)?.let { it > 0 } == true) Badge { Text(badges[i].toString()) } }) { icon(i) }
                    }, label = { RootLabel(prefs.tr(label)) })
                }
            }
            Box(Modifier.weight(1f).fillMaxHeight()) { content() }
        }
    } else {
        Column(Modifier.fillMaxSize()) {
            Box(Modifier.weight(1f).fillMaxWidth()) { content() }
            if (window.smallestScreenWidthDp < 600) {
                Row(Modifier.fillMaxWidth().height(68.dp).background(MaterialTheme.colorScheme.surface).selectableGroup()) {
                    for ((i, key) in rootLabels.withIndex()) {
                        val active = selected == i
                        val colors = MaterialTheme.colorScheme
                        Column(
                            Modifier.weight(1f).fillMaxHeight().selectable(selected=active, role=Role.Tab, onClick={select(i)}),
                            horizontalAlignment=Alignment.CenterHorizontally, verticalArrangement=Arrangement.Center
                        ) {
                            Box(Modifier.size(64.dp, 32.dp).then(if(active) Modifier.background(colors.secondaryContainer, CircleShape) else Modifier),
                                contentAlignment=Alignment.Center) {
                                BadgedBox(badge={ if ((badges.getOrNull(i) ?: 0) > 0) Badge { Text(badges[i].toString()) } }) {
                                    Icon(painterResource(if(active) activeIcons[i] else rootIcons[i]), null,
                                        tint=if(active) colors.onSecondaryContainer else colors.onSurfaceVariant)
                                }
                            }
                            Spacer(Modifier.height(4.dp))
                            val style = MaterialTheme.typography.labelLarge
                            val density = LocalDensity.current
                            val labelSize = with(density) { style.fontSize.toDp().coerceAtMost((style.fontSize.value * 1.3f).dp).toSp() }
                            val line = with(density) { style.lineHeight.toDp().coerceAtMost((style.lineHeight.value * 1.3f).dp).toSp() }
                            BasicText(prefs.tr(key), style=style.copy(fontSize=labelSize, lineHeight=line, letterSpacing=.2.sp,
                                fontWeight=if(active) FontWeight.SemiBold else FontWeight.Medium,
                                color=if(active) colors.onSurface else colors.onSurfaceVariant), maxLines=1, softWrap=false,
                                autoSize=TextAutoSize.StepBased(minFontSize=minOf(8f, labelSize.value).sp, maxFontSize=labelSize))
                        }
                    }
                }
            } else NavigationBar(windowInsets = WindowInsets(0.dp), containerColor = MaterialTheme.colorScheme.surface, tonalElevation = 0.dp) {
                rootLabels.forEachIndexed { i, label ->
                    NavigationBarItem(selected == i, { select(i) }, {
                        BadgedBox(badge = { if (badges.getOrNull(i)?.let { it > 0 } == true) Badge { Text(badges[i].toString()) } }) { icon(i) }
                    }, label = { RootLabel(prefs.tr(label)) })
                }
            }
        }
    }
}

@Composable
private fun RootLabel(label: String) {
    BasicText(label,style=LocalTextStyle.current.copy(color=LocalContentColor.current),
        maxLines=1,softWrap=false,autoSize=TextAutoSize.StepBased(minFontSize=8.sp,maxFontSize=12.sp,stepSize=.5.sp))
}
