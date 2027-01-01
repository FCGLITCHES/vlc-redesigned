package com.fcglitches.vlcredesign.ui

import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.composed
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.unit.dp

/** Click without the ripple, for surfaces that show their own pressed/selected state. */
fun Modifier.clickableNoRipple(onClick: () -> Unit): Modifier = composed {
    clickable(interactionSource = remember { MutableInteractionSource() }, indication = null, onClick = onClick)
}

/**
 * Tap to open, long-press for the item's menu (the desktop's right-click). A remote does the same by holding OK,
 * or with its menu button when it has one; on a game controller that is Y.
 */
@OptIn(ExperimentalFoundationApi::class)
fun Modifier.pressable(onClick: () -> Unit, onLongClick: (() -> Unit)?): Modifier = composed {
    val haptics = LocalHapticFeedback.current
    val menuKey = if (onLongClick == null) Modifier else Modifier.onKeyEvent {
        if (it.key == Key.Menu && it.type == KeyEventType.KeyUp) onLongClick()
        it.key == Key.Menu
    }
    menuKey.combinedClickable(
        interactionSource = remember { MutableInteractionSource() },
        indication = null,
        onClick = onClick,
        onLongClick = onLongClick?.let { action ->
            {
                haptics.performHapticFeedback(HapticFeedbackType.LongPress)
                action()
            }
        },
    )
}

/** The field behind a list row, amber for the item that is playing. Not clipped on TV, where the focus outline reaches past it. */
@Composable
fun Modifier.rowBackground(current: Boolean): Modifier {
    val shape = RoundedCornerShape(8.dp)
    val color = if (current) Vlc.AccentDeep else Color.Transparent
    return if (LocalTv.current) background(color, shape) else clip(shape).background(color)
}

/** Touch: the whole row opens the item. On TV that is [RowBody]'s job. */
@Composable
fun Modifier.rowPress(onClick: () -> Unit, onLongClick: () -> Unit): Modifier =
    if (LocalTv.current) this else tvFocus(8.dp, inset = true).pressable(onClick, onLongClick)

/**
 * The part of a list row that opens the item. On TV it takes focus by itself, so the row's buttons sit beside it
 * and Right reaches them instead of Down falling into them.
 */
@Composable
fun RowScope.RowBody(onClick: () -> Unit, onLongClick: (() -> Unit)?, first: Boolean = false, content: @Composable RowScope.() -> Unit) {
    if (!LocalTv.current) {
        content()
        return
    }
    Row(
        Modifier.weight(1f).tvFocus(6.dp, 1.01f, first = first).pressable(onClick, onLongClick),
        verticalAlignment = Alignment.CenterVertically,
        content = content,
    )
}
