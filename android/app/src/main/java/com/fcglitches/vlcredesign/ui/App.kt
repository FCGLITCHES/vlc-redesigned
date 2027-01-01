package com.fcglitches.vlcredesign.ui

import android.Manifest
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.provider.Settings as AndroidSettings
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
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
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import androidx.lifecycle.compose.LifecycleResumeEffect
import com.fcglitches.vlcredesign.AppViewModel
import com.fcglitches.vlcredesign.R
import com.fcglitches.vlcredesign.Route
import com.fcglitches.vlcredesign.Tab
import kotlinx.coroutines.delay

private fun mediaPermissions(): Array<String> = when {
    Build.VERSION.SDK_INT >= 33 -> arrayOf(
        Manifest.permission.READ_MEDIA_VIDEO,
        Manifest.permission.READ_MEDIA_AUDIO,
        Manifest.permission.POST_NOTIFICATIONS,
    )
    else -> arrayOf(Manifest.permission.READ_EXTERNAL_STORAGE)
}

private fun hasMediaPermission(context: Context): Boolean {
    val needed = if (Build.VERSION.SDK_INT >= 33) {
        listOf(Manifest.permission.READ_MEDIA_VIDEO, Manifest.permission.READ_MEDIA_AUDIO)
    } else {
        listOf(Manifest.permission.READ_EXTERNAL_STORAGE)
    }
    return needed.any { ContextCompat.checkSelfPermission(context, it) == PackageManager.PERMISSION_GRANTED }
}

private fun Tab.icon(active: Boolean): Int = when (this) {
    Tab.Home -> if (active) R.drawable.vlc_ui_home_active else R.drawable.vlc_ui_home
    Tab.Videos -> if (active) R.drawable.vlc_ui_videos_active else R.drawable.vlc_ui_videos
    Tab.Music -> if (active) R.drawable.vlc_ui_songs_active else R.drawable.vlc_ui_songs
    Tab.Playlists -> if (active) R.drawable.vlc_ui_playlist_rail_active else R.drawable.vlc_ui_playlist_rail
    Tab.Network -> if (active) R.drawable.vlc_ui_network_active else R.drawable.vlc_ui_network
}

@Composable
fun App(vm: AppViewModel) {
    val context = LocalContext.current
    val ps = vm.player
    var askedOnce by rememberSaveable { mutableStateOf(false) }

    val permissionLauncher = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
        vm.onPermission(hasMediaPermission(context))
    }
    val openDocument = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        if (uri != null) {
            runCatching { context.contentResolver.takePersistableUriPermission(uri, Intent.FLAG_GRANT_READ_URI_PERMISSION) }
            vm.playExternal(uri, null)
        }
    }
    val openFile = { openDocument.launch(arrayOf("video/*", "audio/*")) }
    val allowAccess = {
        if (askedOnce && !hasMediaPermission(context)) {
            // Denied twice: Android stops showing the prompt, so send them to the app's settings page.
            context.startActivity(
                Intent(AndroidSettings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", context.packageName, null))
            )
        } else {
            askedOnce = true
            permissionLauncher.launch(mediaPermissions())
        }
    }

    LaunchedEffect(Unit) {
        if (!hasMediaPermission(context)) {
            askedOnce = true
            permissionLauncher.launch(mediaPermissions())
        }
    }
    // Loads the library, and picks up files added (or access granted in system settings) while away.
    LifecycleResumeEffect(Unit) {
        if (hasMediaPermission(context)) vm.onPermission(true)
        onPauseOrDispose { }
    }
    // Position has no change events, so poll it while something is loaded.
    LaunchedEffect(ps.hasMedia, ps.isPlaying) {
        while (ps.hasMedia) {
            ps.tick()
            delay(if (ps.isPlaying) 250 else 1000)
        }
    }

    if (vm.inPip) {
        Box(Modifier.fillMaxSize().background(Color.Black)) { PlayerScreen(vm, onClose = {}) }
        return
    }

    val canGoBack = vm.stack.isNotEmpty() || vm.tab != Tab.Home || vm.videoFolder.isNotEmpty()
    BackHandler(enabled = !vm.playerOpen && canGoBack) { vm.back() }

    Box(Modifier.fillMaxSize().background(Vlc.Bg)) {
        Scaffold(
            containerColor = Vlc.Bg,
            topBar = { TopBar(vm, onOpenFile = openFile) },
            bottomBar = {
                Column(Modifier.background(Vlc.Surface)) {
                    AnimatedVisibility(ps.hasMedia && !vm.playerOpen) {
                        MiniPlayer(vm, onOpen = { vm.playerOpen = true })
                    }
                    BottomNav(vm.tab, vm::selectTab)
                }
            },
        ) { padding ->
            val route = vm.stack.lastOrNull()
            val libraryEmpty = !vm.hasPermission || (vm.libraryLoaded && vm.videos.isEmpty() && vm.songs.isEmpty())
            when {
                route != null -> RouteScreen(vm, route, padding)
                libraryEmpty && vm.tab in setOf(Tab.Videos, Tab.Music) -> EmptyLibrary(
                    padding = padding,
                    needsAccess = !vm.hasPermission,
                    onAllowAccess = allowAccess,
                    onOpenFile = openFile,
                )
                else -> when (vm.tab) {
                    Tab.Home -> HomeScreen(vm, padding, needsAccess = !vm.hasPermission, onAllowAccess = allowAccess, onOpenFile = openFile)
                    Tab.Videos -> VideosScreen(vm, padding)
                    Tab.Music -> MusicScreen(vm, padding)
                    Tab.Playlists -> PlaylistsScreen(vm, padding)
                    Tab.Network -> NetworkScreen(vm, padding)
                }
            }
        }

        AnimatedVisibility(
            visible = vm.playerOpen && ps.hasMedia,
            enter = slideInVertically { it / 3 } + fadeIn(),
            exit = slideOutVertically { it / 3 } + fadeOut(),
        ) {
            PlayerScreen(vm, onClose = { vm.playerOpen = false })
        }

        vm.menu?.let { MediaMenu(vm, it) }
        vm.properties?.let { PropertiesSheet(vm, it) }
        vm.addToPlaylist?.let { AddToPlaylistDialog(vm, it) }
        if (vm.showStreamDialog) StreamDialog(vm)
        AppToast(vm, Modifier.align(Alignment.BottomCenter))
    }
}

@Composable
private fun RouteScreen(vm: AppViewModel, route: Route, padding: PaddingValues) {
    when (route) {
        is Route.Album -> AlbumScreen(vm, route.name, padding)
        is Route.Artist -> ArtistScreen(vm, route.name, padding)
        is Route.Genre -> GenreScreen(vm, route.name, padding)
        is Route.PlaylistDetail -> PlaylistDetailScreen(vm, route.id, padding)
        Route.Favorites -> FavoritesScreen(vm, padding)
        is Route.Podcast -> PodcastScreen(vm, route.url, padding)
        Route.History -> HistoryScreen(vm, padding)
        Route.Search -> SearchScreen(vm, padding)
        Route.Settings -> SettingsScreen(vm, padding)
    }
}

private fun routeTitle(vm: AppViewModel, route: Route): String = when (route) {
    is Route.Album -> route.name
    is Route.Artist -> route.name
    is Route.Genre -> route.name
    is Route.PlaylistDetail -> vm.userData.playlist(route.id)?.name ?: "Playlist"
    Route.Favorites -> "Favorites"
    is Route.Podcast -> vm.userData.podcasts.firstOrNull { it.url == route.url }?.title ?: vm.feeds[route.url]?.podcast?.title ?: "Podcast"
    Route.History -> "History"
    Route.Search -> "Search"
    Route.Settings -> "Settings"
}

@Composable
private fun TopBar(vm: AppViewModel, onOpenFile: () -> Unit) {
    val route = vm.stack.lastOrNull()
    var menuOpen by remember { mutableStateOf(false) }
    Row(
        Modifier
            .fillMaxWidth()
            .background(Vlc.Bg)
            .statusBarsPadding()
            .padding(start = if (route == null) 18.dp else 6.dp, end = 6.dp, top = 4.dp, bottom = 4.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        if (route != null) {
            VIconButton(R.drawable.vlc_ui_arrow_left, "Back", onClick = { vm.back() })
            Spacer(Modifier.width(4.dp))
            Text(
                routeTitle(vm, route),
                style = MaterialTheme.typography.titleMedium,
                color = Vlc.Fg,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.weight(1f),
            )
        } else {
            VIcon(R.drawable.vlc_logo, null, size = 26.dp)
            Spacer(Modifier.width(10.dp))
            Text("VLC", style = MaterialTheme.typography.titleLarge, color = Vlc.Fg)
            Spacer(Modifier.weight(1f))
        }
        if (route != Route.Search) VIconButton(R.drawable.vlc_ui_search, "Search", onClick = { vm.navigate(Route.Search) })
        Box {
            VIconButton(R.drawable.vlc_ui_more, "More", onClick = { menuOpen = true })
            DropdownMenu(
                expanded = menuOpen,
                onDismissRequest = { menuOpen = false },
                containerColor = Vlc.Raised,
                shape = RoundedCornerShape(8.dp),
            ) {
                MenuRow("Open file…", { menuOpen = false; onOpenFile() }, R.drawable.vlc_menu_open_media)
                MenuRow("Open network stream…", { menuOpen = false; vm.showStreamDialog = true }, R.drawable.vlc_menu_streaming)
                MenuRow("History", { menuOpen = false; vm.navigate(Route.History) }, R.drawable.vlc_menu_recent)
                MenuRow("Favorites", { menuOpen = false; vm.navigate(Route.Favorites) }, R.drawable.vlc_menu_favorite)
                MenuRow("Refresh library", { menuOpen = false; vm.refreshLibrary(); vm.toast("Library refreshed") }, R.drawable.vlc_menu_refresh)
                MenuRow("Settings", { menuOpen = false; vm.navigate(Route.Settings) }, R.drawable.vlc_menu_settings)
            }
        }
    }
}

/** The desktop sidebar as a bottom bar: its icons, orange when active. */
@Composable
private fun BottomNav(selected: Tab, onSelect: (Tab) -> Unit) {
    Row(
        Modifier.fillMaxWidth().background(Vlc.Surface).navigationBarsPadding().height(62.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Tab.entries.forEach { tab ->
            val on = tab == selected
            Column(
                Modifier.weight(1f).clickableNoRipple { onSelect(tab) }.padding(vertical = 6.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                Box(
                    Modifier.size(width = 52.dp, height = 30.dp).clip(RoundedCornerShape(8.dp))
                        .background(if (on) Vlc.AccentDeep else Color.Transparent),
                    contentAlignment = Alignment.Center,
                ) {
                    VIcon(tab.icon(on), null, size = 22.dp)
                }
                Spacer(Modifier.height(3.dp))
                Text(tab.label, style = MaterialTheme.typography.labelSmall, color = if (on) Vlc.Accent else Vlc.Fg3, maxLines = 1)
            }
        }
    }
}

@Composable
private fun MiniPlayer(vm: AppViewModel, onOpen: () -> Unit) {
    val ps = vm.player
    val controller = vm.controller
    val entry = vm.entry(ps.mediaId)
    val progress = if (ps.durationMs > 0) ps.positionMs.toFloat() / ps.durationMs else 0f
    Column(Modifier.fillMaxWidth().background(Vlc.Raised2).clickableNoRipple(onOpen)) {
        // Progress strip along the top edge: the seek track in miniature.
        Box(Modifier.fillMaxWidth().height(3.dp).background(Vlc.Raised)) {
            Box(Modifier.fillMaxWidth(progress.coerceIn(0f, 1f)).height(3.dp).background(Vlc.Accent))
        }
        Row(Modifier.padding(horizontal = 10.dp, vertical = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            Thumb(entry, Modifier.size(width = if (ps.isVideo) 72.dp else 44.dp, height = 44.dp), RoundedCornerShape(6.dp))
            Spacer(Modifier.width(12.dp))
            Column(Modifier.weight(1f)) {
                Text(ps.title, style = MaterialTheme.typography.titleSmall, color = Vlc.Fg, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Text(
                    "${formatTime(ps.positionMs)} / ${formatTime(ps.durationMs)}" + if (ps.subtitle.isNotEmpty()) "  ·  ${ps.subtitle}" else "",
                    style = MaterialTheme.typography.bodySmall,
                    color = Vlc.Fg2,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            Spacer(Modifier.width(8.dp))
            PlayPill(playing = ps.isPlaying || ps.isBuffering, onClick = { controller?.let { if (it.isPlaying) it.pause() else it.play() } }, height = 34.dp)
            VIconButton(R.drawable.vlc_next, "Next", onClick = { controller?.seekToNextMediaItem() }, enabled = ps.hasNext, size = 18.dp)
        }
    }
}

/** The desktop's gray rounded play/pause pill with the dark glyph inside. */
@Composable
fun PlayPill(playing: Boolean, onClick: () -> Unit, modifier: Modifier = Modifier, height: androidx.compose.ui.unit.Dp = 40.dp) {
    Box(
        modifier
            .size(width = height * 1.5f, height = height)
            .clip(RoundedCornerShape(height / 2))
            .background(Vlc.Pill)
            .clickableNoRipple(onClick),
        contentAlignment = Alignment.Center,
    ) {
        VIcon(if (playing) R.drawable.vlc_pause else R.drawable.vlc_play, if (playing) "Pause" else "Play", size = height * 0.55f)
    }
}

@Composable
private fun AppToast(vm: AppViewModel, modifier: Modifier) {
    var visible by remember { mutableStateOf(false) }
    LaunchedEffect(vm.messageKey) {
        if (vm.messageKey == 0) return@LaunchedEffect
        visible = true
        delay(2200)
        visible = false
    }
    AnimatedVisibility(
        visible = visible && vm.message != null,
        enter = fadeIn(tween(120)),
        exit = fadeOut(tween(300)),
        modifier = modifier.navigationBarsPadding().padding(bottom = if (vm.playerOpen) 120.dp else 150.dp, start = 24.dp, end = 24.dp),
    ) {
        Text(
            vm.message.orEmpty(),
            style = MaterialTheme.typography.bodyMedium,
            color = Vlc.Fg,
            modifier = Modifier
                .clip(RoundedCornerShape(8.dp))
                .background(Vlc.Raised)
                .padding(horizontal = 16.dp, vertical = 11.dp),
        )
    }
}

@Composable
fun EmptyLibrary(padding: PaddingValues, needsAccess: Boolean, onAllowAccess: () -> Unit, onOpenFile: () -> Unit) {
    Column(
        Modifier.fillMaxSize().padding(padding).padding(horizontal = 32.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.Center,
    ) {
        Box(Modifier.size(112.dp).clip(CircleShape).background(Vlc.AccentDeep), contentAlignment = Alignment.Center) {
            VIcon(R.drawable.vlc_logo, null, size = 56.dp)
        }
        Spacer(Modifier.height(28.dp))
        Text(
            if (needsAccess) "Let VLC find your media" else "No media found yet",
            style = MaterialTheme.typography.headlineSmall,
            color = Vlc.Fg,
            textAlign = TextAlign.Center,
        )
        Spacer(Modifier.height(10.dp))
        Text(
            if (needsAccess) "Allow access to videos and music on this device to build your library. Notifications let playback controls stay up while VLC is in the background."
            else "Videos and music saved on this device show up here automatically. You can also open a single file or a network stream.",
            style = MaterialTheme.typography.bodyMedium,
            color = Vlc.Fg2,
            textAlign = TextAlign.Center,
        )
        Spacer(Modifier.height(28.dp))
        if (needsAccess) {
            VlcButton("Allow access", onAllowAccess, Modifier.fillMaxWidth().height(48.dp))
            Spacer(Modifier.height(10.dp))
        }
        VlcButton("Open a file", onOpenFile, Modifier.fillMaxWidth().height(48.dp), primary = false, icon = R.drawable.vlc_menu_open_media)
    }
}
