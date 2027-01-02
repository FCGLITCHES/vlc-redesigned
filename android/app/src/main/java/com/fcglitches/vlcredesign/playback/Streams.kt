package com.fcglitches.vlcredesign.playback

import android.content.Context
import android.net.Uri
import android.util.Base64
import androidx.annotation.OptIn
import androidx.media3.common.PlaybackException
import androidx.media3.common.util.UnstableApi
import androidx.media3.datasource.DataSource
import androidx.media3.datasource.DefaultDataSource
import androidx.media3.datasource.DefaultHttpDataSource
import androidx.media3.datasource.HttpDataSource
import androidx.media3.datasource.ResolvingDataSource
import androidx.media3.exoplayer.ExoPlaybackException
import com.fcglitches.vlcredesign.Updater
import java.net.HttpURLConnection
import java.net.URI
import java.net.URL

/** What a failed item failed on, in words for the screen and as names for the telemetry (never an address). */
class Fault(val message: String, val name: String, val about: List<String>)

@OptIn(UnstableApi::class)
object Streams {
    private const val LIST_BYTES = 8_000_000
    /** More than this makes the queue slow to open and hopeless to scroll. */
    const val MAX_CHANNELS = 1_000

    /** Follows a redirect from http to https and the other way round, and signs in with the name and password written in the address. */
    fun dataSources(context: Context): DataSource.Factory {
        val http = DefaultHttpDataSource.Factory().setUserAgent(Updater.AGENT).setAllowCrossProtocolRedirects(true)
        return ResolvingDataSource.Factory(DefaultDataSource.Factory(context, http)) { spec ->
            login(spec.uri)?.let { spec.withAdditionalHeaders(mapOf("Authorization" to it)) } ?: spec
        }
    }

    private fun login(uri: Uri): String? =
        uri.takeIf { it.scheme == "http" || it.scheme == "https" }?.encodedUserInfo?.takeIf { it.isNotEmpty() }
            ?.let { "Basic " + Base64.encodeToString(Uri.decode(it).toByteArray(), Base64.NO_WRAP) }

    fun fault(e: PlaybackException): Fault {
        val code = generateSequence<Throwable>(e) { it.cause }.take(10).filterIsInstance<HttpDataSource.InvalidResponseCodeException>().firstOrNull()?.responseCode
        val format = (e as? ExoPlaybackException)?.rendererFormat
        val about = listOfNotNull(format?.sampleMimeType, format?.takeIf { it.width > 0 }?.let { "${it.width}x${it.height}" })
            .map { it.replace('/', '.').replace(Regex("[^A-Za-z0-9_.-]"), "_") }
        val message = when (e.errorCode) {
            PlaybackException.ERROR_CODE_IO_BAD_HTTP_STATUS -> when (code) {
                401 -> "This stream needs a name and password"
                403 -> "The server refused this stream. The link may have expired"
                404, 410 -> "There is nothing at this address any more"
                in 500..599 -> "The server has a problem right now. Try again later"
                else -> "The server refused this stream"
            }
            PlaybackException.ERROR_CODE_IO_NETWORK_CONNECTION_FAILED, PlaybackException.ERROR_CODE_IO_NETWORK_CONNECTION_TIMEOUT -> "Can't reach the server. Check the address and your connection"
            PlaybackException.ERROR_CODE_IO_FILE_NOT_FOUND -> "This file is no longer there"
            PlaybackException.ERROR_CODE_IO_NO_PERMISSION -> "VLC isn't allowed to open this file"
            PlaybackException.ERROR_CODE_DECODING_FAILED, PlaybackException.ERROR_CODE_DECODER_INIT_FAILED,
            PlaybackException.ERROR_CODE_DECODING_FORMAT_UNSUPPORTED, PlaybackException.ERROR_CODE_DECODING_FORMAT_EXCEEDS_CAPABILITIES -> "This device can't decode this " + if (format?.sampleMimeType?.startsWith("audio") == true) "sound" else "video"
            PlaybackException.ERROR_CODE_PARSING_MANIFEST_MALFORMED, PlaybackException.ERROR_CODE_PARSING_MANIFEST_UNSUPPORTED -> "This address doesn't lead to a stream VLC can read"
            PlaybackException.ERROR_CODE_PARSING_CONTAINER_MALFORMED, PlaybackException.ERROR_CODE_IO_READ_POSITION_OUT_OF_RANGE -> "This file is damaged, or not all of it is here"
            PlaybackException.ERROR_CODE_PARSING_CONTAINER_UNSUPPORTED -> "VLC can't read this kind of file yet"
            else -> "Can't play this"
        }
        return Fault(message, e.errorCodeName + if (code != null) ".$code" else "", about)
    }

    sealed interface Found {
        /** A list of channels or songs: title and address. */
        class Channels(val list: List<Pair<String, String>>, val all: Int) : Found
        /** One stream after all, at an address that doesn't say so. */
        data object Hls : Found
        data object WebPage : Found
    }

    /** A playlist file on the device. Only addresses in it can be followed: Android doesn't let the app at the files beside it. Blocking. */
    fun look(context: Context, file: Uri): Found? = runCatching {
        context.contentResolver.openInputStream(file)?.use { it.readUpTo(LIST_BYTES) }?.toString(Charsets.UTF_8)?.removePrefix("\uFEFF")?.let { read(it, "") as? Found.Channels }
    }.getOrNull()

    /** Looks at what an address that wouldn't play really leads to. Blocking. */
    fun look(address: String): Found? = runCatching {
        var url = URL(address)
        repeat(6) {
            val c = url.openConnection() as HttpURLConnection
            try {
                c.connectTimeout = 10_000
                c.readTimeout = 10_000
                c.instanceFollowRedirects = false
                c.setRequestProperty("User-Agent", Updater.AGENT)
                login(Uri.parse(url.toString()))?.let { c.setRequestProperty("Authorization", it) }
                if (c.responseCode in 300..399) {
                    url = URL(url, c.getHeaderField("Location") ?: return null)
                    return@repeat
                }
                if (c.responseCode != 200) return null
                val text = c.inputStream.use { it.readUpTo(LIST_BYTES) }.toString(Charsets.UTF_8).removePrefix("\uFEFF")
                return read(text, url.toString())
            } finally {
                c.disconnect()
            }
        }
        null
    }.getOrNull()

    private fun java.io.InputStream.readUpTo(max: Int): ByteArray {
        val out = java.io.ByteArrayOutputStream()
        val buffer = ByteArray(64 * 1024)
        while (out.size() < max) {
            val n = read(buffer, 0, minOf(buffer.size, max - out.size()))
            if (n < 0) break
            // Not text: a film or a picture, which isn't worth fetching here.
            if (out.size() == 0 && buffer.take(n).any { it == 0.toByte() }) return ByteArray(0)
            out.write(buffer, 0, n)
        }
        return out.toByteArray()
    }

    internal fun read(text: String, base: String): Found? {
        val start = text.trimStart()
        if (start.startsWith("#EXTM3U") && ("#EXT-X-STREAM-INF" in text || "#EXT-X-TARGETDURATION" in text)) return Found.Hls
        if (start.startsWith("<!doctype html", true) || start.startsWith("<html", true)) return Found.WebPage
        val found = if (start.startsWith("[playlist]", true)) pls(text) else if (start.startsWith("#EXTM3U")) m3u(text) else return null
        // A list with a single address of its own would only lead in a circle.
        val list = found.mapNotNull { (title, at) -> resolve(base, at)?.takeIf { it != base }?.let { title.ifBlank { it.substringAfterLast('/') } to it } }
        return if (list.isEmpty()) null else Found.Channels(list.take(MAX_CHANNELS), list.size)
    }

    private fun resolve(base: String, at: String): String? =
        if ("://" in at) at else if (base.isEmpty()) null else runCatching { URI(base).resolve(at.replace(" ", "%20")).toString() }.getOrNull()

    private fun m3u(text: String): List<Pair<String, String>> {
        val out = ArrayList<Pair<String, String>>()
        var title = ""
        for (raw in text.lineSequence()) {
            val line = raw.trim()
            when {
                line.startsWith("#EXTINF", true) -> title = name(line)
                line.isEmpty() || line.startsWith("#") -> {}
                else -> { out += title to line; title = "" }
            }
        }
        return out
    }

    /** The text after the first comma that isn't inside quotes: #EXTINF:-1 group-title="News, world",Channel 4 */
    private fun name(line: String): String {
        var quoted = false
        line.forEachIndexed { i, c -> if (c == '"') quoted = !quoted else if (c == ',' && !quoted) return line.substring(i + 1).trim() }
        return ""
    }

    private fun pls(text: String): List<Pair<String, String>> {
        val values = text.lineSequence().mapNotNull { l -> l.split('=', limit = 2).takeIf { it.size == 2 }?.let { it[0].trim().lowercase() to it[1].trim() } }.toMap()
        return values.keys.filter { it.startsWith("file") }.sortedBy { it.drop(4).toIntOrNull() ?: 0 }.map { (values["title" + it.drop(4)] ?: "") to values.getValue(it) }
    }
}
