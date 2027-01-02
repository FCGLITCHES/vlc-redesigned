package com.fcglitches.vlcredesign

import android.content.Context
import android.content.SharedPreferences
import androidx.compose.runtime.MutableState
import androidx.compose.runtime.mutableStateOf
import androidx.core.content.edit
import kotlin.properties.ReadWriteProperty
import kotlin.reflect.KProperty

/**
 * App preferences, backed by SharedPreferences and exposed as Compose state so screens
 * recompose when a toggle changes. One instance per process: the activity and the
 * playback service read the same values.
 */
class Settings private constructor(context: Context) {
    private val prefs = context.applicationContext.getSharedPreferences("settings", Context.MODE_PRIVATE)

    // Playback
    /** Keep playing when the app leaves the screen (home, app switch, screen off, swiped from recents). */
    var backgroundPlay by pref(true)
    /** Start media where it was left off. */
    var resumePlayback by pref(true)
    /** Seconds jumped by the skip buttons and by double-tapping the sides of the video. */
    var skipSeconds by pref(10)
    /** Shrink video into a floating window when leaving the app while it plays. */
    var autoPip by pref(true)
    var showStatistics by pref(false)
    var rememberSpeed by pref(false)
    var lastSpeed by pref(1f)

    // Video
    var defaultZoom by pref(0)
    var swipeGestures by pref(true)
    var doubleTapSeek by pref(true)
    var autoRotate by pref(true)

    // Audio
    var eqEnabled by pref(false)
    /** Preset index, or -1 for custom band levels. */
    var eqPreset by pref(0)
    /** Custom band levels in millibels, comma separated. */
    var eqBands by pref("")
    var bassBoost by pref(0)
    var virtualizer by pref(0)
    /** LoudnessEnhancer gain in millibels (0 = off). */
    var volumeBoost by pref(0)
    var preferredAudioLanguage by pref("")

    // Subtitles
    var preferredSubtitleLanguage by pref("")
    /** Multiplier on the default subtitle size. */
    var subtitleScale by pref(1f)
    var subtitleColor by pref(0xFFFFFFFF.toInt())
    var subtitleBackground by pref(false)
    var subtitleOutline by pref(true)
    var embeddedSubtitleStyles by pref(true)

    // Library
    var videoGrid by pref(true)
    var videoSort by pref("Newest")
    var songSort by pref("TitleAsc")
    var showFolders by pref(false)

    /** The steps of the first start were gone through. */
    var welcomed by pref(false)

    // About and privacy
    var autoUpdate by pref(true)
    /** Anonymous usage and errors: on until turned off, but nothing is sent before [telemetryShown]. */
    var telemetry by pref(true)
    /** The user has seen that telemetry is on and where to turn it off. */
    var telemetryShown by pref(false)
    /** The user has also seen that it says what the device is, which it didn't in 0.5.0. Until then it leaves that out. */
    var telemetryDeviceShown by pref(false)

    private fun <T> pref(default: T) = Pref(default)

    private inner class Pref<T>(private val default: T) : ReadWriteProperty<Any?, T> {
        private var state: MutableState<T>? = null

        private fun state(key: String): MutableState<T> = state ?: mutableStateOf(read(prefs, key, default)).also { state = it }

        override fun getValue(thisRef: Any?, property: KProperty<*>): T = state(property.name).value

        override fun setValue(thisRef: Any?, property: KProperty<*>, value: T) {
            if (state(property.name).value != value && property.name !in SILENT) Usage.count("changed." + property.name.lowercase())
            state(property.name).value = value
            prefs.edit { write(this, property.name, value) }
        }
    }

    companion object {
        val SKIP_CHOICES = listOf(5, 10, 15, 30)
        /** Written by the app itself, so not a setting someone changed. */
        private val SILENT = setOf("lastSpeed", "welcomed", "telemetry", "telemetryShown", "telemetryDeviceShown")

        @Suppress("UNCHECKED_CAST")
        private fun <T> read(prefs: SharedPreferences, key: String, default: T): T = when (default) {
            is Boolean -> prefs.getBoolean(key, default)
            is Int -> prefs.getInt(key, default)
            is Float -> prefs.getFloat(key, default)
            is String -> prefs.getString(key, default)
            else -> error("unsupported preference type")
        } as T

        private fun write(editor: SharedPreferences.Editor, key: String, value: Any?) {
            when (value) {
                is Boolean -> editor.putBoolean(key, value)
                is Int -> editor.putInt(key, value)
                is Float -> editor.putFloat(key, value)
                is String -> editor.putString(key, value)
            }
        }

        @Volatile private var instance: Settings? = null

        fun get(context: Context): Settings =
            instance ?: synchronized(this) { instance ?: Settings(context).also { instance = it } }
    }
}
