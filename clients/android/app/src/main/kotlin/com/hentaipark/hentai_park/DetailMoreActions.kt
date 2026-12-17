package com.hentaipark.hentai_park

import android.content.ActivityNotFoundException
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Intent
import android.widget.Toast
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.size
import androidx.compose.ui.unit.dp
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import org.json.JSONObject

private val titleGroup = Regex("""[\[(【（{「『〔][^\[(【（{「『〔\])】）}」』〕]*[\])】）}」』〕]""")
private val wordSpace = Regex("""\s+""")

private fun titleQuery(title: String): String {
    var text = title
    repeat(4) { text = titleGroup.replace(text, " ") }
    return wordSpace.replace(text, " ").trim().ifEmpty { title.trim() }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun DetailMoreActions(source: String, id: String, item: JSONObject, prefs: ReaderPreferences,
    favorite: Boolean, hasInteractions: Boolean, search: (String) -> Unit, migrate: () -> Unit) {
    val context = LocalContext.current
    val title = item.getString("title")
    val url = item.optString("url")
    val uri = webAddress(url)
    var menu by rememberSaveable(source,id) { mutableStateOf(false) }
    var interactions by rememberSaveable(source,id) { mutableStateOf(false) }
    fun notice(key: String) { Toast.makeText(context,prefs.tr(key),Toast.LENGTH_SHORT).show() }
    fun launch(intent: Intent) {
        try { context.startActivity(intent) }
        catch (_: ActivityNotFoundException) { notice("操作失败，请重试") }
        catch (_: SecurityException) { notice("操作失败，请重试") }
    }
    fun copy(text: String) {
        context.getSystemService(ClipboardManager::class.java).setPrimaryClip(ClipData.newPlainText("",text))
        notice("已复制")
    }
    DetailIconButton(onClick={menu=true}) {
        Icon(painterResource(R.drawable.more_action),prefs.tr("更多"))
    }
    if (interactions) SiteInteractionDialog(source,id,prefs) { interactions=false }
    if (menu) ModalBottomSheet(onDismissRequest={menu=false}) {
        Column(Modifier.verticalScroll(rememberScrollState()).navigationBarsPadding()) {
            @Composable fun action(label: String, description: String?=null, run: () -> Unit) {
                ListItem(headlineContent={ Text(label) },supportingContent=description?.let { { Text(it) } },
                    modifier=Modifier.clickable { menu=false;run() })
            }
            if (hasInteractions) action(prefs.tr("原站互动")) { interactions=true }
            if (uri!=null) action(prefs.tr("在浏览器中打开")) { launch(Intent(Intent.ACTION_VIEW,uri)) }
            if (url.isNotBlank()) action(prefs.tr("分享链接")) {
                val send=Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT,"$title\n$url")
                launch(Intent.createChooser(send,null))
            }
            item.optString("workCode").takeIf { it.isNotBlank() && it != id }?.let { code ->
                action(prefs.tr("复制编号  {id}",mapOf("id" to code))) { copy(code) }
            }
            action(prefs.tr("复制标题")) { copy(title) }
            action(prefs.tr("复制编号  {id}",mapOf("id" to id))) { copy(id) }
            action(prefs.tr("在所有站点搜索标题")) { search(titleQuery(title)) }
            if (favorite) action(prefs.tr("迁移到其他站点"),prefs.tr("保留分类与已读进度"),migrate)
        }
    }
}

@Composable
internal fun DetailIconButton(enabled: Boolean = true, onClick: () -> Unit, content: @Composable () -> Unit) {
    val modifier = if (LocalConfiguration.current.smallestScreenWidthDp < 600) Modifier.size(48.dp) else Modifier
    FilledTonalIconButton(onClick=onClick, modifier=modifier, enabled=enabled, content=content)
}
