package com.fcglitches.vlcredesign

import android.app.Application
import android.content.ComponentName
import android.content.SharedPreferences
import android.net.Uri
import android.view.KeyEvent
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.core.content.ContextCompat
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import androidx.media3.common.MimeTypes
import androidx.media3.common.PlaybackException
import androidx.media3.session.MediaController
import androidx.media3.session.SessionToken
import com.fcglitches.vlcredesign.data.Feed
import com.fcglitches.vlcredesign.data.MediaRef
import com.fcglitches.vlcredesign.data.PodcastFeed
import com.fcglitches.vlcredesign.data.UserData
import com.fcglitches.vlcredesign.library.MediaEntry
import com.fcglitches.vlcredesign.library.MediaRepository
import com.fcglitches.vlcredesign.library.toEntry
import com.fcglitches.vlcredesign.playback.Fault
import com.fcglitches.vlcredesign.playback.PlaybackService
import com.fcglitches.vlcredesign.playback.PlayerState
import com.fcglitches.vlcredesign.playback.ResumeStore
import com.fcglitches.vlcredesign.playback.Streams
import com.fcglitches.vlcredesign.ui.FocusMemory
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** Sections of the bottom bar, mirroring the desktop sidebar. */
enum class Tab(val label: String) { Home("Home"), Videos("Videos"), Music("Music"), Playlists("Playlists"), Network("Network") }

/** Screens pushed on top of a tab. */
sealed interface Route {
    data class Album(val name: String) : Route
    data class Artist(val name: String) : Route
    data class Genre(val name: String) : Route
    data class PlaylistDetail(val id: String) : Route
    data object Favorites : Route
    data class Podcast(val url: String) : Route
    data object History : Route
    data object Search : Route
    data object Settings : Route
    data object About : Route
}

/** What the long-press menu was opened on, and where, so it can offer "Remove from …". */
data class MenuTarget(
    val entry: MediaEntry,
    val playlistId: String? = null,
    val playlistIndex: Int = -1,
    val fromHistory: Boolean = false,
)

class AppViewModel(app: Application) : AndroidViewModel(app) {
    val settings = Settings.get(app)
    val userData = UserData.get(app)
    private val resumeStore = ResumeStore(app)

    var videos by mutableStateOf<List<MediaEntry>>(emptyList()); private set
    var songs by mutableStateOf<List<MediaEntry>>(emptyList()); private set
    var libraryLoaded by mutableStateOf(false); private set
    var hasPermission by mutableStateOf(false); private set
    var resumeEntries by mutableStateOf(resumeStore.all()); private set
    private var byId: Map<String, MediaEntry> = emptyMap()
    /** Remembered items whose file has been deleted; left out of Home, but kept in case the file comes back (an SD card). */
    var missing by mutableStateOf<Set<String>>(emptySet()); private set
    /** Items opened from outside the library, so the player and mini player can still describe them. */
    private val external = HashMap<String, MediaEntry>()

    val player = PlayerState()
    var controller: MediaController? by mutableStateOf(null); private set
    var playerOpen by mutableStateOf(false)
    var inPip by mutableStateOf(false)
    /** The open player's answer to keys, which count there wherever focus is. */
    var playerKeys: ((KeyEvent) -> Boolean)? = null

    // Navigation
    var tab by mutableStateOf(Tab.Home); private set
    var stack by mutableStateOf<List<Route>>(emptyList()); private set
    /** Folder path open in the Videos tab ("" = top level). */
    var videoFolder by mutableStateOf("")
    /** What each screen had focused on a television; outlives the activity like the rest of the navigation. */
    val focusMemory = FocusMemory()

    // Overlays owned by the app shell
    var menu by mutableStateOf<MenuTarget?>(null)
    var properties by mutableStateOf<MediaEntry?>(null)
    var addToPlaylist by mutableStateOf<List<MediaRef>?>(null)
    var showStreamDialog by mutableStateOf(false)
    /** An address to open on another device. */
    var address by mutableStateOf<String?>(null)
    /** Counts the answers to Android's question about the default player. */
    var defaultAnswered by mutableIntStateOf(0); private set
    var message by mutableStateOf<String?>(null); private set
    var messageKey by mutableIntStateOf(0); private set

    // Podcasts
    var feeds by mutableStateOf<Map<String, Feed>>(emptyMap()); private set
    var feedLoading by mutableStateOf<Set<String>>(emptySet()); private set

    private val pending = ArrayList<(MediaController) -> Unit>()
    private val controllerFuture = MediaController.Builder(app, SessionToken(app, ComponentName(app, PlaybackService::class.java))).buildAsync()
    private val resumeListener = SharedPreferences.OnSharedPreferenceChangeListener { _, _ -> resumeEntries = resumeStore.all() }

    init {
        Usage.follow(app, settings)
        resumeStore.register(resumeListener)
        player.elsewhere = ::lookAgain
        controllerFuture.addListener({
            val c = runCatching { controllerFuture.get() }.getOrNull() ?: return@addListener
            controller = c
            player.attach(c)
            pending.forEach { it(c) }
            pending.clear()
        }, ContextCompat.getMainExecutor(app))
    }

    // ---- Navigation -----------------------------------------------------------------------

    fun selectTab(t: Tab) {
        if (t == tab && stack.isEmpty() && t == Tab.Videos) videoFolder = ""
        tab = t
        stack = emptyList()
        Usage.count("tab." + t.name.lowercase())
    }

    fun navigate(route: Route) {
        stack = stack + route
        Usage.count(
            when (route) {
                is Route.Album -> "album"
                is Route.Artist -> "artist"
                is Route.Genre -> "genre"
                is Route.PlaylistDetail -> "playlist"
                Route.Favorites -> "favorites"
                is Route.Podcast -> "podcast"
                Route.History -> "history"
                Route.Search -> "search"
                Route.Settings -> "settings"
                Route.About -> "about"
            }
        )
    }

    /** Called from the notice and from the switch in the settings; both show that telemetry exists. */
    fun setTelemetry(on: Boolean) {
        settings.telemetry = on
        settings.telemetryShown = true
        settings.telemetryDeviceShown = true
        Usage.follow(getApplication(), settings)
    }

    /** Returns false when there was nothing to go back from. */
    fun back(): Boolean = when {
        stack.isNotEmpty() -> {
            stack = stack.dropLast(1)
            true
        }
        tab == Tab.Videos && videoFolder.isNotEmpty() -> {
            videoFolder = videoFolder.substringBeforeLast('/', "")
            true
        }
        tab != Tab.Home -> {
            tab = Tab.Home
            true
        }
        else -> false
    }

    fun toast(text: String) {
        message = text
        messageKey++
    }

    // ---- Library --------------------------------------------------------------------------

    fun entry(id: String?): MediaEntry? = id?.let { byId[it] ?: external[it] }

    /** Library entry for a remembered item, or one rebuilt from the reference itself. */
    fun resolve(ref: MediaRef): MediaEntry = byId[ref.id] ?: external[ref.id] ?: ref.toEntry().also { external[it.id] = it }

    fun resumeFor(id: String): ResumeStore.Entry? = resumeEntries.firstOrNull { it.id == id }

    fun onPermission(granted: Boolean) {
        hasPermission = granted
        if (granted) refreshLibrary()
    }

    fun refreshLibrary() {
        viewModelScope.launch {
            val lib = withContext(Dispatchers.IO) { runCatching { MediaRepository.query(getApplication()) }.getOrNull() }
                ?: MediaRepository.Library(emptyList(), emptyList())
            videos = lib.videos
            songs = lib.songs
            byId = (lib.videos + lib.songs).associateBy { it.id }
            val remembered = (resumeEntries.map { it.id } + userData.history.map { it.ref.id }).filter { it !in byId }
            missing = withContext(Dispatchers.IO) { MediaRepository.missing(getApplication(), remembered) }
            libraryLoaded = true
            if (videos.isEmpty() && songs.isEmpty()) Usage.count("library-empty")
        }
    }

    // ---- Playback -------------------------------------------------------------------------

    /** Plays [queue] starting at [index], resuming that item where it was left off. */
    fun play(queue: List<MediaEntry>, index: Int = 0, shuffle: Boolean = false, open: Boolean = true) {
        looked.clear()
        begin(queue, index, shuffle, open)
    }

    private fun begin(queue: List<MediaEntry>, index: Int = 0, shuffle: Boolean = false, open: Boolean = true) {
        if (queue.isEmpty()) return
        val i = index.coerceIn(queue.indices)
        val first = queue[i]
        if (first.isStream) reaching(first.uri) { start(queue, i, shuffle, open) } else start(queue, i, shuffle, open)
    }

    /** What to go on with once Android has asked about the local network, whatever the answer. */
    var afterLocalNetwork by mutableStateOf<(() -> Unit)?>(null); private set

    private fun reaching(address: Uri, then: () -> Unit) {
        if (LocalNetwork.mustAsk(getApplication(), address)) afterLocalNetwork = then else then()
    }

    fun onLocalNetwork(granted: Boolean) {
        val then = afterLocalNetwork
        afterLocalNetwork = null
        if (!granted) toast("VLC can't reach devices on your network until you allow it in Android's settings")
        then?.invoke()
    }

    private fun start(queue: List<MediaEntry>, i: Int, shuffle: Boolean, open: Boolean) {
        val first = queue[i]
        Usage.count("play." + if (first.isStream) "stream" else if (first.isVideo) "video" else "music")
        val start = if (settings.resumePlayback && !first.isStream) resumeStore.get(first.id)?.positionMs ?: 0 else 0
        queue.filter { it.id !in byId }.forEach { external[it.id] = it }
        withController { c ->
            c.shuffleModeEnabled = shuffle
            c.setMediaItems(queue.map { it.toMediaItem() }, i, start)
            c.prepare()
            c.play()
        }
        if (open) playerOpen = true
    }

    fun playRefs(refs: List<MediaRef>, index: Int = 0, shuffle: Boolean = false) = play(refs.map(::resolve), index, shuffle)

    /** Inserts right after the current item; starts playback if nothing is loaded. */
    fun playNext(entries: List<MediaEntry>) {
        if (entries.isEmpty()) return
        val c = controller
        if (c == null || c.mediaItemCount == 0) return play(entries)
        entries.forEach { if (it.id !in byId) external[it.id] = it }
        Usage.count("play-next")
        c.addMediaItems(c.currentMediaItemIndex + 1, entries.map { it.toMediaItem() })
        toast(if (entries.size == 1) "Plays next: ${entries[0].title}" else "${entries.size} items play next")
    }

    fun addToQueue(entries: List<MediaEntry>) {
        if (entries.isEmpty()) return
        val c = controller
        if (c == null || c.mediaItemCount == 0) return play(entries, open = false)
        entries.forEach { if (it.id !in byId) external[it.id] = it }
        Usage.count("add-to-queue")
        c.addMediaItems(entries.map { it.toMediaItem() })
        toast(if (entries.size == 1) "Added to queue: ${entries[0].title}" else "${entries.size} items added to queue")
    }

    fun playExternal(uri: Uri, mime: String?) {
        // Not something to play: Android's question about the default player was answered with this app.
        DefaultPlayer.answer(getApplication(), uri)?.let { video ->
            defaultAnswered++
            if (DefaultPlayer.now(getApplication(), video) != Opener.Us) toast("That was for once. Tap Always to keep it.")
            return
        }
        viewModelScope.launch {
            val described = withContext(Dispatchers.IO) { MediaRepository.describe(getApplication(), uri, mime) }
            val known = byId[described.id] ?: described.also { external[it.id] = it }
            play(listOf(known))
        }
    }

    fun playStream(url: String, title: String? = null, isVideo: Boolean? = null) {
        val clean = url.trim()
        if (!clean.contains("://")) {
            toast("Enter a full address, e.g. https://example.com/live.m3u8")
            return
        }
        val entry = MediaRepository.stream(clean, title, isVideo)
        external[entry.id] = entry
        play(listOf(entry))
    }

    /** Addresses already looked at since the user opened something, so that lists leading to each other come to an end. */
    private val looked = HashSet<String>()

    /** An address that isn't a stream itself is often a list of them (TV channels, radio), or a stream that doesn't say so. */
    private fun lookAgain(code: Int, fault: Fault): Boolean {
        val entry = player.mediaId?.let { external[it] ?: byId[it] } ?: return false
        val web = entry.uri.scheme?.startsWith("http") == true
        if (code !in NOT_A_STREAM || (web && !entry.isStream) || entry.uri.scheme !in LOOKED_INTO || !looked.add(entry.id)) return false
        viewModelScope.launch {
            val found = withContext(Dispatchers.IO) { if (web) Streams.look(entry.uri.toString()) else Streams.look(getApplication(), entry.uri) }
            if (player.mediaId != entry.id) return@launch // something else was opened meanwhile
            when (found) {
                is Streams.Found.Channels -> {
                    Usage.count("play.list")
                    begin(found.list.map { (title, url) -> MediaRepository.stream(url, title, isVideo = null) })
                    toast(if (found.all > found.list.size) "The first ${found.list.size} of ${found.all} channels are in the queue" else "${found.list.size} items are in the queue")
                }
                Streams.Found.Hls -> begin(listOf(entry.copy(mimeType = MimeTypes.APPLICATION_M3U8)))
                Streams.Found.WebPage -> player.show(fault, "This address leads to a web page, not to a video or stream")
                null -> player.show(fault)
            }
        }
        return true
    }

    fun forgetResume(id: String) = resumeStore.clear(id)

    fun forgetAllResume() = resumeStore.clearAll()

    fun toggleFavorite(entry: MediaEntry) {
        Usage.count("favorite")
        val now = userData.toggleFavorite(entry.toRef())
        toast(if (now) "Added to Favorites" else "Removed from Favorites")
    }

    fun setWatched(entry: MediaEntry, watched: Boolean) {
        userData.setWatched(entry.id, watched)
        if (watched) resumeStore.clear(entry.id)
    }

    /** Re-reads preferred languages into the player after they change in settings. */
    fun applyTrackPreferences() {
        controller?.let { PlaybackService.applyTrackPreferences(it, settings) }
    }

    // ---- Podcasts -------------------------------------------------------------------------

    fun subscribe(url: String) {
        val clean = url.trim()
        if (!clean.startsWith("http")) {
            toast("Enter the podcast's RSS feed address")
            return
        }
        Usage.count("podcast-added")
        loadFeed(clean) { feed ->
            userData.addPodcast(feed.podcast)
            toast("Subscribed to ${feed.podcast.title}")
        }
    }

    fun loadFeed(url: String, onLoaded: (Feed) -> Unit = {}) = reaching(Uri.parse(url)) { fetchFeed(url, onLoaded) }

    private fun fetchFeed(url: String, onLoaded: (Feed) -> Unit) {
        if (url in feedLoading) return
        feedLoading = feedLoading + url
        viewModelScope.launch {
            val result = withContext(Dispatchers.IO) { runCatching { PodcastFeed.fetch(url) } }
            feedLoading = feedLoading - url
            result.onSuccess { feed ->
                feeds = feeds + (url to feed)
                onLoaded(feed)
            }.onFailure {
                toast("Couldn't load the feed: ${it.message ?: it.javaClass.simpleName}")
            }
        }
    }

    private fun withController(action: (MediaController) -> Unit) {
        controller?.let(action) ?: pending.add(action)
    }

    override fun onCleared() {
        resumeStore.unregister(resumeListener)
        player.detach()
        MediaController.releaseFuture(controllerFuture)
    }
}

/** Failures that say "this isn't a stream", so the address may be a list of them. */
private val LOOKED_INTO = setOf("http", "https", "content", "file")

private val NOT_A_STREAM = setOf(
    PlaybackException.ERROR_CODE_PARSING_MANIFEST_MALFORMED, PlaybackException.ERROR_CODE_PARSING_MANIFEST_UNSUPPORTED,
    PlaybackException.ERROR_CODE_PARSING_CONTAINER_UNSUPPORTED, PlaybackException.ERROR_CODE_PARSING_CONTAINER_MALFORMED,
)
