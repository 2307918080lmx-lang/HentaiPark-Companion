package com.hentaipark.hentai_park

import android.content.*
import android.database.Cursor
import android.database.MatrixCursor
import android.net.Uri
import android.os.ParcelFileDescriptor
import android.provider.OpenableColumns
import java.io.File
import java.io.FileNotFoundException
import java.util.UUID

/** 只对明确选择打开的成品授予只读访问，外部调用者不能提供文件系统路径。 */
class ExportFileProvider : ContentProvider() {
    companion object {
        private const val GRANT_TTL = 24 * 60 * 60 * 1000L
        private val bundleKey = Regex("[0-9a-f]{64}")

        private fun exportCache(context: Context): File {
            val cache = File(context.cacheDir.canonicalFile, "shared-hls")
            check(cache == cache.canonicalFile)
            return cache
        }

        @Synchronized
        private fun purgeExpiredBundles(context: Context, now: Long) {
            val cache = exportCache(context)
            val grants = context.getSharedPreferences("export_grants", Context.MODE_PRIVATE).all
            val active = grants.mapNotNull { (key, value) ->
                if (key.endsWith(".until") && value is Long && value >= now)
                    grants[key.removeSuffix(".until")] as? String
                else null
            }.toSet()
            for (directory in cache.listFiles().orEmpty()) {
                if (!bundleKey.matches(directory.name) || directory != directory.canonicalFile || !directory.isDirectory) continue
                for (copy in directory.listFiles().orEmpty()) {
                    if (copy == copy.canonicalFile && copy.isFile &&
                        (copy.extension == "zip" || copy.extension == "part") &&
                        copy.path !in active && copy.lastModified() <= now - GRANT_TTL) copy.delete()
                }
                directory.delete() // 只删除空目录，不递归清理。
            }
        }

        fun grant(context: Context, file: File): Uri {
            val name=file.canonicalFile
            val backup=name.parentFile==backupDirectory(context).canonicalFile && name.extension=="parkbak"
            val sharedPage=name.parentFile?.parentFile==File(context.cacheDir,"shared-pages").canonicalFile &&
                name.extension in setOf("png","jpg","webp","gif","avif")
            val exported=name.parentFile?.name=="exports" && name==file.absoluteFile && !name.name.startsWith(".")
            require(name.isFile && (backup || sharedPage || exported))
            return grantValidated(context,name)
        }
        internal fun grantBundle(context: Context, store: uniffi.park_ffi.ProgressStore, key: uniffi.park_ffi.ChapterKey, entry: uniffi.park_ffi.BundleEntry): Uri {
            val asset = store.bundleFile(key, entry.id)
            val file = File(asset.path)
            require(file == file.canonicalFile && file.isFile)
            return grantValidated(context, file, entry.name)
        }
        internal fun grantGame(context: Context, store: uniffi.park_ffi.ProgressStore, key: DownloadKey): Uri {
            val task=org.json.JSONArray(store.gameDownloads()).objects().first { it.gameKey()==key && it.getString("status")=="done" }
            val recorded=File(task.getString("file"))
            val file=recorded.canonicalFile
            // Android 允许同一应用根目录具有多个别名。仅发布存储层已校验的渠道目录及原始文件名。
            require(file.isFile && file.name==recorded.name && file.parentFile==recorded.parentFile?.canonicalFile)
            return grantValidated(context,file)
        }
        @Synchronized
        internal fun grantVideo(context: Context, store: uniffi.park_ffi.ProgressStore, key: uniffi.park_ffi.ChapterKey): Uri {
            val asset = store.videoFile(key)
            val video = File(asset.path)
            require(video == video.canonicalFile && video.isFile)
            if (!video.extension.equals("m3u8", ignoreCase = true)) return grantValidated(context, video)
            require(asset.resources.isNotEmpty())
            val parent = requireNotNull(video.parentFile)
            val files = listOf(video) + asset.resources.map(::File)
            val digest = java.security.MessageDigest.getInstance("SHA-256")
            for (file in files) {
                require(file == file.canonicalFile && file.isFile && file.path.startsWith(parent.path + File.separator))
                // 文件发生变化后使用新的导出缓存键。
                for (field in listOf(file.path, file.length().toString(), file.lastModified().toString())) {
                    digest.update(field.toByteArray(Charsets.UTF_8))
                    digest.update(0.toByte())
                }
            }
            val now = System.currentTimeMillis()
            purgeExpiredBundles(context, now)
            val exports = exportCache(context)
            val workspace = File(exports, digest.digest().joinToString("") { "%02x".format(it) })
            check(workspace == workspace.canonicalFile && (workspace.isDirectory || workspace.mkdirs()))
            val output = File(workspace, video.name + ".zip")
            check(output == output.canonicalFile)
            if (output.isFile && output.length() > 0) {
                check(output.setLastModified(now))
                return grantValidated(context, output)
            }
            val partial = File.createTempFile("export-", ".part", workspace)
            try {
                java.util.zip.ZipOutputStream(partial.outputStream().buffered()).use { zip ->
                    zip.setLevel(0)
                    for (file in files) {
                        zip.putNextEntry(java.util.zip.ZipEntry(file.relativeTo(parent).invariantSeparatorsPath))
                        file.inputStream().use { it.copyTo(zip) }
                        zip.closeEntry()
                    }
                }
                check(partial.renameTo(output))
                check(output.setLastModified(System.currentTimeMillis()))
                return grantValidated(context, output)
            } finally {
                partial.delete()
                if (!output.exists()) workspace.delete()
            }
        }
        internal fun shareDiagnostic(context: Context, report: String): Uri {
            val directory = File(context.cacheDir, "diagnostic-reports")
            check(directory.isDirectory || directory.mkdirs())
            val expired = System.currentTimeMillis() - 24L * 60 * 60 * 1000
            directory.listFiles()?.filter { it.isFile && it.lastModified() < expired }?.forEach { it.delete() }
            val file = File.createTempFile("report-", ".txt", directory)
            return try {
                file.writeText(report, Charsets.UTF_8)
                grantValidated(context, file.canonicalFile, "hentaipark_log.txt")
            } catch (e: Exception) {
                file.delete()
                throw e
            }
        }
        private fun grantValidated(context: Context,name: File, displayName: String = name.name): Uri {
            val token=UUID.randomUUID().toString()
            val tokens=context.getSharedPreferences("export_grants",Context.MODE_PRIVATE)
            val now=System.currentTimeMillis()
            val edit=tokens.edit()
            for((key,value) in tokens.all){
                if(key.endsWith(".until") && value is Long && value<=now){
                    val expired = key.removeSuffix(".until")
                    edit.remove(key).remove(expired).remove("$expired.label")
                }
            }
            val label = displayName.substringAfterLast('/').substringAfterLast('\\').filterNot(Char::isISOControl).take(255).ifBlank { name.name }
            check(edit.putString("$token.label", label).putString(token,name.path).putLong("$token.until",now + GRANT_TTL).commit())
            return Uri.Builder().scheme("content").authority(context.packageName+".exports").appendPath(token).appendPath(name.name).build()
        }
    }
    private fun file(uri: Uri): File {
        val parts=uri.pathSegments
        if(parts.size!=2) throw FileNotFoundException()
        val grants=requireNotNull(context).getSharedPreferences("export_grants",Context.MODE_PRIVATE)
        val token=parts[0]
        if(grants.getLong("$token.until",0)<System.currentTimeMillis()) throw FileNotFoundException()
        val recorded=grants.getString(token,null) ?: throw FileNotFoundException()
        val file=File(recorded)
        if(file.canonicalPath!=recorded || file.name!=parts[1] || !file.isFile) throw FileNotFoundException()
        return file
    }
    override fun onCreate()=true
    override fun getType(uri:Uri)=when(val extension=file(uri).extension.lowercase()) {
        "parkbak" -> "application/gzip"
        "pdf" -> "application/pdf"
        "png","jpg","gif","webp","avif" -> android.webkit.MimeTypeMap.getSingleton().getMimeTypeFromExtension(extension) ?: "image/avif"
        "cbz" -> "application/vnd.comicbook+zip"
        else -> android.webkit.MimeTypeMap.getSingleton().getMimeTypeFromExtension(extension) ?: "application/octet-stream"
    }
    override fun openFile(uri:Uri,mode:String):ParcelFileDescriptor {
        if(mode!="r") throw FileNotFoundException()
        return ParcelFileDescriptor.open(file(uri),ParcelFileDescriptor.MODE_READ_ONLY)
    }
    override fun query(uri:Uri,projection:Array<out String>?,selection:String?,selectionArgs:Array<out String>?,sortOrder:String?):Cursor{
        val file=file(uri)
        val cols=projection?.filter { it==OpenableColumns.DISPLAY_NAME || it==OpenableColumns.SIZE } ?: listOf(OpenableColumns.DISPLAY_NAME,OpenableColumns.SIZE)
        val label = requireNotNull(context).getSharedPreferences("export_grants", Context.MODE_PRIVATE).getString(uri.pathSegments.first()+".label", file.name)
        return MatrixCursor(cols.toTypedArray()).apply { addRow(cols.map { if(it==OpenableColumns.SIZE) file.length() else label }) }
    }
    override fun insert(uri:Uri,values:ContentValues?):Uri?=throw UnsupportedOperationException()
    override fun update(uri:Uri,values:ContentValues?,selection:String?,selectionArgs:Array<out String>?):Int=throw UnsupportedOperationException()
    override fun delete(uri:Uri,selection:String?,selectionArgs:Array<out String>?):Int=throw UnsupportedOperationException()
}
