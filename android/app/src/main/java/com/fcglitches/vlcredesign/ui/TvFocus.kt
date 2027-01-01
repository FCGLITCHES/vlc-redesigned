package com.fcglitches.vlcredesign.ui

import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.focusGroup
import androidx.compose.foundation.gestures.BringIntoViewSpec
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Modifier
import androidx.compose.ui.composed
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusProperties
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.InputMode
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.layout.boundsInRoot
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.platform.LocalInputModeManager
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.delay
import kotlin.random.Random

/**
 * True when the app runs on a television. Elsewhere this file only draws the focus outline, and only while arrow keys
 * or a game controller are in use: touching the screen takes focus away again.
 */
val LocalTv = staticCompositionLocalOf { false }

/** The outer 5 % of the picture, which some televisions cut off. */
val TvMarginX = 40.dp
val TvMarginY = 23.dp
/** The menu on the left goes half as far in: the full margin there reads as empty space beside the icons. */
val TvRailMargin = 20.dp
/** Between the menu on the left and the content; the focus outline needs part of it. */
val TvGap = 16.dp

/** Space beside a screen's content; lists still scroll under it. */
@Composable
fun sidePadding(): PaddingValues = if (LocalTv.current) PaddingValues(start = TvGap, end = TvMarginX) else PaddingValues(horizontal = 20.dp)

@Composable
fun screenPadding(padding: PaddingValues): PaddingValues = PaddingValues(
    start = if (LocalTv.current) TvGap else 20.dp,
    end = if (LocalTv.current) TvMarginX else 20.dp,
    top = padding.calculateTopPadding() + 8.dp,
    bottom = padding.calculateBottomPadding() + 24.dp,
)

/**
 * Scrolls only as far as it takes to show the focused item with some of what comes before and after it. Compose's own
 * television default parks every item at the same height, which pushes page titles off the top for no reason.
 */
@OptIn(ExperimentalFoundationApi::class)
internal class TvScroll(density: Density) : BringIntoViewSpec {
    private val before = with(density) { 144.dp.toPx() }
    private val after = with(density) { 48.dp.toPx() }

    override fun calculateScrollDistance(offset: Float, size: Float, containerSize: Float): Float {
        val trail = after.coerceAtMost((containerSize - size) / 2).coerceAtLeast(0f)
        val lead = before.coerceAtMost(containerSize - size - trail).coerceAtLeast(0f)
        return when {
            offset < lead -> offset - lead
            offset + size > containerSize - trail -> offset + size - (containerSize - trail)
            else -> 0f
        }
    }
}

/** Which item each screen had focused, so coming back lands on it again. */
class FocusMemory {
    internal val last = HashMap<String, Long>()
    /** Counts key presses, to tell a viewer who is moving about from a screen that is still loading. */
    var presses = 0
    fun forget(screen: String) { last.remove(screen) }
}

/** The focusable items of one screen, dialog or menu. */
class TvFocusScope internal constructor(private val memory: FocusMemory, private val screen: String) {
    internal class Item(val id: Long, val requester: FocusRequester, val first: Boolean) {
        var bounds = Rect.Zero
    }

    private val items = LinkedHashMap<Long, Item>()
    private var lastBounds = Rect.Zero
    /** Set while the scope itself moves focus, so entering it does not redirect elsewhere. */
    private var moving = false

    internal var hasFocus by mutableStateOf(false)
    internal var touched = false
    /** OK went down since this scope appeared. */
    internal var pressed = false

    internal fun add(item: Item) { items[item.id] = item }
    internal fun remove(item: Item) { if (items[item.id] === item) items.remove(item.id) }

    internal fun focused(item: Item) {
        memory.last[screen] = item.id
        lastBounds = item.bounds
    }

    internal val remembered: Item? get() = memory.last[screen]?.let(items::get)
    internal val expectsRemembered: Boolean get() = memory.last[screen] != null
    internal val preferred: Item? get() = items.values.firstOrNull { it.first }
    internal val any: Item? get() = items.values.firstOrNull()

    /** The focused item went away (removed, or its row changed): whatever is closest to where it was. */
    internal val nearest: Item?
        get() = if (lastBounds == Rect.Zero) null
        else items.values.filter { it.bounds != Rect.Zero }.minByOrNull { (it.bounds.center - lastBounds.center).getDistanceSquared() }

    internal fun focus(item: Item?): Boolean {
        if (item == null) return false
        moving = true
        return runCatching { item.requester.requestFocus() }.getOrDefault(false).also { moving = false }
    }

    /** Coming in with the D-pad: back to the item that had focus before. */
    internal fun enter() {
        if (!moving) remembered?.let(::focus)
    }
}

private val LocalTvFocusScope = staticCompositionLocalOf<TvFocusScope?> { null }

/**
 * Keeps focus somewhere visible inside [content]: the remembered item when there is one, otherwise the item marked
 * `first`, otherwise the nearest to one that disappeared. [fallback] takes it while there is nothing to focus yet.
 * [elsewhere] tells whether another part of the screen holds focus, so an empty scope doesn't steal it.
 */
@Composable
fun TvFocusScope(
    screen: String = "popup",
    modifier: Modifier = Modifier,
    memory: FocusMemory = remember { FocusMemory() },
    fallback: FocusRequester? = null,
    elsewhere: () -> Boolean = { false },
    propagateMinConstraints: Boolean = false,
    /** Frames to wait for the remembered or first item before taking any other; menus are complete at once. */
    patience: Int = if (screen == "popup") 2 else 18,
    content: @Composable BoxScope.() -> Unit,
) {
    if (!LocalTv.current) {
        Box(modifier, propagateMinConstraints = propagateMinConstraints, content = content)
        return
    }
    val scope = remember(screen, memory) { TvFocusScope(memory, screen) }
    LaunchedEffect(scope) {
        // The library may still be loading, so keep trying for a while, unless the viewer has already moved on.
        val presses = memory.presses
        for (frame in 0 until 300) {
            withFrameNanos { }
            if (scope.hasFocus || scope.touched || (elsewhere() && memory.presses != presses)) break
            val item = scope.remembered
                ?: scope.preferred.takeIf { !scope.expectsRemembered || frame > patience }
                ?: scope.any.takeIf { frame > patience }
            if (scope.focus(item)) break
            if (frame == 40) fallback?.let { runCatching { it.requestFocus() } }
        }
    }
    LaunchedEffect(scope, scope.hasFocus) {
        while (!scope.hasFocus) {
            delay(120)
            if (elsewhere() || scope.hasFocus) continue
            // Before the first key press this is still the page arriving, so start where the page starts.
            scope.focus(scope.remembered ?: scope.preferred.takeIf { !scope.touched } ?: scope.nearest ?: scope.preferred ?: scope.any)
        }
    }
    CompositionLocalProvider(LocalTvFocusScope provides scope) {
        Box(
            modifier
                .onPreviewKeyEvent { e ->
                    scope.touched = true
                    // A menu opened by holding OK must not take the rest of that press as its own.
                    val ok = e.key == Key.DirectionCenter || e.key == Key.Enter || e.key == Key.NumPadEnter
                    if (ok && e.type == KeyEventType.KeyDown && e.nativeKeyEvent.repeatCount == 0) scope.pressed = true
                    ok && !scope.pressed
                }
                .onFocusChanged { scope.hasFocus = it.hasFocus }
                .focusProperties { onEnter = { scope.enter() } }
                .focusGroup(),
            propagateMinConstraints = propagateMinConstraints,
            content = content,
        )
    }
}

/** Shared between an item that takes focus and the part of it that shows the outline. */
class FocusFrame {
    var focused by mutableStateOf(false)
    /** Something inside has focus on its behalf: a text field being typed in. */
    var held by mutableStateOf(false)
}

@Composable
fun rememberFocusFrame() = remember { FocusFrame() }

/**
 * Registers the next focusable in the chain with its screen and grows it slightly while focused.
 * [first] marks where focus starts when the screen opens.
 */
fun Modifier.tvItem(frame: FocusFrame, scale: Float = 1.04f, first: Boolean = false): Modifier = composed {
    if (!LocalTv.current) return@composed Modifier.onFocusChanged { frame.focused = it.isFocused }
    val scope = LocalTvFocusScope.current
    // Saved with the screen, so the same card has the same id after going away and coming back.
    val id = rememberSaveable { Random.nextLong() }
    val item = remember(id, first) { TvFocusScope.Item(id, FocusRequester(), first) }
    DisposableEffect(scope, item) {
        scope?.add(item)
        onDispose { scope?.remove(item) }
    }
    val grow by animateFloatAsState(if (frame.focused) scale else 1f, tween(120), label = "focus")
    Modifier
        .onGloballyPositioned { item.bounds = it.boundsInRoot() }
        .focusRequester(item.requester)
        .onFocusChanged {
            frame.focused = it.isFocused
            if (it.isFocused) scope?.focused(item)
        }
        .graphicsLayer {
            // A wide button would otherwise grow into the one beside it.
            val scaled = grow.coerceAtMost(1f + 6.dp.toPx() / size.width.coerceAtLeast(1f))
            scaleX = scaled
            scaleY = scaled
        }
}

/**
 * The focus outline: 2 dp of accent, set 2 dp off the edge so it also shows on accent-coloured buttons.
 * [inset] draws it inside instead, for items whose container clips them. [trim] takes that much off the top and bottom,
 * for a control whose touch area is taller than it looks.
 */
fun Modifier.tvRing(frame: FocusFrame, corner: Dp = 8.dp, inset: Boolean = false, trim: Dp = 0.dp): Modifier = composed {
    val tv = LocalTv.current
    val input = LocalInputModeManager.current
    Modifier.drawWithContent {
        drawContent()
        if (!frame.focused && !frame.held) return@drawWithContent
        if (!tv && input.inputMode != InputMode.Keyboard) return@drawWithContent
        val line = 2.dp.toPx()
        val out = if (inset) -line / 2 else 2.dp.toPx() + line / 2
        val cut = trim.toPx()
        val radius = (corner.toPx() + out).coerceIn(0f, size.minDimension / 2 + out)
        drawRoundRect(
            Vlc.Accent,
            topLeft = Offset(-out, cut - out),
            size = Size(size.width + 2 * out, size.height - 2 * cut + 2 * out),
            cornerRadius = CornerRadius(radius),
            style = Stroke(line),
        )
    }
}

/** Focus style for an item that is its own outline. Goes first in the chain, before any clip. */
fun Modifier.tvFocus(corner: Dp = 8.dp, scale: Float = 1.04f, inset: Boolean = false, first: Boolean = false, trim: Dp = 0.dp): Modifier = composed {
    val frame = rememberFocusFrame()
    Modifier.tvItem(frame, if (inset) 1f else scale, first).tvRing(frame, corner, inset, trim)
}
