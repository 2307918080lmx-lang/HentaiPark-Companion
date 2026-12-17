package com.hentaipark.hentai_park

import android.app.Activity
import android.content.Context
import android.content.ContextWrapper
import android.graphics.Rect
import android.provider.Settings
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.findViewTreeLifecycleOwner
import android.view.KeyEvent
import android.view.MotionEvent
import android.view.View
import android.view.ViewConfiguration
import android.view.ViewGroup
import android.widget.FrameLayout
import androidx.media3.common.Player
import androidx.media3.ui.PlayerView
import androidx.media3.ui.TimeBar
import kotlin.math.abs
import kotlin.math.hypot
import kotlin.math.roundToLong

internal tailrec fun Context.activity(): Activity? = when (this) {
    is Activity -> this
    is ContextWrapper -> baseContext.activity()
    else -> null
}

@androidx.annotation.OptIn(androidx.media3.common.util.UnstableApi::class)
internal class VideoStage(context: Context, val playback: Player, val volume:()->Float, val changeVolume: (Float) -> Unit, val mute:()->Unit,
                          val fullscreen: (Boolean) -> Unit, controlsVisible: (Boolean) -> Unit,
                          val preview: (Long?) -> Unit) : FrameLayout(context) {
    private val display = PlayerView(context).apply {
        player = playback
        setFullscreenButtonClickListener { fullscreen(it) }
        setControllerVisibilityListener(PlayerView.ControllerVisibilityListener { controlsVisible(it == View.VISIBLE) })
    }
    fun updateFullscreen(active: Boolean) = display.setFullscreenButtonState(active)
    private val window = context.activity()?.window
    private val initialBrightness = window?.attributes?.screenBrightness ?: -1f
    private var requestedBrightness:Float?=null
    private var hostLifecycle:Lifecycle?=null
    private fun brightness(level:Float) {
        window?.let { w -> w.attributes=w.attributes.apply { screenBrightness=level } }
    }
    private val observer=LifecycleEventObserver { _,event ->
        when(event) {
            Lifecycle.Event.ON_STOP -> brightness(initialBrightness)
            Lifecycle.Event.ON_START -> requestedBrightness?.let(::brightness)
            else -> Unit
        }
    }
    override fun onAttachedToWindow() {
        super.onAttachedToWindow()
        hostLifecycle=findViewTreeLifecycleOwner()?.lifecycle
        hostLifecycle?.addObserver(observer)
    }
    override fun onDetachedFromWindow() {
        hostLifecycle?.removeObserver(observer)
        hostLifecycle=null
        brightness(initialBrightness)
        super.onDetachedFromWindow()
    }
    override fun dispatchKeyEvent(event:KeyEvent):Boolean {
        if (event.keyCode==KeyEvent.KEYCODE_M && event.hasNoModifiers()) {
            if (event.action==KeyEvent.ACTION_DOWN && event.repeatCount==0) mute()
            return true
        }
        return super.dispatchKeyEvent(event)
    }
    private val density = resources.displayMetrics.density
    private enum class Drag { SEEK, BRIGHTNESS, VOLUME }
    private var drag: Drag? = null
    private var enabledStart = false
    private var x0 = 0f
    private var y0 = 0f
    private var startTime = 0L
    private var startBrightness = 1f
    private var startVolume = 1f
    private var target = 0L
    private var lastTap = 0L
    private var tapX = 0f
    private var tapY = 0f
    private var previousSpeed: Float? = null
    private val boost = Runnable {
        if (enabledStart && drag == null && previousSpeed == null &&
            playback.currentMediaItem != null && !playback.isCurrentMediaItemLive) {
            previousSpeed = playback.playbackParameters.speed
            playback.setPlaybackSpeed(2f)
        }
    }

    init { addView(display, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT)) }
    private fun controlAt(view: View, x: Int, y: Int): Boolean {
        if (view.visibility != View.VISIBLE || !view.isShown) return false
        val rect = Rect()
        if (!view.getGlobalVisibleRect(rect) || !rect.contains(x, y)) return false
        if (view is TimeBar || (view !is ViewGroup && view.isClickable)) return true
        if (view is ViewGroup) for (i in 0 until view.childCount) {
            if (controlAt(view.getChildAt(i), x, y)) return true
        }
        return false
    }
    private fun cancelChild(event: MotionEvent) {
        val cancel = MotionEvent.obtain(event)
        cancel.action = MotionEvent.ACTION_CANCEL
        super.dispatchTouchEvent(cancel)
        cancel.recycle()
    }
    private fun endBoost(): Boolean {
        removeCallbacks(boost)
        val original = previousSpeed ?: return false
        previousSpeed = null
        playback.setPlaybackSpeed(original)
        return true
    }
    override fun onWindowFocusChanged(hasWindowFocus: Boolean) {
        super.onWindowFocusChanged(hasWindowFocus)
        if (!hasWindowFocus) {
            enabledStart = false
            endBoost()
        }
    }
    override fun dispatchTouchEvent(event: MotionEvent): Boolean {
        when (event.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                x0 = event.x
                y0 = event.y
                drag = null
                enabledStart = y0 >= 16 * density && y0 < height - 48 * density &&
                    !controlAt(display, event.rawX.toInt(), event.rawY.toInt())
                startTime = playback.currentPosition
                target = startTime
                startVolume = volume()
                startBrightness = window?.attributes?.screenBrightness?.takeIf { it >= 0 } ?:
                    (Settings.System.getInt(context.contentResolver, Settings.System.SCREEN_BRIGHTNESS, 128) / 255f)
                if (enabledStart) postDelayed(boost, ViewConfiguration.getLongPressTimeout().toLong())
            }
            MotionEvent.ACTION_MOVE -> if (enabledStart && width > 0 && height > 0) {
                val dx = event.x - x0
                val dy = event.y - y0
                if (drag == null && hypot(dx, dy) >= 12 * density) {
                    removeCallbacks(boost)
                    if (previousSpeed != null) return true
                    drag = when {
                        abs(dx) > abs(dy) && playback.isCurrentMediaItemSeekable -> Drag.SEEK
                        abs(dy) >= abs(dx) && x0 < width / 3f -> Drag.BRIGHTNESS
                        abs(dy) >= abs(dx) && x0 > width * 2 / 3f -> Drag.VOLUME
                        else -> null
                    }
                    if (drag != null) {
                        lastTap = 0
                        cancelChild(event)
                        parent.requestDisallowInterceptTouchEvent(true)
                    }
                }
                when (drag) {
                    Drag.SEEK -> {
                        val duration = playback.duration.coerceAtLeast(0)
                        target = (startTime + dx.toDouble() / width * minOf(duration, 120000L)).roundToLong().coerceIn(0, duration)
                        preview(target)
                    }
                    Drag.BRIGHTNESS -> {
                        val level=(startBrightness-dy/height).coerceIn(0f,1f)
                        requestedBrightness=level
                        brightness(level)
                    }
                    Drag.VOLUME -> changeVolume((startVolume - dy / height).coerceIn(0f, 1f))
                    null -> return super.dispatchTouchEvent(event)
                }
                return true
            }
            MotionEvent.ACTION_CANCEL, MotionEvent.ACTION_UP -> {
                if (endBoost()) {
                    cancelChild(event)
                    return true
                }
                if (drag != null) {
                    if (event.actionMasked == MotionEvent.ACTION_UP && drag == Drag.SEEK) playback.seekTo(target)
                    preview(null)
                    drag = null
                    parent.requestDisallowInterceptTouchEvent(false)
                    return true
                }
                if (enabledStart && event.actionMasked == MotionEvent.ACTION_UP && hypot(event.x - x0, event.y - y0) < 12 * density) {
                    val elapsed = event.eventTime - lastTap
                    if (elapsed in 1..ViewConfiguration.getDoubleTapTimeout().toLong() &&
                        hypot(x0 - tapX, y0 - tapY) < ViewConfiguration.get(context).scaledDoubleTapSlop) {
                        lastTap = 0
                        cancelChild(event)
                        when {
                            x0 <= width * .2f && playback.isCurrentMediaItemSeekable -> playback.seekTo((startTime - 5000).coerceAtLeast(0))
                            x0 >= width * .8f && playback.isCurrentMediaItemSeekable -> playback.seekTo(minOf(startTime + 5000, playback.duration.coerceAtLeast(0)))
                            playback.playWhenReady -> playback.pause()
                            else -> playback.play()
                        }
                        return true
                    }
                    lastTap = event.eventTime
                    tapX = x0
                    tapY = y0
                }
            }
        }
        return super.dispatchTouchEvent(event)
    }
    fun detach() {
        endBoost()
        display.setControllerVisibilityListener(null as PlayerView.ControllerVisibilityListener?)
        display.player = null
        window?.let { w ->
            val params = w.attributes
            params.screenBrightness = initialBrightness
            w.attributes = params
        }
    }
}
