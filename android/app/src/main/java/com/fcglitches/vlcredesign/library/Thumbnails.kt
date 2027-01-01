package com.fcglitches.vlcredesign.library

import android.content.ContentUris
import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Color
import android.media.MediaMetadataRetriever
import android.net.Uri
import android.os.Build
import android.provider.MediaStore
import android.util.LruCache
import android.util.Size
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.produceState
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.platform.LocalContext
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withContext
import java.util.Collections

/** Video frames and album art, decoded off the main thread and kept in a small memory cache. */
object Thumbnails {
    private const val WIDTH = 480
    private const val HEIGHT = 270
    private const val GRID = 24
    private const val DARK = 32f

    private val cache = object : LruCache<String, ImageBitmap>(40 * 1024 * 1024) {
        override fun sizeOf(key: String, value: ImageBitmap) = value.width * value.height * 4
    }
    private val missing: MutableSet<String> = Collections.synchronizedSet(HashSet())
    private val gate = Semaphore(4)

    fun cached(entry: MediaEntry): ImageBitmap? = cache.get(entry.id)

    fun isMissing(entry: MediaEntry) = entry.id in missing

    suspend fun load(context: Context, entry: MediaEntry): ImageBitmap? {
        cache.get(entry.id)?.let { return it }
        if (entry.id in missing) return null
        return gate.withPermit {
            withContext(Dispatchers.IO) {
                val bitmap = fromMediaStore(context, entry.uri)?.takeUnless { entry.isVideo && isNearlyBlack(it) }
                    ?: fromAlbumArt(context, entry)
                    ?: fromRetriever(context, entry)
                bitmap?.asImageBitmap()?.also { cache.put(entry.id, it) } ?: run {
                    missing += entry.id
                    null
                }
            }
        }
    }

    private fun fromMediaStore(context: Context, uri: Uri): Bitmap? {
        if (Build.VERSION.SDK_INT < 29 || uri.authority != MediaStore.AUTHORITY) return null
        return runCatching { context.contentResolver.loadThumbnail(uri, Size(WIDTH, HEIGHT), null) }.getOrNull()
    }

    @Suppress("DEPRECATION")
    private fun fromAlbumArt(context: Context, entry: MediaEntry): Bitmap? {
        if (entry.isVideo || entry.albumId <= 0 || Build.VERSION.SDK_INT >= 29) return null
        val art = ContentUris.withAppendedId(Uri.parse("content://media/external/audio/albumart"), entry.albumId)
        return runCatching {
            context.contentResolver.openInputStream(art)?.use { decodeScaled(it.readBytes()) }
        }.getOrNull()
    }

    private fun fromRetriever(context: Context, entry: MediaEntry): Bitmap? {
        val retriever = MediaMetadataRetriever()
        return try {
            retriever.setDataSource(context, entry.uri)
            if (entry.isVideo) {
                videoFrame(retriever)
            } else {
                retriever.embeddedPicture?.let(::decodeScaled)
            }
        } catch (_: Exception) {
            null
        } finally {
            runCatching { retriever.release() }
        }
    }

    /**
     * Films often open on black or fade in, so look further in until a frame shows something. The last try is kept
     * even when it is dark too: then the film really is.
     */
    private fun videoFrame(retriever: MediaMetadataRetriever): Bitmap? {
        val durationUs = (retriever.extractMetadata(MediaMetadataRetriever.METADATA_KEY_DURATION)?.toLongOrNull() ?: 0) * 1000
        val times = if (durationUs <= 0) listOf(1_000_000L) else listOf(1_000_000L, durationUs / 10, durationUs / 4, durationUs / 2)
        var best: Bitmap? = null
        for (time in times.distinct()) {
            val frame = retriever.getFrameAtTime(time, MediaMetadataRetriever.OPTION_CLOSEST_SYNC)?.let(::scaleDown) ?: continue
            best = frame
            if (!isNearlyBlack(frame)) break
        }
        return best
    }

    /** Samples a coarse grid: nearly black means hardly a point brighter than a dark grey. */
    private fun isNearlyBlack(source: Bitmap): Boolean {
        // Hardware bitmaps can't be read pixel by pixel.
        val bitmap = if (source.config == Bitmap.Config.HARDWARE) source.copy(Bitmap.Config.ARGB_8888, false) ?: return false else source
        var lit = 0
        for (y in 0 until GRID) for (x in 0 until GRID) {
            val c = bitmap.getPixel((x * 2 + 1) * bitmap.width / (GRID * 2), (y * 2 + 1) * bitmap.height / (GRID * 2))
            if (Color.red(c) * 0.3f + Color.green(c) * 0.59f + Color.blue(c) * 0.11f > DARK) lit++
        }
        return lit < GRID * GRID * 0.03f
    }

    fun decodeScaled(bytes: ByteArray): Bitmap? {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(bytes, 0, bytes.size, bounds)
        var sample = 1
        while (bounds.outWidth / (sample * 2) >= WIDTH && bounds.outHeight / (sample * 2) >= HEIGHT) sample *= 2
        return BitmapFactory.decodeByteArray(bytes, 0, bytes.size, BitmapFactory.Options().apply { inSampleSize = sample })
    }

    private fun scaleDown(source: Bitmap): Bitmap {
        if (source.width <= WIDTH) return source
        val height = (source.height * WIDTH.toFloat() / source.width).toInt().coerceAtLeast(1)
        return Bitmap.createScaledBitmap(source, WIDTH, height, true).also { if (it !== source) source.recycle() }
    }
}

@Composable
fun rememberThumbnail(entry: MediaEntry?): ImageBitmap? {
    val context = LocalContext.current
    val state by produceState(initialValue = entry?.let(Thumbnails::cached), entry?.id) {
        // produceState keeps its holder across key changes, so drop the previous item's image.
        value = entry?.let(Thumbnails::cached)
        if (entry != null && value == null && !Thumbnails.isMissing(entry)) value = Thumbnails.load(context, entry)
    }
    return state
}
