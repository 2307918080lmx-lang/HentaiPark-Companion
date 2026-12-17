package com.hentaipark.hentai_park

import android.content.ContentResolver
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.ImageDecoder
import android.graphics.Matrix
import android.media.ExifInterface
import android.net.Uri
import android.os.Build
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.unit.dp
import java.io.ByteArrayOutputStream
import kotlin.math.roundToInt

internal data class SearchPicture(val bitmap:Bitmap,val png:ByteArray)

internal fun readSearchPicture(resolver:ContentResolver,uri:Uri):SearchPicture {
    val bitmap=if(Build.VERSION.SDK_INT>=28){
        ImageDecoder.decodeBitmap(ImageDecoder.createSource(resolver,uri)){decoder,info,_->
            val size=info.size
            val ratio=(2048.0/maxOf(size.width,size.height)).coerceAtMost(1.0)
            decoder.setTargetSize((size.width*ratio).roundToInt().coerceAtLeast(1),(size.height*ratio).roundToInt().coerceAtLeast(1))
            decoder.allocator=ImageDecoder.ALLOCATOR_SOFTWARE
            decoder.setTargetColorSpace(android.graphics.ColorSpace.get(android.graphics.ColorSpace.Named.SRGB))
        }
    }else{
        val options=BitmapFactory.Options().apply{inJustDecodeBounds=true}
        resolver.openInputStream(uri)?.use{BitmapFactory.decodeStream(it,null,options)}
        require(options.outWidth>0 && options.outHeight>0)
        options.inJustDecodeBounds=false
        while(maxOf(options.outWidth,options.outHeight)/options.inSampleSize.coerceAtLeast(1)>2048)
            options.inSampleSize=options.inSampleSize.coerceAtLeast(1)*2
        val decoded=requireNotNull(resolver.openInputStream(uri)?.use{BitmapFactory.decodeStream(it,null,options)})
        val rotation=try{resolver.openInputStream(uri)?.use{ExifInterface(it).getAttributeInt(ExifInterface.TAG_ORIENTATION,1)}}catch(_:java.io.IOException){null}
        val transform=Matrix().apply{
            when(rotation){2->setScale(-1f,1f);3->setRotate(180f);4->setScale(1f,-1f)
                5->{setRotate(90f);postScale(-1f,1f)};6->setRotate(90f);7->{setRotate(-90f);postScale(-1f,1f)};8->setRotate(-90f)}
        }
        Bitmap.createBitmap(decoded,0,0,decoded.width,decoded.height,transform,true)
    }
    return encodeSearchPicture(bitmap)
}

internal fun encodeSearchPicture(bitmap:Bitmap):SearchPicture {
    var scaled=bitmap
    while(true){
        val bytes=ByteArrayOutputStream()
        check(scaled.compress(Bitmap.CompressFormat.PNG,100,bytes))
        if(bytes.size()<=1_800_000)return SearchPicture(scaled,bytes.toByteArray())
        val ratio=kotlin.math.sqrt(1_800_000.0/bytes.size())*.95
        scaled=Bitmap.createScaledBitmap(scaled,(scaled.width*ratio).toInt().coerceAtLeast(1),
            (scaled.height*ratio).toInt().coerceAtLeast(1),true)
    }
}

@Composable
internal fun CropPicture(bitmap:Bitmap,prefs:ReaderPreferences,close:()->Unit,apply:(Bitmap)->Unit){
    var start by remember(bitmap){mutableStateOf(Offset.Zero)}
    var end by remember(bitmap){mutableStateOf(Offset(1f,1f))}
    val rect=Rect(minOf(start.x,end.x),minOf(start.y,end.y),maxOf(start.x,end.x),maxOf(start.y,end.y))
    AlertDialog(onDismissRequest=close,title={Text(prefs.tr("裁剪图片"))},text={
        Column{
            Text(prefs.tr("在图片上拖动选择区域；保留需要识别的画面"))
            BoxWithConstraints(Modifier.fillMaxWidth().heightIn(max=380.dp),contentAlignment=Alignment.Center){
                val aspect=bitmap.width.toFloat()/bitmap.height
                val w=minOf(maxWidth,maxHeight*aspect)
                Box(Modifier.width(w).aspectRatio(aspect)){
                    Image(bitmap.asImageBitmap(),prefs.tr("待反搜图片"),Modifier.fillMaxSize())
                    Canvas(Modifier.fillMaxSize().pointerInput(bitmap){
                        fun norm(point:Offset)=Offset((point.x/size.width).coerceIn(0f,1f),(point.y/size.height).coerceIn(0f,1f))
                        detectDragGestures(onDragStart={start=norm(it);end=start}){change,_->end=norm(change.position);change.consume()}
                    }){
                        val left=rect.left*size.width;val top=rect.top*size.height
                        val box=androidx.compose.ui.geometry.Size(rect.width*size.width,rect.height*size.height)
                        drawRect(Color.Black,Offset(left,top),box,style=Stroke(4.dp.toPx()))
                        drawRect(Color.White,Offset(left,top),box,style=Stroke(2.dp.toPx()))
                    }
                }
            }
        }
    },confirmButton={TextButton(enabled=rect.width*bitmap.width>=1 && rect.height*bitmap.height>=1,onClick={
        val x=(rect.left*bitmap.width).toInt().coerceIn(0,bitmap.width-1)
        val y=(rect.top*bitmap.height).toInt().coerceIn(0,bitmap.height-1)
        apply(Bitmap.createBitmap(bitmap,x,y,(rect.right*bitmap.width).roundToInt().coerceIn(x+1,bitmap.width)-x,
            (rect.bottom*bitmap.height).roundToInt().coerceIn(y+1,bitmap.height)-y))
    }){Text(prefs.tr("应用裁剪"))}},dismissButton={TextButton(onClick=close){Text(prefs.tr("取消"))}})
}
