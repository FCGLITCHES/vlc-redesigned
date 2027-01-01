package com.fcglitches.vlcredesign.ui

import androidx.annotation.DrawableRes
import androidx.compose.foundation.background
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.positionInParent
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.fcglitches.vlcredesign.AppViewModel
import com.fcglitches.vlcredesign.R
import com.fcglitches.vlcredesign.Settings
import com.fcglitches.vlcredesign.supportsPip
import kotlinx.coroutines.launch

private enum class SettingsSection(val label: String, @DrawableRes val icon: Int, val blurb: String) {
    Playback("Playback", R.drawable.vlc_ui_playback, "Resume, skipping and what happens when you leave"),
    Video("Video", R.drawable.vlc_ui_video, "Default zoom and touch gestures"),
    Audio("Audio", R.drawable.vlc_ui_audio, "Equalizer, effects and language"),
    Subtitles("Subtitles", R.drawable.vlc_ui_subtitles, "How captions look and which language comes first"),
    Library("Library", R.drawable.vlc_ui_folder, "How Videos and Music are laid out"),
    Data("Your data", R.drawable.vlc_ui_privacy, "Everything this app remembers, kept on this device"),
    About("About", R.drawable.vlc_ui_info, ""),
}

@Composable
fun SettingsScreen(vm: AppViewModel, padding: PaddingValues) {
    val s = vm.settings
    val scroll = rememberScrollState()
    val scope = rememberCoroutineScope()
    val offsets = remember { mutableStateMapOf<SettingsSection, Int>() }
    var confirm by remember { mutableStateOf<Pair<String, () -> Unit>?>(null) }
    val tv = LocalTv.current
    val context = LocalContext.current
    val pip = remember { context.supportsPip() }
    val chip: @Composable (SettingsSection, Modifier) -> Unit = { section, m ->
        Row(
            m.tvFocus(6.dp, first = section == SettingsSection.Playback).clip(RoundedCornerShape(6.dp)).background(Vlc.Raised)
                .clickableNoRipple { offsets[section]?.let { y -> scope.launch { scroll.animateScrollTo(y) } } }
                .padding(start = 10.dp, end = 14.dp, top = 8.dp, bottom = 8.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            VIcon(section.icon, null, tint = Vlc.Fg2, size = 16.dp)
            Spacer(Modifier.width(8.dp))
            Text(section.label, style = MaterialTheme.typography.labelLarge, color = Vlc.Fg2)
        }
    }

    Row(Modifier.fillMaxSize().padding(top = padding.calculateTopPadding())) {
    if (tv) Column(Modifier.padding(start = TvGap, top = 8.dp).width(132.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        // Three metres away there is width to spare: the sections stay in view beside the settings.
        Text("Settings", style = MaterialTheme.typography.headlineMedium, color = Vlc.Fg, modifier = Modifier.padding(bottom = 6.dp))
        SettingsSection.entries.forEach { chip(it, Modifier.fillMaxWidth().onFocusChanged { f -> if (f.isFocused) offsets[it]?.let { y -> scope.launch { scroll.animateScrollTo(y) } } }) }
    }
    Column(Modifier.weight(1f).fillMaxHeight()) {
        // Jump strip: every section one tap away instead of a long scroll.
        if (!tv) Row(
            Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(horizontal = 20.dp, vertical = 10.dp),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            SettingsSection.entries.forEach { chip(it, Modifier) }
        }

        Column(
            Modifier.weight(1f).verticalScroll(scroll).padding(sidePadding())
                .padding(bottom = padding.calculateBottomPadding() + 32.dp)
        ) {
            Section(SettingsSection.Playback, offsets) {
                SettingRow("Resume where you left off", detail = "Videos and long tracks pick up at the last position") { VlcToggle(s.resumePlayback, { s.resumePlayback = it }) }
                SettingRow("Background play", detail = "Keep playing when you leave the app") { VlcToggle(s.backgroundPlay, { s.backgroundPlay = it }) }
                if (pip) SettingRow("Picture-in-picture on leave", detail = "Video shrinks to a floating window") { VlcToggle(s.autoPip, { s.autoPip = it }) }
                SettingRow("Remember playback speed") { VlcToggle(s.rememberSpeed, { s.rememberSpeed = it }) }
                SettingRow("Show statistics", detail = "Bitrate, dropped frames and buffer over the video") { VlcToggle(s.showStatistics, { s.showStatistics = it }) }
                SettingRow("Skip step") {
                    Segmented(Settings.SKIP_CHOICES.map { "${it}s" }, Settings.SKIP_CHOICES.indexOf(s.skipSeconds), { s.skipSeconds = Settings.SKIP_CHOICES[it] }, Modifier.width(200.dp))
                }
            }

            Section(SettingsSection.Video, offsets) {
                SettingRow("Default zoom") { Segmented(ZOOMS, s.defaultZoom, { s.defaultZoom = it }, Modifier.width(200.dp)) }
                // No touch on a television, and nothing to rotate.
                if (!tv) SettingRow("Swipe gestures", detail = "Left edge for brightness, right edge for volume, across to seek") { VlcToggle(s.swipeGestures, { s.swipeGestures = it }) }
                if (!tv) SettingRow("Double-tap to skip", detail = "Tap twice on either side of the picture") { VlcToggle(s.doubleTapSeek, { s.doubleTapSeek = it }) }
                if (!tv) SettingRow("Rotate with the video", detail = "Landscape for wide videos, portrait for tall ones") { VlcToggle(s.autoRotate, { s.autoRotate = it }) }
            }

            Section(SettingsSection.Audio, offsets) {
                AudioEffectsControls(s)
                PanelSection("Language")
                SettingRow("Preferred audio language") {
                    Dropdown(LANGUAGES.map { it.second }, LANGUAGES.indexOfFirst { it.first == s.preferredAudioLanguage }, {
                        s.preferredAudioLanguage = LANGUAGES[it].first
                        vm.applyTrackPreferences()
                    }, Modifier.width(150.dp))
                }
            }

            Section(SettingsSection.Subtitles, offsets) { SubtitleStyleControls(vm) }

            Section(SettingsSection.Library, offsets) {
                SettingRow("Videos as a grid", detail = "Off shows a compact list") { VlcToggle(s.videoGrid, { s.videoGrid = it }) }
                SettingRow("Browse videos by folder") { VlcToggle(s.showFolders, { s.showFolders = it }) }
                SettingRow("Rescan the device", detail = "${vm.videos.size} videos · ${vm.songs.size} songs found") {
                    VlcButton("Rescan", { vm.refreshLibrary(); vm.toast("Rescanning your library") }, primary = false, icon = R.drawable.vlc_ui_refresh)
                }
            }

            Section(SettingsSection.Data, offsets) {
                val u = vm.userData
                // What is stored, as a row of counters: the number carries the weight, the label sits under it.
                Row(Modifier.fillMaxWidth().padding(top = 4.dp, bottom = 14.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    Counter(u.history.size, "played", Modifier.weight(1f))
                    Counter(vm.resumeEntries.size, "in progress", Modifier.weight(1f))
                    Counter(u.playlists.size, "playlists", Modifier.weight(1f))
                    Counter(u.favorites.size, "favorites", Modifier.weight(1f))
                }
                SettingRow("History", detail = "What you played and when") {
                    VlcButton("Clear", { confirm = "Clear your play history?" to { u.clearHistory() } }, primary = false)
                }
                SettingRow("Resume positions", detail = "Where each video and long track stopped") {
                    VlcButton("Forget", { confirm = "Forget every resume position?" to { vm.forgetAllResume() } }, primary = false)
                }
                SettingRow("Everything", detail = "Playlists, favorites, bookmarks, stations, podcasts and history") {
                    VlcButton("Erase", {
                        confirm = "Erase all playlists, favorites, bookmarks, stations, podcasts and history? Your media files are not touched." to {
                            u.clearAll()
                            vm.forgetAllResume()
                        }
                    }, primary = false, icon = R.drawable.vlc_ui_remove)
                }
            }

            Section(SettingsSection.About, offsets) {
                val version = remember {
                    runCatching { context.packageManager.getPackageInfo(context.packageName, 0).versionName }.getOrNull() ?: "?"
                }
                Row(
                    Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(Vlc.AccentDeep).padding(18.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Cone(Modifier.size(44.dp))
                    Spacer(Modifier.width(16.dp))
                    Column {
                        Text("VLC Redesign", style = MaterialTheme.typography.titleMedium.copy(fontWeight = FontWeight.SemiBold), color = Vlc.Fg)
                        Text("Version $version · playback by Media3 ExoPlayer", style = MaterialTheme.typography.bodySmall, color = Vlc.Fg2)
                    }
                }
            }
        }
    }

    }

    confirm?.let { (question, action) ->
        VlcDialog(
            title = "Are you sure?",
            onDismiss = { confirm = null },
            confirmLabel = "Clear",
            onConfirm = { action(); confirm = null; vm.toast("Done") },
        ) {
            Text(question, style = MaterialTheme.typography.bodyMedium, color = Vlc.Fg2)
        }
    }
}

@Composable
private fun Section(section: SettingsSection, offsets: MutableMap<SettingsSection, Int>, content: @Composable ColumnScope.() -> Unit) {
    Column(Modifier.fillMaxWidth().onGloballyPositioned { offsets[section] = it.positionInParent().y.toInt() }.padding(top = 26.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.size(40.dp).clip(RoundedCornerShape(10.dp)).background(Vlc.AccentDeep), contentAlignment = Alignment.Center) {
                VIcon(section.icon, null, tint = Vlc.Accent, size = 20.dp)
            }
            Spacer(Modifier.width(14.dp))
            Column {
                Text(section.label, style = MaterialTheme.typography.titleLarge, color = Vlc.Fg)
                if (section.blurb.isNotEmpty()) Text(if (LocalTv.current && section == SettingsSection.Video) "How the picture fills the screen" else section.blurb, style = MaterialTheme.typography.bodySmall, color = Vlc.Hint)
            }
        }
        Spacer(Modifier.height(8.dp))
        content()
    }
}

@Composable
private fun Counter(value: Int, label: String, modifier: Modifier) {
    Column(modifier.clip(RoundedCornerShape(8.dp)).background(Vlc.Raised).padding(horizontal = 10.dp, vertical = 12.dp)) {
        Text("$value", style = MaterialTheme.typography.headlineSmall.copy(fontWeight = FontWeight.SemiBold), color = if (value > 0) Vlc.Accent else Vlc.Hint)
        Text(label, style = MaterialTheme.typography.labelSmall, color = Vlc.Fg2)
    }
}
