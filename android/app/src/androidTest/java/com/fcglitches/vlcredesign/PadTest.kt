package com.fcglitches.vlcredesign

import android.content.Context
import android.media.AudioManager
import android.view.InputDevice.SOURCE_GAMEPAD
import android.view.InputDevice.SOURCE_KEYBOARD
import android.view.KeyEvent.KEYCODE_BUTTON_A
import android.view.KeyEvent.KEYCODE_BUTTON_B
import android.view.KeyEvent.KEYCODE_BUTTON_L1
import android.view.KeyEvent.KEYCODE_BUTTON_L2
import android.view.KeyEvent.KEYCODE_BUTTON_R1
import android.view.KeyEvent.KEYCODE_BUTTON_R2
import android.view.KeyEvent.KEYCODE_BUTTON_START
import android.view.KeyEvent.KEYCODE_BUTTON_X
import android.view.KeyEvent.KEYCODE_BUTTON_Y
import android.view.KeyEvent.KEYCODE_DPAD_CENTER
import android.view.KeyEvent.KEYCODE_DPAD_DOWN
import android.view.KeyEvent.KEYCODE_DPAD_LEFT
import android.view.KeyEvent.KEYCODE_DPAD_RIGHT
import android.view.KeyEvent.KEYCODE_DPAD_UP
import android.view.KeyEvent.KEYCODE_HOME
import android.view.MotionEvent.AXIS_BRAKE
import android.view.MotionEvent.AXIS_GAS
import android.view.MotionEvent.AXIS_HAT_X
import android.view.MotionEvent.AXIS_LTRIGGER
import android.view.MotionEvent.AXIS_RTRIGGER
import android.view.MotionEvent.AXIS_RZ
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.uiautomator.By
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.FixMethodOrder
import org.junit.Test
import org.junit.runner.RunWith
import org.junit.runners.MethodSorters
import java.util.regex.Pattern

/**
 * The app with a game controller, on a television and on a phone. The events are made up here, with the sources and
 * axes a controller reports. Needs "Test film", "Second film" and "Long film" (over 3 minutes) in the device's library.
 */
@RunWith(AndroidJUnit4::class)
@FixMethodOrder(MethodSorters.NAME_ASCENDING)
class PadTest {
    private val s = Screen()

    @Before
    fun start() {
        s.shell("am force-stop $APP")
        if (!s.isTv) s.device.setOrientationNatural()
        s.device.pressKeyCode(KEYCODE_HOME)
        s.open()
        s.stick = true
        if (s.isTv) {
            s.press(KEYCODE_DPAD_LEFT)
            s.go("Videos")
            s.pad(KEYCODE_BUTTON_A)
        } else {
            // Picked up after using the screen: the first push only brings the outline back.
            s.tap(By.text("Videos"))
            s.need(By.textContains(" videos"))
            for (i in 0..2) if (s.focus()?.label.isNullOrEmpty()) s.press(KEYCODE_DPAD_DOWN)
        }
        s.need(By.textContains(" videos"))
        s.pause(600)
    }

    private fun play() {
        s.go("Long film")
        s.pad(KEYCODE_BUTTON_A)
        s.waitFor("A opens the film") { s.session()?.playing == true }
        s.pause(1500)
        // Android explains full screen once per phone, on top of the film.
        s.find(By.text("Got it"), if (s.isTv) 0 else 1_500)?.let { it.click(); s.pause(500) }
    }

    private fun position() = s.session()!!.positionMs

    /** [action] while paused moves the film by [by] ms, once. */
    private fun jumps(what: String, by: Long, action: () -> Unit) {
        val from = position()
        action()
        s.pause(700)
        val moved = position() - from
        assertTrue("$what moved the film by $moved ms instead of $by", moved in by - 900..by + 900)
    }

    private fun toggles(what: String, action: () -> Unit) {
        val playing = s.session()!!.playing
        action()
        s.pause(900)
        assertEquals("$what should have toggled once", !playing, s.session()!!.playing)
    }

    @Test
    fun a_stickAndPadMoveFocus() {
        val places = listOf("Test film", "Second film", "Long film").associateWith { s.need(By.text(it)).visibleBounds }
        val corner = places.minBy { (_, at) -> at.top * 10_000 + at.left }.key
        val first = s.go(corner)
        for (hat in listOf(false, true)) {
            s.push(KEYCODE_DPAD_RIGHT, hat = hat)
            s.pause(300)
            val second = s.assertFocusVisible("one to the right")
            assertEquals("Right leaves the row", first.bounds.centerY().toFloat(), second.bounds.centerY().toFloat(), 40f)
            assertTrue("Right skips a film", second.bounds.left in first.bounds.centerX()..first.bounds.right + 120)
            s.push(KEYCODE_DPAD_LEFT, hat = hat)
            s.pause(300)
            assertEquals(first.label, s.assertFocusVisible("back on the first").label)
        }
        s.push(KEYCODE_DPAD_RIGHT, far = 0.3f)
        s.pause(300)
        assertEquals("The stick has no dead zone", first.label, s.focus()?.label)

        // From the far side it takes at least two steps to the rail on a television, or to the top bar on a phone.
        val far = places.maxBy { (_, at) -> if (s.isTv) at.left else at.top }.key
        val away = if (s.isTv) KEYCODE_DPAD_LEFT else KEYCODE_DPAD_UP
        val from = s.go(far)
        s.push(away)
        s.pause(300)
        val step = s.assertFocusVisible("after one push")
        assertNotEquals(from, step)
        s.go(far)
        s.push(away, ms = 1200)
        s.pause(300)
        val held = s.assertFocusVisible("after holding the stick")
        assertTrue("Holding the stick doesn't repeat: $step, $held", held.bounds.left < step.bounds.left - 40 || held.bounds.top < step.bounds.top - 40)
        s.shot(if (s.isTv) "tv-pad-rail" else "phone-pad-focus")
    }

    @Test
    fun b_libraryButtons() {
        s.go("Second film")
        s.pad(KEYCODE_BUTTON_Y)
        s.need(By.text("Play next"))
        s.pad(KEYCODE_BUTTON_B)
        s.pause(700)
        assertNull("B doesn't close the menu", s.find(By.text("Play next"), 100))
        s.need(By.textContains(" videos"))
        s.go("Second film")
        s.hold(KEYCODE_BUTTON_A, 900, SOURCE_GAMEPAD)
        s.need(By.text("Play next"))
        s.pause(400)
        s.pad(KEYCODE_BUTTON_B)
        s.pause(700)
        s.need(By.textContains(" videos"))
        // Without a meaning here, and not OK or Back either.
        for (b in listOf(KEYCODE_BUTTON_X, KEYCODE_BUTTON_L1, KEYCODE_BUTTON_R1, KEYCODE_BUTTON_L2, KEYCODE_BUTTON_R2)) s.pad(b)
        s.need(By.textContains(" videos"))

        play()
        for (i in 0..2) if (s.find(By.textContains(" videos"), 700) == null) s.pad(KEYCODE_BUTTON_B)
        s.need(By.textContains(" videos"))
        toggles("Start in the library") { s.pad(KEYCODE_BUTTON_START) }
        s.pad(KEYCODE_BUTTON_B)
        s.need(By.text(Pattern.compile("Recently (played|added)")))
        assertTrue("B leaves the app from Videos", s.inFront())
    }

    @Test
    fun c_playerButtons() {
        play()
        toggles("A") { s.pad(KEYCODE_BUTTON_A) }
        s.assertFocusVisible("on the seek bar")
        s.shot(if (s.isTv) "tv-pad-player" else "phone-pad-player")
        toggles("A") { s.pad(KEYCODE_BUTTON_A) }
        toggles("Start") { s.pad(KEYCODE_BUTTON_START) }

        jumps("The stick to the right", 10_000) { s.push(KEYCODE_DPAD_RIGHT) }
        jumps("The stick to the left", -10_000) { s.push(KEYCODE_DPAD_LEFT) }
        jumps("The D-pad to the right", 10_000) { s.push(KEYCODE_DPAD_RIGHT, hat = true) }
        jumps("R2", 10_000) { s.pad(KEYCODE_BUTTON_R2) }
        jumps("L2", -10_000) { s.pad(KEYCODE_BUTTON_L2) }
        for (axis in listOf(AXIS_RTRIGGER, AXIS_GAS)) jumps("R2 as an axis", 10_000) { s.axes(axis to 1f); s.pause(100); s.axes() }
        for (axis in listOf(AXIS_LTRIGGER, AXIS_BRAKE)) jumps("L2 as an axis", -10_000) { s.axes(axis to 1f); s.pause(100); s.axes() }
        var from = position()
        s.push(KEYCODE_DPAD_RIGHT, ms = 2_000)
        s.waitFor("holding the stick scrubs") { position() > from + 20_000 }
        from = position()
        s.axes(AXIS_LTRIGGER to 1f)
        s.pause(2_000)
        s.axes()
        s.waitFor("holding L2 rewinds") { position() < from - 20_000 }

        s.pad(KEYCODE_BUTTON_X)
        s.need(By.text("Appearance"))
        if (s.isTv) s.assertFocusVisible("in the subtitles panel")
        s.pad(KEYCODE_BUTTON_X)
        s.pause(500)
        assertNull("X doesn't close the panel", s.find(By.text("Appearance"), 100))
        s.pad(KEYCODE_BUTTON_Y)
        s.need(By.text("Queue"))
        s.pad(KEYCODE_BUTTON_Y)
        s.pause(500)
        assertNull("Y doesn't close the panel", s.find(By.text("Queue"), 100))
        s.pad(KEYCODE_BUTTON_Y)
        s.need(By.text("Queue"))
        s.pad(KEYCODE_BUTTON_B)
        s.pause(500)
        assertNull("B doesn't close the panel", s.find(By.text("Queue"), 100))
        s.need(By.text("Long film"))

        val audio = s.context.getSystemService(Context.AUDIO_SERVICE) as AudioManager
        val volume = { audio.getStreamVolume(AudioManager.STREAM_MUSIC) }
        s.shell("cmd media_session volume --stream 3 --set 5")
        s.pause(500)
        val before = volume()
        s.axes(AXIS_RZ to -1f); s.pause(100); s.axes()
        s.pause(500)
        assertEquals("Right stick up", before + 1, volume())
        s.axes(AXIS_RZ to 1f); s.pause(100); s.axes()
        s.pause(500)
        assertEquals("Right stick down", before, volume())

        s.pad(KEYCODE_BUTTON_R1)
        s.waitFor("R1 plays the next film") { s.session()!!.title.let { it.isNotEmpty() && it != "Long film" } }
        s.pad(KEYCODE_BUTTON_L1)
        s.waitFor("L1 goes back to it") { s.session()!!.title == "Long film" }
    }

    /** Controllers that report one press in two ways. */
    @Test
    fun d_onePressOneAction() {
        play()
        toggles("A with OK") { s.padDown(KEYCODE_BUTTON_A); s.padDown(KEYCODE_DPAD_CENTER, SOURCE_KEYBOARD); s.pause(60); s.padUp(KEYCODE_BUTTON_A); s.padUp(KEYCODE_DPAD_CENTER, SOURCE_KEYBOARD) }
        if (s.session()!!.playing) s.pad(KEYCODE_BUTTON_START)
        jumps("R2 as a button and an axis", 10_000) { s.padDown(KEYCODE_BUTTON_R2); s.axes(AXIS_RTRIGGER to 1f); s.pause(80); s.axes(); s.padUp(KEYCODE_BUTTON_R2) }
        jumps("L2 as an axis and a button", -10_000) { s.axes(AXIS_LTRIGGER to 1f, AXIS_BRAKE to 1f); s.padDown(KEYCODE_BUTTON_L2); s.pause(80); s.padUp(KEYCODE_BUTTON_L2); s.axes() }
        jumps("The D-pad as a key and an axis", 10_000) { s.padDown(KEYCODE_DPAD_RIGHT); s.axes(AXIS_HAT_X to 1f); s.pause(80); s.axes(); s.padUp(KEYCODE_DPAD_RIGHT) }
    }
}