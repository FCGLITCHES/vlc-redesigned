package com.fcglitches.vlcredesign.ui

import android.content.Context
import android.content.Intent
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.fcglitches.vlcredesign.AppViewModel
import com.fcglitches.vlcredesign.MenuTarget
import com.fcglitches.vlcredesign.R
import com.fcglitches.vlcredesign.Route
import com.fcglitches.vlcredesign.Tab
import com.fcglitches.vlcredesign.data.MediaRef
import com.fcglitches.vlcredesign.library.MediaEntry

/** Long-press menu for a video, song or stream: the desktop context menu as a sheet. */
@Composable
fun MediaMenu(vm: AppViewModel, target: MenuTarget) {
    val context = LocalContext.current
    val e = target.entry
    val close = { vm.menu = null }
    val favorite = vm.userData.isFavorite(e.id)
    val watched = vm.userData.isWatched(e.id)

    MenuSheet(onDismiss = close, header = {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Thumb(e, Modifier.size(width = if (e.isVideo) 80.dp else 48.dp, height = 48.dp), RoundedCornerShape(6.dp))
            Spacer(Modifier.width(14.dp))
            Column(Modifier.weight(1f)) {
                Text(e.title, style = MaterialTheme.typography.titleSmall, color = Vlc.Fg, maxLines = 2, overflow = TextOverflow.Ellipsis)
                Text(describe(e), style = MaterialTheme.typography.bodySmall, color = Vlc.Fg2, maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
        }
    }) {
        MenuRow("Play", { close(); vm.play(listOf(e)) }, R.drawable.vlc_menu_play)
        MenuRow("Play next", { close(); vm.playNext(listOf(e)) }, R.drawable.vlc_menu_next)
        MenuRow("Add to queue", { close(); vm.addToQueue(listOf(e)) }, R.drawable.vlc_menu_queue)
        MenuRow("Add to playlist", { close(); vm.addToPlaylist = listOf(e.toRef()) }, R.drawable.vlc_menu_playlist)
        MenuRow(if (favorite) "Remove from Favorites" else "Favorite", { close(); vm.toggleFavorite(e) }, if (favorite) R.drawable.vlc_ui_favorite_active else R.drawable.vlc_menu_favorite)
        if (e.isVideo) {
            MenuRow(if (watched) "Mark as unwatched" else "Mark as watched", { close(); vm.setWatched(e, !watched) }, if (watched) R.drawable.vlc_ui_eye_off else R.drawable.vlc_ui_eye)
        }
        if (e.isVideo && e.folderPath.isNotEmpty()) {
            MenuRow("Go to folder", {
                close()
                vm.selectTab(Tab.Videos)
                vm.videoFolder = e.folderPath
            }, R.drawable.vlc_menu_folder, detail = e.folderPath)
        }
        if (!e.isVideo && e.album.isNotEmpty()) {
            MenuRow("Go to album", { close(); vm.navigate(Route.Album(e.album)) }, R.drawable.vlc_ui_album, detail = e.album)
        }
        if (!e.isVideo && e.artist.isNotEmpty() && !e.isStream) {
            MenuRow("Go to artist", { close(); vm.navigate(Route.Artist(e.artist)) }, R.drawable.vlc_ui_artist, detail = e.artist)
        }
        if (!LocalTv.current) MenuRow("Share", { close(); share(context, e) }, R.drawable.vlc_menu_link)
        MenuRow("Properties & Metadata", { close(); vm.properties = e }, R.drawable.vlc_menu_info)
        if (target.playlistId != null) {
            MenuRow("Remove from playlist", {
                close()
                vm.userData.removeFromPlaylist(target.playlistId, target.playlistIndex)
            }, R.drawable.vlc_ui_remove, danger = true)
        }
        if (target.fromHistory) {
            MenuRow("Remove from history", { close(); vm.userData.removeFromHistory(e.id) }, R.drawable.vlc_ui_remove, danger = true)
        }
    }
}

private fun describe(e: MediaEntry): String = when {
    e.isStream -> e.subtitle.ifEmpty { "Network stream" }
    e.isVideo -> listOf(e.folder, e.durationMs.takeIf { it > 0 }?.let(::formatTime).orEmpty()).filter { it.isNotEmpty() }.joinToString(" Â· ")
    else -> listOf(e.artist, e.album).filter { it.isNotEmpty() }.joinToString(" Â· ")
}

private fun share(context: Context, e: MediaEntry) {
    val intent = if (e.isStream || e.uri.scheme?.startsWith("http") == true) {
        Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, e.id)
    } else {
        Intent(Intent.ACTION_SEND)
            .setType(e.mimeType.ifEmpty { if (e.isVideo) "video/*" else "audio/*" })
            .putExtra(Intent.EXTRA_STREAM, e.uri)
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
    }
    runCatching { context.startActivity(Intent.createChooser(intent, e.title)) }
}

/**
 * Properties & Metadata. The headline numbers sit in amber stamps; the rest is a two-column
 * grid of label-over-value blocks separated by space rather than rules.
 */
@OptIn(ExperimentalLayoutApi::class)
@Composable
fun PropertiesSheet(vm: AppViewModel, e: MediaEntry) {
    val resume = vm.resumeFor(e.id)
    val plays = vm.userData.history.firstOrNull { it.ref.id == e.id }?.plays ?: 0
    MenuSheet(onDismiss = { vm.properties = null }, readOnly = true) {
        Column(Modifier.padding(horizontal = 14.dp)) {
            if (e.isVideo) {
                Thumb(e, Modifier.fillMaxWidth().aspectRatio(if (LocalTv.current) 2.7f else 16f / 9f), RoundedCornerShape(8.dp)) {
                    resume?.let { WatchProgress(it.progress, 4.dp) }
                }
            } else {
                Thumb(e, Modifier.size(132.dp), RoundedCornerShape(8.dp))
            }
            Spacer(Modifier.height(16.dp))
            Text(e.title, style = MaterialTheme.typography.titleLarge, color = Vlc.Fg)
            Text(describe(e), style = MaterialTheme.typography.bodyMedium, color = Vlc.Fg2)
            Spacer(Modifier.height(18.dp))

            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Stamp("Length", if (e.durationMs > 0) formatTime(e.durationMs) else "Live", Modifier.weight(1f))
                if (e.isVideo) Stamp("Picture", e.resolutionLabel ?: "â€”", Modifier.weight(1f))
                else Stamp("Plays", "$plays", Modifier.weight(1f))
                Stamp("Size", if (e.sizeBytes > 0) formatSize(e.sizeBytes) else "â€”", Modifier.weight(1f))
            }
            Spacer(Modifier.height(22.dp))

            val facts = buildList {
                if (e.isVideo && e.width > 0) add("Dimensions" to "${e.width} Ã— ${e.height}")
                if (e.mimeType.isNotEmpty()) add("Format" to e.mimeType.substringAfter('/').uppercase())
                if (e.artist.isNotEmpty()) add("Artist" to e.artist)
                if (e.album.isNotEmpty()) add("Album" to e.album)
                if (e.genre.isNotEmpty()) add("Genre" to e.genre)
                if (e.year > 0) add("Year" to "${e.year}")
                if (e.track > 0) add("Track" to (if (e.track >= 1000) "Disc ${e.track / 1000}, track ${e.track % 1000}" else "${e.track}"))
                if (e.dateAddedSec > 0) add("Added" to java.text.DateFormat.getDateInstance().format(java.util.Date(e.dateAddedSec * 1000)))
                if (resume != null) add("Stopped at" to "${formatTime(resume.positionMs)} (${(resume.progress * 100).toInt()} %)")
                if (e.isVideo) add("Watched" to if (vm.userData.isWatched(e.id)) "Yes" else "No")
                if (vm.userData.isFavorite(e.id)) add("Favorite" to "Yes")
            }
            FlowRow(
                maxItemsInEachRow = 2,
                horizontalArrangement = Arrangement.spacedBy(16.dp),
                verticalArrangement = Arrangement.spacedBy(16.dp),
            ) {
                facts.forEach { (label, value) -> Fact(label, value, Modifier.weight(1f)) }
                if (facts.size % 2 == 1) Spacer(Modifier.weight(1f))
            }
            Spacer(Modifier.height(18.dp))
            Fact("Location", e.folderPath.ifEmpty { e.id }, Modifier.fillMaxWidth())
            Spacer(Modifier.height(8.dp))
        }
    }
}

@Composable
private fun Stamp(label: String, value: String, modifier: Modifier) {
    Column(
        modifier.clip(RoundedCornerShape(8.dp)).background(Vlc.AccentDeep).padding(horizontal = 12.dp, vertical = 12.dp)
    ) {
        Text(value, style = MaterialTheme.typography.titleMedium.copy(fontWeight = FontWeight.SemiBold), color = Vlc.Accent, maxLines = 1)
        Text(label.uppercase(), style = MaterialTheme.typography.labelSmall, color = Vlc.Fg2)
    }
}

@Composable
private fun Fact(label: String, value: String, modifier: Modifier) {
    Column(modifier) {
        Text(label.uppercase(), style = MaterialTheme.typography.labelSmall, color = Vlc.Hint)
        Spacer(Modifier.height(2.dp))
        Text(value, style = MaterialTheme.typography.bodyMedium, color = Vlc.Fg)
    }
}

/** Pick a playlist for [refs], or name a new one. */
@Composable
fun AddToPlaylistDialog(vm: AppViewModel, refs: List<MediaRef>) {
    var name by remember { mutableStateOf("") }
    val close = { vm.addToPlaylist = null }
    val create = {
        val p = vm.userData.createPlaylist(name, refs)
        vm.toast("Created \"${p.name}\" with ${refs.size} ${if (refs.size == 1) "item" else "items"}")
        close()
    }
    VlcDialog(
        title = if (refs.size == 1) "Add \"${refs[0].title}\" to playlist" else "Add ${refs.size} items to playlist",
        onDismiss = close,
        confirmLabel = "Create",
        onConfirm = create,
    ) {
        vm.userData.playlists.forEach { p ->
            MenuRow(
                p.name,
                onClick = {
                    val added = vm.userData.addToPlaylist(p.id, refs)
                    vm.toast(if (added == 0) "Already in ${p.name}" else "Added to ${p.name}")
                    close()
                },
                icon = R.drawable.vlc_menu_playlist,
                detail = "${p.items.size} ${if (p.items.size == 1) "item" else "items"}",
            )
        }
        if (vm.userData.playlists.isNotEmpty()) Spacer(Modifier.height(12.dp))
        Text("New playlist", style = MaterialTheme.typography.labelMedium, color = Vlc.Fg2)
        Spacer(Modifier.height(6.dp))
        VlcTextField(name, { name = it }, "Playlist name", Modifier.fillMaxWidth(), onDone = create)
    }
}

/** "Open network stream": address plus play. */
@Composable
fun StreamDialog(vm: AppViewModel) {
    var url by remember { mutableStateOf("") }
    val play = {
        if (url.isNotBlank()) {
            vm.showStreamDialog = false
            vm.playStream(url)
        }
    }
    VlcDialog("Open network stream", onDismiss = { vm.showStreamDialog = false }, confirmLabel = "Play", onConfirm = play) {
        Text(
            "HTTP(S) video or audio, HLS (.m3u8), DASH (.mpd) or an internet radio address.",
            style = MaterialTheme.typography.bodySmall,
            color = Vlc.Fg2,
        )
        Spacer(Modifier.height(10.dp))
        VlcTextField(url, { url = it }, "https://", Modifier.fillMaxWidth(), keyboardType = androidx.compose.ui.text.input.KeyboardType.Uri, onDone = play)
        if (vm.userData.streams.isNotEmpty()) {
            Spacer(Modifier.height(14.dp))
            Text("Recent", style = MaterialTheme.typography.labelMedium, color = Vlc.Fg2)
            vm.userData.streams.take(4).forEach { s ->
                MenuRow(s.title, { vm.showStreamDialog = false; vm.playRefs(listOf(s)) }, R.drawable.vlc_menu_streaming, detail = s.subtitle)
            }
        }
        Box {}
    }
}
