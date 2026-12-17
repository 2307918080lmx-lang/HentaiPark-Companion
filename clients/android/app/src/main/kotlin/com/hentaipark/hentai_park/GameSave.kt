package com.hentaipark.hentai_park

import android.content.Context
import android.webkit.WebView
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import org.json.JSONObject
import org.json.JSONTokener
import uniffi.park_ffi.OnlineGame
import java.io.File
import kotlin.coroutines.resume

internal const val gameSaveLimit=8*1024*1024

private suspend fun WebView.evaluate(script:String):String?=suspendCancellableCoroutine{continuation->
    evaluateJavascript(script){if(continuation.isActive)continuation.resume(it)}
}

private fun origin(view:WebView,target:OnlineGame):String {
    val address=requireNotNull(view.url)
    require(target.allowsDocument(address))
    val uri=java.net.URI(address)
    return "https://"+requireNotNull(uri.host).lowercase()
}

internal suspend fun gameSnapshot(view:WebView,source:String,target:OnlineGame):JSONObject {
    val expected=origin(view,target)
    // 页面可能正在导航，取值之前在同一个 JS 任务中再次核对 origin。
    val raw=requireNotNull(view.evaluate("""(()=>{
        if(location.origin!==${JSONObject.quote(expected)})return null;
        const items=Object.create(null);
        for(let i=0;i<localStorage.length;i++){const k=localStorage.key(i);items[k]=localStorage.getItem(k);}
        const json=JSON.stringify(items);return json.length<=${gameSaveLimit}?json:null;
    })()"""))
    val entries=JSONTokener(raw).nextValue() as? String ?: error("invalid_game_save")
    require(entries.toByteArray().size<=gameSaveLimit)
    return JSONObject().put("source",source).put("game",target.storageId()).put("origin",expected).put("localStorage",JSONObject(entries))
}

internal fun validateGameSave(data:JSONObject,source:String,target:OnlineGame){
    require(data.opt("source")==source && data.opt("game")==target.storageId())
    val raw=data.opt("origin") as? String ?: error("invalid_game_save")
    require(target.allowsDocument(raw))
    require(raw=="https://"+java.net.URI(raw).host.lowercase())
    val entries=data.getJSONObject("localStorage")
    require(entries.keys().asSequence().all{entries.get(it) is String})
}

internal suspend fun importGameSave(context:Context,view:WebView,source:String,target:OnlineGame,data:JSONObject){
    validateGameSave(data,source,target)
    val current=gameSnapshot(view,source,target)
    require(current.getString("origin")==data.getString("origin"))
    withContext(Dispatchers.IO){
        val directory=File(context.filesDir,"park/online_game_saves")
        check(directory.isDirectory || directory.mkdirs())
        val stem=target.profileName().removePrefix("park_game_")
        val prior=File.createTempFile(stem+"_",".tmp",directory)
        try{
            prior.outputStream().use{it.write(current.toString().toByteArray());it.fd.sync()}
            android.system.Os.rename(prior.path,File(directory,prior.nameWithoutExtension+".json").path)
            val fd=android.system.Os.open(directory.path,android.system.OsConstants.O_RDONLY,0)
            try{android.system.Os.fsync(fd)}finally{android.system.Os.close(fd)}
        }finally{prior.delete()}
    }
    val address=JSONObject.quote(data.getString("origin"))
    val before=JSONObject.quote(current.getJSONObject("localStorage").toString())
    val incoming=JSONObject.quote(data.getJSONObject("localStorage").toString())
    val result=view.evaluate("""(()=>{
        if(location.origin!==$address)return false;
        const old=JSON.parse($before), next=JSON.parse($incoming);
        if(Object.keys(old).length!==localStorage.length || !Object.keys(old).every(k=>localStorage.getItem(k)===old[k]))return false;
        function replace(items){localStorage.clear();for(const [k,v] of Object.entries(items))localStorage.setItem(k,v);}
        try{replace(next);return true;}catch(e){try{replace(old);}catch(_){}return false;}
    })()""")
    check(result=="true")
    view.reload()
}
