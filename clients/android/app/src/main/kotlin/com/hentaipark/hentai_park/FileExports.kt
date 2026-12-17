package com.hentaipark.hentai_park

import android.Manifest
import android.content.ContentValues
import android.content.Context
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.DocumentsContract
import android.provider.MediaStore
import android.webkit.MimeTypeMap
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.listSaver
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalContext
import androidx.core.content.ContextCompat
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File
import java.io.IOException
import java.io.InputStream

/** 导出成品的文件名主体：只保留文字、数字与 . _ -，与阅读器导出图片一致。 */
internal fun exportStem(raw: String): String = raw.replace(Regex("[^\\p{L}\\p{N}._-]"), "_").take(72)

/** 写入媒体库的成品：所在集合、公共子目录、显示名与类型。 */
internal class MediaExport(
    val collection: Uri, val directory: String, val name: String, val mime: String, val extension: String,
)

/** 下载的视频文件对应的媒体库条目；系统不认识的容器返回 null。 */
internal fun videoExport(name: String, extension: String): MediaExport? {
    val mime = MimeTypeMap.getSingleton().getMimeTypeFromExtension(extension.lowercase()) ?: return null
    val (collection, directory) = when {
        mime.startsWith("video/") -> MediaStore.Video.Media.EXTERNAL_CONTENT_URI to Environment.DIRECTORY_MOVIES
        mime.startsWith("audio/") -> MediaStore.Audio.Media.EXTERNAL_CONTENT_URI to Environment.DIRECTORY_MUSIC
        else -> return null
    }
    return MediaExport(collection, "$directory/HentaiPark", name, mime, extension)
}

/** 复制一份到媒体库；Android 10 起免权限，旧系统写公共目录后登记。 */
internal fun saveToGallery(context: Context, media: MediaExport, open: () -> InputStream): Uri {
    val resolver = context.contentResolver
    var legacy: File? = null
    val columns = ContentValues().apply {
        put(MediaStore.MediaColumns.DISPLAY_NAME, media.name)
        put(MediaStore.MediaColumns.MIME_TYPE, media.mime)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            put(MediaStore.MediaColumns.RELATIVE_PATH, media.directory)
            put(MediaStore.MediaColumns.IS_PENDING, 1)
        } else {
            @Suppress("DEPRECATION")
            val root = Environment.getExternalStoragePublicDirectory(media.directory.substringBefore('/'))
            val folder = File(root, media.directory.substringAfter('/'))
            if (!folder.isDirectory && !folder.mkdirs()) throw IOException()
            legacy = File.createTempFile(media.name.substringBeforeLast('.') + "_", "." + media.extension, folder)
            @Suppress("DEPRECATION")
            put(MediaStore.MediaColumns.DATA, legacy!!.path)
        }
    }
    val uri = try {
        resolver.insert(media.collection, columns) ?: throw IOException()
    } catch (e: Exception) {
        legacy?.delete()
        throw e
    }
    try {
        val output = resolver.openOutputStream(uri) ?: throw IOException()
        output.use { sink -> open().use { it.copyTo(sink) } }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            if (resolver.update(uri, ContentValues().apply { put(MediaStore.MediaColumns.IS_PENDING, 0) }, null, null) != 1)
                throw IOException()
        }
    } catch (e: Exception) {
        resolver.delete(uri, null, null)
        throw e
    }
    return uri
}

/** Android 9 及以下写公共目录需要存储权限。 */
internal fun needsLegacyStoragePermission(context: Context) =
    Build.VERSION.SDK_INT < Build.VERSION_CODES.Q && ContextCompat.checkSelfPermission(
        context, Manifest.permission.WRITE_EXTERNAL_STORAGE,
    ) != PackageManager.PERMISSION_GRANTED

private data class DocumentSave(val source: String, val target: String, val copying: Boolean)

private val DocumentSaveSaver = listSaver<DocumentSave?, Any>(
    save = { value -> value?.let { listOf(it.source, it.target, it.copying) } ?: emptyList() },
    restore = { saved ->
        if (saved.isEmpty()) null else DocumentSave(saved[0] as String, saved[1] as String, saved[2] as Boolean)
    },
)

/**
 * 返回“另存到系统选择的位置”的发起函数：传入已校验的只读来源、建议文件名与 MIME 类型。
 * 写入完成后以 true 回调，失败为 false，用户取消为 null；文件选择期间进程被杀后仍能完成。
 */
@Composable
internal fun rememberDocumentSaver(finished: (Boolean?) -> Unit): (Uri, String, String) -> Unit {
    val context = LocalContext.current
    val current by rememberUpdatedState(finished)
    var pending by rememberSaveable(stateSaver = DocumentSaveSaver) { mutableStateOf<DocumentSave?>(null) }
    fun picked(target: Uri?) {
        val request = pending ?: return
        if (target == null) {
            pending = null
            current(null)
        } else {
            pending = request.copy(target = target.toString(), copying = true)
        }
    }
    val pdf = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("application/pdf"), ::picked)
    val cbz = rememberLauncherForActivityResult(
        ActivityResultContracts.CreateDocument("application/vnd.comicbook+zip"), ::picked)
    val zip = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("application/zip"), ::picked)
    val file = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("application/octet-stream"), ::picked)
    LaunchedEffect(pending) {
        val request = pending ?: return@LaunchedEffect
        if (!request.copying) return@LaunchedEffect
        val saved = withContext(Dispatchers.IO) {
            val resolver = context.contentResolver
            val target = Uri.parse(request.target)
            try {
                requireNotNull(resolver.openInputStream(Uri.parse(request.source))).use { input ->
                    requireNotNull(resolver.openOutputStream(target, "wt"))
                        .use { input.copyTo(it) }
                }
                true
            } catch (_: Exception) {
                // CreateDocument 为这次保存新建了文件，部分文档提供方不支持删除。
                runCatching { DocumentsContract.deleteDocument(resolver, target) }
                false
            }
        }
        pending = null
        current(saved)
    }
    return { source, name, mime ->
        if (pending == null) {
            pending = DocumentSave(source.toString(), "", false)
            try {
                when (mime) {
                    "application/pdf" -> pdf.launch(name)
                    "application/vnd.comicbook+zip" -> cbz.launch(name)
                    "application/zip" -> zip.launch(name)
                    else -> file.launch(name)
                }
            } catch (_: Exception) {
                pending = null
                current(false)
            }
        }
    }
}
