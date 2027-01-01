package com.fcglitches.vlcredesign.ui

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
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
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
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.fcglitches.vlcredesign.AppViewModel
import com.fcglitches.vlcredesign.MenuTarget
import com.fcglitches.vlcredesign.R
import com.fcglitches.vlcredesign.Route
import com.fcglitches.vlcredesign.data.Playlist
import com.fcglitches.vlcredesign.library.MediaEntry
import java.text.SimpleDateFormat
import java.util.Calendar
import java.util.Date
import java.util.Locale

/** One row for any kind of item: 16:9 frame for videos, square art for audio, a signal glyph for streams. */
@Composable
fun MediaRow(
    entry: MediaEntry,
    current: Boolean,
    onClick: () -> Unit,
    onMenu: () -> Unit,
    leading: (@Composable () -> Unit)? = null,
    meta: String? = null,
    trailing: (@Composable () -> Unit)? = null,
    first: Boolean = false,
) {
    Row(
        Modifier
            .fillMaxWidth().rowBackground(current).rowPress(onClick, onMenu)
            .padding(horizontal = 6.dp, vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        RowBody(onClick, onMenu, first) {
        leading?.invoke()
        Thumb(entry, if (entry.isVideo) Modifier.size(width = 86.dp, height = 48.dp) else Modifier.size(48.dp), RoundedCornerShape(6.dp)) {
            if (entry.isStream) {
                Box(Modifier.fillMaxSize().background(Vlc.AccentDeep), contentAlignment = Alignment.Center) {
                    VIcon(R.drawable.vlc_menu_streaming, null, tint = Vlc.Accent, size = 20.dp)
                }
            }
        }
        Spacer(Modifier.width(14.dp))
        Column(Modifier.weight(1f)) {
            Text(entry.title, style = MaterialTheme.typography.titleSmall, color = if (current) Vlc.Accent else Vlc.Fg, maxLines = 1, overflow = TextOverflow.Ellipsis)
            val line = meta ?: listOf(if (entry.isVideo) entry.folder else entry.artist, entry.subtitle.takeIf { entry.isStream }.orEmpty())
                .filter { it.isNotEmpty() }.joinToString(" · ").ifEmpty { if (entry.isVideo) "Video" else "Audio" }
            Text(line, style = MaterialTheme.typography.bodySmall, color = Vlc.Fg2, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        Spacer(Modifier.width(8.dp))
        if (trailing == null && entry.durationMs > 0) Text(formatTime(entry.durationMs), style = MaterialTheme.typography.labelMedium, color = Vlc.Hint)
        }
        if (trailing != null) trailing() else VIconButton(R.drawable.vlc_more, "More", onClick = onMenu, size = 18.dp)
    }
}

/** How the long-press menu is reached, for hints. */
@Composable
private fun holdOn(what: String) = if (LocalTv.current) "hold OK on $what" else "long-press $what"

// ---- Playlists ----------------------------------------------------------------------------

@Composable
fun PlaylistsScreen(vm: AppViewModel, padding: PaddingValues) {
    var creating by remember { mutableStateOf(false) }
    var editing by remember { mutableStateOf<Playlist?>(null) }
    var renaming by remember { mutableStateOf<Playlist?>(null) }
    var deleting by remember { mutableStateOf<Playlist?>(null) }
    val playlists = vm.userData.playlists
    val favorites = vm.userData.favorites

    LazyVerticalGrid(
        columns = if (LocalTv.current) GridCells.Fixed(4) else GridCells.Adaptive(150.dp),
        modifier = Modifier.fillMaxSize(),
        contentPadding = screenPadding(padding),
        horizontalArrangement = Arrangement.spacedBy(14.dp),
        verticalArrangement = Arrangement.spacedBy(20.dp),
    ) {
        item(span = { GridItemSpan(maxLineSpan) }, key = "header") {
            Column {
                Row(verticalAlignment = Alignment.Bottom) {
                    Column(Modifier.weight(1f)) { LibraryTitle("Playlists", if (playlists.size == 1) "1 playlist" else "${playlists.size} playlists") }
                    VlcButton("New", { creating = true }, icon = R.drawable.vlc_ui_add)
                }
                Spacer(Modifier.height(4.dp))
            }
        }
        item(key = "fav") {
            // Favorites as an amber field with the heart, apart from the art-covered playlists.
            val focus = rememberFocusFrame()
            Column(Modifier.tvItem(focus, first = true).clickableNoRipple { vm.navigate(Route.Favorites) }) {
                Box(Modifier.tvRing(focus, 10.dp).fillMaxWidth().aspectRatio(1f).clip(RoundedCornerShape(10.dp)).background(Vlc.AccentDeep), contentAlignment = Alignment.Center) {
                    VIcon(R.drawable.vlc_ui_favorite_active, null, size = 46.dp)
                    Text(
                        "${favorites.size}",
                        style = MaterialTheme.typography.headlineMedium.copy(fontWeight = FontWeight.SemiBold),
                        color = Vlc.Accent,
                        modifier = Modifier.align(Alignment.BottomStart).padding(12.dp),
                    )
                }
                Spacer(Modifier.height(8.dp))
                Text("Favorites", style = MaterialTheme.typography.titleSmall, color = Vlc.Fg)
                Text(if (favorites.size == 1) "1 item" else "${favorites.size} items", style = MaterialTheme.typography.bodySmall, color = Vlc.Fg2)
            }
        }
        items(playlists, key = { it.id }) { p ->
            PlaylistCover(vm, p, side = 150, modifier = Modifier.fillMaxWidth(), onLongClick = { editing = p }) {
                vm.navigate(Route.PlaylistDetail(p.id))
            }
        }
        if (playlists.isEmpty()) {
            item(span = { GridItemSpan(maxLineSpan) }) {
                Text(
                    "Create a playlist here, or ${holdOn("any video or song")} and choose \"Add to playlist\".",
                    style = MaterialTheme.typography.bodyMedium, color = Vlc.Hint,
                )
            }
        }
    }

    editing?.let { p ->
        MenuSheet(onDismiss = { editing = null }, header = { Text(p.name, style = MaterialTheme.typography.titleMedium, color = Vlc.Fg) }) {
            MenuRow("Play", { editing = null; vm.playRefs(p.items) }, R.drawable.vlc_menu_play)
            MenuRow("Shuffle", { editing = null; if (p.items.isNotEmpty()) vm.playRefs(p.items, p.items.indices.random(), shuffle = true) }, R.drawable.vlc_menu_shuffle)
            MenuRow("Add to queue", { editing = null; vm.addToQueue(p.items.map(vm::resolve)) }, R.drawable.vlc_menu_queue)
            MenuRow("Rename", { editing = null; renaming = p }, R.drawable.vlc_ui_edit)
            MenuRow("Delete", { editing = null; deleting = p }, R.drawable.vlc_ui_remove, danger = true)
        }
    }
    if (creating) NameDialog("New playlist", "", "Create", onDismiss = { creating = false }) { name ->
        creating = false
        val p = vm.userData.createPlaylist(name)
        vm.navigate(Route.PlaylistDetail(p.id))
    }
    renaming?.let { p ->
        NameDialog("Rename playlist", p.name, "Rename", onDismiss = { renaming = null }) { name ->
            renaming = null
            vm.userData.renamePlaylist(p.id, name)
        }
    }
    deleting?.let { p ->
        VlcDialog("Delete \"${p.name}\"?", onDismiss = { deleting = null }, confirmLabel = "Delete", onConfirm = {
            deleting = null
            vm.userData.deletePlaylist(p.id)
            vm.toast("Playlist deleted")
        }) {
            Text("The videos and songs themselves stay on your device.", style = MaterialTheme.typography.bodyMedium, color = Vlc.Fg2)
        }
    }
}

@Composable
fun NameDialog(title: String, initial: String, confirm: String, onDismiss: () -> Unit, onConfirm: (String) -> Unit) {
    var name by remember { mutableStateOf(initial) }
    val focus = remember { FocusRequester() }
    VlcDialog(title, onDismiss, confirmLabel = confirm, onConfirm = { onConfirm(name) }) {
        VlcTextField(name, { name = it }, "Playlist name", Modifier.fillMaxWidth().focusRequester(focus), onDone = { onConfirm(name) })
    }
    LaunchedEffect(Unit) { runCatching { focus.requestFocus() } }
}

@Composable
fun PlaylistDetailScreen(vm: AppViewModel, id: String, padding: PaddingValues) {
    val playlist = vm.userData.playlist(id) ?: return Missing(padding, "This playlist was deleted.")
    var edit by rememberSaveable { mutableStateOf(false) }
    var moreOpen by remember { mutableStateOf(false) }
    var showRename by remember { mutableStateOf(false) }
    var deleting by remember { mutableStateOf(false) }
    val entries = remember(playlist.items, vm.videos, vm.songs) { playlist.items.map(vm::resolve) }

    LazyColumn(Modifier.fillMaxSize(), contentPadding = screenPadding(padding), verticalArrangement = Arrangement.spacedBy(4.dp)) {
        item(key = "header") {
            Column {
                Row(verticalAlignment = Alignment.Bottom) {
                    PlaylistMosaic(vm, playlist, Modifier.size(128.dp))
                    Spacer(Modifier.width(16.dp))
                    Column(Modifier.weight(1f)) {
                        Text("PLAYLIST", style = MaterialTheme.typography.labelSmall, color = Vlc.Accent)
                        Spacer(Modifier.height(4.dp))
                        Text(playlist.name, style = MaterialTheme.typography.headlineSmall, color = Vlc.Fg, maxLines = 3, overflow = TextOverflow.Ellipsis)
                        Spacer(Modifier.height(4.dp))
                        Text(
                            "${if (entries.size == 1) "1 item" else "${entries.size} items"} · ${formatTime(entries.sumOf { it.durationMs })}",
                            style = MaterialTheme.typography.bodySmall, color = Vlc.Fg2,
                        )
                    }
                }
                Spacer(Modifier.height(18.dp))
                Row(verticalAlignment = Alignment.CenterVertically) {
                    VlcButton("Play", { vm.play(entries) }, Modifier.weight(1f), icon = R.drawable.vlc_menu_play, first = true)
                    Spacer(Modifier.width(8.dp))
                    VlcButton("Shuffle", { if (entries.isNotEmpty()) vm.play(entries, entries.indices.random(), shuffle = true) }, Modifier.weight(1f), primary = false, icon = R.drawable.vlc_menu_shuffle)
                    Spacer(Modifier.width(4.dp))
                    VIconButton(R.drawable.vlc_ui_edit, if (edit) "Done editing" else "Edit order", onClick = { edit = !edit }, active = edit)
                    VIconButton(R.drawable.vlc_ui_more, "More", onClick = { moreOpen = true })
                }
                if (edit) {
                    Spacer(Modifier.height(10.dp))
                    Text("Move items with the arrows, remove with ×. ${if (LocalTv.current) "Press" else "Tap"} the pencil when you're done.", style = MaterialTheme.typography.bodySmall, color = Vlc.Hint)
                }
                Spacer(Modifier.height(12.dp))
            }
        }
        itemsIndexed(entries, key = { i, e -> "$i:${e.id}" }) { i, e ->
            MediaRow(
                e,
                current = vm.player.mediaId == e.id,
                onClick = { if (!edit) vm.play(entries, i) },
                onMenu = { vm.menu = MenuTarget(e, playlistId = id, playlistIndex = i) },
                trailing = if (!edit) null else {
                    {
                        VIconButton(R.drawable.vlc_ui_arrow_left, "Move up", onClick = { vm.userData.movePlaylistItem(id, i, i - 1) }, modifier = Modifier.rotate(90f), enabled = i > 0, size = 18.dp)
                        VIconButton(R.drawable.vlc_ui_arrow_left, "Move down", onClick = { vm.userData.movePlaylistItem(id, i, i + 1) }, modifier = Modifier.rotate(-90f), enabled = i < entries.lastIndex, size = 18.dp)
                        VIconButton(R.drawable.vlc_close, "Remove", onClick = { vm.userData.removeFromPlaylist(id, i) }, size = 16.dp)
                    }
                },
            )
        }
        if (entries.isEmpty()) item {
            Text("Empty. ${holdOn("any video or song").replaceFirstChar(Char::uppercase)} and choose \"Add to playlist\".", style = MaterialTheme.typography.bodyMedium, color = Vlc.Hint, modifier = Modifier.padding(vertical = 20.dp))
        }
    }

    if (moreOpen) {
        MenuSheet(onDismiss = { moreOpen = false }, header = { Text(playlist.name, style = MaterialTheme.typography.titleMedium, color = Vlc.Fg) }) {
            MenuRow("Add to queue", { moreOpen = false; vm.addToQueue(entries) }, R.drawable.vlc_menu_queue)
            MenuRow("Rename", { moreOpen = false; showRename = true }, R.drawable.vlc_ui_edit)
            MenuRow("Delete playlist", { moreOpen = false; deleting = true }, R.drawable.vlc_ui_remove, danger = true)
        }
    }
    if (showRename) NameDialog("Rename playlist", playlist.name, "Rename", onDismiss = { showRename = false }) {
        showRename = false
        vm.userData.renamePlaylist(id, it)
    }
    if (deleting) {
        VlcDialog("Delete \"${playlist.name}\"?", onDismiss = { deleting = false }, confirmLabel = "Delete", onConfirm = {
            deleting = false
            vm.back()
            vm.userData.deletePlaylist(id)
            vm.toast("Playlist deleted")
        }) {
            Text("The videos and songs themselves stay on your device.", style = MaterialTheme.typography.bodyMedium, color = Vlc.Fg2)
        }
    }
}

// ---- Favorites ----------------------------------------------------------------------------

@Composable
fun FavoritesScreen(vm: AppViewModel, padding: PaddingValues) {
    val favorites = vm.userData.favorites
    val entries = remember(favorites, vm.videos, vm.songs) { favorites.map(vm::resolve) }
    LazyColumn(Modifier.fillMaxSize(), contentPadding = screenPadding(padding), verticalArrangement = Arrangement.spacedBy(4.dp)) {
        item(key = "header") {
            Column {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Box(Modifier.size(56.dp).clip(RoundedCornerShape(10.dp)).background(Vlc.AccentDeep), contentAlignment = Alignment.Center) {
                        VIcon(R.drawable.vlc_ui_favorite_active, null, size = 28.dp)
                    }
                    Spacer(Modifier.width(14.dp))
                    LibraryTitle("Favorites", if (entries.size == 1) "1 item" else "${entries.size} items")
                }
                Spacer(Modifier.height(16.dp))
                if (entries.isNotEmpty()) Row {
                    VlcButton("Play", { vm.play(entries) }, Modifier.weight(1f), icon = R.drawable.vlc_menu_play, first = true)
                    Spacer(Modifier.width(8.dp))
                    VlcButton("Shuffle", { vm.play(entries, entries.indices.random(), shuffle = true) }, Modifier.weight(1f), primary = false, icon = R.drawable.vlc_menu_shuffle)
                }
                Spacer(Modifier.height(12.dp))
            }
        }
        itemsIndexed(entries, key = { _, e -> e.id }) { i, e ->
            MediaRow(e, vm.player.mediaId == e.id, onClick = { vm.play(entries, i) }, onMenu = { vm.menu = MenuTarget(e) }, trailing = {
                VIconButton(R.drawable.vlc_ui_favorite_active, "Remove from Favorites", onClick = { vm.toggleFavorite(e) }, size = 18.dp)
            })
        }
        if (entries.isEmpty()) item {
            Text("${holdOn("anything").replaceFirstChar(Char::uppercase)} and choose \"Favorite\" to keep it here.", style = MaterialTheme.typography.bodyMedium, color = Vlc.Hint)
        }
    }
}

// ---- History ------------------------------------------------------------------------------

private fun dayLabel(ms: Long): String {
    val cal = Calendar.getInstance()
    val today = cal.apply { timeInMillis = System.currentTimeMillis() }.get(Calendar.DAY_OF_YEAR) to cal.get(Calendar.YEAR)
    cal.timeInMillis = ms
    val day = cal.get(Calendar.DAY_OF_YEAR) to cal.get(Calendar.YEAR)
    cal.timeInMillis = System.currentTimeMillis()
    cal.add(Calendar.DAY_OF_YEAR, -1)
    val yesterday = cal.get(Calendar.DAY_OF_YEAR) to cal.get(Calendar.YEAR)
    return when (day) {
        today -> "Today"
        yesterday -> "Yesterday"
        else -> SimpleDateFormat("EEEE, d MMMM", Locale.getDefault()).format(Date(ms))
    }
}

@Composable
fun HistoryScreen(vm: AppViewModel, padding: PaddingValues) {
    val history = vm.userData.history
    var confirmClear by remember { mutableStateOf(false) }
    val groups = remember(history) { history.groupBy { dayLabel(it.lastPlayed) }.toList() }
    val timeFormat = remember { SimpleDateFormat("HH:mm", Locale.getDefault()) }

    LazyColumn(Modifier.fillMaxSize(), contentPadding = screenPadding(padding), verticalArrangement = Arrangement.spacedBy(4.dp)) {
        item(key = "header") {
            Row(verticalAlignment = Alignment.Bottom) {
                Column(Modifier.weight(1f)) { LibraryTitle("History", if (history.size == 1) "1 item" else "${history.size} items") }
                if (history.isNotEmpty()) VlcButton("Clear", { confirmClear = true }, primary = false, icon = R.drawable.vlc_ui_remove)
            }
        }
        groups.forEach { (day, items) ->
            item(key = "day:$day") {
                Text(day, style = MaterialTheme.typography.titleMedium, color = Vlc.Accent, modifier = Modifier.padding(top = 18.dp, bottom = 6.dp))
            }
            items(items, key = { "h:" + it.ref.id }) { h ->
                val e = vm.resolve(h.ref)
                Row(verticalAlignment = Alignment.CenterVertically) {
                    // Time on a rail: the day reads as a timeline rather than a ruled list.
                    Column(Modifier.width(48.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                        Text(timeFormat.format(Date(h.lastPlayed)), style = MaterialTheme.typography.labelSmall, color = Vlc.Hint)
                        Spacer(Modifier.height(4.dp))
                        Box(Modifier.size(6.dp).clip(CircleShape).background(if (vm.player.mediaId == e.id) Vlc.Accent else Vlc.Line))
                    }
                    Box(Modifier.weight(1f)) {
                        MediaRow(
                            e, vm.player.mediaId == e.id,
                            onClick = { vm.play(listOf(e)) },
                            onMenu = { vm.menu = MenuTarget(e, fromHistory = true) },
                            first = h == history.first(),
                            meta = listOf(
                                if (e.isVideo) e.folder else e.artist,
                                if (h.plays > 1) "played ${h.plays}×" else "",
                                vm.resumeFor(e.id)?.let { formatLeft(it.remainingMs) }.orEmpty(),
                            ).filter { it.isNotEmpty() }.joinToString(" · ").ifEmpty { if (e.isStream) "Stream" else if (e.isVideo) "Video" else "Audio" },
                        )
                    }
                }
            }
        }
        if (history.isEmpty()) item {
            Text("Things you play show up here.", style = MaterialTheme.typography.bodyMedium, color = Vlc.Hint, modifier = Modifier.padding(top = 20.dp))
        }
    }

    if (confirmClear) {
        VlcDialog("Clear history?", onDismiss = { confirmClear = false }, confirmLabel = "Clear", onConfirm = {
            confirmClear = false
            vm.userData.clearHistory()
            vm.toast("History cleared")
        }) {
            Text("Resume positions are kept.", style = MaterialTheme.typography.bodyMedium, color = Vlc.Fg2)
        }
    }
}

// ---- Search -------------------------------------------------------------------------------

@Composable
fun SearchScreen(vm: AppViewModel, padding: PaddingValues) {
    var query by rememberSaveable { mutableStateOf("") }
    val focus = remember { FocusRequester() }
    LaunchedEffect(Unit) { runCatching { focus.requestFocus() } }
    val q = query.trim().lowercase()
    val videos = remember(q, vm.videos) { if (q.isEmpty()) emptyList() else vm.videos.filter { q in it.title.lowercase() || q in it.folderPath.lowercase() } }
    val songs = remember(q, vm.songs) {
        if (q.isEmpty()) emptyList() else vm.songs.filter { q in it.title.lowercase() || q in it.artist.lowercase() || q in it.album.lowercase() }
    }
    val albums = remember(q, vm.songs) { if (q.isEmpty()) emptyList() else albumsOf(vm.songs).filter { q in it.name.lowercase() || q in it.artist.lowercase() } }
    val artists = remember(q, vm.songs) {
        if (q.isEmpty()) emptyList() else vm.songs.map { it.artist }.filter { it.isNotEmpty() && q in it.lowercase() }.distinct().sortedBy { it.lowercase() }
    }
    val playlists = vm.userData.playlists.filter { q.isNotEmpty() && q in it.name.lowercase() }

    LazyColumn(Modifier.fillMaxSize(), contentPadding = screenPadding(padding), verticalArrangement = Arrangement.spacedBy(4.dp)) {
        item(key = "field") {
            // On TV the field stands alone, so its focus outline has room.
            val tv = LocalTv.current
            if (tv) {
                LibraryTitle("Search", "Everything in your library")
                Spacer(Modifier.height(16.dp))
            }
            Row(if (tv) Modifier.fillMaxWidth() else Modifier.fillMaxWidth().clip(RoundedCornerShape(8.dp)).background(Vlc.Raised).padding(start = 12.dp), verticalAlignment = Alignment.CenterVertically) {
                if (!tv) VIcon(R.drawable.vlc_ui_search, null, size = 18.dp)
                VlcTextField(query, { query = it }, "Search videos, music and playlists", Modifier.weight(1f).focusRequester(focus))
                if (query.isNotEmpty()) VIconButton(R.drawable.vlc_close, "Clear", onClick = { query = "" }, size = 14.dp)
            }
            Spacer(Modifier.height(8.dp))
        }
        if (q.isEmpty()) return@LazyColumn
        if (videos.isEmpty() && songs.isEmpty() && albums.isEmpty() && artists.isEmpty() && playlists.isEmpty()) {
            item { Text("Nothing matches \"$query\".", style = MaterialTheme.typography.bodyMedium, color = Vlc.Hint, modifier = Modifier.padding(top = 24.dp)) }
        }
        if (artists.isNotEmpty() || albums.isNotEmpty() || playlists.isNotEmpty()) item(key = "shelves") {
            LazyRow(horizontalArrangement = Arrangement.spacedBy(12.dp), modifier = Modifier.padding(vertical = 10.dp)) {
                items(playlists, key = { "p" + it.id }) { p -> PlaylistCover(vm, p, side = 104) { vm.navigate(Route.PlaylistDetail(p.id)) } }
                items(artists, key = { "a$it" }) { a ->
                    val focus = rememberFocusFrame()
                    Column(Modifier.width(96.dp).tvItem(focus).clickableNoRipple { vm.navigate(Route.Artist(a)) }, horizontalAlignment = Alignment.CenterHorizontally) {
                        Box(Modifier.tvRing(focus, 48.dp).size(96.dp).clip(CircleShape).background(placeholderBrush(a)), contentAlignment = Alignment.Center) {
                            VIcon(R.drawable.vlc_ui_artist, null, tint = Color.White.copy(alpha = 0.8f), size = 30.dp)
                        }
                        Spacer(Modifier.height(6.dp))
                        Text(a, style = MaterialTheme.typography.titleSmall, color = Vlc.Fg, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        Text("Artist", style = MaterialTheme.typography.bodySmall, color = Vlc.Hint)
                    }
                }
                items(albums, key = { "al" + it.name }) { a ->
                    AlbumSquare(a.tracks.first(), a.name, a.artist, side = 104) { vm.navigate(Route.Album(a.name)) }
                }
            }
        }
        if (videos.isNotEmpty()) {
            item(key = "vh") { ResultHeading("Videos", videos.size) }
            itemsIndexed(videos.take(50), key = { _, e -> "v" + e.id }) { i, e ->
                MediaRow(e, vm.player.mediaId == e.id, onClick = { vm.play(videos, i) }, onMenu = { vm.menu = MenuTarget(e) })
            }
        }
        if (songs.isNotEmpty()) {
            item(key = "sh") { ResultHeading("Songs", songs.size) }
            itemsIndexed(songs.take(100), key = { _, e -> "s" + e.id }) { i, e ->
                MediaRow(e, vm.player.mediaId == e.id, onClick = { vm.play(songs, i) }, onMenu = { vm.menu = MenuTarget(e) })
            }
        }
    }
}

@Composable
private fun ResultHeading(title: String, count: Int) {
    Row(Modifier.padding(top = 16.dp, bottom = 6.dp), verticalAlignment = Alignment.Bottom) {
        Text(title, style = MaterialTheme.typography.titleMedium, color = Vlc.Fg)
        Spacer(Modifier.width(8.dp))
        Text("$count", style = MaterialTheme.typography.labelLarge, color = Vlc.Accent)
    }
}
