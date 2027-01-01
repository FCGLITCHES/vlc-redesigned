package com.fcglitches.vlcredesign

import android.app.PictureInPictureParams
import android.content.Intent
import android.content.pm.PackageManager
import android.content.res.Configuration
import android.graphics.Color
import android.os.Bundle
import android.util.Rational
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.viewModels
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import com.fcglitches.vlcredesign.ui.App
import com.fcglitches.vlcredesign.ui.VlcTheme

class MainActivity : ComponentActivity() {
    private val vm: AppViewModel by viewModels()

    override fun onCreate(savedInstanceState: Bundle?) {
        enableEdgeToEdge(
            statusBarStyle = SystemBarStyle.dark(Color.TRANSPARENT),
            navigationBarStyle = SystemBarStyle.dark(Color.TRANSPARENT),
        )
        super.onCreate(savedInstanceState)
        if (savedInstanceState == null) handleIntent(intent)

        lifecycle.addObserver(LifecycleEventObserver { _, event ->
            if (event != Lifecycle.Event.ON_STOP || isChangingConfigurations) return@LifecycleEventObserver
            // Closing the floating window stops the activity: that means "stop watching".
            // With background play off, leaving the app (home, app switch, screen off) pauses too.
            if (vm.inPip || !vm.settings.backgroundPlay) vm.controller?.pause()
        })

        setContent {
            VlcTheme {
                App(vm)
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handleIntent(intent)
    }

    /** Home or app switch while a video plays: keep it going in a floating window. */
    override fun onUserLeaveHint() {
        super.onUserLeaveHint()
        if (vm.settings.autoPip && vm.playerOpen && vm.player.isVideo && vm.player.isPlaying) enterPip()
    }

    fun enterPip() {
        if (!packageManager.hasSystemFeature(PackageManager.FEATURE_PICTURE_IN_PICTURE)) return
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
    }

    private fun handleIntent(intent: Intent?) {
        when (intent?.action) {
            Intent.ACTION_VIEW -> intent.data?.let { vm.playExternal(it, intent.type) }
            // Tapping the media notification brings the player back up.
            ACTION_SHOW_PLAYER -> vm.playerOpen = true
        }
    }

    companion object {
        const val ACTION_SHOW_PLAYER = "com.fcglitches.vlcredesign.SHOW_PLAYER"
    }
}
