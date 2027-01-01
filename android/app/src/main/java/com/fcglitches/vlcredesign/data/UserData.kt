package com.fcglitches.vlcredesign.data

import android.content.Context
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.util.UUID
import java.util.concurrent.Executors

/**
 * A playable item remembered outside the MediaStore library: the id is the URI string, so
 * entries for network streams, podcast episodes and opened files still play after the
 * library changes.
 */
data class MediaRef(
    val id: String,
    val title: String,
    val isVideo: Boolean,
    val subtitle: String = "",
    val isStream: Boolean = false,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("id", id).put("title", title).put("video", isVideo).put("sub", subtitle).put("stream", isStream)

    companion object {
        fun fromJson(o: JSONObject) = MediaRef(
            id = o.getString("id"),
            title = o.optString("title"),
            isVideo = o.optBoolean("video"),
            subtitle = o.optString("sub"),
            isStream = o.optBoolean("stream"),
        )
    }
}

data class Playlist(val id: String, val name: String, val items: List<MediaRef>, val createdAt: Long)

data class HistoryItem(val ref: MediaRef, val lastPlayed: Long, val plays: Int)

data class Bookmark(val positionMs: Long, val label: String)

data class Station(val name: String, val url: String)

data class Podcast(val url: String, val title: String, val author: String, val image: String?)

/**
 * Everything the user builds up (playlists, favourites, watched marks, history, bookmarks,
 * radio stations, podcasts, recent stream URLs), kept in one JSON file and exposed as
 * Compose state. One instance per process so the playback service records history into
 * the same object the screens read.
 */
class UserData private constructor(context: Context) {
    private val file = File(context.applicationContext.filesDir, "userdata.json")
    private val writer = Executors.newSingleThreadExecutor()

    var playlists by mutableStateOf<List<Playlist>>(emptyList()); private set
    var favorites by mutableStateOf<List<MediaRef>>(emptyList()); private set
    var watched by mutableStateOf<Set<String>>(emptySet()); private set
    var history by mutableStateOf<List<HistoryItem>>(emptyList()); private set
    var bookmarks by mutableStateOf<Map<String, List<Bookmark>>>(emptyMap()); private set
    var stations by mutableStateOf<List<Station>>(emptyList()); private set
    var podcasts by mutableStateOf<List<Podcast>>(emptyList()); private set
    var streams by mutableStateOf<List<MediaRef>>(emptyList()); private set

    init {
        runCatching { if (file.exists()) load(JSONObject(file.readText())) }
    }

    // ---- Favourites and watched ----------------------------------------------------------

    fun isFavorite(id: String) = favorites.any { it.id == id }

    fun toggleFavorite(ref: MediaRef): Boolean {
        val now = !isFavorite(ref.id)
        favorites = if (now) listOf(ref) + favorites else favorites.filterNot { it.id == ref.id }
        save()
        return now
    }

    fun isWatched(id: String) = id in watched

    fun setWatched(id: String, value: Boolean) {
        if (value == (id in watched)) return
        watched = if (value) watched + id else watched - id
        save()
    }

    // ---- Playlists ------------------------------------------------------------------------

    fun playlist(id: String) = playlists.firstOrNull { it.id == id }

    fun createPlaylist(name: String, items: List<MediaRef> = emptyList()): Playlist {
        val p = Playlist(UUID.randomUUID().toString(), name.trim().ifEmpty { "New playlist" }, items.distinctBy { it.id }, System.currentTimeMillis())
        playlists = playlists + p
        save()
        return p
    }

    fun renamePlaylist(id: String, name: String) = updatePlaylist(id) { it.copy(name = name.trim().ifEmpty { it.name }) }

    fun deletePlaylist(id: String) {
        playlists = playlists.filterNot { it.id == id }
        save()
    }

    /** Adds the items not already in the playlist; returns how many were added. */
    fun addToPlaylist(id: String, refs: List<MediaRef>): Int {
        var added = 0
        updatePlaylist(id) { p ->
            val fresh = refs.distinctBy { it.id }.filter { r -> p.items.none { it.id == r.id } }
            added = fresh.size
            p.copy(items = p.items + fresh)
        }
        return added
    }

    fun removeFromPlaylist(id: String, index: Int) = updatePlaylist(id) { p ->
        p.copy(items = p.items.filterIndexed { i, _ -> i != index })
    }

    fun movePlaylistItem(id: String, from: Int, to: Int) = updatePlaylist(id) { p ->
        if (from !in p.items.indices || to !in p.items.indices) return@updatePlaylist p
        val list = p.items.toMutableList()
        list.add(to, list.removeAt(from))
        p.copy(items = list)
    }

    private fun updatePlaylist(id: String, change: (Playlist) -> Playlist) {
        playlists = playlists.map { if (it.id == id) change(it) else it }
        save()
    }

    // ---- History --------------------------------------------------------------------------

    fun recordPlay(ref: MediaRef) {
        val previous = history.firstOrNull { it.ref.id == ref.id }
        val item = HistoryItem(ref, System.currentTimeMillis(), (previous?.plays ?: 0) + 1)
        history = (listOf(item) + history.filterNot { it.ref.id == ref.id }).take(MAX_HISTORY)
        if (ref.isStream && ref.id.startsWith("http")) {
            streams = (listOf(ref) + streams.filterNot { it.id == ref.id }).take(MAX_STREAMS)
        }
        save()
    }

    fun removeFromHistory(id: String) {
        history = history.filterNot { it.ref.id == id }
        save()
    }

    fun clearHistory() {
        history = emptyList()
        save()
    }

    fun removeStream(id: String) {
        streams = streams.filterNot { it.id == id }
        save()
    }

    // ---- Bookmarks ------------------------------------------------------------------------

    fun bookmarksFor(id: String?): List<Bookmark> = id?.let { bookmarks[it] }.orEmpty()

    fun addBookmark(id: String, positionMs: Long) {
        val list = bookmarksFor(id)
        if (list.any { kotlin.math.abs(it.positionMs - positionMs) < 1000 }) return
        bookmarks = bookmarks + (id to (list + Bookmark(positionMs, "Bookmark ${list.size + 1}")).sortedBy { it.positionMs })
        save()
    }

    fun removeBookmark(id: String, bookmark: Bookmark) {
        val list = bookmarksFor(id) - bookmark
        bookmarks = if (list.isEmpty()) bookmarks - id else bookmarks + (id to list)
        save()
    }

    // ---- Network --------------------------------------------------------------------------

    fun addStation(name: String, url: String) {
        stations = stations.filterNot { it.url == url } + Station(name.trim().ifEmpty { url }, url.trim())
        save()
    }

    fun removeStation(url: String) {
        stations = stations.filterNot { it.url == url }
        save()
    }

    fun addPodcast(p: Podcast) {
        podcasts = podcasts.filterNot { it.url == p.url } + p
        save()
    }

    fun removePodcast(url: String) {
        podcasts = podcasts.filterNot { it.url == url }
        save()
    }

    // ---- Storage --------------------------------------------------------------------------

    fun clearAll() {
        playlists = emptyList(); favorites = emptyList(); watched = emptySet(); history = emptyList()
        bookmarks = emptyMap(); stations = emptyList(); podcasts = emptyList(); streams = emptyList()
        save()
    }

    private fun save() {
        val json = toJson().toString()
        writer.execute {
            runCatching {
                val tmp = File(file.parentFile, file.name + ".tmp")
                tmp.writeText(json)
                tmp.renameTo(file)
            }
        }
    }

    private fun toJson(): JSONObject = JSONObject()
        .put("playlists", JSONArray(playlists.map { p ->
            JSONObject().put("id", p.id).put("name", p.name).put("created", p.createdAt)
                .put("items", JSONArray(p.items.map { it.toJson() }))
        }))
        .put("favorites", JSONArray(favorites.map { it.toJson() }))
        .put("watched", JSONArray(watched.toList()))
        .put("history", JSONArray(history.map { h ->
            JSONObject().put("ref", h.ref.toJson()).put("at", h.lastPlayed).put("plays", h.plays)
        }))
        .put("bookmarks", JSONObject().apply {
            bookmarks.forEach { (id, list) ->
                put(id, JSONArray(list.map { JSONObject().put("ms", it.positionMs).put("label", it.label) }))
            }
        })
        .put("stations", JSONArray(stations.map { JSONObject().put("name", it.name).put("url", it.url) }))
        .put("podcasts", JSONArray(podcasts.map {
            JSONObject().put("url", it.url).put("title", it.title).put("author", it.author).put("image", it.image ?: "")
        }))
        .put("streams", JSONArray(streams.map { it.toJson() }))

    private fun load(o: JSONObject) {
        playlists = o.optJSONArray("playlists").objects().map { p ->
            Playlist(p.getString("id"), p.optString("name"), p.optJSONArray("items").objects().map(MediaRef::fromJson), p.optLong("created"))
        }
        favorites = o.optJSONArray("favorites").objects().map(MediaRef::fromJson)
        watched = o.optJSONArray("watched").strings().toSet()
        history = o.optJSONArray("history").objects().map { h ->
            HistoryItem(MediaRef.fromJson(h.getJSONObject("ref")), h.optLong("at"), h.optInt("plays", 1))
        }
        bookmarks = o.optJSONObject("bookmarks")?.let { b ->
            b.keys().asSequence().associateWith { id ->
                b.getJSONArray(id).objects().map { Bookmark(it.optLong("ms"), it.optString("label")) }
            }
        }.orEmpty()
        stations = o.optJSONArray("stations").objects().map { Station(it.optString("name"), it.optString("url")) }
        podcasts = o.optJSONArray("podcasts").objects().map {
            Podcast(it.optString("url"), it.optString("title"), it.optString("author"), it.optString("image").ifEmpty { null })
        }
        streams = o.optJSONArray("streams").objects().map(MediaRef::fromJson)
    }

    private fun JSONArray?.objects(): List<JSONObject> = this?.let { a -> (0 until a.length()).mapNotNull { a.optJSONObject(it) } }.orEmpty()

    private fun JSONArray?.strings(): List<String> = this?.let { a -> (0 until a.length()).map { a.optString(it) } }.orEmpty()

    companion object {
        private const val MAX_HISTORY = 300
        private const val MAX_STREAMS = 30

        @Volatile private var instance: UserData? = null

        fun get(context: Context): UserData =
            instance ?: synchronized(this) { instance ?: UserData(context).also { instance = it } }
    }
}
