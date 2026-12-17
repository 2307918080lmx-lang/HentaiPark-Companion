package com.hentaipark.hentai_park

import android.content.ClipData
import android.content.ClipboardManager
import android.view.Gravity
import android.view.ActionMode
import android.view.Menu
import android.view.MenuItem
import android.widget.TextView
import android.util.TypedValue
import kotlin.math.roundToInt
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.unit.isSpecified
import androidx.compose.ui.viewinterop.AndroidView
import kotlinx.coroutines.CancellationException

@Composable
internal fun SelectableArticleText(body:String,prefs:ReaderPreferences,style:TextStyle) {
    val context=LocalContext.current
    val color=LocalContentColor.current.toArgb()
    val label=prefs.tr("翻译")
    var selected by remember(body){mutableStateOf<String?>(null)}
    val select by rememberUpdatedState<(String)->Unit> {selected=it}
    AndroidView(factory={ctx->TextView(ctx).apply {
        setTextIsSelectable(true)
        setPadding(0,0,0,0)
        customSelectionActionModeCallback=object:ActionMode.Callback {
            override fun onCreateActionMode(mode:ActionMode,menu:Menu):Boolean {
                menu.add(Menu.NONE,android.R.id.custom,Menu.NONE,label)
                return true
            }
            override fun onPrepareActionMode(mode:ActionMode,menu:Menu)=false
            override fun onDestroyActionMode(mode:ActionMode) {}
            override fun onActionItemClicked(mode:ActionMode,item:MenuItem):Boolean {
                if(item.itemId!=android.R.id.custom) return false
                val start=minOf(selectionStart,selectionEnd)
                val end=maxOf(selectionStart,selectionEnd)
                if(start>=0 && end>start && end<=text.length) select(text.subSequence(start,end).toString())
                mode.finish()
                return true
            }
        }
    }},update={view->
        view.setTextColor(color)
        if(style.fontSize.isSpecified) view.setTextSize(android.util.TypedValue.COMPLEX_UNIT_SP,style.fontSize.value)
        val metrics = view.resources.displayMetrics
        view.letterSpacing = when {
            style.letterSpacing.isEm -> style.letterSpacing.value
            style.letterSpacing.isSp && view.textSize > 0f ->
                TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_SP, style.letterSpacing.value, metrics) / view.textSize
            else -> 0f
        }
        if (style.lineHeight.isSpecified) {
            val height = if (style.lineHeight.isEm) view.textSize * style.lineHeight.value
                else TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_SP, style.lineHeight.value, metrics)
            val target = height.roundToInt()
            androidx.core.widget.TextViewCompat.setLineHeight(view, target)
            view.minHeight = target
            view.gravity = Gravity.START or Gravity.CENTER_VERTICAL
        }
        if(view.text.toString()!=body) view.text=body
    },modifier=Modifier.fillMaxWidth())
    val text=selected ?: return
    var result by remember(text){mutableStateOf<String?>(null)}
    var failed by remember(text){mutableStateOf(false)}
    var attempt by remember {mutableIntStateOf(0)}
    LaunchedEffect(text,attempt,prefs.proxy,prefs.copy.locale()){
        failed=false;result=null
        try{result=translate(context,prefs.proxy,text,translationCode(prefs.copy.locale()))}
        catch(e:CancellationException){throw e}
        catch(_:Exception){failed=true}
    }
    AlertDialog(onDismissRequest={selected=null},title={Text(label)},text={Column(Modifier.verticalScroll(rememberScrollState())) {
        androidx.compose.foundation.text.selection.SelectionContainer {Text(text)}
        result?.let { value->androidx.compose.foundation.text.selection.SelectionContainer {Text(value)} }
        if(failed) Failure("翻译失败，请重试",prefs::tr){attempt++}
        else if(result==null) LinearProgressIndicator()
    }},confirmButton={TextButton(enabled=result!=null,onClick={
        result?.let{context.getSystemService(ClipboardManager::class.java).setPrimaryClip(ClipData.newPlainText("",it))}
    }){Text(prefs.tr("复制译文"))}},dismissButton={TextButton(onClick={selected=null}){Text(prefs.tr("关闭"))}})
}
