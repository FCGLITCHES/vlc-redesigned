package com.fcglitches.vlcredesign.ui

import android.graphics.ColorMatrix
import androidx.annotation.DrawableRes
import androidx.annotation.OptIn
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.gestures.detectVerticalDragGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.media3.common.C
import androidx.media3.common.Format
import androidx.media3.common.MimeTypes
import androidx.media3.common.Player
import androidx.media3.common.TrackSelectionOverride
import androidx.media3.common.util.UnstableApi
import androidx.media3.exoplayer.SeekParameters
import androidx.media3.session.MediaController
import com.fcglitches.vlcredesign.AppViewModel
import com.fcglitches.vlcredesign.R
import com.fcglitches.vlcredesign.Settings
import com.fcglitches.vlcredesign.Usage
import com.fcglitches.vlcredesign.hasFilePicker
import com.fcglitches.vlcredesign.supportsPip
import com.fcglitches.vlcredesign.playback.PlaybackService
import com.fcglitches.vlcredesign.playback.SleepTimer
import kotlinx.coroutines.delay
import java.util.Locale
import kotlin.math.roundToInt

val LANGUAGES = listOf(
    "" to "File default",
    "en" to "English",
    "fr" to "French",
    "es" to "Spanish",
    "de" to "German",
    "it" to "Italian",
    "pt" to "Portuguese",
    "nl" to "Dutch",
    "ru" to "Russian",
    "ar" to "Arabic",
    "tr" to "Turkish",
    "hi" to "Hindi",
    "ja" to "Japanese",
    "ko" to "Korean",
    "zh" to "Chinese",
)

val SUBTITLE_COLORS = listOf(
    0xFFFFFFFF.toInt() to "White",
    0xFFFFE14D.toInt() to "Yellow",
    0xFF6FE3F2.toInt() to "Cyan",
    0xFF8EE36F.toInt() to "Green",
    0xFFD37918.toInt() to "Amber",
)

val ASPECTS = listOf("Default" to 0f, "16:9" to 16f / 9f, "4:3" to 4f / 3f, "21:9" to 21f / 9f, "2.35:1" to 2.35f, "1:1" to 1f, "9:16" to 9f / 16f)
val ZOOMS = listOf("Fit", "Crop", "Stretch")

enum class PanelTab(val label: String, @DrawableRes val icon: Int) {
    Playback("Playback", R.drawable.vlc_ui_playback),
    Video("Video", R.drawable.vlc_ui_video),
    Audio("Audio", R.drawable.vlc_ui_audio),
    Subtitles("Subtitles", R.drawable.vlc_ui_subtitles),
    Queue("Queue", R.drawable.vlc_ui_queue),
}

/** Per-session picture adjustments from the Video panel (not saved, like the desktop's). */
class VideoAdjust(zoom: Int) {
    var zoom by mutableIntStateOf(zoom)
    var aspect by mutableIntStateOf(0)
    /** 0 none, 1 horizontal, 2 vertical. */
    var flip by mutableIntStateOf(0)
    /** Quarter turns clockwise. */
    var rotation by mutableIntStateOf(0)
    var brightness by mutableFloatStateOf(1f)
    var contrast by mutableFloatStateOf(1f)
    var saturation by mutableFloatStateOf(1f)

    val colorNeutral: Boolean get() = brightness == 1f && contrast == 1f && saturation == 1f

    fun resetColor() {
        brightness = 1f
        contrast = 1f
        saturation = 1f
    }

    fun colorMatrix(): ColorMatrix {
        val m = ColorMatrix().apply { setSaturation(saturation) }
        val c = contrast
        val t = (0.5f - 0.5f * c) * 255f + (brightness - 1f) * 255f
        m.postConcat(ColorMatrix(floatArrayOf(c, 0f, 0f, 0f, t, 0f, c, 0f, 0f, t, 0f, 0f, c, 0f, t, 0f, 0f, 0f, 1f, 0f)))
        return m
    }
}

fun trackTitle(format: Format, n: Int): String {
    val language = format.language?.takeIf { it.isNotEmpty() && it != C.LANGUAGE_UNDETERMINED }
        ?.let { Locale.forLanguageTag(it).getDisplayLanguage(Locale.getDefault()).replaceFirstChar(Char::titlecase) }
    return listOfNotNull(language, format.label?.takeIf { it != language }).joinToString(" · ").ifEmpty { "Track ${n + 1}" }
}

fun codecName(format: Format?): String? = when (val mime = sourceMime(format)) {
    null -> null
    MimeTypes.AUDIO_AAC -> "AAC"
    MimeTypes.AUDIO_AC3 -> "Dolby Digital"
    MimeTypes.AUDIO_E_AC3, MimeTypes.AUDIO_E_AC3_JOC -> "Dolby Digital Plus"
    MimeTypes.AUDIO_OPUS -> "Opus"
    MimeTypes.AUDIO_MPEG -> "MP3"
    MimeTypes.AUDIO_FLAC -> "FLAC"
    MimeTypes.AUDIO_VORBIS -> "Vorbis"
    MimeTypes.AUDIO_DTS -> "DTS"
    MimeTypes.AUDIO_RAW -> "PCM"
    MimeTypes.APPLICATION_SUBRIP -> "SRT"
    MimeTypes.TEXT_VTT -> "WebVTT"
    MimeTypes.TEXT_SSA -> "SSA/ASS"
    MimeTypes.APPLICATION_PGS -> "PGS"
    MimeTypes.APPLICATION_TTML -> "TTML"
    MimeTypes.VIDEO_H264 -> "H.264"
    MimeTypes.VIDEO_H265 -> "H.265 / HEVC"
    MimeTypes.VIDEO_VP9 -> "VP9"
    MimeTypes.VIDEO_VP8 -> "VP8"
    MimeTypes.VIDEO_AV1 -> "AV1"
    MimeTypes.VIDEO_MPEG2 -> "MPEG-2"
    MimeTypes.VIDEO_MP4V -> "MPEG-4"
    else -> mime.substringAfter('/').removePrefix("x-").uppercase()
}

/** Subtitles parsed during extraction arrive as Media3 cues; the file's own format is kept in codecs. */
private fun sourceMime(format: Format?): String? =
    if (format?.sampleMimeType == MimeTypes.APPLICATION_MEDIA3_CUES) format.codecs ?: format.sampleMimeType
    else format?.sampleMimeType ?: format?.codecs

private fun trackDetail(format: Format, isText: Boolean): String? {
    val channels = if (isText) null else when (format.channelCount) {
        1 -> "Mono"
        2 -> "Stereo"
        6 -> "5.1"
        8 -> "7.1"
        Format.NO_VALUE -> null
        else -> "${format.channelCount} ch"
    }
    return listOfNotNull(codecName(format), channels).joinToString(" · ").ifEmpty { null }
}

fun speedLabel(speed: Float): String = String.format(Locale.US, "%.2f×", speed)

// ---- Panel shell --------------------------------------------------------------------------

@Composable
fun PlayerPanel(
    vm: AppViewModel,
    tabs: List<PanelTab>,
    selected: PanelTab,
    onSelect: (PanelTab) -> Unit,
    adjust: VideoAdjust,
    onClose: () -> Unit,
    onSnapshot: () -> Unit,
    onPip: () -> Unit,
    onAddSubtitle: () -> Unit,
    onSeek: (Long) -> Unit,
    modifier: Modifier = Modifier,
) {
    val controller = vm.controller ?: return
    val tv = LocalTv.current
    TvFocusScope(modifier = modifier.background(Vlc.Surface), propagateMinConstraints = true) { Column(if (tv) Modifier.padding(start = 8.dp, top = TvMarginY - 8.dp, end = TvMarginX - 18.dp) else Modifier) {
        Row(verticalAlignment = Alignment.Top) {
            PanelTabs(tabs.map { it.label to it.icon }, tabs.indexOf(selected), { onSelect(tabs[it]) }, Modifier.weight(1f))
            if (!tv) VIconButton(R.drawable.vlc_close, "Close panel", onClick = onClose, size = 14.dp)
        }
        if (selected == PanelTab.Queue) {
            QueuePanel(vm, controller, onSeek, Modifier.weight(1f))
            return@Column
        }
        Column(
            Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(horizontal = 18.dp).padding(bottom = 24.dp).navigationBarsPadding()
        ) {
            when (selected) {
                PanelTab.Playback -> PlaybackPanel(vm, controller, onSeek)
                PanelTab.Video -> VideoPanel(adjust, onSnapshot, onPip)
                PanelTab.Audio -> AudioPanel(vm, controller)
                PanelTab.Subtitles -> SubtitlePanel(vm, controller, onAddSubtitle)
                PanelTab.Queue -> Unit
            }
        }
    } }
}

// ---- Playback -----------------------------------------------------------------------------

@OptIn(UnstableApi::class)
@Composable
private fun ColumnScope.PlaybackPanel(vm: AppViewModel, controller: MediaController, onSeek: (Long) -> Unit) {
    val ps = vm.player
    val s = vm.settings
    var speed by remember(ps.speed) { mutableFloatStateOf(ps.speed) }
    var jump by remember { mutableStateOf("") }

    PanelSection("Speed")
    Row(verticalAlignment = Alignment.CenterVertically) {
        Text(speedLabel(speed), style = MaterialTheme.typography.titleMedium.copy(fontWeight = FontWeight.SemiBold), color = if (speed != 1f) Vlc.Accent else Vlc.Fg, modifier = Modifier.width(70.dp))
        VlcSlider(
            speed, { speed = (it * 20).roundToInt() / 20f }, Modifier.weight(1f), valueRange = 0.25f..2f, keyStep = 0.05f,
            onValueChangeFinished = { controller.setPlaybackSpeed(speed) },
        )
    }
    Spacer(Modifier.height(6.dp))
    val presets = listOf(0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f)
    Segmented(presets.map { if (it == 1f) "1×" else "${it}×".replace(".0×", "×") }, presets.indexOf(ps.speed), { controller.setPlaybackSpeed(presets[it]) })

    PanelSection("Sleep timer")
    SleepTimerControl()

    PanelSection("Order")
    SettingRow("Repeat") {
        Segmented(
            listOf("Off", "All", "One"),
            when (ps.repeatMode) { Player.REPEAT_MODE_ALL -> 1; Player.REPEAT_MODE_ONE -> 2; else -> 0 },
            { controller.repeatMode = listOf(Player.REPEAT_MODE_OFF, Player.REPEAT_MODE_ALL, Player.REPEAT_MODE_ONE)[it] },
            Modifier.width(180.dp),
        )
    }
    SettingRow("Shuffle") { VlcToggle(ps.shuffle, { controller.shuffleModeEnabled = it }) }

    PanelSection("Navigation")
    SettingRow("Jump to time", detail = "e.g. 1:02:30 or 95:00") {
        VlcTextField(jump, { jump = it }, formatClock(ps.positionMs), Modifier.width(120.dp), KeyboardType.Number, onDone = {
            parseClock(jump.replace('.', ':'))?.let(onSeek) ?: vm.toast("Use h:mm:ss, mm:ss or seconds")
            jump = ""
        })
    }
    if (ps.isVideo) SettingRow("Next frame", detail = "Pauses and steps one frame") {
        VlcButton("Step", {
            PlaybackService.exo?.let { exo ->
                val fps = exo.videoFormat?.frameRate?.takeIf { it > 0f } ?: 30f
                exo.pause()
                exo.setSeekParameters(SeekParameters.EXACT)
                exo.seekTo(exo.currentPosition + (1000f / fps).roundToInt().coerceAtLeast(1))
            }
        }, primary = false, icon = R.drawable.vlc_cz_forward10)
    }
    SettingRow("Skip step") {
        Segmented(Settings.SKIP_CHOICES.map { "${it}s" }, Settings.SKIP_CHOICES.indexOf(s.skipSeconds), { s.skipSeconds = Settings.SKIP_CHOICES[it] }, Modifier.width(200.dp))
    }

    PanelSection("While away")
    SettingRow("Background play", detail = "Keep playing when you leave the app") { VlcToggle(s.backgroundPlay, { s.backgroundPlay = it }) }
    SettingRow("Show statistics") { VlcToggle(s.showStatistics, { s.showStatistics = it }) }
}

@Composable
fun SleepTimerControl() {
    val options = listOf("Off") + SleepTimer.MINUTE_CHOICES.map { "$it minutes" } + "End of current item"
    var remaining by remember { mutableLongStateOf(SleepTimer.remainingMs()) }
    LaunchedEffect(SleepTimer.endsAt) {
        while (SleepTimer.endsAt > 0) {
            remaining = SleepTimer.remainingMs()
            delay(1000)
        }
        remaining = 0
    }
    Dropdown(
        options,
        if (SleepTimer.atEndOfItem) options.lastIndex else 0.takeIf { !SleepTimer.isActive } ?: -1,
        { i ->
            val exo = PlaybackService.exo
            Usage.count("sleep-timer")
            when {
                i == 0 -> SleepTimer.cancel()
                exo == null -> Unit
                i == options.lastIndex -> SleepTimer.endOfItem(exo)
                else -> SleepTimer.start(SleepTimer.MINUTE_CHOICES[i - 1], exo)
            }
        },
        Modifier.fillMaxWidth(),
        placeholder = "Pauses in ${formatClock(remaining)}",
    )
    if (SleepTimer.endsAt > 0) {
        Spacer(Modifier.height(10.dp))
        // Countdown as a draining bar: the full width is the time left of the longest choice.
        val fraction = (remaining / (SleepTimer.MINUTE_CHOICES.last() * 60_000f)).coerceIn(0.02f, 1f)
        Box(Modifier.fillMaxWidth().height(6.dp).clip(RoundedCornerShape(3.dp)).background(Vlc.Raised)) {
            Box(Modifier.fillMaxWidth(fraction).height(6.dp).background(Vlc.Accent))
        }
    }
}

// ---- Video --------------------------------------------------------------------------------

@Composable
private fun ColumnScope.VideoPanel(adjust: VideoAdjust, onSnapshot: () -> Unit, onPip: () -> Unit) {
    val context = LocalContext.current
    val pip = remember { context.supportsPip() }
    PanelSection("Display")
    SettingRow("Zoom") { Segmented(ZOOMS, adjust.zoom, { adjust.zoom = it; adjust.aspect = 0 }, Modifier.width(200.dp)) }
    SettingRow("Aspect ratio") { Dropdown(ASPECTS.map { it.first }, adjust.aspect, { adjust.aspect = it }, Modifier.width(140.dp)) }

    PanelSection("Orientation")
    SettingRow("Flip") { Segmented(listOf("None", "Mirror", "Upside"), adjust.flip, { adjust.flip = it }, Modifier.width(220.dp)) }
    SettingRow("Rotate") { Segmented(listOf("0°", "90°", "180°", "270°"), adjust.rotation, { adjust.rotation = it }, Modifier.width(220.dp)) }

    PanelSection("Colour")
    AdjustSlider("Brightness", adjust.brightness) { adjust.brightness = it }
    AdjustSlider("Contrast", adjust.contrast) { adjust.contrast = it }
    AdjustSlider("Saturation", adjust.saturation) { adjust.saturation = it }
    if (!adjust.colorNeutral) {
        Spacer(Modifier.height(6.dp))
        VlcButton("Reset colour", adjust::resetColor, primary = false)
    }

    PanelSection("Capture")
    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        VlcButton("Snapshot", onSnapshot, Modifier.weight(1f), primary = false, icon = R.drawable.vlc_ui_snapshot)
        if (pip) VlcButton("Picture-in-picture", onPip, Modifier.weight(1.3f), primary = false, icon = R.drawable.vlc_ui_pip)
    }
}

@Composable
private fun AdjustSlider(label: String, value: Float, onChange: (Float) -> Unit) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        Text(label, style = MaterialTheme.typography.bodyMedium, color = Vlc.Fg2, modifier = Modifier.width(96.dp))
        VlcSlider(value, { onChange(if (kotlin.math.abs(it - 1f) < 0.04f) 1f else it) }, Modifier.weight(1f), valueRange = 0f..2f)
        Text("${(value * 100).roundToInt()}%", style = MaterialTheme.typography.labelMedium, color = if (value != 1f) Vlc.Accent else Vlc.Hint, modifier = Modifier.width(48.dp).padding(start = 8.dp))
    }
}

// ---- Audio and subtitles ------------------------------------------------------------------

@Composable
private fun TrackList(vm: AppViewModel, controller: MediaController, type: Int) {
    val isText = type == C.TRACK_TYPE_TEXT
    val groups = vm.player.tracks.groups.filter { it.type == type }
    val disabled = controller.trackSelectionParameters.disabledTrackTypes.contains(type)
    Column(Modifier.clip(RoundedCornerShape(8.dp)).background(Vlc.Raised).padding(4.dp)) {
        if (isText) {
            MenuRow("Off", {
                controller.trackSelectionParameters = controller.trackSelectionParameters.buildUpon().setTrackTypeDisabled(type, true).build()
            }, checked = disabled || groups.none { g -> (0 until g.length).any { g.isTrackSelected(it) } })
        }
        var n = 0
        groups.forEach { group ->
            for (i in 0 until group.length) {
                if (!group.isTrackSupported(i)) continue
                val format = group.getTrackFormat(i)
                val index = n++
                MenuRow(trackTitle(format, index), {
                    controller.trackSelectionParameters = controller.trackSelectionParameters.buildUpon()
                        .setTrackTypeDisabled(type, false)
                        .setOverrideForType(TrackSelectionOverride(group.mediaTrackGroup, i))
                        .build()
                }, checked = !disabled && group.isTrackSelected(i), detail = trackDetail(format, isText))
            }
        }
        if (n == 0) {
            Text(
                if (isText) "No subtitle tracks in this file." else "No audio tracks found.",
                style = MaterialTheme.typography.bodySmall, color = Vlc.Hint, modifier = Modifier.padding(12.dp),
            )
        }
    }
}

@Composable
private fun ColumnScope.AudioPanel(vm: AppViewModel, controller: MediaController) {
    PanelSection("Track")
    TrackList(vm, controller, C.TRACK_TYPE_AUDIO)
    AudioEffectsControls(vm.settings)
    PanelSection("Language")
    SettingRow("Preferred audio language") {
        Dropdown(LANGUAGES.map { it.second }, LANGUAGES.indexOfFirst { it.first == vm.settings.preferredAudioLanguage }, {
            vm.settings.preferredAudioLanguage = LANGUAGES[it].first
            vm.applyTrackPreferences()
        }, Modifier.width(150.dp))
    }
}

/** Equalizer, bass, virtualizer and volume boost. Shared by the Audio panel and Settings. */
@Composable
fun ColumnScope.AudioEffectsControls(s: Settings) {
    val effects = PlaybackService.effects
    val info = effects?.info
    val apply = { effects?.apply(); Unit }

    PanelSection("Equalizer")
    SettingRow("Enable") { VlcToggle(s.eqEnabled, { s.eqEnabled = it; apply() }) }
    if (info == null) {
        Text("The equalizer appears here while something is playing.", style = MaterialTheme.typography.bodySmall, color = Vlc.Hint)
    } else {
        SettingRow("Preset") {
            Dropdown(info.presets + "Custom", if (s.eqPreset < 0) info.presets.size else s.eqPreset, {
                s.eqPreset = if (it >= info.presets.size) -1 else it
                apply()
            }, Modifier.width(150.dp))
        }
        var levels by remember(s.eqPreset, info) { mutableStateOf(effects.bandLevels()) }
        Spacer(Modifier.height(6.dp))
        // A remote moves left and right along a level, so there the bands lie down.
        if (LocalTv.current) info.bandFrequenciesHz.forEachIndexed { i, hz ->
            val level = levels.getOrElse(i) { 0 }
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(if (hz >= 1000) "${hz / 1000} kHz" else "$hz Hz", style = MaterialTheme.typography.bodyMedium, color = Vlc.Fg2, modifier = Modifier.width(72.dp))
                VlcSlider(
                    level.toFloat(),
                    { f ->
                        levels = levels.toMutableList().also { l -> if (i < l.size) l[i] = f.roundToInt() }
                        effects.setBand(i, f.roundToInt())
                    },
                    Modifier.weight(1f), valueRange = info.minLevel.toFloat()..info.maxLevel.toFloat(), keyStep = 100f, enabled = s.eqEnabled,
                )
                Text("${if (level > 0) "+" else ""}${level / 100} dB", style = MaterialTheme.typography.labelMedium, color = if (level != 0) Vlc.Accent else Vlc.Hint, modifier = Modifier.width(56.dp).padding(start = 8.dp))
            }
        } else
        // Bands as a row of vertical faders, like a mixing desk.
        Row(Modifier.fillMaxWidth().height(170.dp), horizontalArrangement = Arrangement.SpaceBetween) {
            info.bandFrequenciesHz.forEachIndexed { i, hz ->
                val level = levels.getOrElse(i) { 0 }
                Column(Modifier.weight(1f), horizontalAlignment = Alignment.CenterHorizontally) {
                    Text("${if (level > 0) "+" else ""}${level / 100}", style = MaterialTheme.typography.labelSmall, color = if (level != 0) Vlc.Accent else Vlc.Hint)
                    Fader(
                        value = (level - info.minLevel).toFloat() / (info.maxLevel - info.minLevel),
                        enabled = s.eqEnabled,
                        modifier = Modifier.weight(1f).padding(vertical = 6.dp),
                    ) { f ->
                        val mb = (info.minLevel + f * (info.maxLevel - info.minLevel)).roundToInt()
                        levels = levels.toMutableList().also { l -> if (i < l.size) l[i] = mb }
                        effects.setBand(i, mb)
                    }
                    Text(if (hz >= 1000) "${hz / 1000}k" else "$hz", style = MaterialTheme.typography.labelSmall, color = Vlc.Fg2)
                }
            }
        }
    }

    PanelSection("Effects")
    EffectSlider("Bass boost", s.bassBoost, 1000) { s.bassBoost = it; apply() }
    EffectSlider("Virtualizer", s.virtualizer, 1000) { s.virtualizer = it; apply() }
    EffectSlider("Volume boost", s.volumeBoost, 1500, label = { "+${it / 100} dB" }) { s.volumeBoost = it; apply() }
}

@Composable
private fun EffectSlider(name: String, value: Int, max: Int, label: (Int) -> String = { "${it * 100 / max}%" }, onChange: (Int) -> Unit) {
    var v by remember(value) { mutableFloatStateOf(value.toFloat()) }
    Row(verticalAlignment = Alignment.CenterVertically) {
        Text(name, style = MaterialTheme.typography.bodyMedium, color = Vlc.Fg2, modifier = Modifier.width(104.dp))
        VlcSlider(v, { v = it }, Modifier.weight(1f), valueRange = 0f..max.toFloat(), onValueChangeFinished = { onChange(v.roundToInt()) })
        Text(if (v < 1f) "Off" else label(v.roundToInt()), style = MaterialTheme.typography.labelMedium, color = if (v >= 1f) Vlc.Accent else Vlc.Hint, modifier = Modifier.width(56.dp).padding(start = 8.dp))
    }
}

/** Vertical fader: dark slot, amber fill from the centre line, orange cap. */
@Composable
private fun Fader(value: Float, enabled: Boolean, modifier: Modifier, onChange: (Float) -> Unit) {
    val latest by rememberUpdatedState(onChange)
    androidx.compose.foundation.layout.BoxWithConstraints(
        modifier
            .width(28.dp)
            .faderInput(enabled) { latest(it) }
    ) {
        val h = maxHeight
        val v = value.coerceIn(0f, 1f)
        Box(Modifier.align(Alignment.Center).width(6.dp).fillMaxSize().clip(RoundedCornerShape(3.dp)).background(Vlc.Raised))
        val centre = h / 2
        val capY = h * (1f - v)
        val top = minOf(capY, centre)
        val bottom = maxOf(capY, centre)
        Box(Modifier.align(Alignment.TopCenter).padding(top = top).width(6.dp).height(bottom - top).background(if (enabled) Vlc.AccentDeep else Vlc.Line2))
        Box(
            Modifier.align(Alignment.TopCenter).padding(top = (capY - 4.dp).coerceIn(0.dp, h - 8.dp)).size(width = 22.dp, height = 8.dp)
                .clip(RoundedCornerShape(2.dp)).background(if (enabled) Vlc.Accent else Vlc.Hint)
        )
    }
}

/** Drag or tap anywhere in the slot; the top is 1 and the bottom 0. */
private fun Modifier.faderInput(enabled: Boolean, onChange: (Float) -> Unit): Modifier =
    if (!enabled) this else this
        .pointerInput(Unit) {
            detectTapGestures { onChange((1f - it.y / size.height).coerceIn(0f, 1f)) }
        }
        .pointerInput(Unit) {
            detectVerticalDragGestures { change, _ ->
                change.consume()
                onChange((1f - change.position.y / size.height).coerceIn(0f, 1f))
            }
        }

@Composable
private fun ColumnScope.SubtitlePanel(vm: AppViewModel, controller: MediaController, onAddSubtitle: () -> Unit) {
    val context = LocalContext.current
    val canPick = !LocalTv.current || remember { context.hasFilePicker() }
    PanelSection("Track")
    TrackList(vm, controller, C.TRACK_TYPE_TEXT)
    if (canPick) Spacer(Modifier.height(10.dp))
    if (canPick) VlcButton("Add subtitle file…", onAddSubtitle, Modifier.fillMaxWidth(), primary = false, icon = R.drawable.vlc_ui_add)
    SubtitleStyleControls(vm)
}

/** Size, colour, background and outline. Shared by the Subtitles panel and Settings. */
@Composable
fun ColumnScope.SubtitleStyleControls(vm: AppViewModel) {
    val s = vm.settings
    PanelSection("Appearance")
    var scale by remember(s.subtitleScale) { mutableFloatStateOf(s.subtitleScale) }
    Row(verticalAlignment = Alignment.CenterVertically) {
        Text("Size", style = MaterialTheme.typography.bodyMedium, color = Vlc.Fg2, modifier = Modifier.width(96.dp))
        VlcSlider(scale, { scale = it }, Modifier.weight(1f), valueRange = 0.5f..2.5f, onValueChangeFinished = { s.subtitleScale = scale })
        Text("${(scale * 100).roundToInt()}%", style = MaterialTheme.typography.labelMedium, color = Vlc.Hint, modifier = Modifier.width(48.dp).padding(start = 8.dp))
    }
    Spacer(Modifier.height(10.dp))
    Text("Colour", style = MaterialTheme.typography.bodyMedium, color = Vlc.Fg2)
    Spacer(Modifier.height(8.dp))
    Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
        SUBTITLE_COLORS.forEach { (argb, name) ->
            val on = s.subtitleColor == argb
            Box(
                Modifier.tvFocus(18.dp).size(36.dp).clip(CircleShape)
                    .border(2.dp, if (on) Vlc.Accent else Color.Transparent, CircleShape)
                    .padding(4.dp).clip(CircleShape).background(Color(argb))
                    .clickableNoRipple { s.subtitleColor = argb },
                contentAlignment = Alignment.Center,
            ) {
                if (on) VIcon(R.drawable.vlc_ui_check_active, name, tint = Vlc.OnAccent, size = 14.dp)
            }
        }
    }
    Spacer(Modifier.height(10.dp))
    // Live sample of the current style.
    Box(Modifier.fillMaxWidth().height(64.dp).clip(RoundedCornerShape(8.dp)).background(placeholderBrush("subtitle sample")), contentAlignment = Alignment.Center) {
        Text(
            "The quick brown fox",
            style = MaterialTheme.typography.bodyLarge.copy(
                fontSize = MaterialTheme.typography.bodyLarge.fontSize * scale,
                shadow = if (s.subtitleOutline) androidx.compose.ui.graphics.Shadow(Color.Black, blurRadius = 4f) else null,
            ),
            color = Color(s.subtitleColor),
            maxLines = 1,
            overflow = TextOverflow.Clip,
            modifier = Modifier.background(if (s.subtitleBackground) Color.Black.copy(alpha = 0.75f) else Color.Transparent).padding(horizontal = 6.dp),
        )
    }
    SettingRow("Background box") { VlcToggle(s.subtitleBackground, { s.subtitleBackground = it }) }
    SettingRow("Outline") { VlcToggle(s.subtitleOutline, { s.subtitleOutline = it }) }
    SettingRow("Use the file's own styles", detail = "Fonts and colours set inside SSA/ASS and TTML") { VlcToggle(s.embeddedSubtitleStyles, { s.embeddedSubtitleStyles = it }) }
    PanelSection("Language")
    SettingRow("Preferred subtitle language") {
        Dropdown(LANGUAGES.map { it.second }, LANGUAGES.indexOfFirst { it.first == s.preferredSubtitleLanguage }, {
            s.preferredSubtitleLanguage = LANGUAGES[it].first
            vm.applyTrackPreferences()
        }, Modifier.width(150.dp))
    }
}

// ---- Queue and bookmarks ------------------------------------------------------------------

@Composable
private fun QueuePanel(vm: AppViewModel, controller: MediaController, onSeek: (Long) -> Unit, modifier: Modifier) {
    val ps = vm.player
    val tv = LocalTv.current
    val bookmarks = vm.userData.bookmarksFor(ps.mediaId)
    LazyColumn(modifier.fillMaxWidth(), contentPadding = PaddingValues(start = 12.dp, end = 12.dp, top = 8.dp, bottom = 24.dp)) {
        item(key = "bh") {
            Row(Modifier.padding(start = 6.dp, top = 8.dp, bottom = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                Text("Bookmarks", style = MaterialTheme.typography.titleSmall.copy(fontWeight = FontWeight.SemiBold), color = Vlc.Fg, modifier = Modifier.weight(1f))
                VlcButton("Add at ${formatTime(ps.positionMs)}", { Usage.count("bookmark"); ps.mediaId?.let { vm.userData.addBookmark(it, ps.positionMs) } }, primary = false, icon = R.drawable.vlc_ui_bookmark)
            }
        }
        if (bookmarks.isEmpty()) item(key = "bnone") {
            Text("Bookmark moments to jump back to them.", style = MaterialTheme.typography.bodySmall, color = Vlc.Hint, modifier = Modifier.padding(start = 6.dp, bottom = 8.dp))
        }
        itemsIndexed(bookmarks, key = { _, b -> "b${b.positionMs}" }) { _, b ->
            Row(
                Modifier.fillMaxWidth().clip(RoundedCornerShape(6.dp)).then(if (tv) Modifier else Modifier.tvFocus(6.dp, inset = true).clickableNoRipple { onSeek(b.positionMs) }).padding(horizontal = 6.dp, vertical = 4.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                RowBody({ onSeek(b.positionMs) }, null) {
                Text(
                    formatTime(b.positionMs),
                    style = MaterialTheme.typography.labelMedium.copy(fontWeight = FontWeight.SemiBold),
                    color = Vlc.Accent,
                    modifier = Modifier.clip(RoundedCornerShape(4.dp)).background(Vlc.AccentDeep).padding(horizontal = 8.dp, vertical = 4.dp),
                )
                Spacer(Modifier.width(12.dp))
                Text(b.label, style = MaterialTheme.typography.bodyMedium, color = Vlc.Fg, modifier = Modifier.weight(1f))
                }
                VIconButton(R.drawable.vlc_close, "Remove bookmark", onClick = { ps.mediaId?.let { vm.userData.removeBookmark(it, b) } }, size = 12.dp)
            }
        }
        item(key = "qh") {
            Row(Modifier.padding(start = 6.dp, top = 22.dp, bottom = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                Text("Up next", style = MaterialTheme.typography.titleSmall.copy(fontWeight = FontWeight.SemiBold), color = Vlc.Fg, modifier = Modifier.weight(1f))
                Text("${ps.index + 1} of ${ps.queue.size}", style = MaterialTheme.typography.labelMedium, color = Vlc.Hint)
            }
        }
        itemsIndexed(ps.queue, key = { i, item -> "q$i:${item.mediaId}" }) { i, item ->
            val current = i == ps.index
            val entry = vm.entry(item.mediaId)
            Row(
                Modifier.fillMaxWidth().clip(RoundedCornerShape(6.dp)).background(if (current) Vlc.AccentDeep else Color.Transparent)
                    .then(if (tv) Modifier else Modifier.tvFocus(6.dp, inset = true).clickableNoRipple { controller.seekTo(i, 0); controller.play() })
                    .padding(horizontal = 6.dp, vertical = 6.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                RowBody({ controller.seekTo(i, 0); controller.play() }, null) {
                Text("${i + 1}", style = MaterialTheme.typography.labelMedium, color = if (current) Vlc.Accent else Vlc.Hint, modifier = Modifier.width(28.dp))
                Thumb(entry, if (entry?.isVideo == true) Modifier.size(64.dp, 36.dp) else Modifier.size(36.dp), RoundedCornerShape(4.dp))
                Spacer(Modifier.width(10.dp))
                Column(Modifier.weight(1f)) {
                    Text(item.mediaMetadata.title?.toString().orEmpty(), style = MaterialTheme.typography.bodyMedium, color = if (current) Vlc.Accent else Vlc.Fg, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    item.mediaMetadata.artist?.let { Text(it.toString(), style = MaterialTheme.typography.bodySmall, color = Vlc.Hint, maxLines = 1, overflow = TextOverflow.Ellipsis) }
                }
                }
                if (!current) VIconButton(R.drawable.vlc_close, "Remove from queue", onClick = { controller.removeMediaItem(i) }, size = 12.dp)
            }
        }
    }
}
