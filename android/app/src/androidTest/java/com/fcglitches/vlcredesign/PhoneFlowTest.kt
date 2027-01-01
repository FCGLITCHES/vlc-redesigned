package com.fcglitches.vlcredesign

import android.content.Context
import android.media.AudioManager
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.uiautomator.By
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeFalse
import org.junit.Before
import org.junit.FixMethodOrder
import org.junit.Test
import org.junit.runner.RunWith
import org.junit.runners.MethodSorters
import java.util.regex.Pattern

/**
 * The main path on a phone, by touch. Needs two videos named "Test film" and "Second film" and the song
 * "Voxel Revolution" in the device's library.
 */
@RunWith(AndroidJUnit4::class)
@FixMethodOrder(MethodSorters.NAME_ASCENDING)
class PhoneFlowTest {
    private val s = Screen()

    @Before
    fun start() {
        assumeFalse("Phone only", s.isTv)
        s.device.setOrientationNatural()
        s.shell("am force-stop $APP")
        s.open()
    }

    @Test
    fun a_opensToHome() {
        s.need(By.text("VLC"))
        s.need(By.text("Home"))
        s.need(By.text("Recently added"))
        s.pause(1500)
        s.shot("phone-home")
    }

    @Test
    fun b_videosListsBothFilms() {
        s.tap(By.text("Videos"))
        s.need(By.textStartsWith("2 videos"))
        s.need(By.text("Test film"))
        s.need(By.text("Second film"))
        s.pause(3000)
        s.shot("phone-videos")
    }

    @Test
    fun c_filmPlaysPausesAndSeeks() {
        s.tap(By.text("Videos"))
        s.tap(By.text("Second film"))
        s.waitFor("the film plays") { s.session()?.playing == true }
        val from = s.session()!!.positionMs
        s.waitFor("time advances") { s.session()!!.positionMs > from + 2000 }
        s.pause(1500)
        showControls()
        s.shot("phone-player")
        s.tap(By.desc("Pause"))
        s.waitFor("it pauses") { s.session()?.paused == true }
        val stopped = s.session()!!.positionMs
        s.pause(1200)
        assertTrue("Time moves while paused", s.session()!!.positionMs == stopped)

        s.tap(By.desc("Forward 10 seconds"))
        s.waitFor("it jumps ahead") { s.session()!!.positionMs >= minOf(stopped + 9_000, 14_000) }

        // The seek bar sits level with the time left, which is to its right.
        val left = s.need(By.text(Pattern.compile("-\\d+:\\d\\d"))).visibleBounds
        val w = s.device.displayWidth
        val before = s.session()!!.positionMs
        s.device.click((w * 0.4f).toInt(), left.centerY())
        s.waitFor("a tap on the seek bar moves it") { kotlin.math.abs(s.session()!!.positionMs - before) > 3_000 }
        s.tap(By.desc("Play"))
        s.waitFor("it plays on") { s.session()?.playing == true }
        s.device.pressBack()
        s.need(By.textStartsWith("2 videos"))
    }

    @Test
    fun d_songKeepsPlayingAfterHome() {
        s.tap(By.text("Music"))
        s.tap(By.text("Voxel Revolution"))
        s.waitFor("the song plays") { s.session()?.playing == true }
        s.pause(1500)
        s.shot("phone-song")
        s.device.pressHome()
        s.pause(1500)
        val from = s.session()!!.positionMs
        s.pause(5000)
        val now = s.session()!!
        assertTrue("Stopped after Home: $now", now.playing && now.positionMs > from + 4000)
        val audio = s.context.getSystemService(Context.AUDIO_SERVICE) as AudioManager
        assertTrue("Nothing is sounding", audio.isMusicActive)
        s.shell("am start -n $APP/.MainActivity")
        s.tap(By.desc("Pause"))
    }

    private fun showControls() {
        // Android explains full screen once per device, on top of the film.
        s.find(By.text("Got it"), 1_500)?.click()
        if (s.find(By.desc("Pause"), 400) == null) s.device.click(s.device.displayWidth / 2, (s.device.displayHeight * 0.4f).toInt())
        s.need(By.desc("Pause"))
    }
}
