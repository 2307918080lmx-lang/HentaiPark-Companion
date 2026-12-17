package com.hentaipark.hentai_park

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.launch
import org.json.JSONArray
import org.json.JSONObject
import uniffi.park_ffi.SitePreference
import uniffi.park_ffi.SourceFailure

@Composable
internal fun SiteInteractionDialog(source:String,id:String,prefs:ReaderPreferences,dismiss:()->Unit){
    val context=LocalContext.current
    val scope=rememberCoroutineScope()
    var rows by remember{mutableStateOf(emptyList<JSONObject>())}
    var error by remember{mutableStateOf<String?>(null)}
    var busy by remember{mutableStateOf(true)}
    var refresh by remember{mutableIntStateOf(0)}
    var pending by remember{mutableStateOf<SitePreference?>(null)}
    var label by remember{mutableStateOf("")}
    var ratingMenu by remember{mutableStateOf(false)}
    suspend fun update(change:SitePreference?){
        try{rows=JSONArray(sourceCall(context,prefs.proxy){s,r->s.siteInteractions(source,id,change,r)}).objects();error=null}
        catch(e:CancellationException){throw e}
        catch(e:Exception){error=if(e is SourceFailure.Unsupported)"原站互动数据无效" else sourceMessage(e)}
        finally{busy=false}
    }
    LaunchedEffect(source,id,refresh){busy=true;update(null)}
    fun propose(change:SitePreference,title:String){label=title;pending=change}
    AlertDialog(onDismissRequest={if(!busy || pending==null)dismiss()},title={Text(prefs.tr("原站互动"))},text={
        Column(Modifier.verticalScroll(rememberScrollState()),verticalArrangement=Arrangement.spacedBy(8.dp)){
            val problem=error
            when {
                busy->LinearProgressIndicator(Modifier.fillMaxWidth())
                pending!=null->{Text(label);Text(prefs.tr("使用当前登录账号，保存到原站用于表达喜好"))}
                problem!=null->Failure(problem,prefs::tr){refresh++}
                else->rows.forEach{row->
                    val type=row.getString("type")
                    if(type=="rating"){
                        val name=prefs.tr("原站评分")
                        Box{
                            OutlinedButton(onClick={ratingMenu=true}){Text(if(row.isNull("value"))name else name+" · "+row.get("value"))}
                            DropdownMenu(ratingMenu,{ratingMenu=false}){
                                (1..10).forEach{n->
                                    val stars=n/2.0
                                    DropdownMenuItem(text={Text(stars.toString())},onClick={ratingMenu=false;propose(SitePreference.Rating(stars),"$name · $stars")})
                                }
                            }
                        }
                        if(row.isNull("value"))Text(prefs.tr("原站未提供个人评分"))
                    }else{
                        val now=row.getBoolean("value")
                        val title=prefs.tr(if(type=="like")"原站点赞" else "原站收藏")
                        val canChange=!now || row.optBoolean("canUnset",true)
                        TextButton(enabled=canChange,onClick={
                            val next=if(type=="like")SitePreference.Like(!now) else SitePreference.Favorite(!now)
                            propose(next,if(now)title+" · "+prefs.tr("取消原站喜好") else title)
                        }){Text(title+" · "+prefs.tr(if(!canChange)"已点赞，原站不支持取消" else if(now)"已保存到原站" else "未保存到原站"))}
                    }
                }
            }
        }
    },confirmButton={
        if(pending!=null)TextButton(enabled=!busy,onClick={
            val change=pending ?: return@TextButton
            pending=null;busy=true;scope.launch{update(change)}
        }){Text(prefs.tr("确定"))}
        else TextButton(onClick=dismiss){Text(prefs.tr("完成"))}
    },dismissButton={if(pending!=null)TextButton(onClick={pending=null}){Text(prefs.tr("取消"))}})
}
