package com.fcglitches.vlcredesign.playback

import android.media.audiofx.BassBoost
import android.media.audiofx.Equalizer
import android.media.audiofx.LoudnessEnhancer
import android.media.audiofx.Virtualizer
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.fcglitches.vlcredesign.Settings

/** What the device's equalizer offers, for the Audio panel to lay out its bands and presets. */
data class EqInfo(
    val bandFrequenciesHz: List<Int>,
    val minLevel: Int,
    val maxLevel: Int,
    val presets: List<String>,
)

/**
 * Equalizer, bass boost, virtualizer and volume boost bound to the player's audio session.
 * Devices may refuse any of them (some OEM builds disable audio effects), so each one is
 * optional and failures leave playback untouched.
 */
class AudioEffects(private val settings: Settings) {
    private var eq: Equalizer? = null
    private var bass: BassBoost? = null
    private var virtualizer: Virtualizer? = null
    private var loudness: LoudnessEnhancer? = null

    var info by mutableStateOf<EqInfo?>(null); private set

    fun attach(sessionId: Int) {
        release()
        if (sessionId == 0) return
        eq = runCatching { Equalizer(0, sessionId) }.getOrNull()
        bass = runCatching { BassBoost(0, sessionId) }.getOrNull()
        virtualizer = runCatching { Virtualizer(0, sessionId) }.getOrNull()
        loudness = runCatching { LoudnessEnhancer(sessionId) }.getOrNull()
        info = eq?.let { e ->
            runCatching {
                val range = e.bandLevelRange
                EqInfo(
                    bandFrequenciesHz = (0 until e.numberOfBands).map { e.getCenterFreq(it.toShort()) / 1000 },
                    minLevel = range[0].toInt(),
                    maxLevel = range[1].toInt(),
                    presets = (0 until e.numberOfPresets).map { e.getPresetName(it.toShort()) },
                )
            }.getOrNull()
        }
        apply()
    }

    /** Pushes the current settings into the effects; call after any audio setting changes. */
    fun apply() {
        eq?.let { e ->
            runCatching {
                e.enabled = settings.eqEnabled
                if (settings.eqEnabled) {
                    val preset = settings.eqPreset
                    if (preset >= 0 && preset < e.numberOfPresets) {
                        e.usePreset(preset.toShort())
                    } else {
                        bandLevels().forEachIndexed { i, level ->
                            if (i < e.numberOfBands) e.setBandLevel(i.toShort(), level.toShort())
                        }
                    }
                }
            }
        }
        bass?.let { b ->
            runCatching {
                b.enabled = settings.bassBoost > 0
                if (b.strengthSupported) b.setStrength(settings.bassBoost.coerceIn(0, 1000).toShort())
            }
        }
        virtualizer?.let { v ->
            runCatching {
                v.enabled = settings.virtualizer > 0
                if (v.strengthSupported) v.setStrength(settings.virtualizer.coerceIn(0, 1000).toShort())
            }
        }
        loudness?.let { l ->
            runCatching {
                l.setTargetGain(settings.volumeBoost.coerceAtLeast(0))
                l.enabled = settings.volumeBoost > 0
            }
        }
    }

    /** Current band levels in millibels: the custom ones, or the preset's when one is chosen. */
    fun bandLevels(): List<Int> {
        val e = eq
        val saved = settings.eqBands.split(',').mapNotNull { it.trim().toIntOrNull() }
        if (settings.eqPreset < 0 || e == null) {
            val count = info?.bandFrequenciesHz?.size ?: saved.size
            return List(count) { saved.getOrElse(it) { 0 } }
        }
        return runCatching {
            if (e.currentPreset.toInt() != settings.eqPreset) e.usePreset(settings.eqPreset.toShort())
            (0 until e.numberOfBands).map { e.getBandLevel(it.toShort()).toInt() }
        }.getOrDefault(saved)
    }

    /** Moving a band switches to a custom curve that starts from what was showing. */
    fun setBand(index: Int, level: Int) {
        val levels = bandLevels().toMutableList()
        if (index !in levels.indices) return
        levels[index] = level
        settings.eqBands = levels.joinToString(",")
        settings.eqPreset = -1
        apply()
    }

    fun release() {
        listOf(eq, bass, virtualizer, loudness).forEach { fx -> runCatching { fx?.release() } }
        eq = null
        bass = null
        virtualizer = null
        loudness = null
    }
}
