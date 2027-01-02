package com.fcglitches.vlcredesign.ui

import androidx.activity.compose.BackHandler
import androidx.annotation.DrawableRes
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.systemBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.LifecycleResumeEffect
import com.fcglitches.vlcredesign.AppViewModel
import com.fcglitches.vlcredesign.DefaultPlayer
import com.fcglitches.vlcredesign.Opener
import com.fcglitches.vlcredesign.R

private enum class Step { Media, Default, Online }

/** The first start: access to the media, the default player and what goes online. A television has no files to tap in other apps, so it skips the middle one. */
@Composable
internal fun WelcomeScreen(vm: AppViewModel, onAllowAccess: () -> Unit) {
    val tv = LocalTv.current
    val s = vm.settings
    val steps = if (tv) listOf(Step.Media, Step.Online) else Step.entries
    var at by rememberSaveable { mutableIntStateOf(0) }
    var telemetry by rememberSaveable { mutableStateOf(s.telemetry) }
    val step = steps[at]
    val ask = step == Step.Media && !vm.hasPermission
    BackHandler(enabled = at > 0) { at-- }

    TvFocusScope("welcome-$step", Modifier.fillMaxSize().background(Vlc.Bg).systemBarsPadding(), vm.focusMemory) {
        Column(
            Modifier.align(Alignment.Center).then(if (tv) Modifier.width(520.dp) else Modifier.widthIn(max = 480.dp)).fillMaxSize()
                .padding(horizontal = if (tv) 0.dp else 24.dp, vertical = if (tv) 28.dp else 20.dp)
        ) {
            Column(Modifier.weight(1f).verticalScroll(rememberScrollState()), verticalArrangement = if (tv || step == Step.Media) Arrangement.Center else Arrangement.Top) {
                if (!tv && step != Step.Media) Spacer(Modifier.height(44.dp))
                when (step) {
                    Step.Media -> {
                        VIcon(R.drawable.vlc_logo, null, size = 72.dp)
                        Spacer(Modifier.height(28.dp))
                        val empty = !ask && vm.libraryLoaded && vm.videos.isEmpty() && vm.songs.isEmpty()
                        Words(
                            "Welcome to VLC Redesigned",
                            if (ask) "Allow access to the videos and music on this device, and they become your library." + if (tv) "" else " Notifications keep the controls at hand while something plays in the background."
                            else if (empty) "No videos or music on this device yet. They show up here by themselves."
                            else "Your library is ready.",
                        )
                        if (!ask && !empty && vm.libraryLoaded) Row(Modifier.padding(top = 28.dp), horizontalArrangement = Arrangement.spacedBy(36.dp)) {
                            Count(vm.videos.size, if (vm.videos.size == 1) "video" else "videos")
                            Count(vm.songs.size, if (vm.songs.size == 1) "song" else "songs")
                        }
                    }
                    Step.Default -> {
                        Words("Open your files with it", "Make this your default player, so a film or song you tap in another app opens here. Skip this if you like what you have.")
                        Spacer(Modifier.height(28.dp))
                        DefaultPlayerRows(vm)
                    }
                    Step.Online -> {
                        Words("Going online", "Playing your files needs no connection. These do, and each can be turned off in Settings.")
                        Spacer(Modifier.height(24.dp))
                        SettingRow("Update automatically", detail = "Asks GitHub once a day for a new version") { VlcToggle(s.autoUpdate, { s.autoUpdate = it }) }
                        Spacer(Modifier.height(10.dp))
                        SettingRow("Telemetry", detail = "Which parts are used, where errors happen and on what kind of device. Never what you play.") { VlcToggle(telemetry, { telemetry = it }) }
                        if (!tv) {
                            val open = rememberLinks(vm)
                            Box(Modifier.clickableNoRipple { open("privacy") }) {
                                Text("What is sent", style = MaterialTheme.typography.bodySmall, color = Vlc.Accent, modifier = Modifier.padding(vertical = 8.dp))
                            }
                        }
                    }
                }
            }
            Row(Modifier.padding(vertical = 18.dp).align(if (tv) Alignment.Start else Alignment.CenterHorizontally), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                steps.indices.forEach { Box(Modifier.height(6.dp).width(if (it == at) 22.dp else 6.dp).clip(CircleShape).background(if (it == at) Vlc.Accent else Vlc.Line)) }
            }
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                val next: () -> Unit = { if (at < steps.lastIndex) at++ else { s.welcomed = true; vm.setTelemetry(telemetry) } }
                if (at > 0) VlcButton("Back", { at-- }, Modifier.height(48.dp), primary = false)
                if (ask && !tv) VlcButton("Not now", next, Modifier.height(48.dp), primary = false)
                VlcButton(
                    if (ask) "Allow access" else if (at == steps.lastIndex) "Start watching" else "Next", if (ask) onAllowAccess else next,
                    (if (tv) Modifier else Modifier.weight(1f)).height(48.dp), first = true,
                )
                // When the app opens, a television puts the focus on the first button there is, so that has to be the main one.
                if (ask && tv) VlcButton("Not now", next, Modifier.height(48.dp), primary = false)
            }
        }
    }
}

@Composable
private fun Words(title: String, text: String) {
    Text(title, style = MaterialTheme.typography.headlineMedium, color = Vlc.Fg)
    Spacer(Modifier.height(12.dp))
    Text(text, style = MaterialTheme.typography.bodyLarge.copy(letterSpacing = 0.sp), color = Vlc.Fg2)
}

@Composable
private fun Count(value: Int, label: String) = Column {
    Text("$value", style = MaterialTheme.typography.displaySmall, color = Vlc.Fg)
    Text(label, style = MaterialTheme.typography.bodyMedium, color = Vlc.Hint)
}

/** What opens videos and music now, each with the way to make it this app. */
@Composable
internal fun DefaultPlayerRows(vm: AppViewModel) {
    val context = LocalContext.current
    var look by remember { mutableIntStateOf(0) }
    // The answer is given outside the app, in Android's question or in the other app's settings.
    LifecycleResumeEffect(Unit) { look++; onPauseOrDispose { } }
    val now = remember(look, vm.defaultAnswered) { listOf(DefaultPlayer.now(context, true), DefaultPlayer.now(context, false)) }
    DefaultRow("Videos", R.drawable.vlc_ui_videos, now[0]) { DefaultPlayer.choose(context, true) }
    Spacer(Modifier.height(18.dp))
    DefaultRow("Music", R.drawable.vlc_ui_songs, now[1]) { DefaultPlayer.choose(context, false) }
    val others = now.filterIsInstance<Opener.Other>().map { it.name }.distinct()
    val how = listOfNotNull(
        if (Opener.Asks in now) "Android asks which app to use. Pick VLC, then tap Always." else null,
        if (others.isNotEmpty()) "${others.joinToString(" and ")} ${if (others.size == 1) "is" else "are"} set now. On the page that opens, choose Open by default, clear it, and come back." else null,
    )
    if (how.isNotEmpty()) Text(how.joinToString("\n\n"), style = MaterialTheme.typography.bodyMedium, color = Vlc.Hint, modifier = Modifier.padding(top = 26.dp))
}

@Composable
private fun DefaultRow(name: String, @DrawableRes icon: Int, now: Opener, onChoose: () -> Unit) {
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        VIcon(icon, null, size = 26.dp)
        Column(Modifier.weight(1f).padding(horizontal = 14.dp)) {
            Text(name, style = MaterialTheme.typography.titleMedium, color = Vlc.Fg)
            Text(
                when (now) { Opener.Us -> "Open here"; Opener.Asks -> "No default yet"; is Opener.Other -> "Open in ${now.name}" },
                style = MaterialTheme.typography.bodyMedium, color = if (now == Opener.Us) Vlc.Accent else Vlc.Hint,
            )
        }
        if (now == Opener.Us) VIcon(R.drawable.vlc_ui_check_active, "$name open here", size = 26.dp)
        else VlcButton(if (now is Opener.Other) "Change" else "Choose", onChoose, primary = false)
    }
}
