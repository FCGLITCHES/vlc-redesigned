package com.fcglitches.vlcredesign.playback

import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.media3.exoplayer.ExoPlayer

/**
 * Pauses playback after a delay or at the end of the current item. The last few seconds
 * fade the volume out so sleep does not end on an abrupt cut.
 */
object SleepTimer {
    val MINUTE_CHOICES = listOf(5, 10, 15, 30, 45, 60, 90)
    private const val FADE_MS = 8_000L

    /** elapsedRealtime at which playback pauses, 0 when no countdown runs. */
    var endsAt by mutableLongStateOf(0L); private set
    var atEndOfItem by mutableStateOf(false); private set
    val isActive: Boolean get() = endsAt > 0 || atEndOfItem

    private val handler = Handler(Looper.getMainLooper())
    private var player: ExoPlayer? = null

    private val fade = object : Runnable {
        override fun run() {
            val p = player ?: return
            val left = endsAt - SystemClock.elapsedRealtime()
            if (left <= 0) {
                p.pause()
                p.volume = 1f
                endsAt = 0
                return
            }
            if (left < FADE_MS) p.volume = left.toFloat() / FADE_MS
            handler.postDelayed(this, if (left < FADE_MS) 200 else (left - FADE_MS).coerceAtMost(1000))
        }
    }

    fun start(minutes: Int, player: ExoPlayer) {
        cancel()
        this.player = player
        endsAt = SystemClock.elapsedRealtime() + minutes * 60_000L
        handler.post(fade)
    }

    fun endOfItem(player: ExoPlayer) {
        cancel()
        this.player = player
        atEndOfItem = true
        player.pauseAtEndOfMediaItems = true
    }

    fun remainingMs(): Long = if (endsAt > 0) (endsAt - SystemClock.elapsedRealtime()).coerceAtLeast(0) else 0

    /** Called by the service once the player stopped at the end of an item. */
    fun onItemEndPause() {
        if (!atEndOfItem) return
        player?.pauseAtEndOfMediaItems = false
        atEndOfItem = false
    }

    fun cancel() {
        handler.removeCallbacks(fade)
        player?.let {
            it.volume = 1f
            if (atEndOfItem) it.pauseAtEndOfMediaItems = false
        }
        endsAt = 0
        atEndOfItem = false
    }
}
