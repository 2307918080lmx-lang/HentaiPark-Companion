package com.hentaipark.hentai_park

import android.content.Context
import android.media.AudioAttributes
import android.media.AudioManager
import android.speech.tts.TextToSpeech
import android.speech.tts.UtteranceProgressListener
import java.util.Locale
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.job

/** 每个章节的朗读任务单独持有引擎和焦点，协程取消时停止旧音频。 */
@Suppress("DEPRECATION")
internal suspend fun readNovelAloud(context: Context, text: String, offset: Int, language: String,
                                    rate: Float, onPosition: suspend (Int) -> Unit) {
    if (offset >= text.length) return
    val ready = CompletableDeferred<Int>()
    val engine = TextToSpeech(context.applicationContext) { ready.complete(it) }
    val manager = context.getSystemService(AudioManager::class.java)
    val job = currentCoroutineContext().job
    val focus = AudioManager.OnAudioFocusChangeListener { change ->
        if (change < 0) job.cancel(CancellationException("audio focus"))
    }
    var focused = false
    try {
        check(ready.await() == TextToSpeech.SUCCESS)
        val locale = Locale.forLanguageTag(language.replace('_','-'))
        val voice = listOf(locale, Locale.forLanguageTag(locale.language)).firstOrNull {
            it.language.isNotEmpty() && engine.isLanguageAvailable(it) >= TextToSpeech.LANG_AVAILABLE
        }
        check(voice != null && engine.setLanguage(voice) >= TextToSpeech.LANG_AVAILABLE)
        check(engine.setSpeechRate(rate.coerceIn(.2f,.8f) * 2) == TextToSpeech.SUCCESS)
        engine.setAudioAttributes(AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA)
            .setContentType(AudioAttributes.CONTENT_TYPE_SPEECH).build())
        focused = manager.requestAudioFocus(focus, AudioManager.STREAM_MUSIC,
            AudioManager.AUDIOFOCUS_GAIN_TRANSIENT) == AudioManager.AUDIOFOCUS_REQUEST_GRANTED
        check(focused)
        var start = text.safeOffset(offset)
        while (start < text.length) {
            currentCoroutineContext().ensureActive()
            val paragraph = text.indexOf("\n\n", start).let { if (it < 0) text.length else it }
            val end = text.safeOffset(minOf(paragraph, start + 800))
            val chunk = text.substring(start,end).trim()
            if (chunk.isNotEmpty()) {
                val token = start.toString()
                val spoken = CompletableDeferred<Boolean>()
                engine.setOnUtteranceProgressListener(object : UtteranceProgressListener() {
                    override fun onStart(id: String?) {}
                    override fun onDone(id: String?) { if (id == token) spoken.complete(true) }
                    override fun onError(id: String?) { if (id == token) spoken.complete(false) }
                    override fun onStop(id: String?, interrupted: Boolean) { if (id == token) spoken.complete(false) }
                })
                onPosition(start)
                currentCoroutineContext().ensureActive()
                check(engine.speak(chunk, TextToSpeech.QUEUE_FLUSH, null, token) == TextToSpeech.SUCCESS)
                check(spoken.await())
            }
            start = end
            while (start < text.length && text[start] == '\n') start++
        }
    } finally {
        engine.stop()
        engine.shutdown()
        if (focused) manager.abandonAudioFocus(focus)
    }
}
