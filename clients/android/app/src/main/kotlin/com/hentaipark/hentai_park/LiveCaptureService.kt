package com.hentaipark.hentai_park

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import android.os.PowerManager
import androidx.core.content.ContextCompat
import kotlinx.coroutines.*
import kotlinx.coroutines.flow.MutableStateFlow
import uniffi.park_ffi.CopyCatalog
import uniffi.park_ffi.Request

/** 录像寿命由用户的开始、停止操作与系统前台服务管理，页面离开时继续写同一卷。 */
class LiveCaptureService:Service(){
    private val scope=CoroutineScope(SupervisorJob()+Dispatchers.Main.immediate)
    private val requests=mutableMapOf<Pair<String,String>,Request>()
    private var wake:PowerManager.WakeLock?=null
    override fun onBind(intent:Intent?):IBinder?=null
    override fun onStartCommand(intent:Intent?,flags:Int,startId:Int):Int{
        if(intent==null){stopSelf(startId);return START_NOT_STICKY}
        val source=intent.getStringExtra("source").orEmpty()
        val work=intent.getStringExtra("work").orEmpty()
        val key=source to work
        if(intent.action==STOP){
            requests[key]?.cancel()
            if(requests.isEmpty())stopSelf(startId)
            return START_NOT_STICKY
        }
        if(intent.action!=START || source.isBlank() || work.isBlank()){if(requests.isEmpty())stopSelf(startId);return START_NOT_STICKY}
        if(key in requests)return START_NOT_STICKY
        val text=intent.getStringExtra("notice").orEmpty().ifBlank{"HentaiPark"}
        val manager=getSystemService(NotificationManager::class.java)
        if(Build.VERSION.SDK_INT>=26)manager.createNotificationChannel(NotificationChannel(CHANNEL,text,NotificationManager.IMPORTANCE_LOW))
        @Suppress("DEPRECATION")
        val builder=if(Build.VERSION.SDK_INT>=26)Notification.Builder(this,CHANNEL) else Notification.Builder(this)
        val open=PendingIntent.getActivity(this,NOTIFICATION,Intent(this,MainActivity::class.java)
            .addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP),PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        val note=builder.setSmallIcon(android.R.drawable.ic_menu_save).setContentTitle("HentaiPark").setContentText(text)
            .setContentIntent(open).setOngoing(true).setVisibility(Notification.VISIBILITY_SECRET).build()
        try{
            if(Build.VERSION.SDK_INT>=29)startForeground(NOTIFICATION,note,ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC) else startForeground(NOTIFICATION,note)
            if(wake==null)wake=getSystemService(PowerManager::class.java).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK,"HentaiPark:record").apply{setReferenceCounted(false);acquire()}
        }catch(_:RuntimeException){
            failures.value=failures.value+key
            if(requests.isEmpty())stopSelf(startId)
            return START_NOT_STICKY
        }
        val request=Request()
        requests[key]=request;busy.value=requests.keys.toSet();failures.value=failures.value-key
        scope.launch{
            try{
                withContext(Dispatchers.IO){
                    openLibrary(this@LiveCaptureService).use{db->
                        val proxy=updateSettings(this@LiveCaptureService).optString("proxy")
                        val service=AndroidSources.get(this@LiveCaptureService,proxy)
                        service.createRecording(db,source,work,intent.getStringExtra("title").orEmpty(),defaultDownloadDirectory(this@LiveCaptureService).path,request).use{
                            it.capture(service,request)
                        }
                    }
                }
            }catch(e:CancellationException){throw e}
            catch(_:Exception){failures.value=failures.value+key}
            finally{
                requests.remove(key);request.close();busy.value=requests.keys.toSet()
                if(requests.isEmpty()){stopForeground(STOP_FOREGROUND_REMOVE);stopSelf()}
            }
        }
        return START_NOT_STICKY
    }
    override fun onTaskRemoved(rootIntent:Intent?){requests.values.forEach(Request::cancel);super.onTaskRemoved(rootIntent)}
    override fun onTimeout(startId:Int,fgsType:Int){requests.values.forEach(Request::cancel);stopSelf(startId)}
    override fun onDestroy(){
        requests.values.forEach(Request::cancel);scope.cancel()
        wake?.let{if(it.isHeld)it.release()};wake=null
        super.onDestroy()
    }
    companion object{
        private const val CHANNEL="live_recordings"
        private const val NOTIFICATION=3003
        private const val START="com.hentaipark.hentai_park.RECORD"
        private const val STOP="com.hentaipark.hentai_park.STOP_RECORD"
        val busy=MutableStateFlow(emptySet<Pair<String,String>>())
        val failures=MutableStateFlow(emptySet<Pair<String,String>>())
        fun start(context:Context,source:String,work:String,title:String,text:String){
            try{ContextCompat.startForegroundService(context,Intent(context,LiveCaptureService::class.java).setAction(START)
                .putExtra("source",source).putExtra("work",work).putExtra("title",title).putExtra("notice",text))}
            catch(_:RuntimeException){failures.value=failures.value+(source to work)}
        }
        fun stop(context:Context,source:String,work:String){
            context.startService(Intent(context,LiveCaptureService::class.java).setAction(STOP).putExtra("source",source).putExtra("work",work))
        }
    }
}
