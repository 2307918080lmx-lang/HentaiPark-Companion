package com.hentaipark.hentai_park

import org.json.JSONObject
import android.widget.Toast
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.*
import uniffi.park_ffi.*

internal object DownloadChanges {
    var revision by mutableIntStateOf(0)
        private set
    fun notifyQueued() { revision++ }
}

@Composable
internal fun WorkDownload(
    store: ProgressStore, book: DownloadBook, episodes: List<OfflineChapter>, prefs: ReaderPreferences,
    selectedOnly: Boolean = false, buttonLabel: String = "下载", iconOnly: Boolean = false, onQueued: () -> Unit = {}
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var choosing by remember { mutableStateOf(false) }
    var selected by remember { mutableStateOf(emptySet<String>()) }
    var requested by remember { mutableStateOf(emptyList<OfflineChapter>()) }
    var lines by remember { mutableStateOf<VideoLines?>(null) }
    var options by remember { mutableStateOf(emptyList<VideoLine>()) }
    var busy by remember { mutableStateOf(false) }
    var failure by remember { mutableStateOf<String?>(null) }
    var attempt by remember { mutableIntStateOf(0) }
    fun save(chapters: List<OfflineChapter>, grant: VideoLines? = null, index: UInt? = null) {
        if (busy) return
        busy = true
        failure = null
        scope.launch {
            try {
                withContext(NonCancellable) {
                    withContext(Dispatchers.IO) {
                        store.enqueueDownload(book, chapters, downloadDirectory(context, prefs.downloadDirectory), grant, index)
                    }
                    DownloadChanges.notifyQueued()
                }
                Toast.makeText(context, prefs.tr("已加入下载队列"), Toast.LENGTH_SHORT).show()
                requested = emptyList()
                choosing = false
                onQueued()
            } catch (e: CancellationException) { throw e }
            catch (_: Exception) { failure = "保存失败，请重试" }
            finally { busy = false }
        }
    }
    fun choose(chapters: List<OfflineChapter>) {
        failure = null
        if (book.media == "video") { choosing = false; requested = chapters }
        else save(chapters)
    }
    val activate: () -> Unit = {
        if (selectedOnly || episodes.size == 1) choose(episodes)
        else { selected = emptySet(); failure = null; choosing = true }
    }
    if (iconOnly) DetailIconButton(enabled=!busy,onClick=activate) {
        Icon(androidx.compose.ui.res.painterResource(R.drawable.nav_downloads),prefs.tr(buttonLabel))
    } else TextButton(enabled=!busy,onClick=activate) { Text(prefs.tr(buttonLabel)) }
    if (!choosing && requested.isEmpty()) failure?.let { Text(prefs.tr(it)) }
    if (choosing) {
        AlertDialog(onDismissRequest = { if (!busy) choosing = false },
            title = { Text(prefs.tr("选择要下载的章节（{count}）", mapOf("count" to selected.size.toString()))) },
            text = { Column {
                TextButton(enabled = !busy, onClick = {
                    selected = if (selected.size == episodes.size) emptySet() else episodes.map { it.id }.toSet()
                }) { Text(prefs.tr(if (selected.size == episodes.size) "取消全选" else "全选")) }
                LazyColumn(Modifier.heightIn(max = 340.dp)) {
                    items(episodes, key = { it.id }) { chapter ->
                        val checked = chapter.id in selected
                        Row(Modifier.fillMaxWidth().toggleable(checked, enabled = !busy, role = Role.Checkbox) {
                            selected = if (it) selected + chapter.id else selected - chapter.id
                        }, verticalAlignment = Alignment.CenterVertically) {
                            Checkbox(checked = checked, onCheckedChange = null)
                            Text(chapter.title)
                        }
                    }
                }
                failure?.let { Text(prefs.tr(it)) }
            } },
            confirmButton = { TextButton(enabled = !busy && selected.isNotEmpty(), onClick = {
                choose(episodes.filter { it.id in selected })
            }) { Text(prefs.tr("确定")) } },
            dismissButton = { TextButton(enabled = !busy, onClick = { choosing = false }) { Text(prefs.tr("取消")) } })
    }
    if (requested.isNotEmpty()) {
        LaunchedEffect(requested.first().id, attempt) {
            var handle: VideoLines? = null
            try {
                failure = null
                val chapter = requested.first()
                val choices = sourceCall(context, prefs.proxy) { service, request ->
                    service.videoLines(book.source, book.work, chapter.id, request).also { handle = it }.options()
                }
                lines = handle
                options = choices
                if (choices.isEmpty()) failure = "此影片暂无可用播放地址"
                awaitCancellation()
            } catch (e: CancellationException) { throw e }
            catch (e: Exception) { failure = sourceMessage(e) }
            finally { lines = null; options = emptyList(); handle?.close() }
        }
        AlertDialog(onDismissRequest = { if (!busy) requested = emptyList() },
            title = { Text(prefs.tr("选择下载线路")) },
            text = { LazyColumn {
                if (lines == null && failure == null) item { CircularProgressIndicator() }
                items(options.size) { index ->
                    TextButton(enabled = !busy, onClick = { save(requested, lines, index.toUInt()) }) {
                        Text(options[index].label)
                    }
                }
                failure?.let { message -> item {
                    Text(prefs.tr(message))
                    if (options.isEmpty()) TextButton(onClick = { attempt++ }) { Text(prefs.tr("重试")) }
                } }
            } },
            confirmButton = { TextButton(enabled = !busy, onClick = { requested = emptyList() }) { Text(prefs.tr("取消")) } })
    }
}


@Composable
internal fun DetailDownload(store: ProgressStore, book: DownloadBook, episodes: List<OfflineChapter>, prefs: ReaderPreferences) {
    var revision by remember { mutableIntStateOf(0) }
    var confirm by remember { mutableStateOf<Long?>(null) }
    var busy by remember { mutableStateOf(false) }
    var failure by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()
    val state by produceState<Result<DetailDownloadTask?>?>(null, book.source, book.work, revision, DownloadChanges.revision) {
        value = try { Result.success(withContext(Dispatchers.IO) { store.detailDownloadTask(book.source, book.work) }) }
        catch (e: StorageException) { Result.failure(e) }
    }
    val task = state?.getOrNull()
    when {
        state == null -> CircularProgressIndicator(Modifier.size(32.dp))
        state?.isFailure == true -> Failure("下载记录恢复失败，请前往下载页处理",prefs::tr){ revision++ }
        task == null -> WorkDownload(store,book,episodes,prefs,iconOnly=true)
        else -> DetailIconButton(enabled=!busy,onClick={ confirm=task.createdAt }) {
            Icon(androidx.compose.ui.res.painterResource(if(task.completed) R.drawable.check_action else R.drawable.nav_downloads),
                prefs.tr("移除下载项"))
        }
    }
    if (failure) Text(prefs.tr("删除失败，请重试"))
    confirm?.let { identity ->
        AlertDialog(onDismissRequest={confirm=null},title={Text(prefs.tr("移除下载项"))},
            text={Text(prefs.tr("从下载列表移除「{title}」并删除已下载内容？",mapOf("title" to book.title)))},
            dismissButton={TextButton(onClick={confirm=null}){Text(prefs.tr("取消"))}},
            confirmButton={TextButton(onClick={
                confirm=null; busy=true; failure=false
                scope.launch {
                    try {
                        withContext(Dispatchers.IO) { store.deleteConfirmedDownload(book.source,book.work,identity) }
                        DownloadChanges.notifyQueued()
                    } catch (_: StorageException) { failure=true }
                    finally { busy=false; revision++ }
                }
            }) { Text(prefs.tr("删除")) }})
    }
}


@Composable
internal fun BundleDownload(store:ProgressStore,prefs:ReaderPreferences,book:DownloadBook,
                            node:JSONObject?=null,scope:JSONObject?=null) {
    val context=LocalContext.current
    val jobs=rememberCoroutineScope()
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf(false) }
    Column {
        IconButton(enabled=!busy,onClick={
            busy=true;error=false
            jobs.launch {
                try {
                    withContext(NonCancellable+Dispatchers.IO) {
                        store.enqueueAttachmentBundle(book,node?.toString(),scope?.toString(),downloadDirectory(context,prefs.downloadDirectory))
                        DownloadChanges.notifyQueued()
                    }
                    Toast.makeText(context,prefs.tr("已加入下载队列"),Toast.LENGTH_SHORT).show()
                } catch(e:CancellationException) {throw e}
                catch(_:Exception) {error=true} finally {busy=false}
            }
        }) {Icon(androidx.compose.ui.res.painterResource(R.drawable.nav_downloads),prefs.tr("下载"))}
        if(error) Text(prefs.tr("下载失败"))
    }
}
