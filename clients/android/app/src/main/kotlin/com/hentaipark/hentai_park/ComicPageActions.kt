package com.hentaipark.hentai_park

import android.content.ClipData
import android.content.Context
import android.content.Intent
import android.graphics.BitmapFactory
import android.os.Environment
import android.provider.MediaStore
import java.io.File
import java.io.IOException
import java.util.UUID

/** 在持有图片租约期间复制实际显示的文件，接收方不直接访问下载目录。 */
internal fun exportReaderPage(context: Context, original: File, work: String, index: Int, share: Boolean): Intent? {
    val info = BitmapFactory.Options().apply { inJustDecodeBounds = true }
    BitmapFactory.decodeFile(original.path, info)
    val mime = info.outMimeType ?: throw IOException()
    val extension = when (mime) {
        "image/jpeg" -> "jpg"
        "image/png" -> "png"
        "image/webp" -> "webp"
        "image/gif" -> "gif"
        "image/avif" -> "avif"
        else -> throw IOException()
    }
    val stem = exportStem(work)
    val name = "hentaipark_${stem}_${index + 1}.$extension"
    if (share) {
        val root = File(context.cacheDir, "shared-pages")
        // 已发出的读取授权有效一天，期间保留独立副本。
        root.listFiles()?.filter { it.lastModified() < System.currentTimeMillis() - 86_400_000L }
            ?.forEach { it.deleteRecursively() }
        val dir = File(root, UUID.randomUUID().toString())
        if (!dir.mkdirs()) throw IOException()
        val file = File(dir, name)
        try {
            original.copyTo(file)
            val uri = ExportFileProvider.grant(context, file)
            return Intent(Intent.ACTION_SEND).setType(mime).putExtra(Intent.EXTRA_STREAM, uri)
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION).apply {
                    clipData = ClipData.newRawUri(name, uri)
                }
        } catch (e: Exception) {
            file.delete()
            dir.delete()
            throw e
        }
    }
    saveToGallery(context, MediaExport(MediaStore.Images.Media.EXTERNAL_CONTENT_URI,
        Environment.DIRECTORY_PICTURES + "/HentaiPark", name, mime, extension)) { original.inputStream() }
    return null
}
