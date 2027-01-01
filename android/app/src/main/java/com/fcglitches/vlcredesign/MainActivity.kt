package com.fcglitches.vlcredesign

import android.app.PictureInPictureParams
import android.content.Context
import android.content.Intent
import android.content.res.Configuration
import android.graphics.Color
import android.media.AudioManager
import android.os.Bundle
import android.util.Rational
import android.view.KeyEvent
import android.view.MotionEvent
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.viewModels
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.gestures.LocalBringIntoViewSpec
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.platform.LocalDensity
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import com.fcglitches.vlcredesign.ui.App
import com.fcglitches.vlcredesign.ui.LocalTv
import com.fcglitches.vlcredesign.ui.TvScroll
import com.fcglitches.vlcredesign.ui.VlcTheme
import kotlin.math.roundToInt

@OptIn(ExperimentalFoundationApi::class)
class MainActivity : ComponentActivity() {
    private val vm: AppViewModel by viewModels()

    private val gamepad = Gamepad(
        send = { if (!answer(it)) startButton(it) },
        volume = { step ->
            if (playerShowing) getSystemService(AudioManager::class.java)
                .adjustStreamVolume(AudioManager.STREAM_MUSIC, if (step > 0) AudioManager.ADJUST_RAISE else AudioManager.ADJUST_LOWER, AudioManager.FLAG_SHOW_UI)
        },
    )
    private val playerShowing get() = vm.playerOpen && vm.playerKeys != null

    /** Everything a little larger on a television: the screens are laid out for reading at arm's length. */
    override fun attachBaseContext(newBase: Context) {
        super.attachBaseContext(newBase)
        if (!newBase.isTelevision()) return
        applyOverrideConfiguration(Configuration().apply { densityDpi = (newBase.resources.configuration.densityDpi * TV_SCALE).roundToInt() })
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        enableEdgeToEdge(
            statusBarStyle = SystemBarStyle.dark(Color.TRANSPARENT),
            navigationBarStyle = SystemBarStyle.dark(Color.TRANSPARENT),
        )
        super.onCreate(savedInstanceState)
        if (savedInstanceState == null) {
            handleIntent(intent)
            vm.settings.starts++
            vm.askUsage = vm.settings.shareUsage == Usage.ASK && vm.settings.starts > 1
        }

        lifecycle.addObserver(LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_START) Updater.daily(this)
            if (event != Lifecycle.Event.ON_STOP || isChangingConfigurations) return@LifecycleEventObserver
            // Closing the floating window stops the activity: that means "stop watching".
            // With background play off, leaving the app (home, app switch, screen off) pauses too.
            if (vm.inPip || !vm.settings.backgroundPlay) vm.controller?.pause()
            Usage.leave()
        })

        setContent {
            if (!isTelevision()) VlcTheme { App(vm) }
            else CompositionLocalProvider(LocalTv provides true, LocalBringIntoViewSpec provides TvScroll(LocalDensity.current)) {
                VlcTheme { App(vm) }
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handleIntent(intent)
    }

    override fun dispatchKeyEvent(event: KeyEvent): Boolean = gamepad.key(event) || answer(event)

    private fun answer(event: KeyEvent): Boolean = (playerShowing && vm.playerKeys?.invoke(event) == true) || super.dispatchKeyEvent(event)

    /** Outside the player, Start still pauses and resumes what is playing. */
    private fun startButton(event: KeyEvent) {
        if (event.keyCode != KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE || event.action != KeyEvent.ACTION_DOWN || event.repeatCount > 0) return
        vm.controller?.takeIf { vm.player.hasMedia }?.run { if (isPlaying) pause() else play() }
    }

    override fun dispatchGenericMotionEvent(event: MotionEvent): Boolean {
        gamepad.motion(event)
        return super.dispatchGenericMotionEvent(event)
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (!hasFocus) gamepad.release()
    }

    /** Home or app switch while a video plays: keep it going in a floating window. */
    override fun onUserLeaveHint() {
        super.onUserLeaveHint()
        if (vm.settings.autoPip && vm.playerOpen && vm.player.isVideo && vm.player.isPlaying) enterPip()
    }

    fun enterPip() {
        if (!supportsPip()) return
        // Android rejects ratios outside 1:2.39 … 2.39:1.
        val aspect = vm.player.videoAspect.takeIf { it > 0f }?.coerceIn(0.42f, 2.39f) ?: (16f / 9f)
        runCatching {
            enterPictureInPictureMode(
                PictureInPictureParams.Builder().setAspectRatio(Rational((aspect * 1000).toInt(), 1000)).build()
            )
        }
    }

    override fun onPictureInPictureModeChanged(isInPictureInPictureMode: Boolean, newConfig: Configuration) {
        super.onPictureInPictureModeChanged(isInPictureInPictureMode, newConfig)
        vm.inPip = isInPictureInPictureMode
        if (isInPictureInPictureMode) Usage.count("picture-in-picture")
    }

    private fun handleIntent(intent: Intent?) {
        when (intent?.action) {
            Intent.ACTION_VIEW -> intent.data?.let { vm.playExternal(it, intent.type) }
            // Tapping the media notification brings the player back up.
            ACTION_SHOW_PLAYER -> vm.playerOpen = true
        }
    }

    companion object {
        private const val TV_SCALE = 1.2f
        const val ACTION_SHOW_PLAYER = "com.fcglitches.vlcredesign.SHOW_PLAYER"
    }
}
