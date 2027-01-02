package com.fcglitches.vlcredesign

import android.content.Context
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.graphics.Color
import android.graphics.Rect
import android.os.Build
import android.os.SystemClock
import android.view.InputDevice
import android.view.KeyCharacterMap
import android.view.KeyEvent
import android.view.MotionEvent
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.By
import androidx.test.uiautomator.BySelector
import androidx.test.uiautomator.Configurator
import androidx.test.uiautomator.StaleObjectException
import androidx.test.uiautomator.UiDevice
import androidx.test.uiautomator.UiObject2
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import kotlin.math.abs

const val APP = "com.fcglitches.vlcredesign"
/** Written by the shell, which the tests use for screenshots: readable with `adb pull`. */
const val SHOTS = "/data/local/tmp/shots"

private val ARROWS = setOf(KeyEvent.KEYCODE_DPAD_UP, KeyEvent.KEYCODE_DPAD_DOWN, KeyEvent.KEYCODE_DPAD_LEFT, KeyEvent.KEYCODE_DPAD_RIGHT)

/** The app as someone in front of the device meets it: what is on screen, and what the media session reports. */
class Screen {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    val device: UiDevice = UiDevice.getInstance(instrumentation)
    val context: Context = instrumentation.context
    val isTv = context.packageManager.hasSystemFeature(PackageManager.FEATURE_LEANBACK)

    init {
        // A playing film never lets the screen go idle, so don't wait for that.
        Configurator.getInstance().waitForIdleTimeout = 100
        Configurator.getInstance().waitForSelectorTimeout = 100
        shell("mkdir -p $SHOTS")
    }

    fun shell(command: String): String = device.executeShellCommand(command)

    fun shot(name: String) {
        shell("screencap -p $SHOTS/$name.png")
    }

    fun pause(ms: Long) = Thread.sleep(ms)

    /** Looks at what is on screen now: the cached tree can keep a label that Compose has since changed. */
    private fun fresh() { if (Build.VERSION.SDK_INT >= 34) instrumentation.uiAutomation.clearCache() }

    fun find(selector: BySelector, timeout: Long = 8_000): UiObject2? {
        val end = System.currentTimeMillis() + timeout
        while (true) {
            fresh()
            device.findObject(selector)?.let { return it }
            if (System.currentTimeMillis() >= end) return null
            pause(100)
        }
    }

    fun need(selector: BySelector, timeout: Long = 8_000): UiObject2 =
        find(selector, timeout) ?: throw AssertionError("Not on screen: $selector. Showing: ${texts()}")

    fun texts(): List<String> = runCatching {
        device.findObjects(By.pkg(APP)).mapNotNull { o -> runCatching { o.text ?: o.contentDescription }.getOrNull() }.distinct()
    }.getOrDefault(emptyList())

    /** Compose replaces nodes as it redraws, so a found one may be stale by the time it is clicked. */
    fun tap(selector: BySelector) {
        repeat(4) {
            try {
                need(selector).click()
                return
            } catch (_: StaleObjectException) {
                pause(150)
            }
        }
        fail("Kept changing: $selector")
    }

    fun open() {
        shell("am start -W -n $APP/.MainActivity")
        // The first start on a slow machine takes its time. When something else is in front, the picture shows what.
        if (find(By.pkg(APP), 30_000) == null) { shot("not-open"); fail("The app is not in front: " + shell("dumpsys window").lines().filter { "mCurrentFocus" in it || "mFocusedApp" in it }) }
        if (find(By.text(java.util.regex.Pattern.compile("Welcome to VLC.*|Recently added|Continue watching")), 4_000)?.text?.startsWith("Welcome") == true) welcome()
        allowMedia()
    }

    /** The steps of a first start, answered like someone in a hurry. Telemetry stays off. */
    fun welcome() {
        val ok = { label: String -> if (isTv) { go(label, KeyEvent.KEYCODE_DPAD_DOWN); press(KeyEvent.KEYCODE_DPAD_CENTER) } else tap(By.text(label)) }
        if (find(By.text("Allow access"), 1_000) != null) { shot("welcome-access"); if (isTv) waitFor("the focus on Allow access") { focus()?.label == "Allow access" }; ok("Allow access"); allowMedia() }
        pause(1500)
        shot("welcome-library")
        ok("Next")
        if (!isTv) { need(By.text("Open your files with it")); shot("welcome-default"); ok("Next") }
        need(By.text("Going online"))
        pause(600)
        shot("welcome-online")
        // On a television the switch right above the button, which has the focus, is the one for telemetry.
        if (isTv) { press(KeyEvent.KEYCODE_DPAD_UP); press(KeyEvent.KEYCODE_DPAD_CENTER) } else device.findObjects(By.text("ON")).last().click()
        need(By.text("OFF"))
        ok("Start watching")
    }

    /** Answers Android's own permission questions, if they are asked. */
    fun allowMedia() {
        repeat(4) {
            val allow = find(By.res(java.util.regex.Pattern.compile(".*:id/permission_allow_(all_)?button")), if (it == 0) 3_000 else 1_200) ?: return
            runCatching { if (isTv) device.pressDPadCenter() else allow.click() }
            pause(700)
        }
    }

    // ---- Media session ------------------------------------------------------------------

    data class Session(val state: Int, val positionMs: Long, val title: String) {
        val playing get() = state == 3
        val paused get() = state == 2
    }

    /** What the system sees playing; the position is brought up to now while it moves. */
    fun session(): Session? {
        val dump = shell("dumpsys media_session")
        val own = dump.split(Regex("\\n(?=\\s{4}\\S)")).firstOrNull { "package=$APP" in it } ?: return null
        val state = Regex("state=PlaybackState \\{state=(?:[A-Z_]+\\()?(\\d+)\\)?, position=(-?\\d+).*?updated=(\\d+)").find(own) ?: return null
        val (code, position, updated) = state.destructured
        val playing = code == "3"
        val elapsed = if (playing) SystemClock.elapsedRealtime() - updated.toLong() else 0
        val title = Regex("description=([^,\\n]*)").find(own)?.groupValues?.get(1).orEmpty()
        return Session(code.toInt(), position.toLong() + elapsed, title)
    }

    fun waitFor(what: String, timeout: Long = 8_000, check: () -> Boolean) {
        val end = System.currentTimeMillis() + timeout
        while (System.currentTimeMillis() < end) {
            if (runCatching(check).getOrDefault(false)) return
            pause(150)
        }
        fail("Never happened: $what. Session: ${session()}. Showing: ${texts()}")
    }

    // ---- Focus (television) -------------------------------------------------------------

    /** The focused item: what it says, and where it is. */
    data class Focus(val label: String, val bounds: Rect)

    fun focus(): Focus? = runCatching {
        fresh()
        // The innermost focused node is the item; anything around it is the window or the view.
        device.findObjects(By.focused(true)).minByOrNull { it.visibleBounds.width().toLong() * it.visibleBounds.height() }?.let { Focus(label(it), it.visibleBounds) }
    }.getOrNull()

    private fun label(o: UiObject2): String {
        val own = o.text ?: o.contentDescription
        if (!own.isNullOrEmpty()) return own
        return o.findObjects(By.textStartsWith("")).mapNotNull { it.text }.filter { it.isNotEmpty() }.joinToString(" ").ifEmpty {
            o.findObjects(By.descStartsWith("")).mapNotNull { it.contentDescription }.joinToString(" ")
        }
    }

    /**
     * Something on screen must wear the accent outline: at least one long horizontal accent line at the top or
     * bottom edge of the focused item, whether it is drawn around the whole item or just its picture.
     */
    fun assertFocusVisible(where: String): Focus {
        var last: Focus? = null
        repeat(12) {
            val f = focus()
            if (f != null) {
                last = f
                val picture = instrumentation.uiAutomation.takeScreenshot()
                if (picture != null && outlined(picture, f.bounds)) return f
            }
            pause(120)
        }
        shot("fail-focus")
        fail("No visible focus $where. Focused: $last. Showing: ${texts()}")
        throw IllegalStateException()
    }

    private fun outlined(source: Bitmap, b: Rect): Boolean {
        val bitmap = source.copy(Bitmap.Config.ARGB_8888, false)
        // Round items only have a short flat piece at the top.
        val reach = if (b.width() < 150) 0.08f else 0.25f
        val left = (b.exactCenterX() - b.width() * reach).toInt().coerceIn(0, bitmap.width - 1)
        val right = (b.exactCenterX() + b.width() * reach).toInt().coerceIn(left + 1, bitmap.width)
        val rows = ((b.top - 30)..(b.top + 30)) + ((b.bottom - 30)..(b.bottom + 30))
        val line = { y: Int -> y in 0 until bitmap.height && (left until right).count { x -> isAccent(bitmap.getPixel(x, y)) } > (right - left) * 0.9f }
        // A line, not a field: an orange button is no proof that it has focus.
        return rows.any { y ->
            line(y) && !line(y - 1) && (1..12).any { !line(y + it) }
        }
    }

    private fun isAccent(c: Int) = abs(Color.red(c) - 0xD3) < 24 && abs(Color.green(c) - 0x79) < 24 && abs(Color.blue(c) - 0x18) < 30

    // ---- Remote control -----------------------------------------------------------------

    /** Makes every arrow a push of a game controller's left stick instead of a key. */
    var stick = false

    fun press(vararg keys: Int) = keys.forEach {
        if (stick && it in ARROWS) push(it) else device.pressKeyCode(it)
        pause(260)
    }

    /** Keeps a key down with the repeats a real remote sends. */
    fun hold(key: Int, ms: Long, source: Int = InputDevice.SOURCE_KEYBOARD) {
        val start = SystemClock.uptimeMillis()
        var repeat = 0
        val send = { action: Int, n: Int ->
            instrumentation.uiAutomation.injectInputEvent(
                KeyEvent(start, SystemClock.uptimeMillis(), action, key, n, 0, KeyCharacterMap.VIRTUAL_KEYBOARD, 0, if (n > 0) KeyEvent.FLAG_LONG_PRESS else 0, source), true
            )
        }
        send(KeyEvent.ACTION_DOWN, 0)
        pause(400)
        while (SystemClock.uptimeMillis() - start < ms) {
            send(KeyEvent.ACTION_DOWN, ++repeat)
            pause(50)
        }
        send(KeyEvent.ACTION_UP, 0)
        pause(300)
    }

    // ---- Game controller ----------------------------------------------------------------

    /** One press of a controller's button. */
    fun pad(button: Int, source: Int = InputDevice.SOURCE_GAMEPAD) {
        padDown(button, source)
        pause(60)
        padUp(button, source)
        pause(260)
    }

    fun padDown(button: Int, source: Int = InputDevice.SOURCE_GAMEPAD) = padKey(KeyEvent.ACTION_DOWN, button, source)
    fun padUp(button: Int, source: Int = InputDevice.SOURCE_GAMEPAD) = padKey(KeyEvent.ACTION_UP, button, source)

    private fun padKey(action: Int, button: Int, source: Int) {
        val now = SystemClock.uptimeMillis()
        instrumentation.uiAutomation.injectInputEvent(KeyEvent(now, now, action, button, 0, 0, KeyCharacterMap.VIRTUAL_KEYBOARD, 0, 0, source), true)
    }

    /** Where the sticks, the D-pad's axes and the triggers are; everything left out is at rest. */
    fun axes(vararg values: Pair<Int, Float>) {
        val now = SystemClock.uptimeMillis()
        val at = MotionEvent.PointerCoords().apply { values.forEach { (axis, value) -> setAxisValue(axis, value) } }
        val finger = MotionEvent.PointerProperties().apply { id = 0 }
        val event = MotionEvent.obtain(now, now, MotionEvent.ACTION_MOVE, 1, arrayOf(finger), arrayOf(at), 0, 0, 1f, 1f, KeyCharacterMap.VIRTUAL_KEYBOARD, 0, InputDevice.SOURCE_JOYSTICK, 0)
        instrumentation.uiAutomation.injectInputEvent(event, true)
        event.recycle()
    }

    /** Moves the left stick, or with [hat] the D-pad of a controller that reports it as axes, and lets go after [ms]. */
    fun push(arrow: Int, ms: Long = 80, hat: Boolean = false, far: Float = 1f) {
        val across = arrow == KeyEvent.KEYCODE_DPAD_LEFT || arrow == KeyEvent.KEYCODE_DPAD_RIGHT
        val axis = if (hat) { if (across) MotionEvent.AXIS_HAT_X else MotionEvent.AXIS_HAT_Y } else { if (across) MotionEvent.AXIS_X else MotionEvent.AXIS_Y }
        axes(axis to if (arrow == KeyEvent.KEYCODE_DPAD_LEFT || arrow == KeyEvent.KEYCODE_DPAD_UP) -far else far)
        pause(ms)
        axes()
    }

    /** Steers to the item that says [label] with the D-pad alone; [hint] is the way to go while it is out of sight. */
    fun go(label: String, hint: Int = KeyEvent.KEYCODE_DPAD_DOWN, max: Int = 30): Focus {
        val path = ArrayList<String>()
        repeat(max) {
            val f = assertFocusVisible("on the way to \"$label\" after $path")
            if (label in f.label) return f
            path += f.label
            val target = (device.findObjects(By.text(label)) + device.findObjects(By.textContains(label)) + device.findObjects(By.descContains(label)))
                .mapNotNull { runCatching { it.visibleBounds }.getOrNull() }.firstOrNull { it.height() > 8 }
            press(
                when {
                    target == null -> hint
                    target.centerY() > f.bounds.bottom -> KeyEvent.KEYCODE_DPAD_DOWN
                    target.centerY() < f.bounds.top -> KeyEvent.KEYCODE_DPAD_UP
                    target.centerX() > f.bounds.centerX() -> KeyEvent.KEYCODE_DPAD_RIGHT
                    else -> KeyEvent.KEYCODE_DPAD_LEFT
                }
            )
        }
        shot("fail-go")
        throw AssertionError("The D-pad does not reach \"$label\". Went over: $path")
    }

    /** Presses [key] until focus stops moving. Every stop has to be visible. */
    fun walk(where: String, key: Int = KeyEvent.KEYCODE_DPAD_DOWN, max: Int = 60): List<String> {
        val seen = ArrayList<Focus>()
        while (seen.size < max) {
            val f = assertFocusVisible("in $where after ${seen.map { it.label }}")
            if (seen.lastOrNull() == f) {
                // The same place on screen can be another row that scrolled into it: one more press tells.
                val before = layout()
                press(key)
                if (focus() == f && layout() == before) return seen.map { it.label }
                continue
            }
            seen += f
            press(key)
        }
        throw AssertionError("No end to $where: ${seen.map { it.label }}")
    }

    /** Where every text is, leaving out the ones that count time. */
    private fun layout(): Set<String> = device.findObjects(By.pkg(APP)).mapNotNull { o ->
        runCatching { o.text?.takeIf { it.isNotEmpty() && !clock.containsMatchIn(it) }?.let { "$it ${o.visibleBounds}" } }.getOrNull()
    }.toSet()
    private val clock = Regex("\\d:\\d\\d")

    fun inFront() = device.currentPackageName == APP

    fun assertAppInFront() = assertTrue("The app left the screen", device.hasObject(By.pkg(APP)))
}
