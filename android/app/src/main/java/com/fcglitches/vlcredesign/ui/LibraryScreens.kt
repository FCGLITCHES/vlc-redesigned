package com.fcglitches.vlcredesign.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.horizontalScroll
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
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyGridScope
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.grid.itemsIndexed
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.fcglitches.vlcredesign.AppViewModel
import com.fcglitches.vlcredesign.MenuTarget
import com.fcglitches.vlcredesign.R
import com.fcglitches.vlcredesign.Route
import com.fcglitches.vlcredesign.library.MediaEntry

// ---- Sorting ------------------------------------------------------------------------------

/** Desktop video sort menu, in its order. Keys are what Settings stores. */
private val VIDEO_SORTS = listOf(
    "UnwatchedFirst" to "Unwatched First",
    "WatchedFirst" to "Watched First",
    "Newest" to "Newest",
    "Oldest" to "Oldest",
    "TitleAsc" to "Title A-Z",
    "TitleDesc" to "Title Z-A",
    "Longest" to "Longest",
    "Shortest" to "Shortest",
    "Largest" to "Largest",
)

private val SONG_SORTS = listOf(
    "TitleAsc" to "Title A-Z",
    "TitleDesc" to "Title Z-A",
    "ArtistAsc" to "Artist A-Z",
    "ArtistDesc" to "Artist Z-A",
    "AlbumAsc" to "Album A-Z",
    "AlbumDesc" to "Album Z-A",
    "Track" to "Track Number",
    "Newest" to "Newest",
    "Oldest" to "Oldest",
    "Longest" to "Longest",
)

private fun sortVideos(list: List<MediaEntry>, key: String, watched: Set<String>): List<MediaEntry> {
    val byTitle = compareBy<MediaEntry> { it.title.lowercase() }
    return when (key) {
        "UnwatchedFirst" -> list.sortedWith(compareBy<MediaEntry> { it.id in watched }.thenByDescending { it.dateAddedSec })
        "WatchedFirst" -> list.sortedWith(compareBy<MediaEntry> { it.id !in watched }.thenByDescending { it.dateAddedSec })
        "Oldest" -> list.sortedBy { it.dateAddedSec }
        "TitleAsc" -> list.sortedWith(byTitle)
        "TitleDesc" -> list.sortedWith(byTitle.reversed())
        "Longest" -> list.sortedByDescending { it.durationMs }
        "Shortest" -> list.sortedBy { it.durationMs }
        "Largest" -> list.sortedByDescending { it.sizeBytes }
        else -> list.sortedByDescending { it.dateAddedSec }
    }
}

private fun sortSongs(list: List<MediaEntry>, key: String): List<MediaEntry> {
    val title = compareBy<MediaEntry> { it.title.lowercase() }
    val artist = compareBy<MediaEntry> { it.artist.lowercase() }.then(title)
    val album = compareBy<MediaEntry> { it.album.lowercase() }.thenBy { it.track }.then(title)
    return when (key) {
        "TitleDesc" -> list.sortedWith(title.reversed())
        "ArtistAsc" -> list.sortedWith(artist)
        "ArtistDesc" -> list.sortedWith(compareByDescending<MediaEntry> { it.artist.lowercase() }.then(title))
        "AlbumAsc" -> list.sortedWith(album)
        "AlbumDesc" -> list.sortedWith(compareByDescending<MediaEntry> { it.album.lowercase() }.thenBy { it.track })
        "Track" -> list.sortedWith(compareBy<MediaEntry> { it.track.takeIf { t -> t > 0 } ?: Int.MAX_VALUE }.then(title))
        "Newest" -> list.sortedByDescending { it.dateAddedSec }
        "Oldest" -> list.sortedBy { it.dateAddedSec }
        "Longest" -> list.sortedByDescending { it.durationMs }
        else -> list.sortedWith(title)
    }
}

private fun count(n: Int, one: String, many: String = one + "s") = "$n ${if (n == 1) one else many}"

// ---- Videos -------------------------------------------------------------------------------

@Composable
fun VideosScreen(vm: AppViewModel, padding: PaddingValues) {
    val s = vm.settings
    val watched = vm.userData.watched
    val folders = s.showFolders
    val path = vm.videoFolder

    // In folder view: the videos directly in this folder, plus its child folders with their contents.
    val inFolder = remember(vm.videos, path, folders) {
        if (!folders) vm.videos else vm.videos.filter { it.folderPath == path }
    }
    val subfolders = remember(vm.videos, path, folders) {
        if (!folders) emptyList() else {
            val prefix = if (path.isEmpty()) "" else "$path/"
            vm.videos.filter { it.folderPath.startsWith(prefix) && it.folderPath.length > prefix.length }
                .groupBy { it.folderPath.removePrefix(prefix).substringBefore('/') }
                .toList()
                .sortedBy { it.first.lowercase() }
        }
    }
    val sorted = remember(inFolder, s.videoSort, watched) { sortVideos(inFolder, s.videoSort, watched) }
    val totalSize = remember(vm.videos) { vm.videos.sumOf { it.sizeBytes } }
    val grid = s.videoGrid

    LazyVerticalGrid(
        columns = if (grid) GridCells.Adaptive(160.dp) else GridCells.Fixed(1),
        modifier = Modifier.fillMaxSize(),
        contentPadding = screenPadding(padding),
        horizontalArrangement = Arrangement.spacedBy(12.dp),
        verticalArrangement = Arrangement.spacedBy(if (grid) 18.dp else 10.dp),
    ) {
        item(span = { GridItemSpan(maxLineSpan) }, key = "header") {
            Column {
                LibraryTitle("Videos", "${count(vm.videos.size, "video")} · ${formatSize(totalSize)}")
                Spacer(Modifier.height(16.dp))
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Segmented(listOf("All", "Folders"), if (folders) 1 else 0, { s.showFolders = it == 1; vm.videoFolder = "" }, Modifier.width(150.dp))
                    Spacer(Modifier.width(10.dp))
                    Dropdown(VIDEO_SORTS.map { it.second }, VIDEO_SORTS.indexOfFirst { it.first == s.videoSort }.coerceAtLeast(0), { s.videoSort = VIDEO_SORTS[it].first }, if (LocalTv.current) Modifier.width(220.dp) else Modifier.weight(1f))
                    Spacer(Modifier.width(4.dp))
                    VIconButton(if (grid) R.drawable.vlc_ui_list else R.drawable.vlc_ui_grid, if (grid) "List view" else "Grid view", onClick = { s.videoGrid = !grid })
                }
                if (folders && path.isNotEmpty()) {
                    Spacer(Modifier.height(14.dp))
                    Breadcrumb(path) { vm.videoFolder = it }
                }
            }
        }
        if (folders) {
            items(subfolders, key = { "dir:" + it.first }, span = { if (grid) GridItemSpan(1) else GridItemSpan(maxLineSpan) }) { (name, contents) ->
                FolderTile(name, contents, grid, first = name == subfolders.first().first) { vm.videoFolder = if (path.isEmpty()) name else "$path/$name" }
            }
        }
        itemsIndexed(sorted, key = { _, e -> e.id }) { i, e ->
            val isWatched = e.id in watched
            val progress = if (isWatched) 1f else vm.resumeFor(e.id)?.progress
            val playing = vm.player.mediaId == e.id
            if (grid) {
                VideoTile(e, progress, playing, isWatched, first = i == 0, onClick = { vm.play(sorted, i) }, onMenu = { vm.menu = MenuTarget(e) })
            } else {
                VideoRow(e, progress, playing, isWatched, first = i == 0, onClick = { vm.play(sorted, i) }, onMenu = { vm.menu = MenuTarget(e) })
            }
        }
        if (folders && subfolders.isEmpty() && sorted.isEmpty()) {
            item(span = { GridItemSpan(maxLineSpan) }) {
                Text("This folder is empty.", style = MaterialTheme.typography.bodyMedium, color = Vlc.Hint, modifier = Modifier.padding(vertical = 30.dp))
            }
        }
    }
}

/** Path as tappable steps: Videos › Movies › Shows. The current folder is white, the rest amber. */
@Composable
private fun Breadcrumb(path: String, onOpen: (String) -> Unit) {
    val parts = path.split('/')
    Row(Modifier.horizontalScroll(rememberScrollState()), verticalAlignment = Alignment.CenterVertically) {
        VIcon(R.drawable.vlc_ui_folder, null, size = 18.dp)
        Spacer(Modifier.width(8.dp))
        Text("All folders", style = MaterialTheme.typography.labelLarge, color = Vlc.Accent, modifier = Modifier.tvFocus(4.dp).clickableNoRipple { onOpen("") })
        parts.forEachIndexed { i, part ->
            Text("  ›  ", style = MaterialTheme.typography.labelLarge, color = Vlc.Hint)
            val last = i == parts.lastIndex
            Text(
                part,
                style = MaterialTheme.typography.labelLarge,
                color = if (last) Vlc.Fg else Vlc.Accent,
                modifier = if (last) Modifier else Modifier.tvFocus(4.dp).clickableNoRipple { onOpen(parts.take(i + 1).joinToString("/")) },
            )
        }
    }
}

@Composable
private fun FolderTile(name: String, contents: List<MediaEntry>, grid: Boolean, first: Boolean, onClick: () -> Unit) {
    val focus = rememberFocusFrame()
    val meta = "${count(contents.size, "video")} · ${formatSize(contents.sumOf { it.sizeBytes })}"
    if (grid) {
        Column(Modifier.tvItem(focus, first = first).clickableNoRipple(onClick)) {
            // A stack of two frames behind the folder glyph says "several videos in here".
            Box(Modifier.tvRing(focus, 10.dp).fillMaxWidth().aspectRatio(16f / 9f)) {
                Box(Modifier.fillMaxSize().padding(start = 10.dp, end = 10.dp).clip(RoundedCornerShape(10.dp)).background(Vlc.Raised))
                Thumb(contents.first(), Modifier.fillMaxSize().padding(top = 6.dp), RoundedCornerShape(10.dp)) {
                    Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.55f)))
                    VIcon(R.drawable.vlc_ui_folder, null, Modifier.align(Alignment.Center), tint = Vlc.Accent, size = 34.dp)
                }
            }
            Spacer(Modifier.height(8.dp))
            Text(name, style = MaterialTheme.typography.titleSmall, color = Vlc.Fg, maxLines = 1, overflow = TextOverflow.Ellipsis)
            Text(meta, style = MaterialTheme.typography.bodySmall, color = Vlc.Hint, maxLines = 1)
        }
    } else {
        Row(
            Modifier.fillMaxWidth().tvItem(focus, 1.01f, first).tvRing(focus).clip(RoundedCornerShape(8.dp)).background(Vlc.Surface).clickableNoRipple(onClick).padding(10.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Box(Modifier.size(width = 112.dp, height = 63.dp).clip(RoundedCornerShape(6.dp)).background(Vlc.AccentDeep), contentAlignment = Alignment.Center) {
                VIcon(R.drawable.vlc_ui_folder, null, tint = Vlc.Accent, size = 28.dp)
            }
            Spacer(Modifier.width(14.dp))
            Column(Modifier.weight(1f)) {
                Text(name, style = MaterialTheme.typography.titleSmall, color = Vlc.Fg, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Text(meta, style = MaterialTheme.typography.bodySmall, color = Vlc.Hint)
            }
        }
    }
}

@Composable
private fun VideoTile(entry: MediaEntry, progress: Float?, playing: Boolean, watched: Boolean, first: Boolean, onClick: () -> Unit, onMenu: () -> Unit) {
    val focus = rememberFocusFrame()
    Column(Modifier.tvItem(focus, first = first).pressable(onClick, onMenu).alpha(if (watched && !playing && !focus.focused) 0.6f else 1f)) {
        Thumb(entry, Modifier.tvRing(focus, 10.dp).fillMaxWidth().aspectRatio(16f / 9f), RoundedCornerShape(10.dp)) {
            if (entry.durationMs > 0) DurationBadge(formatTime(entry.durationMs))
            entry.resolutionLabel?.let { ResolutionChip(it, Modifier.align(Alignment.TopEnd)) }
            if (playing) NowPlayingMark(Modifier.align(Alignment.Center))
            progress?.let { WatchProgress(it) }
        }
        Spacer(Modifier.height(8.dp))
        Text(entry.title, style = MaterialTheme.typography.titleSmall, color = if (playing) Vlc.Accent else Vlc.Fg, maxLines = 2, overflow = TextOverflow.Ellipsis)
        Text(entry.folder, style = MaterialTheme.typography.bodySmall, color = Vlc.Hint, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

@Composable
private fun VideoRow(entry: MediaEntry, progress: Float?, playing: Boolean, watched: Boolean, first: Boolean, onClick: () -> Unit, onMenu: () -> Unit) {
    Row(
        Modifier.fillMaxWidth().rowBackground(playing).rowPress(onClick, onMenu)
            .padding(6.dp)
            .alpha(if (watched && !playing) 0.6f else 1f),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        RowBody(onClick, onMenu, first) {
        Thumb(entry, Modifier.size(width = 128.dp, height = 72.dp), RoundedCornerShape(6.dp)) {
            if (playing) NowPlayingMark(Modifier.align(Alignment.Center))
            progress?.let { WatchProgress(it) }
        }
        Spacer(Modifier.width(14.dp))
        Column(Modifier.weight(1f)) {
            Text(entry.title, style = MaterialTheme.typography.titleSmall, color = if (playing) Vlc.Accent else Vlc.Fg, maxLines = 2, overflow = TextOverflow.Ellipsis)
            Spacer(Modifier.height(3.dp))
            Text(
                listOfNotNull(formatTime(entry.durationMs).takeIf { entry.durationMs > 0 }, entry.resolutionLabel, formatSize(entry.sizeBytes).takeIf { entry.sizeBytes > 0 })
                    .joinToString("  ·  "),
                style = MaterialTheme.typography.bodySmall,
                color = Vlc.Hint,
                maxLines = 1,
            )
            if (entry.folder.isNotEmpty()) Text(entry.folder, style = MaterialTheme.typography.bodySmall, color = Vlc.Hint, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        }
        VIconButton(R.drawable.vlc_more, "More", onClick = onMenu, size = 18.dp)
    }
}

@Composable
private fun ResolutionChip(label: String, modifier: Modifier) {
    Text(
        label,
        style = MaterialTheme.typography.labelSmall.copy(fontWeight = FontWeight.SemiBold),
        color = if (label == "4K") Vlc.OnAccent else Color.White,
        modifier = modifier.padding(6.dp).clip(RoundedCornerShape(4.dp))
            .background(if (label == "4K") Vlc.Accent else Color.Black.copy(alpha = 0.6f))
            .padding(horizontal = 5.dp, vertical = 1.dp),
    )
}

@Composable
private fun NowPlayingMark(modifier: Modifier) {
    Box(modifier.size(36.dp).clip(CircleShape).background(Vlc.Accent), contentAlignment = Alignment.Center) {
        VIcon(R.drawable.vlc_play, "Now playing", tint = Vlc.OnAccent, size = 16.dp)
    }
}

@Composable
fun LibraryTitle(title: String, meta: String) {
    Column {
        Text(title, style = MaterialTheme.typography.headlineMedium, color = Vlc.Fg)
        Text(meta, style = MaterialTheme.typography.bodyMedium, color = Vlc.Fg2)
    }
}

// ---- Music --------------------------------------------------------------------------------

private enum class MusicView(val label: String) { Songs("Songs"), Albums("Albums"), Artists("Artists"), Genres("Genres") }

data class Album(val name: String, val artist: String, val year: Int, val tracks: List<MediaEntry>)

fun albumsOf(songs: List<MediaEntry>): List<Album> =
    songs.groupBy { it.album.ifEmpty { "Unknown album" } }.map { (name, tracks) ->
        val sorted = tracks.sortedWith(compareBy<MediaEntry> { it.track.takeIf { t -> t > 0 } ?: Int.MAX_VALUE }.thenBy { it.title.lowercase() })
        val artists = tracks.map { it.artist }.distinct()
        Album(name, if (artists.size == 1) artists[0] else "Various artists", tracks.maxOf { it.year }, sorted)
    }.sortedBy { it.name.lowercase() }

@Composable
fun MusicScreen(vm: AppViewModel, padding: PaddingValues) {
    var view by rememberSaveable { mutableStateOf(MusicView.Songs) }
    val s = vm.settings
    val songs = remember(vm.songs, s.songSort) { sortSongs(vm.songs, s.songSort) }
    val albums = remember(vm.songs) { albumsOf(vm.songs) }
    val artists = remember(vm.songs) { vm.songs.groupBy { it.artist.ifEmpty { "Unknown artist" } }.toList().sortedBy { it.first.lowercase() } }
    val genres = remember(vm.songs) { vm.songs.groupBy { it.genre.ifEmpty { "Unknown genre" } }.toList().sortedBy { it.first.lowercase() } }
    val totalMs = remember(vm.songs) { vm.songs.sumOf { it.durationMs } }
    val tv = LocalTv.current

    val columns = when (view) {
        MusicView.Songs -> GridCells.Fixed(1)
        MusicView.Albums -> if (tv) GridCells.Fixed(4) else GridCells.Adaptive(150.dp)
        MusicView.Artists -> GridCells.Adaptive(104.dp)
        MusicView.Genres -> if (tv) GridCells.Fixed(4) else GridCells.Adaptive(150.dp)
    }
    LazyVerticalGrid(
        columns = columns,
        modifier = Modifier.fillMaxSize(),
        contentPadding = screenPadding(padding),
        horizontalArrangement = Arrangement.spacedBy(14.dp),
        verticalArrangement = Arrangement.spacedBy(if (view == MusicView.Songs) 4.dp else 20.dp),
    ) {
        item(span = { GridItemSpan(maxLineSpan) }, key = "header") {
            Column {
                LibraryTitle("Music", "${count(vm.songs.size, "song")} · ${count(albums.size, "album")} · ${formatTime(totalMs)}")
                Spacer(Modifier.height(16.dp))
                Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    MusicView.entries.forEach { v -> Pill(v.label, v == view, onClick = { view = v }) }
                }
                if (view == MusicView.Songs) {
                    Spacer(Modifier.height(16.dp))
                    val sort: @Composable (Modifier) -> Unit = { m ->
                        Dropdown(SONG_SORTS.map { "Sort: " + it.second }, SONG_SORTS.indexOfFirst { it.first == s.songSort }.coerceAtLeast(0), { s.songSort = SONG_SORTS[it].first }, m)
                    }
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        val button = if (tv) Modifier else Modifier.weight(1f)
                        VlcButton("Play all", { vm.play(songs) }, button, icon = R.drawable.vlc_menu_play)
                        Spacer(Modifier.width(if (tv) 12.dp else 8.dp))
                        VlcButton("Shuffle", { vm.play(songs, songs.indices.random(), shuffle = true) }, button, primary = false, icon = R.drawable.vlc_menu_shuffle)
                        if (tv) {
                            Spacer(Modifier.width(12.dp))
                            sort(Modifier.width(240.dp))
                        }
                    }
                    if (!tv) {
                        Spacer(Modifier.height(10.dp))
                        sort(Modifier.fillMaxWidth())
                    }
                    Spacer(Modifier.height(8.dp))
                }
            }
        }
        when (view) {
            MusicView.Songs -> songItems(vm, songs)
            MusicView.Albums -> items(albums, key = { "al:" + it.name }) { a ->
                AlbumSquareTile(a) { vm.navigate(Route.Album(a.name)) }
            }
            MusicView.Artists -> items(artists, key = { "ar:" + it.first }) { (artist, tracks) ->
                ArtistBubble(artist, count(tracks.size, "song")) { vm.navigate(Route.Artist(artist)) }
            }
            MusicView.Genres -> items(genres, key = { "g:" + it.first }) { (genre, tracks) ->
                GenreTile(genre, tracks) { vm.navigate(Route.Genre(genre)) }
            }
        }
    }
}

private fun LazyGridScope.songItems(vm: AppViewModel, songs: List<MediaEntry>, numbered: Boolean = false) {
    itemsIndexed(songs, key = { _, e -> "s:" + e.id }, span = { _, _ -> GridItemSpan(maxLineSpan) }) { i, e ->
        SongRow(
            e,
            current = vm.player.mediaId == e.id,
            first = i == 0,
            number = if (numbered) (e.track.takeIf { it > 0 }?.rem(1000) ?: (i + 1)) else null,
            onClick = { vm.play(songs, i) },
            onMenu = { vm.menu = MenuTarget(e) },
        )
    }
}

@Composable
fun SongRow(entry: MediaEntry, current: Boolean, first: Boolean = false, number: Int? = null, onClick: () -> Unit, onMenu: () -> Unit) {
    Row(
        Modifier
            .fillMaxWidth().rowBackground(current).rowPress(onClick, onMenu)
            .padding(horizontal = 6.dp, vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        RowBody(onClick, onMenu, first) {
        if (number != null) {
            Box(Modifier.width(34.dp), contentAlignment = Alignment.Center) {
                if (current) VIcon(R.drawable.vlc_ui_music, "Now playing", tint = Vlc.Accent, size = 18.dp)
                else Text("$number", style = MaterialTheme.typography.titleSmall, color = Vlc.Hint)
            }
        } else {
            Thumb(entry, Modifier.size(48.dp), RoundedCornerShape(6.dp)) {
                if (current) {
                    Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.55f)), contentAlignment = Alignment.Center) {
                        VIcon(R.drawable.vlc_ui_music, "Now playing", tint = Vlc.Accent, size = 20.dp)
                    }
                }
            }
        }
        Spacer(Modifier.width(14.dp))
        Column(Modifier.weight(1f)) {
            Text(entry.title, style = MaterialTheme.typography.titleSmall, color = if (current) Vlc.Accent else Vlc.Fg, maxLines = 1, overflow = TextOverflow.Ellipsis)
            Text(
                listOf(entry.artist, entry.album).filter { it.isNotEmpty() }.joinToString(" · "),
                style = MaterialTheme.typography.bodySmall,
                color = Vlc.Fg2,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        Spacer(Modifier.width(10.dp))
        Text(formatTime(entry.durationMs), style = MaterialTheme.typography.labelMedium, color = Vlc.Hint)
        }
        VIconButton(R.drawable.vlc_more, "More", onClick = onMenu, size = 18.dp)
    }
}

@Composable
private fun AlbumSquareTile(album: Album, onClick: () -> Unit) {
    val focus = rememberFocusFrame()
    Column(Modifier.tvItem(focus).clickableNoRipple(onClick)) {
        Thumb(album.tracks.first(), Modifier.tvRing(focus, 10.dp).fillMaxWidth().aspectRatio(1f), RoundedCornerShape(10.dp))
        Spacer(Modifier.height(8.dp))
        Text(album.name, style = MaterialTheme.typography.titleSmall, color = Vlc.Fg, maxLines = 1, overflow = TextOverflow.Ellipsis)
        Text("${album.artist} · ${count(album.tracks.size, "song")}", style = MaterialTheme.typography.bodySmall, color = Vlc.Fg2, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

@Composable
private fun ArtistBubble(artist: String, meta: String, onClick: () -> Unit) {
    val focus = rememberFocusFrame()
    Column(Modifier.tvItem(focus).clickableNoRipple(onClick), horizontalAlignment = Alignment.CenterHorizontally) {
        Box(Modifier.tvRing(focus, 200.dp).fillMaxWidth().aspectRatio(1f).clip(CircleShape).background(placeholderBrush(artist)), contentAlignment = Alignment.Center) {
            Text(initials(artist), style = MaterialTheme.typography.headlineMedium, color = Color.White.copy(alpha = 0.85f))
        }
        Spacer(Modifier.height(10.dp))
        Text(artist, style = MaterialTheme.typography.titleSmall, color = Vlc.Fg, maxLines = 1, overflow = TextOverflow.Ellipsis, textAlign = TextAlign.Center)
        Text(meta, style = MaterialTheme.typography.bodySmall, color = Vlc.Hint)
    }
}

/** Genres as colour fields with the name set large: a shelf of labels, not more album art. */
@Composable
private fun GenreTile(genre: String, tracks: List<MediaEntry>, onClick: () -> Unit) {
    Box(
        Modifier.fillMaxWidth().aspectRatio(1.6f).tvFocus(10.dp).clip(RoundedCornerShape(10.dp)).background(placeholderBrush(genre + "genre")).clickableNoRipple(onClick)
            .padding(14.dp),
    ) {
        VIcon(R.drawable.vlc_ui_genre, null, Modifier.align(Alignment.TopEnd), tint = Color.White.copy(alpha = 0.35f), size = 26.dp)
        Column(Modifier.align(Alignment.BottomStart)) {
            Text(genre, style = MaterialTheme.typography.titleMedium.copy(fontWeight = FontWeight.SemiBold), color = Color.White, maxLines = 2, overflow = TextOverflow.Ellipsis)
            Text(count(tracks.size, "song"), style = MaterialTheme.typography.bodySmall, color = Color.White.copy(alpha = 0.7f))
        }
    }
}

private fun initials(name: String): String =
    name.split(' ', '-', '_').filter { it.isNotBlank() }.take(2).joinToString("") { it.first().uppercase() }.ifEmpty { "?" }

// ---- Album / artist / genre ---------------------------------------------------------------

@Composable
private fun DetailHeader(art: @Composable () -> Unit, kicker: String, title: String, meta: String, onPlay: () -> Unit, onShuffle: () -> Unit, onAdd: () -> Unit) {
    Column {
        Row(verticalAlignment = Alignment.Bottom) {
            art()
            Spacer(Modifier.width(16.dp))
            Column(Modifier.weight(1f)) {
                Text(kicker.uppercase(), style = MaterialTheme.typography.labelSmall, color = Vlc.Accent)
                Spacer(Modifier.height(4.dp))
                Text(title, style = MaterialTheme.typography.headlineSmall, color = Vlc.Fg, maxLines = 3, overflow = TextOverflow.Ellipsis)
                Spacer(Modifier.height(4.dp))
                Text(meta, style = MaterialTheme.typography.bodySmall, color = Vlc.Fg2)
            }
        }
        Spacer(Modifier.height(18.dp))
        Row(verticalAlignment = Alignment.CenterVertically) {
            VlcButton("Play", onPlay, Modifier.weight(1f), icon = R.drawable.vlc_menu_play, first = true)
            Spacer(Modifier.width(8.dp))
            VlcButton("Shuffle", onShuffle, Modifier.weight(1f), primary = false, icon = R.drawable.vlc_menu_shuffle)
            Spacer(Modifier.width(4.dp))
            VIconButton(R.drawable.vlc_menu_add, "Add to playlist", onClick = onAdd)
        }
        Spacer(Modifier.height(12.dp))
    }
}

@Composable
private fun TrackListScreen(
    vm: AppViewModel,
    padding: PaddingValues,
    tracks: List<MediaEntry>,
    numbered: Boolean,
    header: @Composable () -> Unit,
    extra: LazyGridScope.() -> Unit = {},
) {
    LazyVerticalGrid(
        columns = GridCells.Fixed(1),
        modifier = Modifier.fillMaxSize(),
        contentPadding = screenPadding(padding),
        verticalArrangement = Arrangement.spacedBy(4.dp),
    ) {
        item(key = "header") { header() }
        extra()
        songItems(vm, tracks, numbered)
    }
}

@Composable
fun AlbumScreen(vm: AppViewModel, name: String, padding: PaddingValues) {
    val album = remember(vm.songs, name) { albumsOf(vm.songs).firstOrNull { it.name == name } }
    if (album == null) return Missing(padding, "This album is no longer in your library.")
    val tracks = album.tracks
    TrackListScreen(vm, padding, tracks, numbered = true, header = {
        DetailHeader(
            art = { Thumb(tracks.first(), Modifier.size(132.dp), RoundedCornerShape(10.dp)) },
            kicker = "Album",
            title = album.name,
            meta = listOfNotNull(album.artist, album.year.takeIf { it > 0 }?.toString(), count(tracks.size, "song"), formatTime(tracks.sumOf { it.durationMs }))
                .joinToString(" · "),
            onPlay = { vm.play(tracks) },
            onShuffle = { vm.play(tracks, tracks.indices.random(), shuffle = true) },
            onAdd = { vm.addToPlaylist = tracks.map { it.toRef() } },
        )
    })
}

@Composable
fun ArtistScreen(vm: AppViewModel, name: String, padding: PaddingValues) {
    val tracks = remember(vm.songs, name) {
        vm.songs.filter { it.artist.ifEmpty { "Unknown artist" } == name }.sortedWith(compareBy<MediaEntry> { it.album.lowercase() }.thenBy { it.track })
    }
    if (tracks.isEmpty()) return Missing(padding, "No songs by this artist are left in your library.")
    val albums = remember(tracks) { albumsOf(tracks) }
    TrackListScreen(vm, padding, tracks, numbered = false, header = {
        DetailHeader(
            art = {
                Box(Modifier.size(120.dp).clip(CircleShape).background(placeholderBrush(name)), contentAlignment = Alignment.Center) {
                    Text(initials(name), style = MaterialTheme.typography.headlineLarge, color = Color.White.copy(alpha = 0.85f))
                }
            },
            kicker = "Artist",
            title = name,
            meta = "${count(albums.size, "album")} · ${count(tracks.size, "song")}",
            onPlay = { vm.play(tracks) },
            onShuffle = { vm.play(tracks, tracks.indices.random(), shuffle = true) },
            onAdd = { vm.addToPlaylist = tracks.map { it.toRef() } },
        )
    }, extra = {
        if (albums.size > 1) item(key = "albums") {
            Column {
                Text("Albums", style = MaterialTheme.typography.titleMedium, color = Vlc.Fg)
                Spacer(Modifier.height(12.dp))
                LazyRow(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    items(albums, key = { it.name }) { a ->
                        AlbumSquare(a.tracks.first(), a.name, a.year.takeIf { it > 0 }?.toString() ?: count(a.tracks.size, "song"), side = 112) {
                            vm.navigate(Route.Album(a.name))
                        }
                    }
                }
                Spacer(Modifier.height(18.dp))
                Text("Songs", style = MaterialTheme.typography.titleMedium, color = Vlc.Fg)
                Spacer(Modifier.height(6.dp))
            }
        }
    })
}

@Composable
fun GenreScreen(vm: AppViewModel, name: String, padding: PaddingValues) {
    val tracks = remember(vm.songs, name) { sortSongs(vm.songs.filter { it.genre.ifEmpty { "Unknown genre" } == name }, "ArtistAsc") }
    if (tracks.isEmpty()) return Missing(padding, "No songs in this genre are left in your library.")
    TrackListScreen(vm, padding, tracks, numbered = false, header = {
        DetailHeader(
            art = {
                Box(Modifier.size(120.dp).clip(RoundedCornerShape(10.dp)).background(placeholderBrush(name + "genre")), contentAlignment = Alignment.Center) {
                    VIcon(R.drawable.vlc_ui_genre, null, tint = Color.White.copy(alpha = 0.8f), size = 42.dp)
                }
            },
            kicker = "Genre",
            title = name,
            meta = "${count(tracks.size, "song")} · ${count(tracks.map { it.artist }.distinct().size, "artist")}",
            onPlay = { vm.play(tracks) },
            onShuffle = { vm.play(tracks, tracks.indices.random(), shuffle = true) },
            onAdd = { vm.addToPlaylist = tracks.map { it.toRef() } },
        )
    })
}

@Composable
fun Missing(padding: PaddingValues, text: String) {
    Box(Modifier.fillMaxSize().padding(padding).padding(32.dp), contentAlignment = Alignment.Center) {
        Text(text, style = MaterialTheme.typography.bodyMedium, color = Vlc.Hint, textAlign = TextAlign.Center)
    }
}

