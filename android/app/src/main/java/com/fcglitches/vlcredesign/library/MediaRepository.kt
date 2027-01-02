package com.fcglitches.vlcredesign.library

import android.content.ContentUris
import android.content.Context
import android.net.Uri
import android.os.Build
import android.provider.MediaStore
import android.provider.OpenableColumns
import androidx.media3.common.MediaItem
import androidx.media3.common.MediaMetadata
import com.fcglitches.vlcredesign.data.MediaRef

data class MediaEntry(
    val uri: Uri,
    val title: String,
    val durationMs: Long,
    val dateAddedSec: Long,
    val isVideo: Boolean,
    /** Folder for videos, artist for songs. */
    val folder: String = "",
    val artist: String = "",
    val album: String = "",
    val albumId: Long = 0,
    val width: Int = 0,
    val height: Int = 0,
    val sizeBytes: Long = 0,
    /** Folder relative to the storage root, e.g. "Movies/Shows/The Wand/S01" (videos only). */
    val folderPath: String = "",
    val genre: String = "",
    val track: Int = 0,
    val year: Int = 0,
    val mimeType: String = "",
    /** Network stream or podcast episode: no MediaStore row, type known only once it plays. */
    val isStream: Boolean = false,
    val subtitle: String = "",
) {
    val id: String get() = uri.toString()

    fun toRef() = MediaRef(id, title, isVideo, if (isVideo) folder else artist.ifEmpty { subtitle }, isStream)

    /** "4K", "1080p" etc. from the shorter side, so portrait clips label the same way; a film cut to cinema width counts as the 16:9 it came from. */
    val resolutionLabel: String?
        get() {
            val lines = maxOf(minOf(width, height), maxOf(width, height) * 9 / 16)
            return when {
                minOf(width, height) <= 0 -> null
                lines >= 2160 -> "4K"
                lines >= 1440 -> "1440p"
                lines >= 1080 -> "1080p"
                lines >= 720 -> "720p"
                else -> "${lines}p"
            }
        }

    fun toMediaItem(): MediaItem = MediaItem.Builder()
        .setMediaId(id)
        .setUri(uri)
        .setMimeType(mimeType.takeIf { isStream && it.isNotEmpty() })
        // The kind also travels beside the address: a controller can strip everything else about where an item comes from.
        .setRequestMetadata(MediaItem.RequestMetadata.Builder().setMediaUri(uri).apply { if (isStream && mimeType.isNotEmpty()) setExtras(android.os.Bundle().apply { putString(EXTRA_MIME, mimeType) }) }.build())
        .setMediaMetadata(
            MediaMetadata.Builder()
                .setTitle(title)
                .setDisplayTitle(title)
                .setArtist(if (isVideo) folder.ifEmpty { null } else artist.ifEmpty { subtitle.ifEmpty { null } })
                .setAlbumTitle(album.ifEmpty { null })
                .setGenre(genre.ifEmpty { null })
                .setMediaType(
                    when {
                        isStream -> null
                        isVideo -> MediaMetadata.MEDIA_TYPE_VIDEO
                        else -> MediaMetadata.MEDIA_TYPE_MUSIC
                    }
                )
                .setExtras(android.os.Bundle().apply { putBoolean(EXTRA_STREAM, isStream) })
                .build()
        )
        .build()
}

const val EXTRA_STREAM = "vlc.stream"
const val EXTRA_MIME = "vlc.mime"

fun MediaRef.toEntry(): MediaEntry = MediaEntry(
    uri = Uri.parse(id),
    title = title,
    durationMs = 0,
    dateAddedSec = 0,
    isVideo = isVideo,
    isStream = isStream,
    subtitle = subtitle,
)

object MediaRepository {
    data class Library(val videos: List<MediaEntry>, val songs: List<MediaEntry>)

    fun query(context: Context): Library = Library(queryVideos(context), querySongs(context))

    /** Which of [ids] are library items whose file is gone. Anything that can't be asked about counts as present. */
    fun missing(context: Context, ids: Collection<String>): Set<String> = ids.filterTo(HashSet()) { id ->
        id.startsWith("content://media/") && runCatching {
            context.contentResolver.query(Uri.parse(id), arrayOf("_id"), null, null, null)?.use { !it.moveToFirst() }
        }.getOrNull() == true
    }

    private fun collection(video: Boolean): Uri = when {
        Build.VERSION.SDK_INT >= 29 && video -> MediaStore.Video.Media.getContentUri(MediaStore.VOLUME_EXTERNAL)
        Build.VERSION.SDK_INT >= 29 -> MediaStore.Audio.Media.getContentUri(MediaStore.VOLUME_EXTERNAL)
        video -> MediaStore.Video.Media.EXTERNAL_CONTENT_URI
        else -> MediaStore.Audio.Media.EXTERNAL_CONTENT_URI
    }

    private fun queryVideos(context: Context): List<MediaEntry> {
        val base = collection(video = true)
        val pathColumn = if (Build.VERSION.SDK_INT >= 29) "relative_path" else "_data"
        val projection = arrayOf("_id", "_display_name", "duration", "date_added", "_size", "width", "height", "bucket_display_name", pathColumn, "mime_type")
        val out = ArrayList<MediaEntry>()
        context.contentResolver.query(base, projection, null, null, "date_added DESC")?.use { c ->
            while (c.moveToNext()) {
                val id = c.getLong(0)
                out += MediaEntry(
                    uri = ContentUris.withAppendedId(base, id),
                    title = stripExtension(c.getString(1).orEmpty()),
                    durationMs = c.getLong(2),
                    dateAddedSec = c.getLong(3),
                    isVideo = true,
                    folder = c.getString(7).orEmpty(),
                    sizeBytes = c.getLong(4),
                    width = c.getInt(5),
                    height = c.getInt(6),
                    folderPath = folderPath(c.getString(8).orEmpty()),
                    mimeType = c.getString(9).orEmpty(),
                )
            }
        }
        return out
    }

    private fun querySongs(context: Context): List<MediaEntry> {
        val base = collection(video = false)
        val hasGenre = Build.VERSION.SDK_INT >= 30
        val projection = arrayOf("_id", "title", "_display_name", "artist", "album", "album_id", "duration", "date_added", "_size", "track", "year", "mime_type") +
            (if (hasGenre) arrayOf("genre") else emptyArray())
        val out = ArrayList<MediaEntry>()
        context.contentResolver.query(base, projection, "is_music != 0", null, "title COLLATE NOCASE ASC")?.use { c ->
            while (c.moveToNext()) {
                val id = c.getLong(0)
                val artist = c.getString(3).orEmpty().takeUnless { it == MediaStore.UNKNOWN_STRING }.orEmpty()
                out += MediaEntry(
                    uri = ContentUris.withAppendedId(base, id),
                    title = c.getString(1)?.takeIf { it.isNotBlank() } ?: stripExtension(c.getString(2).orEmpty()),
                    durationMs = c.getLong(6),
                    dateAddedSec = c.getLong(7),
                    isVideo = false,
                    artist = artist.ifEmpty { "Unknown artist" },
                    album = c.getString(4).orEmpty(),
                    albumId = c.getLong(5),
                    sizeBytes = c.getLong(8),
                    // MediaStore packs the disc into the thousands: 2005 is disc 2, track 5.
                    track = c.getInt(9),
                    year = c.getInt(10),
                    mimeType = c.getString(11).orEmpty(),
                    genre = if (hasGenre) c.getString(12).orEmpty() else "",
                )
            }
        }
        return out
    }

    /** Describes a file opened from outside the library (file picker or another app). */
    fun describe(context: Context, uri: Uri, mimeHint: String?): MediaEntry {
        val resolver = context.contentResolver
        var name: String? = null
        if (uri.scheme == "content") {
            runCatching {
                resolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use { c ->
                    if (c.moveToFirst()) name = c.getString(0)
                }
            }
        }
        val display = name ?: uri.lastPathSegment?.substringAfterLast('/') ?: "Media"
        val mime = mimeHint ?: runCatching { resolver.getType(uri) }.getOrNull()
        val isVideo = when {
            mime != null -> mime.startsWith("video")
            else -> display.substringAfterLast('.', "").lowercase() in VIDEO_EXTENSIONS
        }
        if (uri.scheme == "http" || uri.scheme == "https") return stream(uri.toString(), isVideo = mime?.startsWith("video"))
        return MediaEntry(uri = uri, title = stripExtension(display), durationMs = 0, dateAddedSec = 0, isVideo = isVideo, mimeType = mime.orEmpty())
    }

    /** Android 10+ gives "Movies/Shows/" directly; older versions give the absolute file path. */
    private fun folderPath(raw: String): String {
        if (raw.isEmpty()) return ""
        val path = if (raw.startsWith("/")) {
            val dir = raw.substringBeforeLast('/')
            // /storage/emulated/0/Movies/x or /storage/XXXX-XXXX/Movies/x
            val match = Regex("^/storage/(emulated/\\d+|[^/]+)/?").find(dir)
            if (match != null) dir.removeRange(match.range) else dir.trimStart('/')
        } else raw
        return path.trim('/')
    }

    /** Builds a playable entry for a typed or shared network address. */
    fun stream(url: String, title: String? = null, isVideo: Boolean? = null): MediaEntry {
        val uri = Uri.parse(url.trim())
        val name = title ?: uri.lastPathSegment?.takeIf { it.isNotBlank() }?.let(::stripExtension) ?: uri.host ?: url
        val ext = uri.lastPathSegment?.substringAfterLast('.', "")?.lowercase().orEmpty()
        val video = isVideo ?: (ext in VIDEO_EXTENSIONS || ext == "m3u8" || ext == "mpd")
        return MediaEntry(uri = uri, title = name, durationMs = 0, dateAddedSec = 0, isVideo = video, isStream = true, subtitle = uri.host.orEmpty())
    }

    private fun stripExtension(name: String) =
        if ('.' in name) name.substringBeforeLast('.') else name

    private val VIDEO_EXTENSIONS = setOf("mp4", "mkv", "webm", "mov", "avi", "m4v", "3gp", "ts", "flv", "wmv")
}
