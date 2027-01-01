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
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.fcglitches.vlcredesign.AppViewModel
import com.fcglitches.vlcredesign.MenuTarget
import com.fcglitches.vlcredesign.R
import com.fcglitches.vlcredesign.Route
import com.fcglitches.vlcredesign.Tab
import com.fcglitches.vlcredesign.data.Playlist
import com.fcglitches.vlcredesign.library.MediaEntry
import com.fcglitches.vlcredesign.playback.ResumeStore

private const val NEW_WINDOW_SEC = 7 * 24 * 3600L

@Composable
fun HomeScreen(vm: AppViewModel, padding: PaddingValues, needsAccess: Boolean, onAllowAccess: () -> Unit, onOpenFile: (() -> Unit)?) {
    val watching = remember(vm.resumeEntries, vm.videos, vm.missing) {
        vm.resumeEntries.filter { it.id !in vm.missing }.mapNotNull { r -> vm.entry(r.id)?.takeIf { it.isVideo }?.let { it to r } }
    }
    val listening = remember(vm.resumeEntries, vm.songs, vm.missing) {
        vm.resumeEntries.filter { it.id !in vm.missing }.mapNotNull { r -> vm.entry(r.id)?.takeIf { !it.isVideo }?.let { it to r } }
    }
    val history = vm.userData.history
    val recentlyPlayed = remember(history, vm.videos, vm.songs, vm.missing) { history.filter { it.ref.id !in vm.missing }.take(16).map { vm.resolve(it.ref) } }
    val favorites = vm.userData.favorites
    val playlists = vm.userData.playlists
    val recentVideos = remember(vm.videos) { vm.videos.sortedByDescending { it.dateAddedSec }.take(12) }
    val recentSongs = remember(vm.songs) { vm.songs.sortedByDescending { it.dateAddedSec }.take(12) }
    val nowSec = remember { System.currentTimeMillis() / 1000 }
    val menu = { e: MediaEntry -> vm.menu = MenuTarget(e) }

    val nothing = watching.isEmpty() && listening.isEmpty() && recentlyPlayed.isEmpty() && favorites.isEmpty() &&
        playlists.isEmpty() && recentVideos.isEmpty() && recentSongs.isEmpty()
    if (nothing && (needsAccess || vm.libraryLoaded)) {
        EmptyLibrary(padding, needsAccess, onAllowAccess, onOpenFile)
        return
    }

    // Rows that arrive one by one would leave focus on a tile that has meanwhile moved off the screen.
    if (LocalTv.current && !needsAccess && !vm.libraryLoaded) return

    // A resume row appearing above the fold would otherwise keep the old anchor and land half off-screen.
    val listState = rememberSaveable(watching.isNotEmpty(), listening.isNotEmpty(), saver = LazyListState.Saver) {
        LazyListState()
    }

    LazyColumn(
        Modifier.fillMaxSize(),
        state = listState,
        contentPadding = PaddingValues(top = padding.calculateTopPadding() + 8.dp, bottom = padding.calculateBottomPadding() + 24.dp),
        verticalArrangement = Arrangement.spacedBy(30.dp),
    ) {
        if (needsAccess) {
            item(key = "access") { AccessBanner(onAllowAccess) }
        }

        watching.firstOrNull()?.let { (entry, resume) ->
            item(key = "hero") {
                Column {
                    SectionHeader("Continue watching")
                    Spacer(Modifier.height(14.dp))
                    ResumeHero(entry, resume, onPlay = { vm.play(listOf(entry)) }, onMenu = { menu(entry) })
                    if (watching.size > 1) {
                        Spacer(Modifier.height(16.dp))
                        LazyRow(contentPadding = sidePadding(), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                            items(watching.drop(1), key = { it.first.id }) { (e, r) ->
                                ResumeTile(e, r, onPlay = { vm.play(listOf(e)) }, onMenu = { menu(e) })
                            }
                        }
                    }
                }
            }
        }

        if (listening.isNotEmpty()) {
            item(key = "listening") {
                Column {
                    SectionHeader("Continue listening")
                    Spacer(Modifier.height(14.dp))
                    LazyRow(contentPadding = sidePadding(), horizontalArrangement = Arrangement.spacedBy(14.dp)) {
                        items(listening, key = { it.first.id }) { (e, r) ->
                            ListeningTile(
                                e, r,
                                playing = vm.player.mediaId == e.id && vm.player.isPlaying,
                                first = e == listening.first().first,
                                onPlay = {
                                    val queue = vm.songs.filter { it.album == e.album && e.album.isNotEmpty() }.ifEmpty { listOf(e) }
                                    vm.play(queue, queue.indexOf(e).coerceAtLeast(0))
                                },
                                onMenu = { menu(e) },
                            )
                        }
                    }
                }
            }
        }

        if (recentlyPlayed.isNotEmpty()) {
            item(key = "played") {
                Column {
                    SectionHeader("Recently played") { SeeAll("History") { vm.navigate(Route.History) } }
                    Spacer(Modifier.height(14.dp))
                    LazyRow(contentPadding = sidePadding(), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        items(recentlyPlayed, key = { "p" + it.id }) { e ->
                            PlayedTile(e, playing = vm.player.mediaId == e.id, resume = vm.resumeFor(e.id), first = e == recentlyPlayed.first(), onPlay = { vm.play(listOf(e)) }) {
                                vm.menu = MenuTarget(e, fromHistory = true)
                            }
                        }
                    }
                }
            }
        }

        if (recentVideos.isNotEmpty()) {
            item(key = "recent") {
                Column {
                    SectionHeader("Recently added") { SeeAll("All videos") { vm.selectTab(Tab.Videos) } }
                    Spacer(Modifier.height(14.dp))
                    LazyRow(contentPadding = sidePadding(), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        items(recentVideos, key = { it.id }) { e ->
                            RecentTile(
                                e,
                                isNew = nowSec - e.dateAddedSec < NEW_WINDOW_SEC,
                                watched = e.id in vm.userData.watched,
                                resume = vm.resumeFor(e.id),
                                first = e == recentVideos.first(),
                                onPlay = { vm.play(recentVideos, recentVideos.indexOf(e)) },
                                onMenu = { menu(e) },
                            )
                        }
                    }
                }
            }
        }

        if (favorites.isNotEmpty()) {
            item(key = "favorites") {
                val entries = remember(favorites, vm.videos, vm.songs) { favorites.map(vm::resolve) }
                Column {
                    SectionHeader("Favorites") { SeeAll("See all") { vm.navigate(Route.Favorites) } }
                    Spacer(Modifier.height(14.dp))
                    LazyRow(contentPadding = sidePadding(), horizontalArrangement = Arrangement.spacedBy(14.dp)) {
                        items(entries, key = { "f" + it.id }) { e ->
                            AlbumSquare(
                                e, e.title, if (e.isVideo) e.folder else e.artist, side = 120,
                                badge = R.drawable.vlc_ui_favorite_active,
                                onLongClick = { menu(e) },
                            ) { vm.play(entries, entries.indexOf(e)) }
                        }
                    }
                }
            }
        }

        if (playlists.isNotEmpty()) {
            item(key = "playlists") {
                Column {
                    SectionHeader("Playlists") { SeeAll("All playlists") { vm.selectTab(Tab.Playlists) } }
                    Spacer(Modifier.height(14.dp))
                    LazyRow(contentPadding = sidePadding(), horizontalArrangement = Arrangement.spacedBy(14.dp)) {
                        items(playlists, key = { it.id }) { p ->
                            PlaylistCover(vm, p, side = 120) { vm.navigate(Route.PlaylistDetail(p.id)) }
                        }
                    }
                }
            }
        }

        if (recentSongs.isNotEmpty()) {
            item(key = "newmusic") {
                Column {
                    SectionHeader("New music") { SeeAll("All music") { vm.selectTab(Tab.Music) } }
                    Spacer(Modifier.height(14.dp))
                    LazyRow(contentPadding = sidePadding(), horizontalArrangement = Arrangement.spacedBy(14.dp)) {
                        items(recentSongs, key = { it.id }) { e ->
                            AlbumSquare(e, title = e.title, subtitle = e.artist, side = 128, first = e == recentSongs.first(), onLongClick = { menu(e) }) {
                                vm.play(recentSongs, recentSongs.indexOf(e))
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun AccessBanner(onAllowAccess: () -> Unit) {
    Row(
        Modifier.padding(sidePadding()).fillMaxWidth().tvFocus(10.dp, 1.01f, first = true).clip(RoundedCornerShape(10.dp)).background(Vlc.AccentDeep)
            .clickableNoRipple(onAllowAccess).padding(16.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        VIcon(R.drawable.vlc_menu_folder, null, size = 26.dp)
        Spacer(Modifier.width(14.dp))
        Column(Modifier.weight(1f)) {
            Text("Your library is hidden", style = MaterialTheme.typography.titleSmall, color = Vlc.Fg)
            Text("Allow access to show videos and music from this device.", style = MaterialTheme.typography.bodySmall, color = Vlc.Fg2)
        }
        Spacer(Modifier.width(10.dp))
        Text("Allow", style = MaterialTheme.typography.labelLarge, color = Vlc.Accent)
    }
}

@Composable
fun SeeAll(label: String, onClick: () -> Unit) {
    Text(
        label,
        style = MaterialTheme.typography.labelLarge,
        color = Vlc.Accent,
        modifier = Modifier.tvFocus(6.dp).clip(RoundedCornerShape(6.dp)).clickableNoRipple(onClick).padding(horizontal = 8.dp, vertical = 4.dp),
    )
}

/** The most recent unfinished video, shown big with how much is left and a play button. */
@Composable
private fun ResumeHero(entry: MediaEntry, resume: ResumeStore.Entry, onPlay: () -> Unit, onMenu: () -> Unit) {
    val tv = LocalTv.current
    Thumb(
        entry,
        Modifier.padding(sidePadding()).fillMaxWidth()
            // A full-width 16:9 frame would fill a television screen on its own.
            .then(if (tv) Modifier.height(224.dp) else Modifier.aspectRatio(16f / 9f))
            .tvFocus(14.dp, 1.01f, first = true).pressable(onPlay, onMenu),
        RoundedCornerShape(14.dp),
    ) {
        Box(
            Modifier.fillMaxSize().background(
                Brush.verticalGradient(0.2f to Color.Transparent, 0.6f to Color.Black.copy(alpha = 0.5f), 1f to Color.Black.copy(alpha = 0.85f))
            )
        )
        Row(
            Modifier.align(Alignment.BottomStart).fillMaxWidth().padding(start = 18.dp, end = 14.dp, bottom = 18.dp),
            verticalAlignment = Alignment.Bottom,
        ) {
            Column(Modifier.weight(1f)) {
                Text(
                    "${formatTime(resume.positionMs)}  ·  ${formatLeft(resume.remainingMs)}".uppercase(),
                    style = MaterialTheme.typography.labelSmall,
                    // Not accent: that disappears on a bright picture.
                    color = Color.White.copy(alpha = 0.85f),
                )
                Spacer(Modifier.height(4.dp))
                Text(entry.title, style = MaterialTheme.typography.titleLarge, color = Color.White, maxLines = 2, overflow = TextOverflow.Ellipsis)
                Spacer(Modifier.height(10.dp))
                Box(Modifier.fillMaxWidth(0.85f).height(4.dp).clip(RoundedCornerShape(2.dp)).background(Color.White.copy(alpha = 0.22f))) {
                    Box(Modifier.fillMaxWidth(resume.progress).height(4.dp).background(Vlc.Accent))
                }
            }
            Spacer(Modifier.width(12.dp))
            PlayPill(playing = false, onClick = onPlay.takeIf { !tv }, height = 44.dp)
        }
    }
}

@Composable
private fun ResumeTile(entry: MediaEntry, resume: ResumeStore.Entry, onPlay: () -> Unit, onMenu: () -> Unit) {
    val focus = rememberFocusFrame()
    Column(Modifier.width(200.dp).tvItem(focus).pressable(onPlay, onMenu)) {
        Thumb(entry, Modifier.tvRing(focus, 10.dp).fillMaxWidth().aspectRatio(16f / 9f), RoundedCornerShape(10.dp)) {
            WatchProgress(resume.progress)
        }
        Spacer(Modifier.height(8.dp))
        Text(entry.title, style = MaterialTheme.typography.titleSmall, color = Vlc.Fg, maxLines = 1, overflow = TextOverflow.Ellipsis)
        Text(formatLeft(resume.remainingMs), style = MaterialTheme.typography.bodySmall, color = Vlc.Fg2)
    }
}

/** Album art with a progress ring badge: listening progress reads at a glance without a bar. */
@Composable
private fun ListeningTile(entry: MediaEntry, resume: ResumeStore.Entry, playing: Boolean, first: Boolean, onPlay: () -> Unit, onMenu: () -> Unit) {
    val focus = rememberFocusFrame()
    Column(Modifier.width(132.dp).tvItem(focus, first = first).pressable(onPlay, onMenu)) {
        Thumb(entry, Modifier.tvRing(focus, 12.dp).size(132.dp), RoundedCornerShape(12.dp)) {
            Box(
                Modifier.align(Alignment.BottomEnd).padding(8.dp).size(40.dp).clip(CircleShape).background(Color.Black.copy(alpha = 0.72f)),
                contentAlignment = Alignment.Center,
            ) {
                CircularProgressIndicator(
                    progress = { resume.progress },
                    modifier = Modifier.size(34.dp),
                    color = Vlc.Accent,
                    trackColor = Color.White.copy(alpha = 0.18f),
                    strokeWidth = 3.dp,
                    strokeCap = StrokeCap.Round,
                    gapSize = 0.dp,
                )
                VIcon(if (playing) R.drawable.vlc_ui_music else R.drawable.vlc_play, null, tint = Color.White, size = 16.dp)
            }
        }
        Spacer(Modifier.height(8.dp))
        Text(entry.title, style = MaterialTheme.typography.titleSmall, color = if (playing) Vlc.Accent else Vlc.Fg, maxLines = 1, overflow = TextOverflow.Ellipsis)
        Text(entry.artist, style = MaterialTheme.typography.bodySmall, color = Vlc.Fg2, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

/** History entry: video frame for videos, square art for songs and streams, so the row reads by type. */
@Composable
private fun PlayedTile(entry: MediaEntry, playing: Boolean, resume: ResumeStore.Entry?, first: Boolean, onPlay: () -> Unit, onMenu: () -> Unit) {
    val video = entry.isVideo
    val focus = rememberFocusFrame()
    Column(Modifier.width(if (video) 168.dp else 104.dp).tvItem(focus, first = first).pressable(onPlay, onMenu)) {
        Thumb(
            entry,
            Modifier.tvRing(focus, 10.dp).then(if (video) Modifier.fillMaxWidth().aspectRatio(16f / 9f) else Modifier.size(104.dp, 94.5.dp)),
            RoundedCornerShape(10.dp),
        ) {
            if (entry.isStream) {
                VIcon(R.drawable.vlc_menu_streaming, null, Modifier.align(Alignment.TopStart).padding(6.dp), tint = Vlc.Accent, size = 16.dp)
            }
            resume?.let { WatchProgress(it.progress) }
        }
        Spacer(Modifier.height(8.dp))
        Text(entry.title, style = MaterialTheme.typography.titleSmall, color = if (playing) Vlc.Accent else Vlc.Fg, maxLines = 1, overflow = TextOverflow.Ellipsis)
        Text(
            if (video) entry.folder.ifEmpty { "Video" } else entry.artist.ifEmpty { entry.subtitle.ifEmpty { "Audio" } },
            style = MaterialTheme.typography.bodySmall, color = Vlc.Fg2, maxLines = 1, overflow = TextOverflow.Ellipsis,
        )
    }
}

@Composable
private fun RecentTile(entry: MediaEntry, isNew: Boolean, watched: Boolean, resume: ResumeStore.Entry?, first: Boolean, onPlay: () -> Unit, onMenu: () -> Unit) {
    val focus = rememberFocusFrame()
    Column(Modifier.width(168.dp).tvItem(focus, first = first).pressable(onPlay, onMenu)) {
        Thumb(entry, Modifier.tvRing(focus, 10.dp).fillMaxWidth().aspectRatio(16f / 9f), RoundedCornerShape(10.dp)) {
            if (isNew && !watched) {
                Text(
                    "NEW",
                    style = MaterialTheme.typography.labelSmall,
                    color = Vlc.OnAccent,
                    modifier = Modifier.align(Alignment.TopStart).padding(6.dp)
                        .clip(RoundedCornerShape(4.dp)).background(Vlc.Accent).padding(horizontal = 6.dp, vertical = 2.dp),
                )
            }
            if (entry.durationMs > 0) DurationBadge(formatTime(entry.durationMs))
            when {
                watched -> WatchProgress(1f)
                resume != null -> WatchProgress(resume.progress)
            }
        }
        Spacer(Modifier.height(8.dp))
        Text(entry.title, style = MaterialTheme.typography.titleSmall, color = if (watched) Vlc.Hint else Vlc.Fg, maxLines = 1, overflow = TextOverflow.Ellipsis)
        Text(entry.folder, style = MaterialTheme.typography.bodySmall, color = Vlc.Fg2, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

@Composable
fun AlbumSquare(
    entry: MediaEntry?,
    title: String,
    subtitle: String,
    side: Int,
    modifier: Modifier = Modifier,
    badge: Int? = null,
    first: Boolean = false,
    onLongClick: (() -> Unit)? = null,
    onClick: () -> Unit,
) {
    val focus = rememberFocusFrame()
    Column(modifier.width(side.dp).tvItem(focus, first = first).pressable(onClick, onLongClick)) {
        Thumb(entry, Modifier.tvRing(focus, 10.dp).size(side.dp), RoundedCornerShape(10.dp)) {
            if (badge != null) VIcon(badge, null, Modifier.align(Alignment.TopEnd).padding(7.dp), size = 16.dp)
        }
        Spacer(Modifier.height(8.dp))
        Text(title, style = MaterialTheme.typography.titleSmall, color = Vlc.Fg, maxLines = 1, overflow = TextOverflow.Ellipsis)
        Text(subtitle, style = MaterialTheme.typography.bodySmall, color = Vlc.Fg2, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

/** Playlist art: a 2×2 mosaic of its first items, or the playlist glyph on amber when empty. */
@Composable
fun PlaylistCover(vm: AppViewModel, playlist: Playlist, side: Int, modifier: Modifier = Modifier, onLongClick: (() -> Unit)? = null, onClick: () -> Unit) {
    val focus = rememberFocusFrame()
    Column(modifier.width(side.dp).tvItem(focus).pressable(onClick, onLongClick)) {
        PlaylistMosaic(vm, playlist, Modifier.tvRing(focus, 10.dp).size(side.dp))
        Spacer(Modifier.height(8.dp))
        Text(playlist.name, style = MaterialTheme.typography.titleSmall, color = Vlc.Fg, maxLines = 1, overflow = TextOverflow.Ellipsis)
        Text(
            if (playlist.items.size == 1) "1 item" else "${playlist.items.size} items",
            style = MaterialTheme.typography.bodySmall, color = Vlc.Fg2,
        )
    }
}

@Composable
fun PlaylistMosaic(vm: AppViewModel, playlist: Playlist, modifier: Modifier) {
    val firsts = remember(playlist.items) { playlist.items.take(4).map(vm::resolve) }
    Box(modifier.clip(RoundedCornerShape(10.dp)).background(Vlc.Raised)) {
        when {
            firsts.isEmpty() -> Box(Modifier.fillMaxSize().background(Vlc.AccentDeep), contentAlignment = Alignment.Center) {
                VIcon(R.drawable.vlc_menu_playlist, null, size = 34.dp)
            }
            firsts.size < 4 -> Thumb(firsts[0], Modifier.fillMaxSize(), RoundedCornerShape(0.dp))
            else -> Column(Modifier.fillMaxSize()) {
                for (r in 0..1) Row(Modifier.weight(1f)) {
                    for (c in 0..1) Thumb(firsts[r * 2 + c], Modifier.weight(1f).fillMaxSize(), RoundedCornerShape(0.dp))
                }
            }
        }
    }
}
