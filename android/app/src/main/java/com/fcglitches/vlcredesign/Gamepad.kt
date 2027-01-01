package com.fcglitches.vlcredesign

import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.view.InputDevice
import android.view.KeyEvent
import android.view.MotionEvent

/**
 * What a game controller needs beyond the system's own help. Android already turns the left stick and the D-pad into
 * arrow keys, A into OK and B into Back, in every window, as long as the app leaves those alone. This gives the other
 * buttons the keys a remote has for the same thing, and does the same for the triggers and the right stick, which
 * only report how far they are pushed.
 */
class Gamepad(private val send: (KeyEvent) -> Unit, private val volume: (Int) -> Unit) {
    private val handler = Handler(Looper.getMainLooper())
    private val echoes = EchoFilter()
    private val pushes = listOf(
        Push(REPEAT_MS, { maxOf(it.getAxisValue(MotionEvent.AXIS_LTRIGGER), it.getAxisValue(MotionEvent.AXIS_BRAKE)) }, trigger(KeyEvent.KEYCODE_MEDIA_REWIND)),
        Push(REPEAT_MS, { maxOf(it.getAxisValue(MotionEvent.AXIS_RTRIGGER), it.getAxisValue(MotionEvent.AXIS_GAS)) }, trigger(KeyEvent.KEYCODE_MEDIA_FAST_FORWARD)),
        Push(VOLUME_MS, { -it.getAxisValue(MotionEvent.AXIS_RZ) }, { down, _ -> if (down) volume(1) }),
        Push(VOLUME_MS, { it.getAxisValue(MotionEvent.AXIS_RZ) }, { down, _ -> if (down) volume(-1) }),
    )

    /** True when [event] has been dealt with here: a button with a meaning of its own, or a second report of one press. */
    fun key(event: KeyEvent): Boolean {
        val pad = event.keyCode in BUTTONS || event.keyCode == KeyEvent.KEYCODE_BUTTON_A || event.flags and KeyEvent.FLAG_FALLBACK != 0
        val meaning = if (event.keyCode == KeyEvent.KEYCODE_BUTTON_A) KeyEvent.KEYCODE_DPAD_CENTER else BUTTONS[event.keyCode] ?: event.keyCode
        if (meaning in ONCE && echoes.isEcho(meaning, if (pad) Origin.Pad else Origin.Key, event.action == KeyEvent.ACTION_DOWN, event.eventTime)) return true
        if (event.keyCode !in BUTTONS) return false
        send(padKey(event.downTime, event.eventTime, event.action, meaning, event.repeatCount, event.deviceId))
        return true
    }

    /** Only listens: the system still has to see the event to make arrow keys of the left stick. */
    fun motion(event: MotionEvent) {
        if (event.isFromSource(InputDevice.SOURCE_JOYSTICK) && event.action == MotionEvent.ACTION_MOVE) pushes.forEach { it.update(event) }
    }

    /** The window lost the controller, so the release will never arrive. */
    fun release() = pushes.forEach { it.release() }

    private fun trigger(code: Int): (Boolean, Int) -> Unit {
        var since = 0L
        return { down, repeat ->
            val now = SystemClock.uptimeMillis()
            if (down && repeat == 0) since = now
            if (!echoes.isEcho(code, Origin.Axis, down, now)) send(padKey(since, now, if (down) KeyEvent.ACTION_DOWN else KeyEvent.ACTION_UP, code, repeat, 0))
        }
    }

    private fun padKey(since: Long, now: Long, action: Int, code: Int, repeat: Int, device: Int) =
        KeyEvent(since, now, action, code, repeat, 0, device, 0, 0, InputDevice.SOURCE_GAMEPAD)

    /** A trigger or one direction of a stick, treated as a button that repeats while it is held. */
    private inner class Push(private val every: Long, private val read: (MotionEvent) -> Float, private val act: (Boolean, Int) -> Unit) {
        private var down = false
        private var repeat = 0
        private val again = object : Runnable {
            override fun run() {
                act(true, ++repeat)
                handler.postDelayed(this, every)
            }
        }

        fun update(event: MotionEvent) {
            val value = read(event)
            if (!down && value >= PUSHED) {
                down = true
                repeat = 0
                act(true, 0)
                handler.postDelayed(again, HOLD_MS)
            } else if (down && value <= LET_GO) release()
        }

        fun release() {
            if (!down) return
            down = false
            handler.removeCallbacks(again)
            act(false, repeat)
        }
    }

    private companion object {
        // Apart, so a trigger resting near the edge doesn't chatter.
        const val PUSHED = 0.5f
        const val LET_GO = 0.3f
        const val HOLD_MS = 400L
        const val REPEAT_MS = 50L
        const val VOLUME_MS = 150L

        val BUTTONS = mapOf(
            KeyEvent.KEYCODE_BUTTON_L1 to KeyEvent.KEYCODE_MEDIA_PREVIOUS,
            KeyEvent.KEYCODE_BUTTON_R1 to KeyEvent.KEYCODE_MEDIA_NEXT,
            KeyEvent.KEYCODE_BUTTON_L2 to KeyEvent.KEYCODE_MEDIA_REWIND,
            KeyEvent.KEYCODE_BUTTON_R2 to KeyEvent.KEYCODE_MEDIA_FAST_FORWARD,
            KeyEvent.KEYCODE_BUTTON_START to KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE,
            KeyEvent.KEYCODE_BUTTON_X to KeyEvent.KEYCODE_CAPTIONS,
            KeyEvent.KEYCODE_BUTTON_Y to KeyEvent.KEYCODE_MENU,
        )

        /** Keys a controller may report twice. */
        val ONCE = BUTTONS.values + listOf(
            KeyEvent.KEYCODE_DPAD_CENTER, KeyEvent.KEYCODE_DPAD_UP, KeyEvent.KEYCODE_DPAD_DOWN, KeyEvent.KEYCODE_DPAD_LEFT, KeyEvent.KEYCODE_DPAD_RIGHT,
        )
    }
}

private enum class Origin { Key, Pad, Axis }

/**
 * Many controllers report one press in two ways: a trigger as a button and as an axis, a D-pad as keys and as a stick.
 * Whichever comes first owns the key until shortly after it is let go; the other is an echo.
 */
private class EchoFilter {
    private class Owner(val origin: Origin) {
        var down = false
        var at = 0L
    }

    private val owners = HashMap<Int, Owner>()

    fun isEcho(key: Int, origin: Origin, down: Boolean, now: Long): Boolean {
        val owner = owners[key]
        if (owner != null && owner.origin != origin && now - owner.at < if (owner.down) HELD_MS else AFTER_MS) return true
        // A release without a press of its own belongs to an echo that outlasted its owner.
        if (!down && owner?.origin != origin) return true
        (if (owner?.origin == origin) owner else Owner(origin).also { owners[key] = it }).run {
            this.down = down
            at = now
        }
        return false
    }

    private companion object {
        /** A held key repeats more often than this; silence means its release got lost. */
        const val HELD_MS = 600L
        const val AFTER_MS = 120L
    }
}