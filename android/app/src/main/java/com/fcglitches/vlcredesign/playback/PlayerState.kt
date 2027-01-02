package com.fcglitches.vlcredesign.playback

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.MediaMetadata
import androidx.media3.common.Player
import androidx.media3.common.Tracks
import com.fcglitches.vlcredesign.Usage

/** Compose-observable snapshot of the session's player, fed by the MediaController. */
class PlayerState {
    var hasMedia by mutableStateOf(false); private set
    var mediaId by mutableStateOf<String?>(null); private set
    var title by mutableStateOf(""); private set
    var subtitle by mutableStateOf(""); private set
    var artwork by mutableStateOf<ByteArray?>(null); private set
    var isVideo by mutableStateOf(false); private set
    var isPlaying by mutableStateOf(false); private set
    var isBuffering by mutableStateOf(false); private set
    var isEnded by mutableStateOf(false); private set
    var hasNext by mutableStateOf(false); private set
    var hasPrevious by mutableStateOf(false); private set
    var speed by mutableFloatStateOf(1f); private set
    var tracks by mutableStateOf(Tracks.EMPTY); private set
    /** Display aspect ratio of the video, 0 until known. */
    var videoAspect by mutableFloatStateOf(0f); private set
    var repeatMode by mutableIntStateOf(Player.REPEAT_MODE_OFF); private set
    var shuffle by mutableStateOf(false); private set
    var index by mutableIntStateOf(0); private set
    /** Items in the play queue, in playback-list order. */
    var queue by mutableStateOf<List<MediaItem>>(emptyList()); private set
    var error by mutableStateOf<String?>(null); private set

    var positionMs by mutableLongStateOf(0); internal set
    var durationMs by mutableLongStateOf(0); private set
    var bufferedMs by mutableLongStateOf(0); private set

    private var player: Player? = null

    private val listener = object : Player.Listener {
        override fun onEvents(player: Player, events: Player.Events) {
            if (events.contains(Player.EVENT_TIMELINE_CHANGED)) rebuildQueue(player)
            sync(player)
        }

        override fun onPlayerError(e: androidx.media3.common.PlaybackException) {
            if (PlaybackService.retrying) return
            val fault = PlaybackService.fault ?: Streams.fault(e)
            if (elsewhere?.invoke(e.errorCode, fault) != true) show(fault)
        }
    }

    /** Looks for another way to play what failed; true when there may be one, and then it calls [show] if there wasn't. */
    var elsewhere: ((Int, Fault) -> Boolean)? = null

    fun show(fault: Fault, message: String = fault.message) {
        error = message
        Usage.cantPlay(mediaId, fault)
    }

    fun attach(player: Player) {
        this.player = player
        player.addListener(listener)
        rebuildQueue(player)
        sync(player)
    }

    fun detach() {
        player?.removeListener(listener)
        player = null
    }

    fun clearError() {
        error = null
    }

    /** Position moves without events; screens poll this while they are showing it. */
    fun tick() {
        val p = player ?: return
        positionMs = p.currentPosition
        bufferedMs = p.bufferedPosition
        durationMs = p.duration.takeIf { it != C.TIME_UNSET } ?: 0
    }

    private fun rebuildQueue(p: Player) {
        queue = (0 until p.mediaItemCount).map { p.getMediaItemAt(it) }
    }

    private fun sync(p: Player) {
        val item = p.currentMediaItem
        hasMedia = item != null
        if (mediaId != item?.mediaId) error = null
        mediaId = item?.mediaId
        val meta = p.mediaMetadata
        title = (meta.title ?: meta.displayTitle ?: item?.mediaMetadata?.title)?.toString().orEmpty()
        subtitle = listOfNotNull(meta.artist, meta.albumTitle).joinToString(" · ")
        artwork = meta.artworkData
        val size = p.videoSize
        videoAspect = if (size.width > 0 && size.height > 0) size.width * size.pixelWidthHeightRatio / size.height else 0f
        isVideo = meta.mediaType == MediaMetadata.MEDIA_TYPE_VIDEO ||
            p.currentTracks.isTypeSelected(C.TRACK_TYPE_VIDEO) ||
            videoAspect > 0f
        isPlaying = p.isPlaying
        isBuffering = p.playbackState == Player.STATE_BUFFERING
        isEnded = p.playbackState == Player.STATE_ENDED
        hasNext = p.hasNextMediaItem()
        hasPrevious = p.hasPreviousMediaItem()
        speed = p.playbackParameters.speed
        tracks = p.currentTracks
        repeatMode = p.repeatMode
        shuffle = p.shuffleModeEnabled
        index = p.currentMediaItemIndex
        tick()
    }
}
