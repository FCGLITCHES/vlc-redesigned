@file:androidx.annotation.OptIn(UnstableApi::class)

package com.fcglitches.vlcredesign.ui

import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.content.pm.ActivityInfo
import android.graphics.Bitmap
import android.graphics.ColorMatrixColorFilter
import android.graphics.Paint
import android.media.AudioManager
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.os.Handler
import android.os.Looper
import android.provider.MediaStore
import android.provider.OpenableColumns
import android.view.InputDevice
import android.view.KeyEvent
import android.view.LayoutInflater
import android.view.PixelCopy
import android.view.SurfaceView
import android.view.TextureView
import androidx.activity.compose.BackHandler
import androidx.activity.compose.LocalActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.annotation.DrawableRes
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.LinearOutSlowInEasing
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.focusable
import androidx.compose.foundation.gestures.detectHorizontalDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.gestures.detectVerticalDragGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.WindowInsetsSides
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.only
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.requiredSize
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.blur
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusProperties
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.InputMode
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.boundsInWindow
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalInputModeManager
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.MimeTypes
import androidx.media3.common.Player
import androidx.media3.common.util.UnstableApi
import androidx.media3.session.MediaController
import androidx.media3.ui.AspectRatioFrameLayout
import androidx.media3.ui.CaptionStyleCompat
import androidx.media3.ui.PlayerView
import androidx.media3.ui.SubtitleView
import com.fcglitches.vlcredesign.AppViewModel
import com.fcglitches.vlcredesign.MainActivity
import com.fcglitches.vlcredesign.R
import com.fcglitches.vlcredesign.Settings
import com.fcglitches.vlcredesign.Usage
import com.fcglitches.vlcredesign.library.Thumbnails
import com.fcglitches.vlcredesign.library.rememberThumbnail
import com.fcglitches.vlcredesign.playback.PlaybackService
import com.fcglitches.vlcredesign.playback.PlayerState
import com.fcglitches.vlcredesign.supportsPip
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import kotlin.math.abs
import kotlin.math.roundToInt

private val VIDEO_TABS = PanelTab.entries.toList()
private val AUDIO_TABS = listOf(PanelTab.Playback, PanelTab.Audio, PanelTab.Queue)

@Composable
fun PlayerScreen(vm: AppViewModel, onClose: () -> Unit) {
    val ps = vm.player
    val controller = vm.controller ?: return
    val s = vm.settings
    val tv = LocalTv.current
    val activity = LocalActivity.current
    val view = LocalView.current
    val context = LocalContext.current
    val scope = rememberCoroutineScope()

    val adjust = remember(ps.mediaId) { VideoAdjust(s.defaultZoom) }
    var playerView by remember { mutableStateOf<PlayerView?>(null) }

    // Floating window: the picture and nothing else.
    if (vm.inPip) {
        VideoSurface(controller, adjust, s, onView = { playerView = it }, modifier = Modifier.fillMaxSize().background(Color.Black))
        return
    }

    var controlsVisible by remember { mutableStateOf(true) }
    var controlsTop by remember { mutableStateOf<Float?>(null) }
    var poke by remember { mutableIntStateOf(0) }
    var panel by rememberSaveable { mutableStateOf<PanelTab?>(null) }
    var lastPanel by rememberSaveable { mutableStateOf(PanelTab.Playback) }
    var locked by rememberSaveable { mutableStateOf(false) }
    val flash = remember { FlashState() }
    val skip = remember { SkipState() }
    val toast = remember { ToastState() }
    val level = remember { LevelState() }
    val seek = remember { SeekDragState() }
    val remote = remember { RemoteState() }
    val tabs = if (ps.isVideo) VIDEO_TABS else AUDIO_TABS

    LaunchedEffect(ps.isVideo) { if (panel != null && panel !in tabs) panel = PanelTab.Playback }
    val openPanel: (PanelTab) -> Unit = { panel = it; lastPanel = it; poke++; Usage.count("panel." + it.name.lowercase()) }

    BackHandler {
        when {
            panel != null -> { panel = null; poke++ }
            // On TV, Back clears the picture first and leaves on the next press.
            tv && ps.isVideo && controlsVisible -> controlsVisible = false
            locked -> { controlsVisible = true; poke++; toast.show("Locked · tap the lock to unlock") }
            else -> onClose()
        }
    }

    // Video controls fade out while playing; the lock button fades sooner.
    LaunchedEffect(controlsVisible, poke, ps.isPlaying, panel, ps.isVideo, locked) {
        if (ps.isVideo && controlsVisible && (locked || (ps.isPlaying && panel == null))) {
            delay(if (locked) 2000 else if (tv) 5000 else 3500)
            controlsVisible = false
        }
    }
    val wide = ps.isVideo && ps.videoAspect > 1.05f
    if (!tv) DisposableEffect(wide, s.autoRotate, locked) {
        activity?.requestedOrientation = when {
            locked -> ActivityInfo.SCREEN_ORIENTATION_LOCKED
            s.autoRotate && wide -> ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
            else -> ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED
        }
        onDispose { activity?.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED }
    }
    val immersive = ps.isVideo && !controlsVisible
    DisposableEffect(immersive) {
        val insets = activity?.window?.let { WindowCompat.getInsetsController(it, view) }
        insets?.systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        if (immersive) insets?.hide(WindowInsetsCompat.Type.systemBars()) else insets?.show(WindowInsetsCompat.Type.systemBars())
        onDispose { insets?.show(WindowInsetsCompat.Type.systemBars()) }
    }
    val keepAwake = ps.isVideo && ps.isPlaying
    DisposableEffect(keepAwake) {
        view.keepScreenOn = keepAwake
        onDispose { view.keepScreenOn = false }
    }
    // Brightness set by swiping only lasts while the player is open.
    DisposableEffect(Unit) {
        onDispose { activity?.window?.let { w -> w.attributes = w.attributes.apply { screenBrightness = -1f } } }
    }

    val actions = remember(controller) { PlayerActions(controller, ps, { s.skipSeconds }, flash, skip) }

    val pickSubtitle = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        if (uri == null) return@rememberLauncherForActivityResult
        runCatching { context.contentResolver.takePersistableUriPermission(uri, Intent.FLAG_GRANT_READ_URI_PERMISSION) }
        scope.launch {
            val name = withContext(Dispatchers.IO) { displayName(context, uri) } ?: "subtitles.srt"
            toast.show(
                when (addSubtitle(uri, name)) {
                    true -> "Subtitles added · ${name.substringBeforeLast('.')}"
                    false -> "Use an .srt, .vtt, .ass or .ttml file"
                    null -> "Nothing is playing"
                }
            )
        }
    }
    val snapshot: () -> Unit = {
        Usage.count("snapshot")
        capture(playerView) { bitmap ->
            if (bitmap == null) toast.show("No picture to capture yet")
            else scope.launch {
                val saved = withContext(Dispatchers.IO) { saveSnapshot(context, bitmap) }
                toast.show(if (saved) "Snapshot saved to Pictures/VLC" else "Couldn't save the snapshot")
            }
        }
    }
    val enterPip: () -> Unit = { (activity as? MainActivity)?.enterPip() }

    val controlsShown = (controlsVisible || !ps.isVideo) && panel == null
    val arrows = LocalInputModeManager.current.inputMode == InputMode.Keyboard
    // A remote, or on a phone a game controller or keyboard: focus follows what is showing.
    val remoteInUse = tv || (arrows && !locked)
    if (remoteInUse) RemoteFocus(remote, controlsShown, panel, ps.isVideo)
    LaunchedEffect(seek.active, seek.target) {
        // The release of a held key can get lost (a dialog, a sleeping remote): land where the scrub stopped.
        if (!seek.active || !seek.byKey) return@LaunchedEffect
        delay(1200)
        actions.seekTo(seek.target)
        seek.end()
    }
    val reveal: (RemoteTarget) -> Unit = { remote.target = it; controlsVisible = true; poke++ }
    val togglePanel: (PanelTab) -> Unit = { tab -> if (panel == tab) { panel = null; poke++ } else openPanel(tab) }
    val onKey: (KeyEvent) -> Boolean = onKey@{ e ->
        if (e.keyCode == KeyEvent.KEYCODE_VOLUME_UP || e.keyCode == KeyEvent.KEYCODE_VOLUME_DOWN) return@onKey false
        poke++
        val first = e.action == KeyEvent.ACTION_DOWN && e.repeatCount == 0
        // On a phone a headset's keys belong to the system, which tells one press from two.
        if (tv || e.isFromSource(InputDevice.SOURCE_GAMEPAD)) when (e.keyCode) {
            KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE, KeyEvent.KEYCODE_HEADSETHOOK -> { if (first) { actions.togglePlay(flash = ps.isVideo); reveal(remote.target) }; return@onKey true }
            KeyEvent.KEYCODE_MEDIA_PLAY -> { if (first) { controller.play(); reveal(remote.target) }; return@onKey true }
            KeyEvent.KEYCODE_MEDIA_PAUSE, KeyEvent.KEYCODE_MEDIA_STOP -> { if (first) { controller.pause(); reveal(remote.target) }; return@onKey true }
            KeyEvent.KEYCODE_MEDIA_NEXT -> { if (first) actions.next(); return@onKey true }
            KeyEvent.KEYCODE_MEDIA_PREVIOUS -> { if (first) actions.previous(); return@onKey true }
            KeyEvent.KEYCODE_MEDIA_FAST_FORWARD -> { actions.jumpOrScrub(1, e, seek) { reveal(RemoteTarget.Bar) }; return@onKey true }
            KeyEvent.KEYCODE_MEDIA_REWIND -> { actions.jumpOrScrub(-1, e, seek) { reveal(RemoteTarget.Bar) }; return@onKey true }
            KeyEvent.KEYCODE_CAPTIONS -> { if (first && !locked && PanelTab.Subtitles in tabs) togglePanel(PanelTab.Subtitles); return@onKey true }
            KeyEvent.KEYCODE_MENU -> { if (first && !locked) togglePanel(panel ?: lastPanel.takeIf { it in tabs } ?: PanelTab.Playback); return@onKey true }
        }
        if (locked) {
            if (first) controlsVisible = true
            return@onKey false
        }
        // The rest belongs to the picture and the seek bar; buttons and panels handle their own keys.
        if (panel != null || ps.error != null || (remoteInUse && controlsShown && !remote.onBar)) return@onKey false
        when (e.keyCode) {
            KeyEvent.KEYCODE_DPAD_CENTER, KeyEvent.KEYCODE_ENTER, KeyEvent.KEYCODE_NUMPAD_ENTER, KeyEvent.KEYCODE_BUTTON_A -> {
                if (first) { actions.togglePlay(flash = ps.isVideo && !controlsShown); reveal(RemoteTarget.Bar) }
                true
            }
            KeyEvent.KEYCODE_DPAD_LEFT -> { actions.jumpOrScrub(-1, e, seek) { reveal(RemoteTarget.Bar) }; true }
            KeyEvent.KEYCODE_DPAD_RIGHT -> { actions.jumpOrScrub(1, e, seek) { reveal(RemoteTarget.Bar) }; true }
            KeyEvent.KEYCODE_DPAD_UP -> if (controlsShown) false else { if (first) reveal(RemoteTarget.Top); true }
            KeyEvent.KEYCODE_DPAD_DOWN -> if (controlsShown) false else { if (first) reveal(RemoteTarget.Bar); true }
            else -> false
        }
    }
    SideEffect { vm.playerKeys = onKey }
    DisposableEffect(vm) { onDispose { vm.playerKeys = null } }
    BoxWithConstraints(Modifier.fillMaxSize().background(if (ps.isVideo) Color.Black else Vlc.Bg)) {
        // Holds the remote's focus while there is nothing but the picture.
        if (remoteInUse) Box(Modifier.fillMaxSize().focusRequester(remote.picture).focusProperties { canFocus = !controlsShown && panel == null }.focusable())
        val landscape = maxWidth > maxHeight
        val panelWidth = if (tv) 384.dp else minOf(380.dp, maxWidth * 0.55f)
        val panelView: @Composable (Modifier) -> Unit = { m ->
            val tab = panel
            if (tab != null) PlayerPanel(
                vm = vm,
                tabs = tabs,
                selected = tab,
                onSelect = openPanel,
                adjust = adjust,
                onClose = { panel = null; poke++ },
                onSnapshot = snapshot,
                onPip = enterPip,
                onAddSubtitle = { pickSubtitle.launch(arrayOf("*/*")) },
                onSeek = actions::seekTo,
                modifier = m,
            )
        }
        val stage: @Composable (Boolean) -> Unit = { compact ->
            if (ps.isVideo) {
                Box(Modifier.fillMaxSize().clipToBounds()) {
                    VideoSurface(controller, adjust, s, onView = { playerView = it }, modifier = Modifier.fillMaxSize(), captionLine = controlsTop.takeIf { controlsVisible && !locked })
                    if (locked) {
                        LockLayer(controlsVisible, onTap = { controlsVisible = true; poke++ }, onUnlock = { locked = false; controlsVisible = true; poke++ })
                    } else if (!tv) {
                        GestureLayer(
                            swipe = s.swipeGestures,
                            doubleTapSeek = s.doubleTapSeek,
                            ps = ps,
                            onTap = { controlsVisible = !controlsVisible; poke++ },
                            onDoubleTapSide = { actions.skip(it) },
                            onDoubleTapCenter = { actions.togglePlay(flash = true) },
                            onSeek = actions::seekTo,
                            level = level,
                            seek = seek,
                        )
                    }
                    SkipOverlay(skip)
                    LevelOverlay(level)
                    SeekPreview(seek, ps, Modifier.align(Alignment.Center))
                    PlayFlash(flash, Modifier.align(Alignment.Center))
                    if (ps.isBuffering) CircularProgressIndicator(Modifier.align(Alignment.Center).size(48.dp), color = Vlc.Accent, strokeWidth = 3.dp)
                    if (s.showStatistics) StatsOverlay(Modifier.align(Alignment.TopStart).windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Top + WindowInsetsSides.Start)).padding(start = if (tv) TvMarginX else 12.dp, top = if (tv) 84.dp else 64.dp))
                    if (!locked) AnimatedVisibility(if (tv) controlsShown else controlsVisible, enter = fadeIn(tween(150)), exit = fadeOut(tween(250))) {
                        VideoControls(
                            vm = vm,
                            actions = actions,
                            panel = panel,
                            onClose = onClose,
                            onPanel = togglePanel,
                            onTogglePanel = { if (panel != null) panel = null else openPanel(lastPanel) },
                            onPip = enterPip,
                            onLock = { Usage.count("lock"); locked = true; panel = null; toast.show("Screen locked") },
                            onInteract = { poke++ },
                            onControlsTop = { controlsTop = it },
                            remote = remote,
                            scrub = seek.target.takeIf { seek.active },
                        )
                    }
                }
            } else {
                if (tv) TvAudioStage(vm, actions, remote, panel != null, seek.target.takeIf { seek.active }) { openPanel(it) }
                else AudioStage(vm, actions, compact, panel, remote, seek.target.takeIf { seek.active }, onClose, onPanel = togglePanel)
                SeekPreview(seek, ps, Modifier.align(Alignment.Center))
            }
        }

        when {
            panel == null -> stage(false)
            // Wide: the picture keeps the space beside the panel instead of sliding under it.
            landscape -> Row(Modifier.fillMaxSize()) {
                Box(Modifier.weight(1f).fillMaxHeight()) { stage(false) }
                panelView(
                    Modifier.width(panelWidth).fillMaxHeight()
                        .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Top + WindowInsetsSides.End))
                )
            }
            // Tall: picture on top, panel underneath.
            else -> Column(Modifier.fillMaxSize()) {
                Box(Modifier.fillMaxWidth().weight(0.42f)) { stage(true) }
                panelView(Modifier.fillMaxWidth().weight(0.58f))
            }
        }

        ps.error?.let { TvFocusScope(modifier = Modifier.align(Alignment.TopCenter)) { ErrorBanner(it, ps.hasNext, onSkip = { ps.clearError(); controller.seekToNext(); controller.prepare(); controller.play() }, onDismiss = ps::clearError, modifier = Modifier) } }
        Toast(toast, Modifier.align(Alignment.TopCenter))
    }
}

// ---- Picture --------------------------------------------------------------------------------

/**
 * The PlayerView with the Video panel applied: zoom or a forced aspect, flips and quarter turns (laid out with
 * swapped sides so a turned picture still fills the box), and the colour matrix as a layer paint. The film goes straight
 * to the screen (SurfaceView), which costs the least and keeps HDR; only a turned, flipped or recoloured picture is
 * drawn by the app (TextureView).
 */
@Composable
private fun VideoSurface(
    controller: MediaController,
    adjust: VideoAdjust,
    settings: Settings,
    onView: (PlayerView) -> Unit,
    modifier: Modifier,
    /** Window y of the top of the bottom controls while they show; captions are kept above it. */
    captionLine: Float? = null,
) {
    BoxWithConstraints(modifier.clipToBounds(), contentAlignment = Alignment.Center) {
        val quarter = adjust.rotation % 2 == 1
        val ratio = ASPECTS.getOrNull(adjust.aspect)?.second ?: 0f
        Box(
            Modifier
                .requiredSize(if (quarter) maxHeight else maxWidth, if (quarter) maxWidth else maxHeight)
                .graphicsLayer {
                    rotationZ = adjust.rotation * 90f
                    scaleX = if (adjust.flip == 1) -1f else 1f
                    scaleY = if (adjust.flip == 2) -1f else 1f
                },
            contentAlignment = Alignment.Center,
        ) {
            val drawn = adjust.rotation != 0 || adjust.flip != 0 || !adjust.colorNeutral
            key(drawn) {
                AndroidView(
                    factory = { ctx ->
                        (LayoutInflater.from(ctx).inflate(if (drawn) R.layout.player_view_drawn else R.layout.player_view, null) as PlayerView).also {
                            if (!drawn) it.setEnableComposeSurfaceSyncWorkaround(true)
                            it.player = controller
                            it.addOnLayoutChangeListener { v, _, _, _, _, _, _, _, _ -> placeCaptions(v as PlayerView, v.tag as? Float) }
                            onView(it)
                        }
                    },
                    update = { v ->
                        if (v.player !== controller) v.player = controller
                        v.resizeMode = if (ratio > 0f) AspectRatioFrameLayout.RESIZE_MODE_FILL else when (adjust.zoom) {
                            1 -> AspectRatioFrameLayout.RESIZE_MODE_ZOOM
                            2 -> AspectRatioFrameLayout.RESIZE_MODE_FILL
                            else -> AspectRatioFrameLayout.RESIZE_MODE_FIT
                        }
                        styleSubtitles(v, settings)
                        // Turned or upside-down pictures keep their captions where the file puts them.
                        v.tag = captionLine.takeIf { adjust.rotation == 0 && adjust.flip != 2 }
                        placeCaptions(v, v.tag as? Float)
                        (v.videoSurfaceView as? TextureView)?.setLayerPaint(
                            if (adjust.colorNeutral) null else Paint().apply { colorFilter = ColorMatrixColorFilter(adjust.colorMatrix()) }
                        )
                    },
                    onRelease = { it.player = null },
                    modifier = if (ratio > 0f) Modifier.aspectRatio(ratio) else Modifier.fillMaxSize(),
                )
            }
        }
    }
}

/** Raises captions above the controls while they cover the bottom of the picture, instead of drawing under them. */
private fun placeCaptions(v: PlayerView, controlsTop: Float?) {
    val sub = v.subtitleView ?: return
    var fraction = SubtitleView.DEFAULT_BOTTOM_PADDING_FRACTION
    if (controlsTop != null && sub.height > 0) {
        val at = IntArray(2).also(sub::getLocationInWindow)
        val covered = at[1] + sub.height - controlsTop
        fraction = maxOf(fraction, covered / sub.height + 0.02f).coerceAtMost(0.6f)
    }
    sub.setBottomPaddingFraction(fraction)
}

private fun styleSubtitles(v: PlayerView, s: Settings) {
    val sub = v.subtitleView ?: return
    sub.setApplyEmbeddedStyles(s.embeddedSubtitleStyles)
    sub.setApplyEmbeddedFontSizes(s.embeddedSubtitleStyles)
    sub.setFractionalTextSize(SubtitleView.DEFAULT_TEXT_SIZE_FRACTION * s.subtitleScale)
    sub.setStyle(
        CaptionStyleCompat(
            s.subtitleColor,
            if (s.subtitleBackground) 0xBF000000.toInt() else android.graphics.Color.TRANSPARENT,
            android.graphics.Color.TRANSPARENT,
            if (s.subtitleOutline) CaptionStyleCompat.EDGE_TYPE_OUTLINE else CaptionStyleCompat.EDGE_TYPE_NONE,
            android.graphics.Color.BLACK,
            null,
        )
    )
}

/** Side-loads a subtitle file into the playing item. Null when nothing plays, false for an unknown format. */
private fun addSubtitle(uri: Uri, name: String): Boolean? {
    val exo = PlaybackService.exo ?: return null
    val item = exo.currentMediaItem ?: return null
    val mime = when (name.substringAfterLast('.', "").lowercase(Locale.US)) {
        "srt" -> MimeTypes.APPLICATION_SUBRIP
        "vtt" -> MimeTypes.TEXT_VTT
        "ass", "ssa" -> MimeTypes.TEXT_SSA
        "ttml", "dfxp", "xml" -> MimeTypes.APPLICATION_TTML
        else -> return false
    }
    val config = MediaItem.SubtitleConfiguration.Builder(uri)
        .setMimeType(mime)
        .setLabel(name.substringBeforeLast('.'))
        .setSelectionFlags(C.SELECTION_FLAG_DEFAULT)
        .build()
    val updated = item.buildUpon()
        .setSubtitleConfigurations(item.localConfiguration?.subtitleConfigurations.orEmpty() + config)
        .build()
    val index = exo.currentMediaItemIndex
    val position = exo.currentPosition
    val playing = exo.playWhenReady
    // replaceMediaItem keeps the loaded source when the URI is unchanged, which would ignore the new
    // subtitles; inserting a copy and dropping the original forces a fresh source.
    exo.addMediaItem(index + 1, updated)
    exo.seekTo(index + 1, position)
    exo.removeMediaItem(index)
    exo.trackSelectionParameters = exo.trackSelectionParameters.buildUpon().setTrackTypeDisabled(C.TRACK_TYPE_TEXT, false).build()
    exo.playWhenReady = playing
    return true
}

private fun displayName(context: Context, uri: Uri): String? =
    runCatching {
        context.contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use { c ->
            if (c.moveToFirst()) c.getString(0) else null
        }
    }.getOrNull() ?: uri.lastPathSegment?.substringAfterLast('/')

@Suppress("DEPRECATION")
/** The picture on the screen now, in the film's own size. Null when there is none. */
private fun capture(view: PlayerView?, done: (Bitmap?) -> Unit) {
    val surface = view?.videoSurfaceView ?: return done(null)
    val film = view.player?.videoSize
    val width = film?.let { (it.width * it.pixelWidthHeightRatio).roundToInt() }?.takeIf { it > 0 } ?: surface.width
    val height = film?.height?.takeIf { it > 0 } ?: surface.height
    if (width <= 0 || height <= 0) return done(null)
    when (surface) {
        is TextureView -> done(if (surface.isAvailable) surface.getBitmap(width, height) else null)
        is SurfaceView -> runCatching {
            val bitmap = Bitmap.createBitmap(width, height, Bitmap.Config.ARGB_8888)
            PixelCopy.request(surface, bitmap, { done(bitmap.takeIf { _ -> it == PixelCopy.SUCCESS }) }, Handler(Looper.getMainLooper()))
        }.onFailure { done(null) }
        else -> done(null)
    }
}

private fun saveSnapshot(context: Context, bitmap: Bitmap): Boolean {
    val name = "vlcsnap-" + SimpleDateFormat("yyyy-MM-dd-HHmmss", Locale.US).format(Date()) + ".png"
    val resolver = context.contentResolver
    return runCatching {
        val values = ContentValues().apply {
            put(MediaStore.Images.Media.DISPLAY_NAME, name)
            put(MediaStore.Images.Media.MIME_TYPE, "image/png")
            if (Build.VERSION.SDK_INT >= 29) {
                put(MediaStore.Images.Media.RELATIVE_PATH, Environment.DIRECTORY_PICTURES + "/VLC")
                put(MediaStore.Images.Media.IS_PENDING, 1)
            } else {
                val dir = File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_PICTURES), "VLC").apply { mkdirs() }
                put(MediaStore.Images.Media.DATA, File(dir, name).absolutePath)
            }
        }
        val uri = resolver.insert(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, values) ?: return false
        val written = resolver.openOutputStream(uri)?.use { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) } ?: false
        if (Build.VERSION.SDK_INT >= 29) resolver.update(uri, ContentValues().apply { put(MediaStore.Images.Media.IS_PENDING, 0) }, null, null)
        written
    }.getOrDefault(false)
}

// ---- Transport ------------------------------------------------------------------------------

/** Transport commands shared by the video overlay and the audio layout. */
private class PlayerActions(
    private val controller: MediaController,
    private val ps: PlayerState,
    private val skipSeconds: () -> Int,
    private val flash: FlashState,
    private val skipState: SkipState,
) {
    fun togglePlay(flash: Boolean = false) {
        val ended = controller.playbackState == Player.STATE_ENDED
        val willPlay = !controller.playWhenReady || ended
        if (willPlay) {
            if (ended) controller.seekTo(0)
            controller.play()
        } else {
            controller.pause()
        }
        if (flash) this.flash.show(willPlay)
    }

    /** [direction] is -1 or +1; repeated skips add up in the on-screen counter. */
    fun skip(direction: Int) {
        val seconds = skipSeconds() * direction
        seekTo(controller.currentPosition + seconds * 1000L)
        skipState.add(seconds)
    }

    fun seekTo(ms: Long) {
        val duration = controller.duration.takeIf { it != C.TIME_UNSET } ?: Long.MAX_VALUE
        val target = ms.coerceIn(0, duration)
        controller.seekTo(target)
        ps.positionMs = target
    }

    /** A remote's Left and Right: a press jumps one step; holding it scrubs, faster the longer it is held, and lands on release. */
    fun jumpOrScrub(direction: Int, e: KeyEvent, seek: SeekDragState, onScrub: () -> Unit) {
        if (ps.durationMs <= 0) return
        val repeat = e.repeatCount
        when {
            e.action == KeyEvent.ACTION_UP -> if (seek.active) {
                seekTo(seek.target)
                seek.end()
            }
            repeat == 0 -> skip(direction)
            else -> {
                if (!seek.active) {
                    seek.begin(controller.currentPosition, byKey = true)
                    onScrub()
                }
                val step = (400L + repeat * 60L).coerceAtMost(maxOf(1_000L, ps.durationMs / 60))
                seek.target = (seek.target + direction * step).coerceIn(0, ps.durationMs)
            }
        }
    }

    fun previous() = controller.seekToPrevious()
    fun next() = controller.seekToNext()
    fun toggleShuffle() { controller.shuffleModeEnabled = !controller.shuffleModeEnabled }
    fun cycleRepeat() {
        controller.repeatMode = when (controller.repeatMode) {
            Player.REPEAT_MODE_OFF -> Player.REPEAT_MODE_ALL
            Player.REPEAT_MODE_ALL -> Player.REPEAT_MODE_ONE
            else -> Player.REPEAT_MODE_OFF
        }
    }
}

// ---- Remote control --------------------------------------------------------------------------

/** Where the remote's focus goes when the controls appear. */
private enum class RemoteTarget { Bar, Top, Opener }

/** Focus inside the player on TV: the bare picture, the seek bar, and the button that opened the last panel. */
private class RemoteState {
    val picture = FocusRequester()
    val bar = FocusRequester()
    val top = FocusRequester()
    private val openers = HashMap<String, FocusRequester>()
    fun opener(name: String) = openers.getOrPut(name) { FocusRequester() }
    var lastOpener: String? = null
    var target by mutableStateOf(RemoteTarget.Bar)
    var onBar by mutableStateOf(false)
}

/** Moves focus along with what is showing: picture, controls, or back to the button a panel was opened from. */
@Composable
private fun RemoteFocus(remote: RemoteState, shown: Boolean, panel: PanelTab?, isVideo: Boolean) {
    var hadPanel by remember { mutableStateOf(false) }
    LaunchedEffect(shown, panel != null, isVideo) {
        if (panel != null) {
            hadPanel = true
            return@LaunchedEffect // the panel takes focus itself
        }
        if (hadPanel && shown) remote.target = RemoteTarget.Opener
        hadPanel = false
        repeat(40) {
            withFrameNanos { }
            val to = when {
                !shown -> remote.picture
                remote.target == RemoteTarget.Top -> remote.top
                remote.target == RemoteTarget.Opener -> remote.lastOpener?.let(remote::opener) ?: remote.bar
                else -> remote.bar
            }
            if (runCatching { to.requestFocus() }.getOrDefault(false)) return@LaunchedEffect
        }
    }
}

/** Marks a button that opens a panel, so closing the panel comes back to it. */
private fun Modifier.opens(remote: RemoteState, name: String): Modifier =
    focusRequester(remote.opener(name)).onFocusChanged { if (it.hasFocus) remote.lastOpener = name }

@Composable
private fun GestureLayer(
    swipe: Boolean,
    doubleTapSeek: Boolean,
    ps: PlayerState,
    onTap: () -> Unit,
    onDoubleTapSide: (Int) -> Unit,
    onDoubleTapCenter: () -> Unit,
    onSeek: (Long) -> Unit,
    level: LevelState,
    seek: SeekDragState,
) {
    val context = LocalContext.current
    val activity = LocalActivity.current
    val audio = remember { context.getSystemService(Context.AUDIO_SERVICE) as AudioManager }
    val tap by rememberUpdatedState(onTap)
    val side by rememberUpdatedState(onDoubleTapSide)
    val centre by rememberUpdatedState(onDoubleTapCenter)
    val seekTo by rememberUpdatedState(onSeek)
    Box(
        Modifier
            .fillMaxSize()
            .pointerInput(doubleTapSeek) {
                detectTapGestures(
                    onTap = { tap() },
                    onDoubleTap = { offset ->
                        when {
                            doubleTapSeek && offset.x < size.width * 0.38f -> side(-1)
                            doubleTapSeek && offset.x > size.width * 0.62f -> side(1)
                            else -> centre()
                        }
                    },
                )
            }
            .then(
                if (!swipe) Modifier else Modifier
                    // Up/down: left half sets brightness, right half sets volume.
                    .pointerInput(Unit) {
                        var value = 0f
                        var isVolume = false
                        val maxVolume = audio.getStreamMaxVolume(AudioManager.STREAM_MUSIC).coerceAtLeast(1)
                        detectVerticalDragGestures(
                            onDragStart = { start ->
                                isVolume = start.x > size.width / 2
                                value = if (isVolume) {
                                    audio.getStreamVolume(AudioManager.STREAM_MUSIC).toFloat() / maxVolume
                                } else {
                                    val current = activity?.window?.attributes?.screenBrightness ?: -1f
                                    if (current >= 0f) current else systemBrightness(context)
                                }
                                level.begin(isVolume, value)
                            },
                            onDragEnd = { level.end() },
                            onDragCancel = { level.end() },
                            onVerticalDrag = { change, dy ->
                                change.consume()
                                value = (value - dy / (size.height * 0.75f)).coerceIn(0f, 1f)
                                if (isVolume) {
                                    audio.setStreamVolume(AudioManager.STREAM_MUSIC, (value * maxVolume).roundToInt(), 0)
                                } else {
                                    activity?.window?.let { w -> w.attributes = w.attributes.apply { screenBrightness = value.coerceAtLeast(0.01f) } }
                                }
                                level.update(value)
                            },
                        )
                    }
                    // Across: scrub, one screen width = 90 seconds; the jump happens on release.
                    .pointerInput(Unit) {
                        detectHorizontalDragGestures(
                            onDragStart = { if (ps.durationMs > 0) seek.begin(ps.positionMs) },
                            onDragEnd = { if (seek.active) seekTo(seek.target); seek.end() },
                            onDragCancel = { seek.end() },
                            onHorizontalDrag = { change, dx ->
                                if (!seek.active) return@detectHorizontalDragGestures
                                change.consume()
                                seek.target = (seek.target + (dx / size.width * 90_000f).toLong()).coerceIn(0, ps.durationMs)
                            },
                        )
                    }
            )
    )
}

private fun systemBrightness(context: Context): Float =
    runCatching { android.provider.Settings.System.getInt(context.contentResolver, android.provider.Settings.System.SCREEN_BRIGHTNESS) / 255f }.getOrDefault(0.5f)

/** While locked only a tap registers, and it just shows the unlock button. */
@Composable
private fun LockLayer(visible: Boolean, onTap: () -> Unit, onUnlock: () -> Unit) {
    val tap by rememberUpdatedState(onTap)
    Box(Modifier.fillMaxSize().pointerInput(Unit) { detectTapGestures(onTap = { tap() }) }) {
        AnimatedVisibility(visible, enter = fadeIn(tween(120)), exit = fadeOut(tween(300)), modifier = Modifier.align(Alignment.Center)) {
            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                Box(
                    Modifier.size(72.dp).clip(CircleShape).background(Vlc.AccentDeep).tvFocus(36.dp, inset = true).clickableNoRipple(onUnlock),
                    contentAlignment = Alignment.Center,
                ) { VIcon(R.drawable.vlc_ui_lock, "Unlock", tint = Vlc.Accent, size = 30.dp) }
                Spacer(Modifier.height(10.dp))
                Text("Tap to unlock", style = MaterialTheme.typography.labelLarge, color = Color.White)
            }
        }
    }
}

// ---- Video controls -------------------------------------------------------------------------

@Composable
private fun VideoControls(
    vm: AppViewModel,
    actions: PlayerActions,
    panel: PanelTab?,
    onClose: () -> Unit,
    onPanel: (PanelTab) -> Unit,
    onTogglePanel: () -> Unit,
    onPip: () -> Unit,
    onLock: () -> Unit,
    onInteract: () -> Unit,
    onControlsTop: (Float) -> Unit,
    remote: RemoteState,
    scrub: Long?,
) {
    val ps = vm.player
    val tv = LocalTv.current
    val context = LocalContext.current
    val pip = remember { context.supportsPip() }
    val textGroups = ps.tracks.groups.filter { it.type == C.TRACK_TYPE_TEXT }
    val subsOn = textGroups.any { g -> (0 until g.length).any { g.isTrackSelected(it) } }
    val audioCount = ps.tracks.groups.filter { it.type == C.TRACK_TYPE_AUDIO }.sumOf { it.length }
    val onVideo = Color.White.copy(alpha = 0.92f)
    Box(Modifier.fillMaxSize()) {
        Box(Modifier.align(Alignment.TopCenter).fillMaxWidth().height(140.dp).background(Brush.verticalGradient(listOf(Color.Black.copy(alpha = 0.78f), Color.Transparent))))
        Box(Modifier.align(Alignment.BottomCenter).fillMaxWidth().height(170.dp).background(Brush.verticalGradient(listOf(Color.Transparent, Color.Black.copy(alpha = 0.88f)))))

        Row(
            Modifier.align(Alignment.TopCenter).fillMaxWidth()
                .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Top + WindowInsetsSides.Horizontal))
                .padding(horizontal = if (tv) TvMarginX - 4.dp else 4.dp, vertical = if (tv) TvMarginY else 4.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            if (!tv) VIconButton(R.drawable.vlc_ui_chevron_down, "Minimise player", onClose, tint = onVideo)
            Column(Modifier.weight(1f).padding(horizontal = 4.dp)) {
                Text(ps.title, style = MaterialTheme.typography.titleMedium, color = Color.White, maxLines = 1, overflow = TextOverflow.Ellipsis)
                if (ps.subtitle.isNotEmpty()) Text(ps.subtitle, style = MaterialTheme.typography.bodySmall, color = Color.White.copy(alpha = 0.65f), maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
            VIconButton(
                if (subsOn) R.drawable.vlc_subtitles_on else R.drawable.vlc_subtitles,
                if (subsOn) "Subtitles (on)" else "Subtitles",
                { onPanel(PanelTab.Subtitles) },
                Modifier.focusRequester(remote.top).opens(remote, "subtitles"),
                tint = if (subsOn) Color.Unspecified else onVideo,
                active = panel == PanelTab.Subtitles,
            )
            VIconButton(
                R.drawable.vlc_audio_track,
                if (audioCount > 1) "Audio ($audioCount tracks)" else "Audio",
                { onPanel(PanelTab.Audio) },
                Modifier.opens(remote, "audio"),
                tint = if (audioCount > 1) onVideo else onVideo.copy(alpha = 0.45f),
                active = panel == PanelTab.Audio,
            )
            if (pip) VIconButton(R.drawable.vlc_ui_pip, "Picture-in-picture", onPip, tint = onVideo)
            if (!tv) VIconButton(R.drawable.vlc_ui_lock, "Lock the screen", onLock, tint = onVideo)
            VIconButton(if (panel != null) R.drawable.vlc_sidebar_active else R.drawable.vlc_sidebar, "Panel", onTogglePanel, Modifier.opens(remote, "panel"), tint = if (panel != null) Color.Unspecified else onVideo, active = panel != null)
        }

        Column(
            Modifier.align(Alignment.BottomCenter).fillMaxWidth()
                .onGloballyPositioned { onControlsTop(it.boundsInWindow().top) }
                .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Bottom + WindowInsetsSides.Horizontal))
                .padding(start = if (tv) TvMarginX else 12.dp, end = if (tv) TvMarginX else 12.dp, bottom = if (tv) TvMarginY - 6.dp else 6.dp),
        ) {
            SeekBar(vm, onSeek = actions::seekTo, onInteract = onInteract, timeColor = Color.White, remote = remote, scrub = scrub)
            if (tv) Spacer(Modifier.height(6.dp)) // room for the focus outline
            TransportStrip(vm, actions, onInteract, onSpeed = { onPanel(PanelTab.Playback) }, tint = onVideo, speedModifier = Modifier.opens(remote, "speed"))
        }
    }
}

/** Desktop bottom strip: transport on the left, the speed readout on the right. */
@Composable
private fun TransportStrip(vm: AppViewModel, actions: PlayerActions, onInteract: () -> Unit, onSpeed: () -> Unit, tint: Color, speedModifier: Modifier = Modifier) {
    val ps = vm.player
    val skip = vm.settings.skipSeconds
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        VIconButton(R.drawable.vlc_previous, "Previous", { actions.previous(); onInteract() }, tint = tint, size = 20.dp)
        SkipButton(skip, forward = false, tint = tint) { actions.skip(-1); onInteract() }
        PlayPill(ps.isPlaying || ps.isBuffering, { actions.togglePlay(); onInteract() }, Modifier.padding(horizontal = 4.dp), height = 38.dp)
        SkipButton(skip, forward = true, tint = tint) { actions.skip(1); onInteract() }
        VIconButton(R.drawable.vlc_next, "Next", { actions.next(); onInteract() }, tint = tint, size = 20.dp, enabled = ps.hasNext)
        Spacer(Modifier.weight(1f))
        Text(
            speedLabel(ps.speed),
            style = MaterialTheme.typography.labelLarge.copy(fontWeight = FontWeight.SemiBold),
            color = if (ps.speed != 1f) Vlc.Accent else tint,
            modifier = speedModifier.tvFocus(6.dp).clip(RoundedCornerShape(6.dp))
                .background(if (ps.speed != 1f) Vlc.AccentDeep else Color.White.copy(alpha = 0.1f))
                .clickableNoRipple(onSpeed)
                .padding(horizontal = 10.dp, vertical = 7.dp),
        )
    }
}

/** The desktop's skip arrows; other step lengths draw the number inside a plain arrow. */
@Composable
private fun SkipButton(seconds: Int, forward: Boolean, tint: Color, onClick: () -> Unit) {
    val desc = if (forward) "Forward $seconds seconds" else "Back $seconds seconds"
    val icon = when (seconds) {
        10 -> if (forward) R.drawable.vlc_cz_forward10 else R.drawable.vlc_cz_backward10
        15 -> if (forward) R.drawable.vlc_cz_forward15 else R.drawable.vlc_cz_backward15
        else -> null
    }
    if (icon != null) {
        VIconButton(icon, desc, onClick, tint = tint, size = 24.dp)
        return
    }
    Box(Modifier.tvFocus(8.dp).size(44.dp).clip(RoundedCornerShape(8.dp)).clickableNoRipple(onClick), contentAlignment = Alignment.Center) {
        VIcon(R.drawable.vlc_ui_replay, desc, Modifier.graphicsLayer { scaleX = if (forward) -1f else 1f }, tint = tint, size = 28.dp)
        Text("$seconds", style = MaterialTheme.typography.labelSmall.copy(fontSize = 9.sp, fontWeight = FontWeight.Bold), color = tint, modifier = Modifier.padding(top = 2.dp))
    }
}

/** Seek bar with the elapsed and remaining time either side and an amber tick for every bookmark. */
@Composable
private fun SeekBar(vm: AppViewModel, onSeek: (Long) -> Unit, onInteract: () -> Unit, timeColor: Color, remote: RemoteState? = null, scrub: Long? = null) {
    val tv = LocalTv.current
    val ps = vm.player
    var dragging by remember { mutableStateOf<Float?>(null) }
    var showRemaining by rememberSaveable { mutableStateOf(true) }
    val duration = ps.durationMs
    val fraction = dragging ?: if (duration > 0) ((scrub ?: ps.positionMs).toFloat() / duration).coerceIn(0f, 1f) else 0f
    val buffered = if (duration > 0) (ps.bufferedMs.toFloat() / duration).coerceIn(0f, 1f) else 0f
    val shown = dragging?.let { (it * duration).toLong() } ?: scrub ?: ps.positionMs
    val bookmarks = vm.userData.bookmarksFor(ps.mediaId)

    Row(verticalAlignment = Alignment.CenterVertically) {
        Text(formatTime(shown), style = MaterialTheme.typography.labelMedium, color = if (dragging != null || scrub != null) Vlc.Accent else timeColor, modifier = Modifier.width(56.dp))
        Box(Modifier.weight(1f)) {
            // The player turns arrow keys into jumps and scrubbing, so here the bar only has to hold focus.
            val arrows = tv || LocalInputModeManager.current.inputMode == InputMode.Keyboard
            Box(
                Modifier.fillMaxWidth()
                    .then(if (remote == null) Modifier else Modifier.tvFocus(6.dp, 1f, trim = if (tv) 0.dp else TouchTrim).focusRequester(remote.bar).onFocusChanged { remote.onBar = it.isFocused }.focusProperties { canFocus = arrows }.focusable())
                    .padding(horizontal = if (tv) 4.dp else 0.dp)
            ) {
                SliderBar(
                    fraction,
                    { if (!tv) { dragging = it; onInteract() } },
                    Modifier.fillMaxWidth().focusProperties { canFocus = false },
                    buffered = buffered,
                    enabled = tv || duration > 0,
                    onValueChangeFinished = {
                        dragging?.let { onSeek((it * duration).toLong()) }
                        dragging = null
                    },
                )
            }
            if (duration > 0 && bookmarks.isNotEmpty()) {
                // The slider insets its track by half the thumb width.
                Canvas(Modifier.matchParentSize().padding(horizontal = if (tv) 10.dp else 6.dp)) {
                    val y = size.height / 2 - 9.dp.toPx()
                    bookmarks.forEach { b ->
                        val x = size.width * (b.positionMs.toFloat() / duration).coerceIn(0f, 1f)
                        drawRect(Vlc.Accent, topLeft = Offset(x - 1.dp.toPx(), y), size = Size(2.dp.toPx(), 5.dp.toPx()))
                    }
                }
            }
        }
        Text(
            if (showRemaining) "-" + formatTime((duration - shown).coerceAtLeast(0)) else formatTime(duration),
            style = MaterialTheme.typography.labelMedium,
            color = timeColor.copy(alpha = 0.75f),
            textAlign = TextAlign.End,
            modifier = Modifier.width(62.dp).then(if (tv) Modifier else Modifier.tvFocus(4.dp).clickableNoRipple { showRemaining = !showRemaining }),
        )
    }
}

// ---- Audio ----------------------------------------------------------------------------------

@Composable
private fun AudioStage(vm: AppViewModel, actions: PlayerActions, compact: Boolean, panel: PanelTab?, remote: RemoteState, scrub: Long?, onClose: () -> Unit, onPanel: (PanelTab) -> Unit) {
    val ps = vm.player
    val embedded = remember(ps.artwork) { ps.artwork?.let { Thumbnails.decodeScaled(it)?.asImageBitmap() } }
    val fromLibrary = rememberThumbnail(vm.entry(ps.mediaId))
    val art = embedded ?: fromLibrary

    Box(Modifier.fillMaxSize().background(Vlc.Bg)) {
        if (art != null) {
            Image(art, null, contentScale = ContentScale.Crop, modifier = Modifier.fillMaxSize().blur(70.dp).graphicsLayer { alpha = 0.5f })
        } else {
            Box(Modifier.fillMaxSize().graphicsLayer { alpha = 0.6f }.background(placeholderBrush(ps.title)))
        }
        Box(Modifier.fillMaxSize().background(Brush.verticalGradient(listOf(Color.Black.copy(alpha = 0.35f), Vlc.Bg.copy(alpha = 0.92f), Vlc.Bg))))

        val artBox: @Composable (Modifier) -> Unit = { m ->
            Box(m.clip(RoundedCornerShape(10.dp)).background(Brush.linearGradient(listOf(Vlc.AccentDeep, Vlc.Raised))), contentAlignment = Alignment.Center) {
                if (art != null) Image(art, null, contentScale = ContentScale.Crop, modifier = Modifier.fillMaxSize())
                else Cone(Modifier.fillMaxSize(0.4f))
            }
        }

        Column(
            Modifier.fillMaxSize().windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Top + WindowInsetsSides.Horizontal + if (panel == null) WindowInsetsSides.Bottom else WindowInsetsSides.Top))
                .padding(horizontal = 20.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            Row(Modifier.fillMaxWidth().padding(top = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                VIconButton(R.drawable.vlc_ui_chevron_down, "Minimise player", onClose, tint = Vlc.Fg)
                Text(
                    "NOW PLAYING",
                    style = MaterialTheme.typography.labelMedium.copy(letterSpacing = 1.5.sp),
                    color = Vlc.Fg2,
                    textAlign = TextAlign.Center,
                    modifier = Modifier.weight(1f),
                )
                VIconButton(if (panel != null) R.drawable.vlc_sidebar_active else R.drawable.vlc_sidebar, "Panel", { onPanel(panel ?: PanelTab.Queue) }, active = panel != null)
            }

            if (compact) {
                // Panel open underneath: a single line of art, title and play.
                Row(Modifier.fillMaxWidth().padding(top = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                    artBox(Modifier.size(64.dp))
                    Spacer(Modifier.width(14.dp))
                    Column(Modifier.weight(1f)) {
                        Text(ps.title, style = MaterialTheme.typography.titleMedium, color = Vlc.Fg, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        if (ps.subtitle.isNotEmpty()) Text(ps.subtitle, style = MaterialTheme.typography.bodySmall, color = Vlc.Fg2, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    }
                    PlayPill(ps.isPlaying || ps.isBuffering, { actions.togglePlay() }, height = 38.dp)
                }
                Spacer(Modifier.weight(1f))
                SeekBar(vm, actions::seekTo, onInteract = {}, timeColor = Vlc.Fg)
                return@Column
            }

            Spacer(Modifier.weight(0.3f))
            artBox(Modifier.weight(1f, fill = false).widthIn(max = 420.dp).aspectRatio(1f))
            Spacer(Modifier.height(28.dp))
            Text(ps.title, style = MaterialTheme.typography.headlineSmall, color = Vlc.Fg, maxLines = 2, overflow = TextOverflow.Ellipsis, textAlign = TextAlign.Center)
            if (ps.subtitle.isNotEmpty()) {
                Spacer(Modifier.height(4.dp))
                Text(ps.subtitle, style = MaterialTheme.typography.bodyLarge, color = Vlc.Fg2, maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
            Spacer(Modifier.height(20.dp))
            SeekBar(vm, actions::seekTo, onInteract = {}, timeColor = Vlc.Fg, remote = remote, scrub = scrub)
            Spacer(Modifier.height(6.dp))
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
                VIconButton(R.drawable.vlc_ui_shuffle_right, "Shuffle", actions::toggleShuffle, active = ps.shuffle)
                VIconButton(R.drawable.vlc_previous, "Previous", actions::previous, tint = Vlc.Fg, size = 22.dp)
                PlayPill(ps.isPlaying || ps.isBuffering, { actions.togglePlay() }, height = 52.dp)
                VIconButton(R.drawable.vlc_next, "Next", actions::next, tint = Vlc.Fg, size = 22.dp, enabled = ps.hasNext)
                Box(contentAlignment = Alignment.TopEnd) {
                    VIconButton(R.drawable.vlc_ui_repeat_right, "Repeat", actions::cycleRepeat, active = ps.repeatMode != Player.REPEAT_MODE_OFF)
                    if (ps.repeatMode == Player.REPEAT_MODE_ONE) {
                        Text("1", style = MaterialTheme.typography.labelSmall.copy(fontSize = 9.sp, fontWeight = FontWeight.Bold), color = Vlc.OnAccent,
                            modifier = Modifier.padding(4.dp).size(14.dp).clip(CircleShape).background(Vlc.Accent), textAlign = TextAlign.Center)
                    }
                }
            }
            Spacer(Modifier.height(18.dp))
            // Each shortcut shows its current state, so the row doubles as a status line.
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                AudioShortcut(R.drawable.vlc_ui_speed, speedLabel(ps.speed), ps.speed != 1f, Modifier.weight(1f)) { onPanel(PanelTab.Playback) }
                AudioShortcut(R.drawable.vlc_ui_audio, if (vm.settings.eqEnabled) "EQ on" else "EQ off", vm.settings.eqEnabled, Modifier.weight(1f)) { onPanel(PanelTab.Audio) }
                AudioShortcut(R.drawable.vlc_ui_queue, "${ps.index + 1} of ${ps.queue.size}", false, Modifier.weight(1f)) { onPanel(PanelTab.Queue) }
            }
            Spacer(Modifier.weight(0.25f))
            Spacer(Modifier.height(12.dp))
        }
    }
}

/** The song screen for a television: art on the left, everything else beside it, and no keys to spare for a top bar. */
@Composable
private fun TvAudioStage(vm: AppViewModel, actions: PlayerActions, remote: RemoteState, panelOpen: Boolean, scrub: Long?, onPanel: (PanelTab) -> Unit) {
    val ps = vm.player
    val embedded = remember(ps.artwork) { ps.artwork?.let { Thumbnails.decodeScaled(it)?.asImageBitmap() } }
    val fromLibrary = rememberThumbnail(vm.entry(ps.mediaId))
    val art = embedded ?: fromLibrary
    Box(Modifier.fillMaxSize().background(Vlc.Bg)) {
        if (art != null) Image(art, null, contentScale = ContentScale.Crop, modifier = Modifier.fillMaxSize().blur(70.dp).graphicsLayer { alpha = 0.4f })
        else Box(Modifier.fillMaxSize().graphicsLayer { alpha = 0.5f }.background(placeholderBrush(ps.title)))
        Box(Modifier.fillMaxSize().background(Brush.verticalGradient(listOf(Vlc.Bg.copy(alpha = 0.5f), Vlc.Bg.copy(alpha = 0.85f)))))

        val picture: @Composable (Modifier) -> Unit = { m ->
            Box(m.clip(RoundedCornerShape(12.dp)).background(Brush.linearGradient(listOf(Vlc.AccentDeep, Vlc.Raised))), contentAlignment = Alignment.Center) {
                if (art != null) Image(art, null, contentScale = ContentScale.Crop, modifier = Modifier.fillMaxSize())
                else Cone(Modifier.fillMaxSize(0.4f))
            }
        }
        if (panelOpen) {
            Column(Modifier.align(Alignment.Center).width(260.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                picture(Modifier.size(220.dp))
                Spacer(Modifier.height(20.dp))
                Text(ps.title, style = MaterialTheme.typography.titleLarge, color = Vlc.Fg, maxLines = 2, overflow = TextOverflow.Ellipsis, textAlign = TextAlign.Center)
                if (ps.subtitle.isNotEmpty()) Text(ps.subtitle, style = MaterialTheme.typography.bodyMedium, color = Vlc.Fg2, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Spacer(Modifier.height(8.dp))
                Text("${formatTime(ps.positionMs)} / ${formatTime(ps.durationMs)}", style = MaterialTheme.typography.labelMedium, color = Vlc.Fg2)
            }
            return@Box
        }
        Row(Modifier.fillMaxSize().padding(horizontal = TvMarginX, vertical = TvMarginY), verticalAlignment = Alignment.CenterVertically) {
            picture(Modifier.size(272.dp))
            Spacer(Modifier.width(40.dp))
            Column(Modifier.weight(1f)) {
                Text("NOW PLAYING", style = MaterialTheme.typography.labelMedium.copy(letterSpacing = 1.5.sp), color = Vlc.Accent)
                Spacer(Modifier.height(8.dp))
                Text(ps.title, style = MaterialTheme.typography.displaySmall, color = Vlc.Fg, maxLines = 2, overflow = TextOverflow.Ellipsis)
                if (ps.subtitle.isNotEmpty()) {
                    Spacer(Modifier.height(4.dp))
                    Text(ps.subtitle, style = MaterialTheme.typography.titleMedium, color = Vlc.Fg2, maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
                Spacer(Modifier.height(24.dp))
                SeekBar(vm, actions::seekTo, onInteract = {}, timeColor = Vlc.Fg, remote = remote, scrub = scrub)
                Spacer(Modifier.height(14.dp))
                Row(horizontalArrangement = Arrangement.spacedBy(12.dp), verticalAlignment = Alignment.CenterVertically) {
                    PlayPill(ps.isPlaying || ps.isBuffering, { actions.togglePlay() }, height = 44.dp)
                    VIconButton(R.drawable.vlc_previous, "Previous", actions::previous, tint = Vlc.Fg)
                    VIconButton(R.drawable.vlc_next, "Next", actions::next, tint = Vlc.Fg, enabled = ps.hasNext)
                    VIconButton(R.drawable.vlc_ui_shuffle_right, "Shuffle", actions::toggleShuffle, active = ps.shuffle)
                    Box(contentAlignment = Alignment.TopEnd) {
                        VIconButton(R.drawable.vlc_ui_repeat_right, "Repeat", actions::cycleRepeat, active = ps.repeatMode != Player.REPEAT_MODE_OFF)
                        if (ps.repeatMode == Player.REPEAT_MODE_ONE) {
                            Text("1", style = MaterialTheme.typography.labelSmall.copy(fontSize = 9.sp, fontWeight = FontWeight.Bold), color = Vlc.OnAccent,
                                modifier = Modifier.padding(4.dp).size(14.dp).clip(CircleShape).background(Vlc.Accent), textAlign = TextAlign.Center)
                        }
                    }
                }
                Spacer(Modifier.height(18.dp))
                Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    AudioShortcut(R.drawable.vlc_ui_speed, speedLabel(ps.speed), ps.speed != 1f, Modifier.weight(1f).opens(remote, "speed")) { onPanel(PanelTab.Playback) }
                    AudioShortcut(R.drawable.vlc_ui_audio, if (vm.settings.eqEnabled) "EQ on" else "EQ off", vm.settings.eqEnabled, Modifier.weight(1f).opens(remote, "audio")) { onPanel(PanelTab.Audio) }
                    AudioShortcut(R.drawable.vlc_ui_queue, "${ps.index + 1} of ${ps.queue.size}", false, Modifier.weight(1f).opens(remote, "queue")) { onPanel(PanelTab.Queue) }
                }
            }
        }
    }
}

@Composable
private fun AudioShortcut(@DrawableRes icon: Int, label: String, on: Boolean, modifier: Modifier, onClick: () -> Unit) {
    Row(
        modifier.tvFocus(6.dp).height(40.dp).clip(RoundedCornerShape(6.dp)).background(if (on) Vlc.AccentDeep else Vlc.Raised.copy(alpha = 0.8f)).clickableNoRipple(onClick),
        horizontalArrangement = Arrangement.Center,
        verticalAlignment = Alignment.CenterVertically,
    ) {
        VIcon(icon, null, tint = if (on) Vlc.Accent else Vlc.Fg2, size = 16.dp)
        Spacer(Modifier.width(8.dp))
        Text(label, style = MaterialTheme.typography.labelLarge, color = if (on) Vlc.Accent else Vlc.Fg2, maxLines = 1)
    }
}

// ---- Overlays -------------------------------------------------------------------------------

/** Decoder figures, refreshed every second, in the desktop's dark-red statistics field. */
@Composable
private fun StatsOverlay(modifier: Modifier) {
    var lines by remember { mutableStateOf<List<Pair<String, String>>>(emptyList()) }
    LaunchedEffect(Unit) {
        while (true) {
            val exo = PlaybackService.exo
            lines = if (exo == null) emptyList() else buildList {
                exo.videoFormat?.let { f ->
                    add("Video" to listOfNotNull(codecName(f), if (f.width > 0) "${f.width}×${f.height}" else null, f.frameRate.takeIf { it > 0 }?.let { "%.2f fps".format(Locale.US, it) }).joinToString(" · "))
                    f.bitrate.takeIf { it > 0 }?.let { add("Bitrate" to "${it / 1000} kb/s") }
                }
                exo.audioFormat?.let { f ->
                    add("Audio" to listOfNotNull(codecName(f), f.sampleRate.takeIf { it > 0 }?.let { "$it Hz" }, f.channelCount.takeIf { it > 0 }?.let { "$it ch" }).joinToString(" · "))
                }
                exo.videoDecoderCounters?.let { c ->
                    add("Frames" to "${c.renderedOutputBufferCount} shown · ${c.droppedBufferCount} dropped")
                }
                add("Buffer" to "%.1f s ahead".format(Locale.US, exo.totalBufferedDuration / 1000f))
            }
            delay(1000)
        }
    }
    if (lines.isEmpty()) return
    Column(modifier.widthIn(max = 300.dp).clip(RoundedCornerShape(8.dp)).background(Vlc.Stats).padding(horizontal = 12.dp, vertical = 10.dp)) {
        lines.forEach { (k, v) ->
            Row(Modifier.padding(vertical = 2.dp)) {
                Text(k.uppercase(), style = MaterialTheme.typography.labelSmall.copy(letterSpacing = 0.8.sp), color = Color.White.copy(alpha = 0.6f), modifier = Modifier.width(62.dp))
                Text(v, style = MaterialTheme.typography.labelMedium, color = Color.White)
            }
        }
    }
}

@Composable
private fun ErrorBanner(message: String, canSkip: Boolean, onSkip: () -> Unit, onDismiss: () -> Unit, modifier: Modifier) {
    Row(
        modifier.windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Top)).padding(top = 60.dp, start = 16.dp, end = 16.dp)
            .clip(RoundedCornerShape(10.dp)).background(Vlc.Raised2).padding(start = 14.dp, end = 6.dp, top = 8.dp, bottom = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(Modifier.size(8.dp).clip(CircleShape).background(Vlc.Accent))
        Spacer(Modifier.width(10.dp))
        Text(message, style = MaterialTheme.typography.bodyMedium, color = Vlc.Fg, modifier = Modifier.weight(1f, fill = false), maxLines = 2, overflow = TextOverflow.Ellipsis)
        if (canSkip) VlcButton("Skip", onSkip, Modifier.padding(start = 10.dp), primary = false)
        VIconButton(R.drawable.vlc_close, "Dismiss", onDismiss, size = 12.dp)
    }
}

private class FlashState {
    var playing by mutableStateOf(true)
    var key by mutableIntStateOf(0)
    fun show(playing: Boolean) {
        this.playing = playing
        key++
    }
}

/** Play/pause symbol that pops and fades in the middle of the video, as on the desktop. */
@Composable
private fun PlayFlash(state: FlashState, modifier: Modifier) {
    val anim = remember { Animatable(0f) }
    LaunchedEffect(state.key) {
        if (state.key == 0) return@LaunchedEffect
        anim.snapTo(1f)
        anim.animateTo(0f, tween(650, easing = LinearOutSlowInEasing))
    }
    if (anim.value > 0f) {
        Box(
            modifier.size(76.dp)
                .graphicsLayer {
                    alpha = anim.value
                    val sc = 1.12f - 0.27f * anim.value
                    scaleX = sc
                    scaleY = sc
                }
                .clip(CircleShape)
                .background(Vlc.Surface.copy(alpha = 0.7f)),
            contentAlignment = Alignment.Center,
        ) {
            VIcon(if (state.playing) R.drawable.vlc_play else R.drawable.vlc_pause, null, tint = Vlc.Fg, size = 30.dp)
        }
    }
}

private class SkipState {
    var total by mutableIntStateOf(0)
    var shown by mutableIntStateOf(0)
    var key by mutableIntStateOf(0)
    fun add(seconds: Int) {
        total = if (total != 0 && (total > 0) == (seconds > 0)) total + seconds else seconds
        shown = total
        key++
    }
}

/** Half-moon on the tapped side with the running total, so repeated taps read "+10 s", "+20 s", … */
@Composable
private fun BoxScope.SkipOverlay(state: SkipState) {
    LaunchedEffect(state.key) {
        if (state.key == 0) return@LaunchedEffect
        delay(900)
        state.total = 0
    }
    val forward = state.shown > 0
    AnimatedVisibility(
        visible = state.total != 0,
        enter = fadeIn(tween(100)),
        exit = fadeOut(tween(300)),
        modifier = Modifier.align(if (forward) Alignment.CenterEnd else Alignment.CenterStart).fillMaxHeight().fillMaxWidth(0.36f),
    ) {
        val shape = if (forward) RoundedCornerShape(topStartPercent = 100, bottomStartPercent = 100)
        else RoundedCornerShape(topEndPercent = 100, bottomEndPercent = 100)
        Box(Modifier.fillMaxSize().clip(shape).background(Color.White.copy(alpha = 0.1f)), contentAlignment = Alignment.Center) {
            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                VIcon(if (forward) R.drawable.vlc_cz_forward10 else R.drawable.vlc_cz_backward10, null, tint = Color.White, size = 30.dp)
                Spacer(Modifier.height(4.dp))
                Text((if (forward) "+" else "−") + "${abs(state.shown)} s", style = MaterialTheme.typography.titleMedium, color = Color.White)
            }
        }
    }
}

private class SeekDragState {
    var active by mutableStateOf(false)
    var start by mutableLongStateOf(0)
    var target by mutableLongStateOf(0)
    /** Scrubbed by a held key rather than a finger. */
    var byKey = false
    fun begin(position: Long, byKey: Boolean = false) {
        this.byKey = byKey
        start = position
        target = position
        active = true
    }
    fun end() {
        active = false
    }
}

/** While scrubbing across the picture: where it will land, and by how much. */
@Composable
private fun SeekPreview(state: SeekDragState, ps: PlayerState, modifier: Modifier) {
    if (!state.active) return
    val delta = state.target - state.start
    Column(
        modifier.clip(RoundedCornerShape(10.dp)).background(Vlc.Surface.copy(alpha = 0.85f)).padding(horizontal = 20.dp, vertical = 12.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Text(
            (if (delta >= 0) "+" else "−") + formatTime(abs(delta)),
            style = MaterialTheme.typography.headlineSmall.copy(fontWeight = FontWeight.SemiBold),
            color = Vlc.Accent,
        )
        Text("${formatTime(state.target)} / ${formatTime(ps.durationMs)}", style = MaterialTheme.typography.labelMedium, color = Vlc.Fg2)
    }
}

private class LevelState {
    var isVolume by mutableStateOf(false)
    var value by mutableFloatStateOf(0f)
    var active by mutableStateOf(false)
    var key by mutableIntStateOf(0)
    fun begin(volume: Boolean, start: Float) {
        isVolume = volume
        value = start
        active = true
        key++
    }
    fun update(v: Float) {
        value = v
    }
    fun end() {
        key++
        active = false
    }
}

/** Vertical gauge on the swiped side showing brightness or volume. */
@Composable
private fun BoxScope.LevelOverlay(state: LevelState) {
    var visible by remember { mutableStateOf(false) }
    LaunchedEffect(state.key, state.active) {
        if (state.active) visible = true
        else if (visible) {
            delay(600)
            visible = false
        }
    }
    AnimatedVisibility(
        visible = visible,
        enter = fadeIn(tween(100)),
        exit = fadeOut(tween(300)),
        modifier = Modifier.align(if (state.isVolume) Alignment.CenterEnd else Alignment.CenterStart).padding(horizontal = 36.dp),
    ) {
        Column(
            Modifier.clip(RoundedCornerShape(10.dp)).background(Vlc.Surface.copy(alpha = 0.8f)).padding(horizontal = 12.dp, vertical = 14.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            VIcon(if (state.isVolume) R.drawable.vlc_volume else R.drawable.vlc_ui_view, null, tint = Color.White, size = 20.dp)
            Spacer(Modifier.height(10.dp))
            Box(Modifier.width(8.dp).height(130.dp).clip(RoundedCornerShape(3.dp)).background(Vlc.Raised)) {
                Box(Modifier.align(Alignment.BottomCenter).fillMaxWidth().fillMaxHeight(state.value).background(Vlc.Accent))
            }
            Spacer(Modifier.height(10.dp))
            Text("${(state.value * 100).roundToInt()}", style = MaterialTheme.typography.labelMedium, color = Color.White)
        }
    }
}

private class ToastState {
    var text by mutableStateOf("")
    var key by mutableIntStateOf(0)
    var visible by mutableStateOf(false)
    fun show(message: String) {
        text = message
        visible = true
        key++
    }
}

@Composable
private fun Toast(state: ToastState, modifier: Modifier) {
    LaunchedEffect(state.key) {
        if (state.key == 0) return@LaunchedEffect
        delay(2000)
        state.visible = false
    }
    AnimatedVisibility(
        visible = state.visible,
        enter = fadeIn(tween(120)),
        exit = fadeOut(tween(300)),
        modifier = modifier.windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Top)).padding(top = 64.dp),
    ) {
        Text(
            state.text,
            style = MaterialTheme.typography.labelLarge,
            color = Vlc.Fg,
            modifier = Modifier.clip(RoundedCornerShape(8.dp)).background(Vlc.Raised2.copy(alpha = 0.95f)).padding(horizontal = 18.dp, vertical = 10.dp),
        )
    }
}
