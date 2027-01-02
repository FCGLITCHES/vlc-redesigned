package com.fcglitches.vlcredesign.playback

import android.app.PendingIntent
import android.content.Intent
import android.os.Handler
import android.os.Looper
import androidx.annotation.OptIn
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.MediaMetadata
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.util.UnstableApi
import androidx.media3.exoplayer.DefaultRenderersFactory
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.mediacodec.MediaCodecSelector
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory
import androidx.media3.extractor.DefaultExtractorsFactory
import androidx.media3.extractor.mkv.MatroskaExtractor
import androidx.media3.session.DefaultMediaNotificationProvider
import androidx.media3.session.MediaSession
import androidx.media3.session.MediaSessionService
import com.fcglitches.vlcredesign.MainActivity
import com.fcglitches.vlcredesign.R
import com.fcglitches.vlcredesign.Settings
import com.fcglitches.vlcredesign.Usage
import com.fcglitches.vlcredesign.data.MediaRef
import com.fcglitches.vlcredesign.data.UserData
import com.fcglitches.vlcredesign.library.EXTRA_MIME
import com.fcglitches.vlcredesign.library.EXTRA_STREAM
import com.google.common.util.concurrent.Futures
import com.google.common.util.concurrent.ListenableFuture

/**
 * Owns the player. Running it in a MediaSessionService is what lets playback carry on
 * after the activity leaves the screen: Media3 promotes the service to the foreground
 * while something is playing and posts the media notification (play/pause, skip, seek)
 * that also drives the lock screen, Bluetooth buttons and Android Auto/Wear controls.
 *
 * The screens talk to it through a MediaController, except for what a controller cannot
 * carry (audio effects, decoder statistics, side-loaded subtitles, the sleep timer); for
 * those they reach the ExoPlayer directly through [exo], which is safe because the
 * service runs in the app's own process on the main thread.
 */
@OptIn(UnstableApi::class)
class PlaybackService : MediaSessionService() {
    private var session: MediaSession? = null
    private lateinit var resume: ResumeStore
    private lateinit var settings: Settings
    private lateinit var userData: UserData
    private val handler = Handler(Looper.getMainLooper())
    private val extractors = DefaultExtractorsFactory()

    private val saver = object : Runnable {
        override fun run() {
            session?.player?.let { if (it.isPlaying) saveProgress(it) }
            handler.postDelayed(this, SAVE_INTERVAL_MS)
        }
    }

    override fun onCreate() {
        super.onCreate()
        resume = ResumeStore(this)
        settings = Settings.get(this)
        userData = UserData.get(this)
        Usage.follow(this, settings)

        // After the device's own decoder gave up on an item, Android's software decoders come first for it.
        val decoders = MediaCodecSelector { mime, secure, tunneling ->
            MediaCodecSelector.DEFAULT.getDecoderInfos(mime, secure, tunneling).let { all -> if (softwareFor != null) all.sortedByDescending { it.softwareOnly } else all }
        }
        val player = ExoPlayer.Builder(this, DefaultRenderersFactory(this).setMediaCodecSelector(decoders).setEnableDecoderFallback(true))
            .setMediaSourceFactory(DefaultMediaSourceFactory(Streams.dataSources(this), extractors))
            .setAudioAttributes(
                AudioAttributes.Builder()
                    .setUsage(C.USAGE_MEDIA)
                    .setContentType(C.AUDIO_CONTENT_TYPE_MOVIE)
                    .build(),
                /* handleAudioFocus = */ true,
            )
            // Unplugging headphones pauses instead of blasting the speaker.
            .setHandleAudioBecomingNoisy(true)
            // Keep the CPU (and Wi-Fi for network streams) awake while playing with the screen off.
            .setWakeMode(C.WAKE_MODE_NETWORK)
            .build()
        player.addListener(ProgressListener(player))
        if (settings.rememberSpeed) player.setPlaybackSpeed(settings.lastSpeed)

        val fx = AudioEffects(settings)
        fx.attach(player.audioSessionId)
        effects = fx
        exo = player
        applyTrackPreferences(player, settings)

        val openApp = PendingIntent.getActivity(
            this,
            0,
            Intent(this, MainActivity::class.java)
                .setAction(MainActivity.ACTION_SHOW_PLAYER)
                .addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
        session = MediaSession.Builder(this, player)
            .setSessionActivity(openApp)
            .setCallback(SessionCallback)
            .build()

        setMediaNotificationProvider(
            DefaultMediaNotificationProvider.Builder(this).build().apply {
                setSmallIcon(R.drawable.ic_notification)
            }
        )
        handler.post(saver)
    }

    override fun onGetSession(controllerInfo: MediaSession.ControllerInfo): MediaSession? = session

    /** The app was swiped away from recents. */
    override fun onTaskRemoved(rootIntent: Intent?) {
        val player = session?.player
        if (player == null || !settings.backgroundPlay || !player.playWhenReady || player.mediaItemCount == 0) {
            player?.let {
                saveProgress(it)
                it.pause()
            }
            stopSelf()
        }
    }

    override fun onDestroy() {
        handler.removeCallbacks(saver)
        SleepTimer.cancel()
        effects?.release()
        effects = null
        exo = null
        session?.run {
            saveProgress(player)
            player.release()
            release()
        }
        session = null
        super.onDestroy()
    }

    private fun saveProgress(player: Player) {
        val id = player.currentMediaItem?.mediaId ?: return
        if (id.isEmpty() || !player.isCurrentMediaItemSeekable) return
        val duration = player.duration.takeIf { it != C.TIME_UNSET } ?: 0
        resume.save(id, player.currentPosition, duration)
        // Played past 92 %: count it as watched even if the credits were skipped.
        if (duration > 0 && player.currentPosition > duration * 0.92) userData.setWatched(id, true)
    }

    private fun record(item: MediaItem?) {
        val id = item?.mediaId?.takeIf { it.isNotEmpty() } ?: return
        val meta = item.mediaMetadata
        userData.recordPlay(
            MediaRef(
                id = id,
                title = (meta.title ?: meta.displayTitle)?.toString() ?: id.substringAfterLast('/'),
                isVideo = meta.mediaType == MediaMetadata.MEDIA_TYPE_VIDEO,
                subtitle = meta.artist?.toString().orEmpty(),
                isStream = meta.extras?.getBoolean(EXTRA_STREAM) == true || id.startsWith("http"),
            )
        )
    }

    private inner class ProgressListener(private val player: ExoPlayer) : Player.Listener {
        /** The item that played to its end and is still loaded: leaving it must not save a place to resume. */
        private var endedId: String? = null

        override fun onIsPlayingChanged(isPlaying: Boolean) {
            if (!isPlaying) saveProgress(player)
        }

        override fun onMediaItemTransition(mediaItem: MediaItem?, reason: Int) {
            // Repeat-one loops report REPEAT; that is the same viewing, not a new play.
            if (reason != Player.MEDIA_ITEM_TRANSITION_REASON_REPEAT) record(mediaItem)
            if (mediaItem?.mediaId != softwareFor) softwareFor = null
            if (mediaItem?.mediaId != unfinished) readIndex(true)
        }

        override fun onPositionDiscontinuity(
            oldPosition: Player.PositionInfo,
            newPosition: Player.PositionInfo,
            reason: Int,
        ) {
            val oldId = oldPosition.mediaItem?.mediaId ?: return
            if (oldId == newPosition.mediaItem?.mediaId) return
            // Finished items have nothing to resume; anything else keeps its place.
            if (reason == Player.DISCONTINUITY_REASON_AUTO_TRANSITION) {
                resume.clear(oldId)
                userData.setWatched(oldId, true)
            } else if (oldId == endedId) {
                resume.clear(oldId)
            } else {
                resume.save(oldId, oldPosition.positionMs, 0)
            }
        }

        override fun onPlaybackStateChanged(playbackState: Int) {
            if (playbackState == Player.STATE_ENDED) {
                player.currentMediaItem?.mediaId?.let {
                    endedId = it
                    resume.clear(it)
                    userData.setWatched(it, true)
                }
            } else if (playbackState == Player.STATE_READY) {
                endedId = null // playing something, or the same item again from an earlier point
            }
        }

        override fun onPlayerError(error: PlaybackException) {
            fault = Streams.fault(error)
            retrying = false
            val id = player.currentMediaItem?.mediaId ?: return
            when {
                error.errorCode in DECODER_GAVE_UP && softwareFor != id -> {
                    Usage.count("decoder.software")
                    softwareFor = id
                }
                // An .mkv that isn't completely there has its index past the end. It plays without one, as far as it goes.
                error.errorCode in CUT_SHORT && unfinished != id -> {
                    Usage.count("file.unfinished")
                    readIndex(false)
                    unfinished = id
                }
                else -> return
            }
            retrying = true
            player.prepare() // goes on from where it stopped
        }

        private fun readIndex(yes: Boolean) {
            if (yes) unfinished = null
            extractors.setMatroskaExtractorFlags(if (yes) 0 else MatroskaExtractor.FLAG_DISABLE_SEEK_FOR_CUES)
        }

        override fun onPlayWhenReadyChanged(playWhenReady: Boolean, reason: Int) {
            if (reason == Player.PLAY_WHEN_READY_CHANGE_REASON_END_OF_MEDIA_ITEM) SleepTimer.onItemEndPause()
        }

        override fun onPlaybackParametersChanged(playbackParameters: androidx.media3.common.PlaybackParameters) {
            if (settings.rememberSpeed) settings.lastSpeed = playbackParameters.speed
        }

        override fun onAudioSessionIdChanged(audioSessionId: Int) {
            effects?.attach(audioSessionId)
        }
    }

    /**
     * Controllers strip a MediaItem's local URI when sending it to the session, so rebuild
     * it from the request metadata (falling back to the media id, which is the URI).
     */
    private object SessionCallback : MediaSession.Callback {
        override fun onAddMediaItems(
            mediaSession: MediaSession,
            controller: MediaSession.ControllerInfo,
            mediaItems: MutableList<MediaItem>,
        ): ListenableFuture<MutableList<MediaItem>> = Futures.immediateFuture(
            mediaItems.map { item ->
                if (item.localConfiguration != null) item
                else item.buildUpon()
                    .setUri(item.requestMetadata.mediaUri ?: android.net.Uri.parse(item.mediaId))
                    .setMimeType(item.requestMetadata.extras?.getString(EXTRA_MIME))
                    .build()
            }.toMutableList()
        )
    }

    companion object {
        private const val SAVE_INTERVAL_MS = 5_000L

        /** The session's player while the service runs (same process, main thread only). */
        var exo: ExoPlayer? = null
            private set
        var effects: AudioEffects? = null
            private set

        /** What the last failed item failed on. The error a controller gets has lost its cause. */
        var fault: Fault? = null
            private set
        /** The service is already trying the failed item another way, so there is nothing to tell yet. */
        var retrying = false
            private set
        private var softwareFor: String? = null
        private var unfinished: String? = null

        private val DECODER_GAVE_UP = setOf(
            PlaybackException.ERROR_CODE_DECODING_FAILED, PlaybackException.ERROR_CODE_DECODER_INIT_FAILED,
            PlaybackException.ERROR_CODE_DECODING_FORMAT_EXCEEDS_CAPABILITIES, PlaybackException.ERROR_CODE_FAILED_RUNTIME_CHECK,
        )
        private val CUT_SHORT = setOf(PlaybackException.ERROR_CODE_IO_READ_POSITION_OUT_OF_RANGE, PlaybackException.ERROR_CODE_IO_UNSPECIFIED)

        /** Preferred audio and subtitle languages from settings; empty means the file's default. */
        fun applyTrackPreferences(player: Player, settings: Settings) {
            val audio = settings.preferredAudioLanguage.ifEmpty { null }
            val text = settings.preferredSubtitleLanguage.ifEmpty { null }
            player.trackSelectionParameters = player.trackSelectionParameters.buildUpon()
                .setPreferredAudioLanguage(audio)
                .setPreferredTextLanguage(text)
                .build()
        }
    }
}
