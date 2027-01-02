package com.fcglitches.vlcredesign

import android.view.KeyEvent.KEYCODE_BACK
import android.view.KeyEvent.KEYCODE_DPAD_CENTER
import android.view.KeyEvent.KEYCODE_DPAD_DOWN
import android.view.KeyEvent.KEYCODE_DPAD_LEFT
import android.view.KeyEvent.KEYCODE_DPAD_RIGHT
import android.view.KeyEvent.KEYCODE_DPAD_UP
import android.view.KeyEvent.KEYCODE_HOME
import android.view.KeyEvent.KEYCODE_MEDIA_FAST_FORWARD
import android.view.KeyEvent.KEYCODE_MEDIA_NEXT
import android.view.KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE
import android.view.KeyEvent.KEYCODE_MEDIA_PREVIOUS
import android.view.KeyEvent.KEYCODE_MEDIA_REWIND
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.uiautomator.By
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Before
import org.junit.FixMethodOrder
import org.junit.Test
import org.junit.runner.RunWith
import org.junit.runners.MethodSorters
import java.util.regex.Pattern

/**
 * The whole app on a television, with nothing but remote control keys. Every step checks that the focused item is
 * on screen with the accent outline around it. Needs "Test film", "Second film" and "Long film" (over 3 minutes)
 * and the song "Voxel Revolution" in the device's library. The last test clears the app's data.
 */
@RunWith(AndroidJUnit4::class)
@FixMethodOrder(MethodSorters.NAME_ASCENDING)
class TvFlowTest {
    private val s = Screen()
    /** What Home starts with depends on whether something was left unfinished. */
    private val home = By.text(Pattern.compile("Recently added|Continue watching"))
    private val rail = listOf("Search", "Home", "Videos", "Music", "Playlists", "Network", "More")

    @Before
    fun start() {
        assumeTrue("Television only", s.isTv)
        s.shell("am force-stop $APP")
        s.press(KEYCODE_HOME)
        s.open()
        s.assertFocusVisible("on opening")
    }

    /** Left until the rail has focus, then up or down to [label], then OK. */
    private fun section(label: String) {
        for (i in 0..8) {
            val f = s.assertFocusVisible("on the way to the rail")
            if (f.label in rail && f.bounds.left < 170) break
            s.press(KEYCODE_DPAD_LEFT)
        }
        val at = rail.indexOf(s.assertFocusVisible("in the rail").label)
        assertTrue("Left does not reach the rail", at >= 0)
        val to = rail.indexOf(label)
        repeat(kotlin.math.abs(to - at)) { s.press(if (to > at) KEYCODE_DPAD_DOWN else KEYCODE_DPAD_UP) }
        assertEquals(label, s.assertFocusVisible("in the rail").label)
        s.press(KEYCODE_DPAD_CENTER)
        s.pause(600)
    }

    private fun play(title: String) {
        section("Videos")
        s.go(title)
        s.press(KEYCODE_DPAD_CENTER)
        s.waitFor("$title plays") { s.session()?.playing == true }
    }

    private fun controls() = s.find(By.textStartsWith("-"), 200) != null

    private fun more(row: String) {
        section("More")
        s.need(By.text("Refresh library"))
        s.go(row)
        s.press(KEYCODE_DPAD_CENTER)
        s.pause(700)
    }

    @Test
    fun a_launcherTileOpensHome() {
        s.shell("am force-stop $APP")
        s.press(KEYCODE_HOME)
        s.pause(1000)
        // The launcher changes its rows by itself, so look for the Apps tab and the tile by name.
        fun on(name: String) = s.device.findObjects(By.focused(true)).any {
            runCatching { it.text == name || it.contentDescription == name || it.hasObject(By.text(name)) || it.hasObject(By.desc(name)) }.getOrDefault(false)
        }
        repeat(5) { s.press(KEYCODE_DPAD_UP) }
        for (i in 0..8) if (!on("Apps")) s.press(KEYCODE_DPAD_RIGHT)
        s.pause(1500)
        s.press(KEYCODE_DPAD_DOWN)
        for (i in 0..14) if (!on("VLC")) s.press(if (i % 7 == 6) KEYCODE_DPAD_DOWN else KEYCODE_DPAD_RIGHT)
        s.shot("tv-launcher")
        s.press(KEYCODE_DPAD_CENTER)
        s.allowMedia()
        s.waitFor("the app opens from its tile") { s.inFront() }
        s.need(home)
        s.assertFocusVisible("on Home")
        s.pause(1500)
        s.shot("tv-home-first")
    }

    @Test
    fun b_everySectionAndBack() {
        for (name in listOf("Videos", "Music", "Playlists", "Network")) {
            section(name)
            val first = s.assertFocusVisible("on $name")
            assertFalse("$name starts in the rail", first.bounds.left < 170)
            s.pause(1200)
            s.shot("tv-${name.lowercase()}")
            s.walk(name)
            s.press(KEYCODE_BACK)
            s.pause(500)
            assertTrue("Back from $name left the app", s.inFront())
            s.need(home)
            s.assertFocusVisible("on Home after $name")
        }
        s.pause(800)
        s.shot("tv-home")
        s.walk("Home")
        s.press(KEYCODE_BACK)
        s.waitFor("Back leaves from Home") { !s.inFront() }
    }

    @Test
    fun c_playerKeys() {
        play("Long film")
        val from = s.session()!!.positionMs
        s.waitFor("time advances") { s.session()!!.positionMs > from + 2000 }
        s.waitFor("controls go away by themselves") { !controls() }

        s.press(KEYCODE_DPAD_CENTER)
        s.waitFor("OK pauses") { s.session()?.paused == true }
        assertTrue("OK shows the controls", controls())
        s.assertFocusVisible("on the seek bar")
        s.pause(700)
        s.shot("tv-player")
        val paused = s.session()!!.positionMs
        s.press(KEYCODE_DPAD_RIGHT)
        s.waitFor("Right jumps 10 s") { s.session()!!.positionMs in paused + 9_000..paused + 11_000 }
        s.press(KEYCODE_DPAD_LEFT)
        s.waitFor("Left jumps back") { s.session()!!.positionMs in paused - 1_000..paused + 1_000 }
        s.hold(KEYCODE_DPAD_RIGHT, 2500)
        s.waitFor("holding Right scrubs") { s.session()!!.positionMs > paused + 20_000 }
        s.assertFocusVisible("after scrubbing")
        s.press(KEYCODE_DPAD_CENTER)
        s.waitFor("OK plays on") { s.session()?.playing == true }

        // Down and up walk the controls; each press keeps them on screen.
        s.press(KEYCODE_DPAD_DOWN)
        s.walk("the transport buttons", KEYCODE_DPAD_RIGHT)
        s.press(KEYCODE_DPAD_UP, KEYCODE_DPAD_UP)
        s.walk("the top buttons", KEYCODE_DPAD_RIGHT)

        assertTrue(controls())
        s.press(KEYCODE_BACK)
        s.waitFor("Back hides the controls first") { !controls() }
        assertTrue("Still in the player", s.session()?.playing == true)
        s.press(KEYCODE_DPAD_UP)
        s.assertFocusVisible("after Up on the bare picture")
        s.press(KEYCODE_BACK)
        s.pause(500)
        s.press(KEYCODE_BACK)
        s.need(By.textContains(" videos"))
        assertTrue("Focus is back on the film", "Long film" in s.assertFocusVisible("after the player").label)
        s.pause(500)
        s.shot("tv-videos-playing")
    }

    @Test
    fun d_playerPanels() {
        play("Long film")
        for ((i, tab) in listOf("Playback", "Video", "Audio", "Subtitles", "Queue").withIndex()) {
            if (i == 0) {
                s.press(KEYCODE_DPAD_UP)
                if (!controls()) s.press(KEYCODE_DPAD_UP)
                s.go("Panel", KEYCODE_DPAD_UP)
                s.press(KEYCODE_DPAD_CENTER)
                s.pause(700)
            } else {
                s.go(tab, KEYCODE_DPAD_UP, 60)
                s.press(KEYCODE_DPAD_CENTER)
                s.pause(500)
            }
            assertTrue("$tab has focus", tab in s.assertFocusVisible("in the panel").label)
            s.pause(400)
            s.shot("tv-panel-${tab.lowercase()}")
            s.walk("the $tab panel")
            s.shot("tv-panel-${tab.lowercase()}-end")
            s.walk("the $tab panel, going up", KEYCODE_DPAD_UP)
        }
        s.press(KEYCODE_BACK)
        s.pause(700)
        assertTrue("Back closes only the panel", s.session()?.playing == true && s.inFront())
        assertEquals("Panel", s.assertFocusVisible("after closing the panel").label)
    }

    @Test
    fun e_mediaKeys() {
        play("Long film")
        s.press(KEYCODE_MEDIA_PLAY_PAUSE)
        s.waitFor("the play/pause key pauses") { s.session()?.paused == true }
        val at = s.session()!!.positionMs
        s.press(KEYCODE_MEDIA_FAST_FORWARD)
        s.waitFor("fast forward") { s.session()!!.positionMs >= at + 9_000 }
        s.press(KEYCODE_MEDIA_REWIND)
        s.waitFor("rewind") { s.session()!!.positionMs <= at + 1_000 }
        s.press(KEYCODE_MEDIA_PLAY_PAUSE)
        s.waitFor("the play/pause key plays") { s.session()?.playing == true }
        val title = s.session()!!.title
        s.press(KEYCODE_MEDIA_NEXT)
        s.waitFor("next") { s.session()!!.title != title }
        s.press(KEYCODE_MEDIA_PREVIOUS)
        s.waitFor("previous") { s.session()!!.title == title || s.session()!!.positionMs < 2_000 }
        s.assertFocusVisible("after the media keys")
    }

    @Test
    fun f_song() {
        section("Music")
        s.go("Voxel Revolution")
        s.press(KEYCODE_DPAD_CENTER)
        s.waitFor("the song plays") { s.session()?.playing == true }
        s.pause(1200)
        s.assertFocusVisible("in the song screen")
        s.shot("tv-song")
        s.walk("the song screen")
        s.press(KEYCODE_DPAD_CENTER)
        s.pause(700)
        s.assertFocusVisible("in the song's panel")
        s.shot("tv-song-panel")
        s.press(KEYCODE_BACK)
        s.pause(500)
        s.assertFocusVisible("after the song's panel")
        s.press(KEYCODE_BACK)
        s.pause(700)
        assertTrue("Focus is back on the song", "Voxel Revolution" in s.assertFocusVisible("after the song screen").label)
        s.shot("tv-music-playing")
        // The bar under the list: its opener and its buttons are all stops.
        s.walk("Music with a song playing")
        s.walk("the bar", KEYCODE_DPAD_RIGHT)
        s.press(KEYCODE_HOME)
        s.pause(2500)
        assertTrue("The song stopped on leaving", s.session()?.playing == true)
        s.press(KEYCODE_MEDIA_PLAY_PAUSE)
    }

    @Test
    fun g_search() {
        section("Search")
        s.assertFocusVisible("on Search")
        s.press(KEYCODE_DPAD_CENTER)
        s.pause(1500)
        s.shot("tv-search-keyboard")
        s.shell("input text second")
        s.pause(700)
        s.press(KEYCODE_BACK)
        s.pause(900)
        s.need(By.text("Second film"))
        s.assertFocusVisible("after typing")
        s.shot("tv-search")
        s.go("Second film")
        s.press(KEYCODE_DPAD_CENTER)
        s.waitFor("the found film plays") { s.session()?.playing == true }
        s.press(KEYCODE_BACK)
        s.pause(500)
        if (s.find(By.text("second"), 800) == null) s.press(KEYCODE_BACK)
        s.need(By.text("second"))
        assertTrue("Second film" in s.assertFocusVisible("back in the results").label)
        s.press(KEYCODE_BACK)
        s.pause(500)
        assertTrue(s.inFront())
        s.assertFocusVisible("after Search")
    }

    @Test
    fun h_menuAndPlaylist() {
        section("Videos")
        s.go("Second film")
        s.hold(KEYCODE_DPAD_CENTER, 900)
        s.need(By.text("Play next"))
        s.assertFocusVisible("in the film's menu")
        s.shot("tv-menu")
        s.walk("the film's menu")
        s.press(KEYCODE_DPAD_CENTER)
        s.need(By.text("Close"))
        s.assertFocusVisible("in the properties")
        s.shot("tv-properties")
        // Nothing to focus in there but Close, so Down scrolls.
        repeat(4) { s.press(KEYCODE_DPAD_DOWN) }
        s.need(By.text("LOCATION"))
        s.press(KEYCODE_BACK)
        s.pause(500)
        assertTrue("Second film" in s.assertFocusVisible("after the properties").label)

        s.hold(KEYCODE_DPAD_CENTER, 900)
        s.go("Add to playlist")
        s.press(KEYCODE_DPAD_CENTER)
        s.need(By.text("New playlist"))
        s.assertFocusVisible("in the playlist dialog, on its name field")
        s.press(KEYCODE_DPAD_CENTER)
        s.pause(1200)
        s.shell("input text Evening")
        s.pause(500)
        s.press(KEYCODE_BACK)
        s.pause(700)
        s.assertFocusVisible("in the playlist dialog")
        s.shot("tv-dialog")
        s.go("Create")
        s.press(KEYCODE_DPAD_CENTER)
        s.pause(700)
        assertTrue("Second film" in s.assertFocusVisible("after the dialog").label)

        section("Playlists")
        s.go("Evening")
        s.press(KEYCODE_DPAD_CENTER)
        s.need(By.text("PLAYLIST"))
        assertTrue("Play" in s.assertFocusVisible("in the playlist").label)
        s.pause(800)
        s.shot("tv-playlist")
        s.walk("the playlist")
        s.press(KEYCODE_BACK)
        s.pause(600)
        assertTrue("Evening" in s.assertFocusVisible("back in Playlists").label)
        s.hold(KEYCODE_DPAD_CENTER, 900)
        s.go("Delete")
        s.press(KEYCODE_DPAD_CENTER)
        s.pause(500)
        s.go("Delete", KEYCODE_DPAD_RIGHT)
        s.press(KEYCODE_DPAD_CENTER)
        s.pause(700)
        s.assertFocusVisible("after deleting the playlist")
        assertEquals(null, s.find(By.text("Evening"), 300))
    }

    @Test
    fun i_settings() {
        more("Settings")
        s.need(By.text("Resume where you left off"))
        s.assertFocusVisible("in Settings")
        s.shot("tv-settings")
        for (gone in listOf("Swipe gestures", "Double-tap to skip", "Rotate with the video")) assertEquals(gone, null, s.find(By.text(gone), 100))
        val sections = s.walk("the settings sections")
        assertTrue("Sections: $sections", sections.size >= 7)
        s.walk("the settings sections, going up", KEYCODE_DPAD_UP)
        s.press(KEYCODE_DPAD_RIGHT)
        s.walk("all settings")
        s.shot("tv-settings-end")
        s.press(KEYCODE_BACK)
        s.pause(500)
        assertTrue("Back from Settings left the app", s.inFront())
        s.assertFocusVisible("after Settings")
    }

    @Test
    fun j_historyFavoritesStream() {
        more("History")
        s.need(By.text("History"))
        s.assertFocusVisible("in History")
        s.shot("tv-history")
        s.walk("History")
        s.press(KEYCODE_BACK)
        s.pause(500)
        s.assertFocusVisible("after History")
        more("Favorites")
        s.pause(300)
        s.assertFocusVisible("in an empty Favorites")
        s.shot("tv-favorites")
        s.press(KEYCODE_BACK)
        s.pause(500)
        more("Open network stream")
        s.need(By.textStartsWith("HTTP(S) video"))
        s.assertFocusVisible("in the stream dialog")
        s.shot("tv-stream")
        s.walk("the stream dialog")
        s.press(KEYCODE_BACK)
        s.pause(500)
        assertTrue(s.inFront())
        s.assertFocusVisible("after the stream dialog")
    }

    @Test
    fun k_accessRefusedThenAllowed() {
        // A first start, with Back on both questions. Revoking is not enough: Android quietly gives part of it back.
        s.shell("pm clear $APP")
        s.shell("am start -W -n $APP/.MainActivity")
        s.pause(2000)
        for (i in 0..3) if (!s.inFront()) s.press(KEYCODE_BACK).also { s.pause(1000) }
        s.need(By.textStartsWith("Allow"))
        s.assertFocusVisible("with access refused")
        s.shot("tv-access")
        s.go("Allow")
        s.press(KEYCODE_DPAD_CENTER)
        s.allowMedia()
        s.welcome()
        s.need(home, 10_000)
        s.assertFocusVisible("once the library is there")

        s.shell("pm clear $APP")
        s.shell("am start -W -n $APP/.MainActivity")
        s.pause(2000)
        // The last answer is "Don't allow" the first time Android asks and "don't ask again" the second.
        repeat(3) {
            for (i in 0..3) if (!s.inFront()) { s.press(KEYCODE_DPAD_DOWN, KEYCODE_DPAD_DOWN, KEYCODE_DPAD_CENTER); s.pause(1000) }
            s.go("Allow")
            s.press(KEYCODE_DPAD_CENTER)
            s.pause(1500)
        }
        s.waitFor("refused for good, the button opens the system's settings") { !s.inFront() && s.find(By.pkg("com.android.tv.settings"), 200) != null }
        // Leaves the app with its access, for whatever runs next.
        s.shell("pm clear $APP")
        s.open()
    }
}