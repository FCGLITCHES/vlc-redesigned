package com.fcglitches.vlcredesign.ui

import android.net.Uri
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.fcglitches.vlcredesign.AppViewModel
import com.fcglitches.vlcredesign.MenuTarget
import com.fcglitches.vlcredesign.R
import com.fcglitches.vlcredesign.Route
import com.fcglitches.vlcredesign.data.Episode
import com.fcglitches.vlcredesign.data.Podcast
import com.fcglitches.vlcredesign.data.Station
import com.fcglitches.vlcredesign.library.MediaRepository
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

private fun host(url: String) = runCatching { Uri.parse(url).host }.getOrNull()?.removePrefix("www.") ?: url

@Composable
private fun Heading(title: String, trailing: @Composable () -> Unit = {}) {
    Row(Modifier.fillMaxWidth().padding(top = 26.dp, bottom = 12.dp), verticalAlignment = Alignment.CenterVertically) {
        Text(title, style = MaterialTheme.typography.titleLarge, color = Vlc.Fg, modifier = Modifier.weight(1f))
        trailing()
    }
}

@Composable
fun NetworkScreen(vm: AppViewModel, padding: PaddingValues) {
    var url by rememberSaveable { mutableStateOf("") }
    var feedUrl by rememberSaveable { mutableStateOf("") }
    var addingStation by remember { mutableStateOf(false) }
    var stationMenu by remember { mutableStateOf<Station?>(null) }
    var podcastMenu by remember { mutableStateOf<Podcast?>(null) }
    val streams = vm.userData.streams
    val stations = vm.userData.stations
    val podcasts = vm.userData.podcasts

    LazyColumn(
        Modifier.fillMaxSize(),
        contentPadding = screenPadding(padding),
        verticalArrangement = Arrangement.spacedBy(4.dp),
    ) {
        item(key = "title") { LibraryTitle("Network", "Streams, internet radio and podcasts") }

        item(key = "open") {
            // The stream box gets the one amber field on the page: it is the main action here.
            Column(
                Modifier.padding(top = 18.dp).fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(Vlc.AccentDeep).padding(16.dp)
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    VIcon(R.drawable.vlc_menu_streaming, null, tint = Vlc.Accent, size = 22.dp)
                    Spacer(Modifier.width(10.dp))
                    Text("Open network stream", style = MaterialTheme.typography.titleMedium, color = Vlc.Fg)
                }
                Spacer(Modifier.height(4.dp))
                Text("HTTP(S), HLS (.m3u8), DASH (.mpd) or a direct file link", style = MaterialTheme.typography.bodySmall, color = Vlc.Fg2)
                Spacer(Modifier.height(12.dp))
                Row(verticalAlignment = Alignment.CenterVertically) {
                    VlcTextField(url, { url = it }, "https://", Modifier.weight(1f), KeyboardType.Uri, onDone = { vm.playStream(url) })
                    Spacer(Modifier.width(8.dp))
                    VlcButton("Play", { vm.playStream(url) }, icon = R.drawable.vlc_menu_play)
                }
            }
        }

        if (streams.isNotEmpty()) {
            item(key = "sh") { Heading("Recent streams") }
            items(streams, key = { "st:" + it.id }) { ref ->
                val e = vm.resolve(ref)
                MediaRow(e, vm.player.mediaId == e.id, onClick = { vm.play(listOf(e)) }, onMenu = { vm.menu = MenuTarget(e) },
                    meta = host(e.id), trailing = {
                        VIconButton(R.drawable.vlc_close, "Forget", onClick = { vm.userData.removeStream(e.id) }, size = 14.dp)
                    })
            }
        }

        item(key = "rh") {
            Heading("Internet radio") { VlcButton("Add", { addingStation = true }, primary = false, icon = R.drawable.vlc_ui_add) }
        }
        item(key = "radio") {
            if (stations.isEmpty()) {
                Text(if (LocalTv.current) "Add a station's stream address to keep it here." else "Add a station's stream address to keep it one tap away.", style = MaterialTheme.typography.bodyMedium, color = Vlc.Hint)
            } else {
                LazyRow(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    items(stations, key = { it.url }) { st ->
                        StationDial(st, playing = vm.player.mediaId == st.url && vm.player.isPlaying, onClick = { vm.playStream(st.url, st.name, false) }, onLongClick = { stationMenu = st })
                    }
                }
            }
        }

        item(key = "ph") { Heading("Podcasts") }
        item(key = "subscribe") {
            Row(verticalAlignment = Alignment.CenterVertically) {
                VlcTextField(feedUrl, { feedUrl = it }, "Podcast RSS feed address", Modifier.weight(1f), KeyboardType.Uri, onDone = { vm.subscribe(feedUrl); feedUrl = "" })
                Spacer(Modifier.width(8.dp))
                if (feedUrl.trim() in vm.feedLoading) {
                    CircularProgressIndicator(Modifier.size(26.dp), color = Vlc.Accent, strokeWidth = 2.dp)
                } else {
                    VlcButton("Subscribe", { vm.subscribe(feedUrl) }, primary = false)
                }
            }
            Spacer(Modifier.height(14.dp))
        }
        item(key = "pods") {
            if (podcasts.isEmpty()) {
                Text("Subscribed podcasts appear here with their latest episodes.", style = MaterialTheme.typography.bodyMedium, color = Vlc.Hint)
            } else {
                LazyRow(horizontalArrangement = Arrangement.spacedBy(14.dp)) {
                    items(podcasts, key = { it.url }) { p ->
                        PodcastCover(p, onClick = { vm.navigate(Route.Podcast(p.url)) }, onLongClick = { podcastMenu = p })
                    }
                }
            }
        }
    }

    if (addingStation) StationDialog(vm) { addingStation = false }
    stationMenu?.let { st ->
        MenuSheet(onDismiss = { stationMenu = null }, header = { Text(st.name, style = MaterialTheme.typography.titleMedium, color = Vlc.Fg) }) {
            MenuRow("Play", { stationMenu = null; vm.playStream(st.url, st.name, false) }, R.drawable.vlc_menu_play)
            MenuRow("Remove station", { stationMenu = null; vm.userData.removeStation(st.url) }, R.drawable.vlc_ui_remove, danger = true)
        }
    }
    podcastMenu?.let { p ->
        MenuSheet(onDismiss = { podcastMenu = null }, header = { Text(p.title, style = MaterialTheme.typography.titleMedium, color = Vlc.Fg) }) {
            MenuRow("Episodes", { podcastMenu = null; vm.navigate(Route.Podcast(p.url)) }, R.drawable.vlc_menu_playlist)
            MenuRow("Unsubscribe", { podcastMenu = null; vm.userData.removePodcast(p.url); vm.toast("Unsubscribed") }, R.drawable.vlc_ui_remove, danger = true)
        }
    }
}

/** A station as a radio dial: frequency-style initials on a coloured face, the name beneath. */
@Composable
private fun StationDial(station: Station, playing: Boolean, onClick: () -> Unit, onLongClick: () -> Unit) {
    val focus = rememberFocusFrame()
    Column(Modifier.width(112.dp).tvItem(focus).pressable(onClick, onLongClick)) {
        Box(Modifier.tvRing(focus, 56.dp).size(112.dp).clip(RoundedCornerShape(56.dp)).background(placeholderBrush(station.url)), contentAlignment = Alignment.Center) {
            Box(Modifier.size(84.dp).clip(RoundedCornerShape(42.dp)).background(Color.Black.copy(alpha = if (playing) 0.2f else 0.45f)), contentAlignment = Alignment.Center) {
                VIcon(R.drawable.vlc_menu_streaming, null, tint = if (playing) Vlc.Accent else Color.White.copy(alpha = 0.85f), size = 30.dp)
            }
        }
        Spacer(Modifier.height(8.dp))
        Text(station.name, style = MaterialTheme.typography.titleSmall, color = if (playing) Vlc.Accent else Vlc.Fg, maxLines = 1, overflow = TextOverflow.Ellipsis)
        Text(host(station.url), style = MaterialTheme.typography.bodySmall, color = Vlc.Hint, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

@Composable
private fun PodcastCover(p: Podcast, onClick: () -> Unit, onLongClick: () -> Unit) {
    val focus = rememberFocusFrame()
    Column(Modifier.width(128.dp).tvItem(focus).pressable(onClick, onLongClick)) {
        Box(Modifier.tvRing(focus, 10.dp).size(128.dp).clip(RoundedCornerShape(10.dp)).background(placeholderBrush(p.title)).padding(12.dp)) {
            VIcon(R.drawable.vlc_ui_music, null, Modifier.align(Alignment.TopEnd), tint = Color.White.copy(alpha = 0.35f), size = 20.dp)
            Text(
                p.title,
                style = MaterialTheme.typography.titleMedium.copy(fontWeight = FontWeight.SemiBold),
                color = Color.White,
                maxLines = 3,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.align(Alignment.BottomStart),
            )
        }
        Spacer(Modifier.height(8.dp))
        Text(p.author.ifEmpty { host(p.url) }, style = MaterialTheme.typography.bodySmall, color = Vlc.Fg2, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

@Composable
private fun StationDialog(vm: AppViewModel, onDismiss: () -> Unit) {
    var name by remember { mutableStateOf("") }
    var address by remember { mutableStateOf("") }
    val save = {
        if (address.trim().contains("://")) {
            vm.userData.addStation(name, address)
            onDismiss()
        } else vm.toast("Enter the station's full stream address")
    }
    VlcDialog("Add radio station", onDismiss, confirmLabel = "Add", onConfirm = save) {
        VlcTextField(name, { name = it }, "Name", Modifier.fillMaxWidth())
        Spacer(Modifier.height(10.dp))
        VlcTextField(address, { address = it }, "Stream address (https://…)", Modifier.fillMaxWidth(), KeyboardType.Uri, onDone = save)
    }
}

// ---- Podcast episodes ---------------------------------------------------------------------

@Composable
fun PodcastScreen(vm: AppViewModel, url: String, padding: PaddingValues) {
    val feed = vm.feeds[url]
    val loading = url in vm.feedLoading
    val subscribed = vm.userData.podcasts.any { it.url == url }
    LaunchedEffect(url) { if (vm.feeds[url] == null) vm.loadFeed(url) }
    val dateFormat = remember { SimpleDateFormat("d MMM yyyy", Locale.getDefault()) }
    val episodes = feed?.episodes.orEmpty()
    val entries = remember(episodes) { episodes.map { MediaRepository.stream(it.url, it.title, it.isVideo) } }
    val podcast = feed?.podcast ?: vm.userData.podcasts.firstOrNull { it.url == url }

    LazyColumn(
        Modifier.fillMaxSize(),
        contentPadding = screenPadding(padding),
        verticalArrangement = Arrangement.spacedBy(10.dp),
    ) {
        item(key = "header") {
            Column {
                Row(verticalAlignment = Alignment.Bottom) {
                    Box(Modifier.size(112.dp).clip(RoundedCornerShape(10.dp)).background(placeholderBrush(podcast?.title ?: url)), contentAlignment = Alignment.Center) {
                        VIcon(R.drawable.vlc_ui_music, null, tint = Color.White.copy(alpha = 0.8f), size = 40.dp)
                    }
                    Spacer(Modifier.width(16.dp))
                    Column(Modifier.weight(1f)) {
                        Text("PODCAST", style = MaterialTheme.typography.labelSmall, color = Vlc.Accent)
                        Spacer(Modifier.height(4.dp))
                        Text(podcast?.title ?: host(url), style = MaterialTheme.typography.headlineSmall, color = Vlc.Fg, maxLines = 3, overflow = TextOverflow.Ellipsis)
                        Text(
                            listOfNotNull(podcast?.author?.ifEmpty { null }, if (feed != null) "${episodes.size} episodes" else null).joinToString(" · "),
                            style = MaterialTheme.typography.bodySmall, color = Vlc.Fg2,
                        )
                    }
                }
                Spacer(Modifier.height(16.dp))
                Row {
                    VlcButton("Play latest", { vm.play(entries) }, Modifier.weight(1f), icon = R.drawable.vlc_menu_play, first = true)
                    Spacer(Modifier.width(8.dp))
                    if (subscribed) VlcButton("Unsubscribe", { vm.userData.removePodcast(url); vm.toast("Unsubscribed") }, Modifier.weight(1f), primary = false)
                    else VlcButton("Subscribe", { vm.subscribe(url) }, Modifier.weight(1f), primary = false, icon = R.drawable.vlc_ui_add)
                }
                Spacer(Modifier.height(8.dp))
            }
        }
        if (loading && feed == null) item {
            Box(Modifier.fillMaxWidth().padding(30.dp), contentAlignment = Alignment.Center) {
                CircularProgressIndicator(color = Vlc.Accent)
            }
        }
        itemsIndexed(episodes, key = { i, ep -> "$i:${ep.url}" }) { i, ep ->
            EpisodeRow(ep, dateFormat, current = vm.player.mediaId == entries[i].id, resume = vm.resumeFor(entries[i].id)?.progress) {
                vm.play(entries, i)
            }
        }
    }
}

/** Episode: date stamp in amber on the left, then title, two lines of notes and the length. */
@Composable
private fun EpisodeRow(ep: Episode, dateFormat: SimpleDateFormat, current: Boolean, resume: Float?, onClick: () -> Unit) {
    Row(
        Modifier.fillMaxWidth().tvFocus(scale = 1.01f).clip(RoundedCornerShape(8.dp)).background(if (current) Vlc.AccentDeep else Vlc.Surface).clickableNoRipple(onClick).padding(12.dp),
    ) {
        Column(Modifier.width(52.dp), horizontalAlignment = Alignment.CenterHorizontally) {
            if (ep.publishedAt > 0) {
                val d = Date(ep.publishedAt)
                Text(SimpleDateFormat("d", Locale.getDefault()).format(d), style = MaterialTheme.typography.titleLarge, color = Vlc.Accent)
                Text(SimpleDateFormat("MMM", Locale.getDefault()).format(d).uppercase(), style = MaterialTheme.typography.labelSmall, color = Vlc.Hint)
            } else {
                VIcon(if (ep.isVideo) R.drawable.vlc_ui_video else R.drawable.vlc_ui_music, null, size = 22.dp)
            }
        }
        Spacer(Modifier.width(10.dp))
        Column(Modifier.weight(1f)) {
            Text(ep.title, style = MaterialTheme.typography.titleSmall, color = if (current) Vlc.Accent else Vlc.Fg, maxLines = 2, overflow = TextOverflow.Ellipsis)
            if (ep.description.isNotEmpty()) {
                Spacer(Modifier.height(3.dp))
                Text(ep.description, style = MaterialTheme.typography.bodySmall, color = Vlc.Fg2, maxLines = 2, overflow = TextOverflow.Ellipsis)
            }
            Spacer(Modifier.height(6.dp))
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    listOfNotNull(
                        ep.durationMs.takeIf { it > 0 }?.let { formatTime(it) },
                        if (ep.isVideo) "Video" else null,
                        ep.publishedAt.takeIf { it > 0 }?.let { dateFormat.format(Date(it)) },
                    ).joinToString(" · "),
                    style = MaterialTheme.typography.labelSmall, color = Vlc.Hint,
                )
                if (resume != null) {
                    Spacer(Modifier.width(10.dp))
                    Box(Modifier.width(60.dp).height(3.dp).clip(RoundedCornerShape(2.dp)).background(Vlc.Raised)) {
                        Box(Modifier.fillMaxWidth(resume).height(3.dp).background(Vlc.Accent))
                    }
                }
            }
        }
    }
}
