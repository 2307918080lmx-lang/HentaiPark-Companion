package com.hentaipark.hentai_park

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.net.Uri
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts.CreateDocument
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.Alignment
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.*
import org.json.JSONArray
import org.json.JSONObject
import uniffi.park_ffi.*
import java.io.File

private data class ResourceChoice(val edition: String, val channel: JSONObject)
private enum class LinkFieldKind { URL, CODE, PASSWORD }
private data class LinkField(val label: String, val value: String, val kind: LinkFieldKind)

// IO 调用可能在页面退出后才返回。明确交接所有权，避免晚到的临时文件或本机句柄泄漏。
internal suspend fun <T : AutoCloseable> receiveHandle(
    context: Context, proxy: String, create: (SourceService, Request) -> T, accept: (T) -> Unit
) {
    var pending: T? = null
    try {
        sourceCall(context, proxy) { service, request -> pending = create(service, request) }
        accept(checkNotNull(pending))
        pending = null
    } finally {
        pending?.close()
    }
}

@Composable
internal fun GameResources(store: ProgressStore, source: String, siteName: String, work: String, title: String, prefs: ReaderPreferences) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var offers by remember { mutableStateOf<GameOffers?>(null) }
    var rows by remember { mutableStateOf(emptyList<JSONObject>()) }
    var consent by remember { mutableStateOf<ResourceChoice?>(null) }
    var failedChoice by remember(source,work) { mutableStateOf<ResourceChoice?>(null) }
    var resolved by remember { mutableStateOf<Pair<ResourceChoice, GameLinks>?>(null) }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }
    var reload by remember { mutableIntStateOf(0) }
    val queue by rememberGameQueue(store,reload,true)
    DisposableEffect(Unit) { onDispose { offers?.close(); resolved?.second?.close() } }
    LaunchedEffect(source, work, reload) {
        error = null
        try {
            receiveHandle(context, prefs.proxy, { service, request -> service.gameOffers(source, work, request) }) {
                rows = JSONArray(it.entries()).objects()
                offers?.close()
                offers = it
            }
        } catch (e: CancellationException) { throw e }
        catch (e: Exception) { error = sourceMessage(e) }
    }
    fun resolve(choice: ResourceChoice, reply: String?, rememberSite: Boolean = false) {
        val available = offers ?: return
        if (busy) return
        consent = null
        failedChoice = null
        busy = true
        error = null
        scope.launch {
            try {
                if(rememberSite) prefs.rememberReplyPermission(source)
                receiveHandle(context, prefs.proxy, { _, request ->
                    available.resolve(choice.edition, choice.channel.getString("id"), reply, request)
                }) { resolved = choice to it }
            } catch (e: CancellationException) { throw e }
            catch (e: Exception) { failedChoice = choice; error = sourceMessage(e) }
            finally { busy = false }
        }
    }
    fun choose(choice: ResourceChoice) {
        val requiresReply = choice.channel.getBoolean("requiresReply")
        if (requiresReply && source !in prefs.replyWithoutAsking) consent = choice
        else resolve(choice, if (requiresReply) choice.channel.getString("replyText") else null)
    }
    fun refreshOffers() { failedChoice = null; offers?.close(); offers = null; rows = emptyList(); reload++ }
    Column(Modifier.fillMaxWidth(),verticalArrangement = Arrangement.spacedBy(12.dp)) {
        Row(verticalAlignment=Alignment.CenterVertically) {
            Text(prefs.tr("游戏资源"),Modifier.weight(1f),style=MaterialTheme.typography.titleMedium)
            TextButton(enabled=!busy && (offers!=null || error!=null),onClick=::refreshOffers) { Text(prefs.tr("刷新")) }
        }
        Text(prefs.tr("直链重试会从头下载；网盘账号与原站账号权限独立。"))
        if (busy || (offers == null && error == null)) CircularProgressIndicator()
        error?.let { message ->
            Text(prefs.tr(message), color = MaterialTheme.colorScheme.error)
            TextButton(enabled = !busy, onClick = { failedChoice?.let(::choose) ?: refreshOffers() }) { Text(prefs.tr("重试")) }
        }
        if (offers != null && rows.isEmpty()) Text(prefs.tr("暂无游戏资源"))
        if (queue?.isFailure==true) Failure("下载记录恢复失败",prefs::tr){reload++}
        for (edition in rows) key(edition.getString("id")) {
            Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                val name = edition.optString("title").ifBlank {
                    prefs.copy.text("资源 {id}", mapOf("id" to edition.getString("id")))
                }
                Text(name, style = MaterialTheme.typography.titleMedium)
                val summary = listOf("version", "size").map { edition.optString(it) } +
                    listOf("platforms", "languages").flatMap { key ->
                        val values = edition.getJSONArray(key)
                        List(values.length()) { values.getString(it) }
                    }
                summary.filter(String::isNotBlank).joinToString(" · ").takeIf(String::isNotEmpty)?.let { Text(it) }
                val status = when (edition.optString("testStatus")) {
                    "tested" -> "原站标记已测试"
                    "untested" -> "未测试"
                    else -> null
                }
                status?.let { Text(prefs.tr(it)) }
                edition.optString("notes").takeIf(String::isNotBlank)?.let { Text(it) }
                val expired = edition.getBoolean("expired")
                if (expired) Text(prefs.tr("已失效"))
                edition.getJSONArray("channels").objects().forEach { channel ->
                    channel.optString("label").takeIf(String::isNotBlank)?.let { Text(it) }
                    val requiresReply = channel.getBoolean("requiresReply")
                    val reply = if(requiresReply) channel.getString("replyText") else null
                    if(reply!=null) Text(prefs.tr("点击后将发送回复：{text}",mapOf("text" to reply)))
                    Button(enabled = !expired && !busy, onClick = {
                        val choice = ResourceChoice(edition.getString("id"), channel)
                        choose(choice)
                    }) { Text(prefs.tr(if (requiresReply) "回复解锁并获取链接" else "获取链接")) }
                    queue?.getOrNull()?.find { it.gameKey()==DownloadKey(source,work,edition.getString("id"),channel.getString("id")) }
                        ?.let { GameDownloadEntry(it,store,prefs) }
                }
            }
        }
    }
    consent?.let { choice ->
        val reply = choice.channel.getString("replyText")
        var rememberSite by remember(choice) { mutableStateOf(false) }
        AlertDialog(onDismissRequest = { consent = null }, title = { Text(prefs.tr("以你的账号发帖？")) },
            text = { Column(Modifier.verticalScroll(rememberScrollState()),verticalArrangement=Arrangement.spacedBy(8.dp)) {
                Text(prefs.tr("{site}要求回复后才显示下载链接。继续会用你的账号在下面的帖子里公开回复。",mapOf("site" to siteName)))
                Text(prefs.tr("帖子"),style=MaterialTheme.typography.labelLarge);Text(title)
                Text(prefs.tr("回复内容"),style=MaterialTheme.typography.labelLarge);Text(reply)
                Row(Modifier.fillMaxWidth().toggleable(rememberSite,role=Role.Checkbox){rememberSite=it},
                    verticalAlignment=Alignment.CenterVertically) {
                    Checkbox(rememberSite,null);Text(prefs.tr("这个站点不再询问"))
                }
            } },
            confirmButton = { TextButton(onClick = { resolve(choice, reply, rememberSite) }) { Text(prefs.tr("回复并获取链接")) } },
            dismissButton = { TextButton(onClick = { consent = null }) { Text(prefs.tr("取消")) } })
    }
    resolved?.let { (choice, result) ->
        fun dismiss() {
            result.close()
            resolved = null
        }
        key(result) {
            GameLinkDialog(result, title, prefs, enqueue = {
                // 写入成功即将已授权的临时句柄交给服务，Activity 退出不会取消已入队任务。
                withContext(NonCancellable) {
                    val grant=withContext(Dispatchers.IO){ result.enqueueDownload(store,downloadDirectory(context,prefs.downloadDirectory),title) }
                    GameQueueGrants.handoff(DownloadKey(source,work,choice.edition,choice.channel.getString("id")),grant)
                    DownloadChanges.notifyQueued()
                }
            }, refresh = {
                dismiss()
                if (choice.channel.getBoolean("requiresReply")) consent = choice else resolve(choice, null)
            }, close = ::dismiss)
        }
    }
}

@Composable
private fun GameLinkDialog(links: GameLinks, title: String, prefs: ReaderPreferences, enqueue: suspend () -> Unit, refresh: () -> Unit, close: () -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val data = remember(links) { JSONObject(links.details()) }
    var file by remember { mutableStateOf<GameFile?>(null) }
    var busy by remember { mutableStateOf(false) }
    var message by remember { mutableStateOf<String?>(null) }
    var copied by remember { mutableStateOf<Int?>(null) }
    var confirming by remember { mutableStateOf(false) }
    var transferFailed by remember { mutableStateOf(false) }
    DisposableEffect(Unit) { onDispose { file?.close() } }
    val export = rememberLauncherForActivityResult(CreateDocument("application/octet-stream")) { destination ->
        val staged = file
        file = null
        if (destination == null || staged == null) {
            staged?.close()
            busy = false
        } else scope.launch(start = CoroutineStart.UNDISPATCHED) {
            try {
                staged.use {
                    withContext(Dispatchers.IO) {
                        File(it.path()).inputStream().use { input ->
                            checkNotNull(context.contentResolver.openOutputStream(destination, "wt")).use { output -> input.copyTo(output) }
                        }
                    }
                }
                message = "下载完成"
            } catch (e: CancellationException) { throw e }
            catch (_: Exception) { message = "无法导出游戏文件" }
            finally { busy = false }
        }
    }
    fun open(address: String) {
        try { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(address)).addCategory(Intent.CATEGORY_BROWSABLE)) }
        catch (_: Exception) { message = "无法打开链接，请复制后手动打开" }
    }
    fun copy(index: Int, value: String) {
        try {
            val clipboard = context.getSystemService(ClipboardManager::class.java)
            val clip = ClipData.newPlainText(prefs.tr("游戏资源"), value)
            if (android.os.Build.VERSION.SDK_INT >= 33) clip.description.extras = android.os.PersistableBundle().apply {
                putBoolean(android.content.ClipDescription.EXTRA_IS_SENSITIVE, true)
            }
            clipboard.setPrimaryClip(clip)
            copied = index
            message = null
        } catch (_: Exception) { message = "复制失败，请重试" }
    }
    val fields = remember(data, prefs) {
        buildList {
            val urls = data.optJSONArray("urls")
            for (i in 0 until (urls?.length() ?: 0)) {
                add(LinkField(prefs.copy.text("链接 {number}", mapOf("number" to (i + 1).toString())), urls!!.getString(i), LinkFieldKind.URL))
                val codes = data.optJSONArray("extractionCodes")
                val code = codes?.optString(i).orEmpty().ifEmpty { data.optString("extractionCode") }
                if (code.isNotEmpty()) add(LinkField(prefs.tr("提取码"), code, LinkFieldKind.CODE))
            }
            data.optString("archivePassword").takeIf(String::isNotEmpty)?.let { add(LinkField(prefs.tr("解压密码"), it, LinkFieldKind.PASSWORD)) }
        }
    }
    if (confirming) {
        ManualSitePage(data.getString("original"), prefs, "完成", cancel = { confirming = false }, finish = close)
        return
    }
    AlertDialog(onDismissRequest = close, title = { Text(prefs.tr("游戏资源")) }, text = {
        Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            Text(title,style=MaterialTheme.typography.titleMedium)
            Text(prefs.tr("复制链接和密码后，可在电脑上下载。"),style=MaterialTheme.typography.bodySmall)
            if (data.optBoolean("confirmRequired")) {
                Text(prefs.tr("请在站点页面中完成确认后继续"))
                if (!data.isNull("original")) TextButton(onClick = { confirming = true }) { Text(prefs.tr("去确认")) }
            }
            fields.forEachIndexed { index, (label, value, kind) ->
                Row(Modifier.fillMaxWidth(),verticalAlignment=Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text(label, style=MaterialTheme.typography.labelLarge)
                        SelectionContainer { Text(value) }
                    }
                    IconButton(onClick={copy(index,value)}) {
                        Icon(painterResource(if(copied==index) R.drawable.check_action else R.drawable.copy_action),
                            prefs.tr(if(copied==index) "已复制" else "复制"))
                    }
                }
                if(!data.optBoolean("direct")) {
                    val next=fields.getOrNull(index+1)
                    val url=when {
                        kind==LinkFieldKind.URL && next?.kind!=LinkFieldKind.CODE -> value
                        kind==LinkFieldKind.CODE -> fields[index-1].value
                        else -> null
                    }
                    if(url!=null) TextButton(onClick={open(url)}) { Text(prefs.tr("打开链接")) }
                }
            }
            if (data.optBoolean("direct")) TextButton(enabled = !busy, onClick = {
                if (transferFailed) refresh()
                else if (!busy) {
                    busy = true
                    scope.launch {
                        try {
                            receiveHandle(context, prefs.proxy, { _, request -> links.download(request) }) { staged ->
                                val filename = data.optString("filename").substringAfterLast('/').substringAfterLast('\\')
                                    .filterNot(Char::isISOControl).take(200).trim().trim('.').ifBlank { "game.bin" }
                                file = staged
                                export.launch(filename)
                            }
                        } catch (e: CancellationException) { throw e }
                        catch (_: Exception) {
                            file = null
                            busy = false
                            transferFailed = true
                            message = "直链下载失败，可重试或选择网盘渠道"
                        }
                    }
                }
            }) { Text(prefs.tr(if (busy) "正在下载" else if (transferFailed) "重试" else "下载")) }
            message?.let { Text(prefs.tr(it)) }
        }
    }, dismissButton = {
        if (data.optBoolean("direct")) TextButton(enabled=!busy,onClick={
            busy=true
            scope.launch {
                try { enqueue();close() }
                catch(e:CancellationException){throw e}
                catch(_:Exception){message="保存失败，请重试"}
                finally {busy=false}
            }
        }) { Text(prefs.tr("直链下载")) }
    }, confirmButton = {
        Row {
            TextButton(onClick=close) { Text(prefs.tr("完成")) }
            if(fields.isNotEmpty()) Button(onClick={
                copy(-1,buildString {
                    append(title)
                    for ((label,value,kind) in fields) {
                        if(kind!=LinkFieldKind.CODE) append('\n')
                        append('\n').append(label).append(": ").append(value)
                    }
                })
            }) { Text(prefs.tr(if(copied == -1) "已复制" else "复制全部")) }
        }
    })
}
