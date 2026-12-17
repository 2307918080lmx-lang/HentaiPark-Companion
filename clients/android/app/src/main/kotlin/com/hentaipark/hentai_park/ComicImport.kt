package com.hentaipark.hentai_park

import android.provider.OpenableColumns
import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.runtime.*
import androidx.compose.ui.platform.LocalContext
import kotlinx.coroutines.*
import uniffi.park_ffi.ProgressStore
import uniffi.park_ffi.StorageException
import java.io.File

@Composable
internal fun rememberComicImport(store: ProgressStore, prefs: ReaderPreferences, changed: () -> Unit): () -> Unit {
    val context=LocalContext.current
    val scope=rememberCoroutineScope()
    val refresh by rememberUpdatedState(changed)
    var busy by remember { mutableStateOf(false) }
    val picker=rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        if(uri==null || busy) return@rememberLauncherForActivityResult
        busy=true
        scope.launch {
            try {
                val name=withContext(Dispatchers.IO) {
                    context.contentResolver.query(uri,arrayOf(OpenableColumns.DISPLAY_NAME),null,null,null)?.use {
                        if(it.moveToFirst()) it.getString(0) else null
                    }
                }
                val message = if(name==null || name.substringAfterLast('.').lowercase() !in setOf("zip","cbz")) {
                    prefs.tr("请选择 CBZ / ZIP 文件")
                } else {
                    val temporary=withContext(Dispatchers.IO) { File.createTempFile("park-import-", ".zip", context.cacheDir) }
                    try {
                        withContext(Dispatchers.IO) {
                            requireNotNull(context.contentResolver.openInputStream(uri)).use { input ->
                                temporary.outputStream().use { output ->
                                    val buffer=ByteArray(65536)
                                    while(true) {
                                        ensureActive()
                                        val count=input.read(buffer)
                                        if(count<0) break
                                        output.write(buffer,0,count)
                                    }
                                }
                            }
                        }
                        val chapter=prefs.tr("全本")
                        nativeRequest { store.importComic(temporary.path,name,downloadDirectory(context,prefs.downloadDirectory),chapter,it) }
                    } finally { temporary.delete() }
                    refresh()
                    prefs.tr("已导入 {value0} 个文件",mapOf("value0" to "1"))
                }
                Toast.makeText(context,message,Toast.LENGTH_LONG).show()
            } catch(e:CancellationException){throw e}
            catch(_:StorageException.InvalidDownload){Toast.makeText(context,prefs.tr("导入失败，请检查文件格式"),Toast.LENGTH_LONG).show()}
            catch(_:Exception){Toast.makeText(context,prefs.tr("无法读取文件，请重试"),Toast.LENGTH_LONG).show()}
            finally { busy=false }
        }
    }
    return {
        if(!busy) picker.launch(arrayOf("application/zip","application/x-zip-compressed","application/vnd.comicbook+zip",
            "application/x-cbz","application/octet-stream"))
    }
}
