package com.hentaipark.hentai_park

import android.graphics.Paint
import android.os.SystemClock
import android.provider.Settings
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.graphics.nativeCanvas
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import kotlinx.coroutines.*
import kotlinx.coroutines.channels.Channel
import uniffi.park_ffi.ChatMessage
import uniffi.park_ffi.LiveChatOutput

@Composable
internal fun ChatArea(prefs:ReaderPreferences){
    var menu by remember{mutableStateOf(false)}
    val scope=rememberCoroutineScope()
    val names=mapOf("topQuarter" to "上方四分之一","topHalf" to "上半屏","bottomHalf" to "下半屏","full" to "全屏")
    Box{
        TextButton(onClick={menu=true}){Text(prefs.tr(names[prefs.danmakuArea] ?: "上半屏"))}
        DropdownMenu(menu,{menu=false}){names.forEach{(key,label)->DropdownMenuItem(text={Text(prefs.tr(label))},onClick={
            menu=false;scope.launch{try{prefs.saveDanmakuArea(key)}catch(e:CancellationException){throw e}catch(_:Exception){}}
        })}}
    }
}
private data class RowText(val text:String,val received:Long)
private data class Flight(val row:RowText,val lane:Int,val start:Long,val width:Float)
@Composable
internal fun LiveChat(source:String,work:String,prefs:ReaderPreferences){
    val context=LocalContext.current.applicationContext
    val lifecycle=LocalLifecycleOwner.current.lifecycle
    var visible by remember{mutableStateOf(lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED))}
    DisposableEffect(lifecycle){
        val observer=LifecycleEventObserver{_,_->visible=lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)}
        lifecycle.addObserver(observer);onDispose{lifecycle.removeObserver(observer)}
    }
    if(!visible)return
    val density=LocalDensity.current
    val paint=remember(density){Paint(Paint.ANTI_ALIAS_FLAG).apply{
        color=android.graphics.Color.WHITE;textSize=with(density){15.sp.toPx()}
        setShadowLayer(3f,1f,1f,android.graphics.Color.BLACK)
    }}
    val pending=remember(source,work){ArrayDeque<RowText>()}
    val flights=remember{mutableStateListOf<Flight>()}
    var revision by remember{mutableIntStateOf(0)}
    var retry by remember{mutableIntStateOf(0)}
    var failed by remember{mutableStateOf(false)}
    var connected by remember{mutableStateOf(false)}
    LaunchedEffect(source,work,retry){
        for(wait in listOf(0L,1000L,3000L,7000L)){
            connected=false;failed=false;pending.clear();flights.clear()
            delay(wait)
            try{
                coroutineScope {
                    val events=Channel<List<ChatMessage>>(32)
                    val consumer=launch{
                        for(rows in events){
                            if(rows.isEmpty()){connected=true;continue}
                            for(row in rows){
                                val text=(if(row.author.isEmpty())row.text else row.author+" · "+row.text).replace('\n',' ').replace('\r',' ')
                                pending.addLast(RowText(text,SystemClock.elapsedRealtime()));while(pending.size>24)pending.removeFirst()
                            }
                            revision++
                        }
                    }
                    try{
                        sourceCall(context,prefs.proxy){s,r->s.listenLiveChat(source,work,r,object:LiveChatOutput{
                            override fun connected(){events.trySend(emptyList())}
                            override fun messages(rows:List<ChatMessage>){if(events.trySend(rows).isFailure)r.cancel()}
                        })}
                    }finally{events.close();consumer.cancelAndJoin()}
                }
            }catch(e:CancellationException){throw e}catch(_:Exception){failed=true}
        }
    }
    val reduce=Settings.Global.getFloat(context.contentResolver,Settings.Global.ANIMATOR_DURATION_SCALE,1f)==0f
    BoxWithConstraints(Modifier.fillMaxSize().clipToBounds()){
        val area=prefs.danmakuArea
        val height=maxHeight*when(area){"topQuarter"->.25f;"full"->1f;else->.5f}
        val width=with(density){maxWidth.toPx()}
        val rowHeight=paint.textSize*1.5f
        val lanes=(with(density){height.toPx()}/rowHeight).toInt().coerceIn(1,16)
        val speed=with(density){85.dp.toPx()}/1000f
        var now by remember{mutableLongStateOf(SystemClock.elapsedRealtime())}
        LaunchedEffect(width,area,lanes){flights.clear()}
        LaunchedEffect(revision,width,area,lanes,reduce){
            while(pending.isNotEmpty() || flights.isNotEmpty()){
                now=SystemClock.elapsedRealtime()
                flights.removeAll{f->if(reduce)now-f.start>4000 else (now-f.start)*speed>=width+f.width}
                while(pending.firstOrNull()?.let{now-it.received>4000}==true)pending.removeFirst()
                for(lane in 0 until lanes){
                    if(pending.isEmpty() || flights.size>=16)break
                    if(flights.any{it.lane==lane && (reduce || (now-it.start)*speed<it.width+paint.textSize*2)})continue
                    val row=pending.removeFirst();flights.add(Flight(row,lane,now,paint.measureText(row.text)))
                }
                if(reduce)delay(100)else withFrameNanos{}
            }
        }
        val text=flights.joinToString("\n"){it.row.text}
        Canvas(Modifier.fillMaxWidth().height(height).align(if(area=="bottomHalf")Alignment.BottomStart else Alignment.TopStart)
            .clipToBounds().semantics{contentDescription=text}){
            flights.forEach{f->
                val x=if(reduce)0f else width-(now-f.start)*speed
                drawContext.canvas.nativeCanvas.drawText(f.row.text,x,(f.lane+1)*rowHeight-paint.descent(),paint)
            }
        }
        if(failed)TextButton(onClick={retry++},modifier=Modifier.align(Alignment.BottomStart)){Text(prefs.tr("重试弹幕"))}
        else if(!connected)Text(prefs.tr("弹幕连接中"),modifier=Modifier.align(Alignment.BottomStart))
    }
}
