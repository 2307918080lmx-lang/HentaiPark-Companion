package com.hentaipark.hentai_park

import android.content.Context
import android.os.SystemClock
import androidx.compose.runtime.*
import kotlinx.coroutines.*
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import org.json.JSONArray
import org.json.JSONObject
import uniffi.park_ffi.*

internal fun JSONObject.entryArguments(): String? {
    val spec = optJSONObject("entryFeed") ?: return null
    val defaults = JSONObject()
    for (option in spec.optJSONArray("options").objects()) {
        if (option.has("default")) defaults.put(option.getString("key"), option.get("default"))
    }
    return JSONArray().put(spec.getString("key")).put(JSONObject().put("page", 1)
        .put("offset", 0).put("options", defaults).put("common", JSONObject())).toString()
}

internal class SiteDisplayOrder {
    data class Result(val group: Int, val elapsed: Long = 0)
    var results by mutableStateOf(emptyMap<String, Result>())
        private set
    var total by mutableIntStateOf(0)
        private set
    var done by mutableIntStateOf(0)
        private set

    fun clear() { results = emptyMap() }

    fun apply(sites: List<JSONObject>): List<JSONObject> {
        if (results.isEmpty()) return sites
        val output = sites.toMutableList()
        val groups = sites.indices.filter { sites[it].isOrdinarySite() && !sites[it].optBoolean("unavailable") }
            .groupBy { sites[it].optString("category") }
        for (positions in groups.values) {
            val sorted = positions.sortedWith(compareBy<Int> { results[sites[it].getString("key")]?.group ?: 1 }
                .thenBy { results[sites[it].getString("key")]?.elapsed ?: 0 })
            positions.forEachIndexed { i, position -> output[position] = sites[sorted[i]] }
        }
        return output
    }

    suspend fun measure(context: Context, proxy: String) = coroutineScope {
        done = 0
        total = 0
        val sites = JSONArray(sourceCall(context, proxy) { s,r -> s.discoverySources(r) }).objects()
            .filter { it.isOrdinarySite() && !it.optBoolean("unavailable") }
        total = sites.size
        val slots = Semaphore(12)
        val records = sites.map { site -> async {
            val id = site.getString("key")
            val value = slots.withPermit {
                withTimeoutOrNull(8_000) {
                    val start = SystemClock.elapsedRealtime()
                    try {
                        val args = site.entryArguments() ?: return@withTimeoutOrNull Result(1)
                        sourceCall(context, proxy) { s,r ->
                            val response = s.browse(id, BrowseMethod.FEED, args, r)
                            try {
                                if (response.confirmation != null) Result(1)
                                else {
                                    val document = JSONObject(requireNotNull(response.content))
                                    if (document.optJSONArray("items") == null && document.optJSONArray("sections") == null)
                                        throw org.json.JSONException("invalid feed")
                                    Result(0, SystemClock.elapsedRealtime() - start)
                                }
                            } finally { response.confirmation?.close() }
                        }
                    } catch (e: CancellationException) { throw e }
                    catch (_: SourceFailure.LoginRequired) { Result(1) }
                    catch (_: SourceFailure.Configuration) { Result(1) }
                    catch (_: SourceFailure.Cancelled) { Result(1) }
                    catch (_: SourceFailure.ConfirmationRequired) { Result(1) }
                    catch (_: SourceFailure.Unsupported) { Result(1) }
                    catch (error: Exception) { RuntimeJournal.sourceFailure(RuntimeJournal.Event.SourceProbe, error); Result(2) }
                } ?: Result(2).also { RuntimeJournal.record(RuntimeJournal.Event.SourceProbe, RuntimeJournal.Code.TIMEOUT) }
            }
            done++
            id to value
        } }.awaitAll()
        ensureActive()
        results = records.toMap()
    }
}
