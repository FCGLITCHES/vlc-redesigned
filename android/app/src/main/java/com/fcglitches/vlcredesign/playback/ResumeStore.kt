package com.fcglitches.vlcredesign.playback

import android.content.Context
import android.content.SharedPreferences
import androidx.core.content.edit

/**
 * Where each media item was left off, keyed by media id (the content URI string).
 * Entries near either end are dropped: there is nothing worth resuming there.
 */
class ResumeStore(context: Context) {
    data class Entry(val id: String, val positionMs: Long, val durationMs: Long, val updatedAt: Long) {
        val progress: Float
            get() = if (durationMs > 0) (positionMs.toFloat() / durationMs).coerceIn(0f, 1f) else 0f
        val remainingMs: Long
            get() = (durationMs - positionMs).coerceAtLeast(0)
    }

    private val prefs = context.applicationContext.getSharedPreferences("resume", Context.MODE_PRIVATE)

    fun get(id: String): Entry? = prefs.getString(id, null)?.let { parse(id, it) }

    fun save(id: String, positionMs: Long, durationMs: Long) {
        val duration = if (durationMs > 0) durationMs else get(id)?.durationMs ?: 0
        val nearStart = positionMs < MIN_MS
        val nearEnd = duration > 0 && duration - positionMs < END_MS
        if (nearStart || nearEnd) {
            if (prefs.contains(id)) prefs.edit { remove(id) }
            return
        }
        prefs.edit { putString(id, "$positionMs|$duration|${System.currentTimeMillis()}") }
    }

    fun clear(id: String) {
        if (prefs.contains(id)) prefs.edit { remove(id) }
    }

    fun clearAll() = prefs.edit { clear() }

    /** Most recently played first. */
    fun all(): List<Entry> = prefs.all
        .mapNotNull { (key, value) -> (value as? String)?.let { parse(key, it) } }
        .sortedByDescending { it.updatedAt }

    fun register(listener: SharedPreferences.OnSharedPreferenceChangeListener) =
        prefs.registerOnSharedPreferenceChangeListener(listener)

    fun unregister(listener: SharedPreferences.OnSharedPreferenceChangeListener) =
        prefs.unregisterOnSharedPreferenceChangeListener(listener)

    private fun parse(id: String, raw: String): Entry? {
        val parts = raw.split('|')
        if (parts.size != 3) return null
        return Entry(
            id = id,
            positionMs = parts[0].toLongOrNull() ?: return null,
            durationMs = parts[1].toLongOrNull() ?: 0,
            updatedAt = parts[2].toLongOrNull() ?: 0,
        )
    }

    private companion object {
        const val MIN_MS = 5_000L
        const val END_MS = 10_000L
    }
}
