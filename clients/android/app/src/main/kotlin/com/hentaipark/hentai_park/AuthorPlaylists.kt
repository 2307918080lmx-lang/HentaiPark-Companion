package com.hentaipark.hentai_park

import android.system.Os
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import java.io.File
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import kotlin.coroutines.coroutineContext

internal data class AuthorPlaylist(
    val source: String,
    val url: String,
    val author: String,
    val items: List<JSONObject>,
    val current: String,
) {
    val key get() = source to url
    val index get() = items.indexOfFirst { it.getString("id") == current }

    fun visible(prefs: ReaderPreferences): AuthorPlaylist? {
        if (!prefs.hasBlockRules) return this
        val visible = prefs.contentFilter().use { filter ->
            if (filter.workMatch(source, "", "", emptyList(), listOf(author)) == "已屏蔽作者") return null
            items.filter { filter.matchItem(source, it) == null }
        }
        return visible.firstOrNull()?.let { first ->
            copy(items = visible, current = current.takeIf { id -> visible.any { it.getString("id") == id } } ?: first.getString("id"))
        }
    }

    fun document() = JSONObject().put("source", source).put("url", url).put("author", author)
        .put("items", JSONArray(items)).put("current", current)

    companion object {
        fun read(row: JSONObject): AuthorPlaylist {
            val items = row.getJSONArray("items")
            return AuthorPlaylist(row.getString("source"), row.getString("url"), row.getString("author"),
                List(items.length()) { items.getJSONObject(it) }, row.getString("current"))
                .also { require(it.index >= 0 && it.current.isNotBlank()) }
        }
    }
}

internal class AuthorPlaylistCollector {
    val items = linkedMapOf<String, JSONObject>()
    private val cursors = mutableSetOf<String>()
    var page = 1
        private set
    var cursor: String? = null
        private set
    var complete = false
        private set

    fun append(result: JSONObject) {
        val rows = result.getJSONArray("items")
        val additions = linkedMapOf<String, JSONObject>()
        for (index in 0 until rows.length()) {
            val row = rows.getJSONObject(index)
            val id = row.getString("id")
            val title = row.getString("title")
            require(id.isNotBlank() && title.isNotBlank())
            if (id in items || id in additions) continue
            val item = JSONObject().put("id", id).put("title", title)
            row.filterTags().takeIf { it.isNotEmpty() }?.let { item.put("tags", JSONArray(it)) }
            row.filterAuthors().takeIf { it.isNotEmpty() }?.let { item.put("authors", JSONArray(it)) }
            additions[id] = item
        }
        val next = (result.opt("cursor") as? String)?.takeIf(String::isNotBlank)
        val more = result.getBoolean("hasNext")
        require(!more || if (next == null) additions.isNotEmpty() else cursors.add(next))
        items.putAll(additions)
        page++
        cursor = next
        complete = !more
    }
}

// v0.15.6 在应用支持目录保存同一文件及字段，覆盖安装直接读回。
internal class AuthorPlaylistStore(private val file: File) {
    private val writes = Mutex()
    private var loaded = false
    var lists by mutableStateOf(emptyMap<Pair<String, String>, AuthorPlaylist>())
        private set

    suspend fun load() = writes.withLock {
        if (!loaded) {
            lists = withContext(Dispatchers.IO) {
                if (!file.exists()) emptyMap() else {
                    val stored = JSONArray(file.readText())
                    (0 until stored.length()).map { AuthorPlaylist.read(stored.getJSONObject(it)) }
                        .associateBy(AuthorPlaylist::key)
                }
            }
            loaded = true
        }
    }

    suspend fun save(list: AuthorPlaylist, canSave: () -> Boolean) = writes.withLock {
        if (canSave()) persist(list, canSave)
    }

    suspend fun select(list: AuthorPlaylist, canSave: () -> Boolean) = writes.withLock {
        val saved = lists[list.key] ?: return@withLock
        if (canSave() && saved.items.any { it.getString("id") == list.current }) {
            persist(saved.copy(current = list.current), canSave)
        }
    }

    private suspend fun persist(list: AuthorPlaylist, canSave: () -> Boolean) {
        val updated = lists + (list.key to list)
        val staging = File(file.parentFile, "author_playlists.json.new")
        try {
            withContext(Dispatchers.IO) {
                staging.outputStream().use {
                    it.write(JSONArray(updated.values.map(AuthorPlaylist::document)).toString().toByteArray())
                    it.fd.sync()
                }
            }
            coroutineContext.ensureActive()
            if (canSave()) {
                Os.rename(staging.path, file.path)
                lists = updated
            }
        } finally {
            if (staging.exists()) staging.delete()
        }
    }
}
