package com.fcglitches.vlcredesign.data

import android.util.Xml
import org.xmlpull.v1.XmlPullParser
import java.net.HttpURLConnection
import java.net.URL
import java.text.SimpleDateFormat
import java.util.Locale

data class Episode(
    val title: String,
    val url: String,
    val publishedAt: Long,
    val durationMs: Long,
    val description: String,
    val isVideo: Boolean,
)

data class Feed(val podcast: Podcast, val episodes: List<Episode>)

/** Minimal RSS 2.0 / iTunes podcast reader: channel title, author, artwork and enclosures. */
object PodcastFeed {
    fun fetch(url: String): Feed {
        val connection = (URL(url).openConnection() as HttpURLConnection).apply {
            connectTimeout = 15_000
            readTimeout = 20_000
            instanceFollowRedirects = true
            setRequestProperty("User-Agent", "VLC-Redesign-Android")
        }
        try {
            if (connection.responseCode !in 200..299) error("The server answered ${connection.responseCode}")
            return connection.inputStream.use { parse(url, it) }
        } finally {
            connection.disconnect()
        }
    }

    private fun parse(url: String, input: java.io.InputStream): Feed {
        val parser = Xml.newPullParser()
        parser.setFeature(XmlPullParser.FEATURE_PROCESS_NAMESPACES, false)
        parser.setInput(input, null)

        var channelTitle = ""
        var author = ""
        var image: String? = null
        val episodes = ArrayList<Episode>()

        var inItem = false
        var inImage = false
        var title = ""
        var enclosure = ""
        var type = ""
        var date = 0L
        var duration = 0L
        var description = ""
        var text = StringBuilder()

        while (parser.next() != XmlPullParser.END_DOCUMENT) {
            when (parser.eventType) {
                XmlPullParser.START_TAG -> {
                    text = StringBuilder()
                    when (parser.name) {
                        "item" -> {
                            inItem = true
                            title = ""; enclosure = ""; type = ""; date = 0; duration = 0; description = ""
                        }
                        "image" -> inImage = true
                        "enclosure" -> if (inItem) {
                            enclosure = parser.getAttributeValue(null, "url").orEmpty()
                            type = parser.getAttributeValue(null, "type").orEmpty()
                        }
                        "itunes:image" -> if (!inItem && image == null) image = parser.getAttributeValue(null, "href")
                    }
                }
                XmlPullParser.TEXT, XmlPullParser.CDSECT -> text.append(parser.text)
                XmlPullParser.END_TAG -> {
                    val value = text.toString().trim()
                    when (parser.name) {
                        "title" -> if (inItem) title = value else if (!inImage && channelTitle.isEmpty()) channelTitle = value
                        "itunes:author" -> if (!inItem) author = value
                        "url" -> if (inImage && image == null) image = value
                        "image" -> inImage = false
                        "pubDate" -> if (inItem) date = parseDate(value)
                        "itunes:duration" -> if (inItem) duration = parseDuration(value)
                        "description", "itunes:summary" -> if (inItem && description.isEmpty()) description = stripHtml(value)
                        "item" -> {
                            inItem = false
                            if (enclosure.isNotEmpty()) {
                                episodes += Episode(title.ifEmpty { "Episode" }, enclosure, date, duration, description, type.startsWith("video"))
                            }
                        }
                    }
                    text = StringBuilder()
                }
            }
        }
        return Feed(Podcast(url, channelTitle.ifEmpty { url }, author, image), episodes)
    }

    private val dateFormats = listOf("EEE, dd MMM yyyy HH:mm:ss Z", "EEE, dd MMM yyyy HH:mm:ss zzz", "EEE, d MMM yyyy HH:mm:ss Z", "dd MMM yyyy HH:mm:ss Z")

    private fun parseDate(value: String): Long {
        for (f in dateFormats) {
            runCatching { return SimpleDateFormat(f, Locale.US).parse(value)!!.time }
        }
        return 0
    }

    /** "3600", "59:12" or "1:02:03". */
    private fun parseDuration(value: String): Long {
        val parts = value.split(':').map { it.trim().toLongOrNull() ?: return 0 }
        val seconds = parts.fold(0L) { acc, p -> acc * 60 + p }
        return seconds * 1000
    }

    private fun stripHtml(s: String) = s.replace(Regex("<[^>]+>"), " ").replace(Regex("\\s+"), " ").trim()
}
