package com.hentaipark.hentai_park

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.launch
import org.json.JSONObject
import uniffi.park_ffi.ProgressStore
import uniffi.park_ffi.SubscriptionSite

@Composable
internal fun SubscriptionEditor(
    store: ProgressStore, prefs: ReaderPreferences, original: JSONObject?, close: () -> Unit, saved: () -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var sites by remember { mutableStateOf<List<SubscriptionSite>?>(null) }
    var source by rememberSaveable { mutableStateOf(original?.getString("source").orEmpty()) }
    var dimension by rememberSaveable { mutableStateOf(original?.getString("dimension").orEmpty()) }
    var input by rememberSaveable { mutableStateOf(original?.getString("target").orEmpty()) }
    var label by rememberSaveable { mutableStateOf(original?.getString("label").orEmpty()) }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }
    var attempt by remember { mutableIntStateOf(0) }
    LaunchedEffect(prefs, attempt) {
        if (original != null) return@LaunchedEffect
        error = null
        try {
            val found = sourceCall(context, prefs.proxy) { service, request ->
                service.subscriptionSites(prefs.copy.locale(), request)
            }
            sites = found
            if (found.none { it.key == source }) {
                source = found.firstOrNull()?.key.orEmpty()
                dimension = found.firstOrNull()?.dimensions?.firstOrNull()?.key.orEmpty()
            }
        } catch (e: CancellationException) { throw e }
        catch (_: Exception) { error = "站点加载失败，请重试" }
    }
    val site = sites?.find { it.key == source }
    AlertDialog(
        onDismissRequest = { if (!busy) close() },
        title = { Text(prefs.tr(if (original == null) "添加订阅" else "编辑订阅")) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                if (original == null) {
                    if (sites == null && error == null) CircularProgressIndicator()
                    if (sites?.isEmpty() == true) Text(prefs.tr("不支持此订阅维度"))
                    if (site != null) {
                        SubscriptionChoice(prefs.tr("订阅站点"), site.name, !busy, sites.orEmpty().map { it.key to it.name }) { key ->
                            source = key
                            dimension = sites.orEmpty().first { it.key == key }.dimensions.first().key
                            error = null
                        }
                        SubscriptionChoice(prefs.tr("订阅维度"), site.dimensions.find { it.key == dimension }?.label.orEmpty(),
                            !busy, site.dimensions.map { it.key to it.label }) { dimension = it; error = null }
                    }
                }
                OutlinedTextField(input, { input = it }, enabled = !busy, singleLine = true, label = { Text(prefs.tr("订阅目标")) })
                OutlinedTextField(label, { label = it }, enabled = !busy, singleLine = true, label = { Text(prefs.tr("备注名称（可选）")) })
                error?.let { Text(prefs.tr(it)) }
                if (original == null && sites == null && error != null) {
                    TextButton(onClick = { attempt++ }) { Text(prefs.tr("重试")) }
                }
            }
        },
        confirmButton = {
            TextButton(enabled = !busy && input.isNotBlank() && source.isNotBlank() && dimension.isNotBlank(), onClick = {
                busy = true
                error = null
                scope.launch {
                    try {
                        val accepted = sourceCall(context, prefs.proxy) { service, request ->
                            service.saveSubscription(store, original?.getString("id"), source, dimension, input, label, request)
                        }
                        if (accepted) saved() else error = "该订阅目标已存在"
                    } catch (e: CancellationException) { throw e }
                    catch (_: Exception) { error = "订阅保存失败，请重试" }
                    finally { busy = false }
                }
            }) { Text(prefs.tr("保存")) }
        },
        dismissButton = { TextButton(onClick = close, enabled = !busy) { Text(prefs.tr("取消")) } },
    )
}

@Composable
private fun SubscriptionChoice(
    label: String, value: String, enabled: Boolean, choices: List<Pair<String, String>>, choose: (String) -> Unit,
) {
    var expanded by remember { mutableStateOf(false) }
    Column {
        Text(label, style = MaterialTheme.typography.labelMedium)
        Box {
            TextButton(enabled = enabled, onClick = { expanded = true }) { Text(value) }
            DropdownMenu(expanded, { expanded = false }) {
                choices.forEach { (id, name) ->
                    DropdownMenuItem(text = { Text(name) }, onClick = { expanded = false; choose(id) })
                }
            }
        }
    }
}
