package com.fcglitches.vlcredesign.ui

import android.content.ActivityNotFoundException
import android.content.Intent
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.core.net.toUri
import com.fcglitches.vlcredesign.AppViewModel
import com.fcglitches.vlcredesign.BuildConfig
import com.fcglitches.vlcredesign.R
import com.fcglitches.vlcredesign.Updater
import com.fcglitches.vlcredesign.Usage

@Composable
fun AboutScreen(vm: AppViewModel, padding: PaddingValues) {
    val tv = LocalTv.current
    val open = rememberLinks(vm)
    Column(
        Modifier.fillMaxSize().padding(top = padding.calculateTopPadding()).verticalScroll(rememberScrollState()).padding(sidePadding())
            .padding(top = 10.dp, bottom = padding.calculateBottomPadding() + 32.dp)
    ) {
        if (tv) Text("About", style = MaterialTheme.typography.headlineMedium, color = Vlc.Fg, modifier = Modifier.padding(bottom = 14.dp))
        Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(Vlc.AccentDeep).padding(18.dp), verticalAlignment = Alignment.CenterVertically) {
            Cone(Modifier.size(44.dp))
            Spacer(Modifier.width(16.dp))
            Column {
                Text("VLC Redesign", style = MaterialTheme.typography.titleMedium.copy(fontWeight = FontWeight.SemiBold), color = Vlc.Fg)
                Text("Version ${BuildConfig.VERSION_NAME} · playback by Media3 ExoPlayer", style = MaterialTheme.typography.bodySmall, color = Vlc.Fg2)
            }
        }
        Spacer(Modifier.height(14.dp))
        UpdateRow(vm)
        SettingRow("Download updates by itself", detail = "On Wi-Fi. They install when you tap Update.") { VlcToggle(vm.settings.autoUpdate, { vm.settings.autoUpdate = it }) }
        SettingRow("Leave a tip", detail = "I make this app on my own. Even a small tip helps me maintain it.") {
            VlcButton("Leave a tip", { open("donate") }, primary = false, icon = R.drawable.vlc_ui_favorite)
        }
        SettingRow("What's new", detail = "What changed in every version") { VlcButton("Read", { open("changelog") }, primary = false, icon = R.drawable.vlc_ui_info) }
        SettingRow("Website") { VlcButton("Open", { open("") }, primary = false, icon = R.drawable.vlc_ui_link) }
        SettingRow("Privacy", detail = "What this app shares, and only if you said yes") { VlcButton("Read", { open("privacy") }, primary = false, icon = R.drawable.vlc_ui_privacy) }
        Spacer(Modifier.height(14.dp))
        Text("An unofficial project, not made or endorsed by VideoLAN, which makes the official VLC.", style = MaterialTheme.typography.bodySmall, color = Vlc.Hint)
    }
}

/** What the updater is doing, with the one button that takes it further. */
@Composable
private fun UpdateRow(vm: AppViewModel) {
    val context = LocalContext.current
    val u = Updater
    val (text, button) = when (u.state) {
        Updater.State.Unknown -> "See if there is a newer version" to "Check"
        Updater.State.Checking -> "Checking…" to null
        Updater.State.Newest -> "This is the newest version" to "Check again"
        Updater.State.Available -> "Version ${u.version} is available" to "Download"
        Updater.State.Downloading -> "Downloading ${u.version} · ${(u.progress * 100).toInt()}%" to null
        Updater.State.Ready -> "Version ${u.version} is ready. VLC closes while Android installs it." to "Update"
        Updater.State.Installing -> "Installing ${u.version}…" to "Update"
        Updater.State.Failed -> u.problem to "Try again"
    }
    SettingRow("Updates", Modifier.heightIn(min = 64.dp), detail = text) {
        // Keeps its place, so a remote's focus isn't lost while it works.
        VlcButton(button ?: "Wait", { if (u.state == Updater.State.Ready) vm.controller?.pause(); u.go(context) }, primary = u.waiting, icon = if (u.waiting) null else R.drawable.vlc_ui_refresh, first = true)
    }
}

/** On the phone's Home tab, while a newer version waits. */
@Composable
internal fun UpdateStrip(vm: AppViewModel) {
    val context = LocalContext.current
    val ready = Updater.state != Updater.State.Available
    Row(
        Modifier.fillMaxWidth().padding(horizontal = 18.dp, vertical = 6.dp).clip(RoundedCornerShape(8.dp)).background(Vlc.AccentDeep).padding(start = 14.dp, end = 8.dp, top = 8.dp, bottom = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text("Version ${Updater.version} is ${if (ready) "ready" else "available"}", style = MaterialTheme.typography.bodyMedium, color = Vlc.Fg, modifier = Modifier.weight(1f))
        VlcButton(if (ready) "Update" else "Download", { if (ready) vm.controller?.pause(); Updater.go(context) })
    }
}

/** Shown once, before anything is sent, and once more to those who had it before it said what the device is. Leaving it any way but OK turns telemetry off. */
@Composable
internal fun TelemetryNotice(vm: AppViewModel) {
    val open = rememberLinks(vm)
    val again = vm.settings.telemetryShown
    VlcDialog(
        title = if (again) "Telemetry now includes your device" else "Telemetry is on",
        onDismiss = { vm.setTelemetry(false) },
        confirmLabel = "OK",
        onConfirm = { vm.setTelemetry(true) },
        dismissLabel = "Turn off",
    ) {
        Text(
            (if (again) "Many problems happen on only one kind of phone or TV, so from this version on the app also sends its make and model, processor, memory, screen and language."
            else "The app counts which parts of it are used, where errors happen and on what kind of device, so I can see what to fix first.") +
                " It's anonymous, and never includes the names of your files, what you watch, links or searches.",
            style = MaterialTheme.typography.bodyMedium, color = Vlc.Fg2,
        )
        Spacer(Modifier.height(12.dp))
        Text("You can turn it off at any time in Settings, under Your data.", style = MaterialTheme.typography.bodySmall, color = Vlc.Hint)
        if (!LocalTv.current) Box(Modifier.padding(top = 8.dp).tvFocus(4.dp).clickableNoRipple { open("privacy") }) {
            Text("What is sent", style = MaterialTheme.typography.bodySmall, color = Vlc.Accent, modifier = Modifier.padding(vertical = 6.dp))
        }
    }
}

/** Opens a page of the app's site. A television has no browser to speak of, so it shows the address instead. */
@Composable
internal fun rememberLinks(vm: AppViewModel): (String) -> Unit {
    val context = LocalContext.current
    val tv = LocalTv.current
    return { page ->
        if (page == "donate") Usage.count("donate")
        val address = BuildConfig.SITE + "/" + page
        if (tv) vm.address = address.removePrefix("https://").trimEnd('/')
        else try {
            context.startActivity(Intent(Intent.ACTION_VIEW, "$address?ref=app-android".toUri()))
        } catch (_: ActivityNotFoundException) {
            vm.address = address.removePrefix("https://").trimEnd('/')
        }
    }
}

@Composable
internal fun AddressDialog(address: String, onDismiss: () -> Unit) {
    VlcDialog("On your phone or computer, open", onDismiss) {
        Text(address, style = MaterialTheme.typography.titleLarge, color = Vlc.Accent)
    }
}
