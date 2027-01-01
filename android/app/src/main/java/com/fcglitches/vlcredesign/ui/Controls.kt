@file:OptIn(ExperimentalMaterial3Api::class)

package com.fcglitches.vlcredesign.ui

import androidx.annotation.DrawableRes
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.focusable
import androidx.compose.foundation.gestures.animateScrollBy
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.isImeVisible
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.LocalMinimumInteractiveComponentSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusDirection
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusProperties
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onKeyEvent
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.fcglitches.vlcredesign.R
import kotlinx.coroutines.launch

/** One of the desktop app's icons, in its own colours unless [tint] recolours it (active/on-video states). */
@Composable
fun VIcon(@DrawableRes res: Int, contentDescription: String?, modifier: Modifier = Modifier, tint: Color = Color.Unspecified, size: Dp = 22.dp) {
    Icon(painterResource(res), contentDescription, modifier.size(size), tint = tint)
}

/** Icon button without Material's circle ripple: the desktop shows a faint square hover field. */
@Composable
fun VIconButton(
    @DrawableRes res: Int,
    contentDescription: String?,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    tint: Color = Color.Unspecified,
    size: Dp = 22.dp,
    active: Boolean = false,
    enabled: Boolean = true,
    first: Boolean = false,
) {
    // A remote skips disabled buttons instead of stopping on them.
    val skipped = LocalTv.current && !enabled
    Box(
        modifier
            .then(if (skipped) Modifier else Modifier.tvFocus(8.dp, first = first))
            .size(size + 20.dp)
            .clip(RoundedCornerShape(8.dp))
            .background(if (active) Vlc.AccentDeep else Color.Transparent)
            .then(if (skipped) Modifier else Modifier.clickableNoRipple { if (enabled) onClick() }),
        contentAlignment = Alignment.Center,
    ) {
        Icon(
            painterResource(res),
            contentDescription,
            Modifier.size(size),
            tint = when {
                !enabled -> Vlc.Fg3.copy(alpha = 0.5f)
                active && tint == Color.Unspecified -> Vlc.Accent
                else -> tint
            },
        )
    }
}

/** The desktop's small square toggle: "OFF" on a dark field, "ON" lit amber. */
@Composable
fun VlcToggle(checked: Boolean, onCheckedChange: (Boolean) -> Unit, modifier: Modifier = Modifier) {
    Box(
        modifier
            .tvFocus(5.dp)
            .width(48.dp)
            .height(26.dp)
            .clip(RoundedCornerShape(5.dp))
            .background(if (checked) Vlc.AccentDeep else Vlc.Raised)
            .clickableNoRipple { onCheckedChange(!checked) },
        contentAlignment = Alignment.Center,
    ) {
        Text(
            if (checked) "ON" else "OFF",
            style = MaterialTheme.typography.labelSmall.copy(fontWeight = FontWeight.SemiBold, letterSpacing = 0.8.sp),
            color = if (checked) Vlc.Accent else Vlc.Hint,
        )
    }
}

/**
 * Thick dark track with an amber fill and an orange caret, as on the desktop seek bar and
 * the panel sliders. [buffered] (0..1) draws a lighter band ahead of the fill.
 */
@Composable
fun VlcSlider(
    value: Float,
    onValueChange: (Float) -> Unit,
    modifier: Modifier = Modifier,
    valueRange: ClosedFloatingPointRange<Float> = 0f..1f,
    steps: Int = 0,
    buffered: Float = 0f,
    enabled: Boolean = true,
    trackHeight: Dp = 6.dp,
    /** One press of Left or Right on a remote. */
    keyStep: Float = (valueRange.endInclusive - valueRange.start) / 20f,
    onValueChangeFinished: (() -> Unit)? = null,
) {
    if (!LocalTv.current) {
        SliderBar(value, onValueChange, modifier.tvFocus(6.dp, 1f, trim = TouchTrim), valueRange, steps, buffered, enabled, trackHeight, onValueChangeFinished)
        return
    }
    Box(
        modifier.padding(vertical = 4.dp).tvFocus(6.dp, 1f).onKeyEvent { e ->
            val direction = when (e.key) { Key.DirectionLeft -> -1; Key.DirectionRight -> 1; else -> return@onKeyEvent false }
            if (e.type == KeyEventType.KeyDown) onValueChange((value + direction * keyStep).coerceIn(valueRange))
            else onValueChangeFinished?.invoke()
            true
        }.focusable(enabled),
    ) {
        SliderBar(value, onValueChange, Modifier.focusProperties { canFocus = false }, valueRange, steps, buffered, enabled, trackHeight, onValueChangeFinished)
    }
}

/** What a slider's touch area adds above and below the part you see. */
internal val TouchTrim = 10.dp

@Composable
fun SliderBar(
    value: Float,
    onValueChange: (Float) -> Unit,
    modifier: Modifier,
    valueRange: ClosedFloatingPointRange<Float> = 0f..1f,
    steps: Int = 0,
    buffered: Float = 0f,
    enabled: Boolean = true,
    trackHeight: Dp = 6.dp,
    onValueChangeFinished: (() -> Unit)? = null,
) {
    val span = (valueRange.endInclusive - valueRange.start).takeIf { it > 0f } ?: 1f
    // Nothing to touch on a television, so the focus outline can sit close around the track.
    val touch = if (LocalTv.current) Dp.Unspecified else LocalMinimumInteractiveComponentSize.current
    CompositionLocalProvider(LocalMinimumInteractiveComponentSize provides touch) { Slider(
        value = value.coerceIn(valueRange),
        onValueChange = onValueChange,
        onValueChangeFinished = onValueChangeFinished,
        valueRange = valueRange,
        steps = steps,
        enabled = enabled,
        modifier = modifier.heightIn(min = 28.dp),
        colors = SliderDefaults.colors(thumbColor = Vlc.Accent),
        thumb = {
            Canvas(Modifier.size(width = 12.dp, height = 22.dp)) {
                val w = size.width
                val caret = Path().apply {
                    moveTo(0f, 0f)
                    lineTo(w, 0f)
                    lineTo(w / 2f, 7.dp.toPx())
                    close()
                }
                drawPath(caret, Vlc.Accent)
                val bar = 3.dp.toPx()
                drawRoundRect(
                    Vlc.Accent,
                    topLeft = Offset((w - bar) / 2f, 5.dp.toPx()),
                    size = Size(bar, size.height - 5.dp.toPx()),
                    cornerRadius = CornerRadius(bar / 2f),
                )
            }
        },
        track = { state ->
            val fraction = ((state.value - valueRange.start) / span).coerceIn(0f, 1f)
            Canvas(Modifier.fillMaxWidth().height(trackHeight)) {
                val r = CornerRadius(2.dp.toPx())
                drawRoundRect(Vlc.Raised, cornerRadius = r)
                if (buffered > 0f) drawRoundRect(Vlc.Line2.copy(alpha = 1f), size = Size(size.width * buffered.coerceIn(0f, 1f), size.height), cornerRadius = r)
                drawRoundRect(Vlc.AccentDeep, size = Size(size.width * fraction, size.height), cornerRadius = r)
                drawRect(Vlc.Accent.copy(alpha = 0.55f), topLeft = Offset(0f, size.height - 1.dp.toPx()), size = Size(size.width * fraction, 1.dp.toPx()))
            }
        },
    ) }
}

/** Desktop segmented switch (Flip: None / Horizontal / Vertical). */
@Composable
fun Segmented(options: List<String>, selected: Int, onSelect: (Int) -> Unit, modifier: Modifier = Modifier) {
    Row(
        modifier.clip(RoundedCornerShape(6.dp)).background(Vlc.Raised).padding(3.dp),
        horizontalArrangement = Arrangement.spacedBy(2.dp),
    ) {
        options.forEachIndexed { i, label ->
            val on = i == selected
            Box(
                Modifier
                    .weight(1f)
                    .tvFocus(4.dp, inset = true)
                    .clip(RoundedCornerShape(4.dp))
                    .background(if (on) Vlc.AccentDeep else Color.Transparent)
                    .clickableNoRipple { onSelect(i) }
                    .padding(horizontal = 8.dp, vertical = 8.dp),
                contentAlignment = Alignment.Center,
            ) {
                Text(
                    label,
                    style = MaterialTheme.typography.labelMedium,
                    color = if (on) Vlc.Accent else Vlc.Fg2,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
    }
}

/** Dark field with a chevron that opens the desktop-style menu; the chosen row carries the orange check. */
@Composable
fun Dropdown(options: List<String>, selected: Int, onSelect: (Int) -> Unit, modifier: Modifier = Modifier, placeholder: String = "") {
    var open by remember { mutableStateOf(false) }
    Box(modifier) {
        Row(
            Modifier
                .fillMaxWidth()
                .tvFocus(6.dp, 1f)
                .clip(RoundedCornerShape(6.dp))
                .background(Vlc.Raised)
                .clickableNoRipple { open = true }
                .padding(start = 12.dp, end = 8.dp, top = 9.dp, bottom = 9.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text(
                options.getOrNull(selected) ?: placeholder,
                style = MaterialTheme.typography.bodyMedium,
                color = if (selected in options.indices) Vlc.Fg else Vlc.Hint,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.weight(1f),
            )
            VIcon(R.drawable.vlc_ui_chevron_down, null, size = 16.dp)
        }
        DropdownMenu(
            expanded = open,
            onDismissRequest = { open = false },
            containerColor = Vlc.Raised,
            shape = RoundedCornerShape(8.dp),
            modifier = Modifier.heightIn(max = 360.dp),
        ) {
            TvMenu {
                options.forEachIndexed { i, label ->
                    MenuRow(label = label, checked = i == selected, onClick = { open = false; onSelect(i) })
                }
            }
        }
    }
}

/** Gives a popup menu its own focus on TV, starting on the checked row. */
@Composable
fun TvMenu(content: @Composable () -> Unit) {
    if (LocalTv.current) TvFocusScope { Column { content() } } else content()
}

/** Row of a desktop menu: icon, label, and an orange check on the selected entry. */
@Composable
fun MenuRow(
    label: String,
    onClick: () -> Unit,
    @DrawableRes icon: Int? = null,
    checked: Boolean = false,
    detail: String? = null,
    danger: Boolean = false,
) {
    Row(
        Modifier
            .fillMaxWidth()
            .widthIn(min = 200.dp)
            .tvFocus(6.dp, inset = true, first = checked)
            .clip(RoundedCornerShape(6.dp))
            .clickableNoRipple(onClick)
            .padding(horizontal = 14.dp, vertical = 12.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        if (icon != null) {
            VIcon(icon, null, size = 20.dp, tint = if (danger) Color(0xFFE0614B) else Color.Unspecified)
            Spacer(Modifier.width(14.dp))
        }
        Column(Modifier.weight(1f)) {
            Text(label, style = MaterialTheme.typography.bodyMedium, color = if (danger) Color(0xFFE0614B) else if (checked) Vlc.Accent else Vlc.Fg)
            if (detail != null) Text(detail, style = MaterialTheme.typography.bodySmall, color = Vlc.Hint)
        }
        Spacer(Modifier.width(16.dp))
        if (checked) VIcon(R.drawable.vlc_ui_check_active, "Selected", size = 18.dp)
    }
}

/** Panel tabs: icon over label; the active one turns orange with an orange bar beneath. */
@Composable
fun PanelTabs(tabs: List<Pair<String, Int>>, selected: Int, onSelect: (Int) -> Unit, modifier: Modifier = Modifier) {
    Row(modifier.fillMaxWidth()) {
        tabs.forEachIndexed { i, (label, icon) ->
            val on = i == selected
            Column(
                Modifier.weight(1f).tvFocus(6.dp, inset = true, first = on).clickableNoRipple { onSelect(i) }.padding(top = 10.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                VIcon(icon, null, size = 20.dp, tint = if (on) Vlc.Accent else Color.Unspecified)
                Spacer(Modifier.height(4.dp))
                Text(label, style = MaterialTheme.typography.labelMedium, color = if (on) Vlc.Accent else Vlc.Fg2, maxLines = 1)
                Spacer(Modifier.height(8.dp))
                Box(Modifier.width(36.dp).height(2.dp).clip(RoundedCornerShape(1.dp)).background(if (on) Vlc.Accent else Color.Transparent))
                if (LocalTv.current) Spacer(Modifier.height(6.dp))
            }
        }
    }
}

/** Section heading inside a panel ("Defaults", "Synchronization", …). */
@Composable
fun PanelSection(title: String, modifier: Modifier = Modifier) {
    Text(
        title,
        style = MaterialTheme.typography.titleSmall.copy(fontWeight = FontWeight.SemiBold),
        color = Vlc.Fg,
        modifier = modifier.padding(top = 22.dp, bottom = 10.dp),
    )
}

/** Gray label on the left, control on the right, generous spacing instead of separators. */
@Composable
fun SettingRow(label: String, modifier: Modifier = Modifier, detail: String? = null, control: @Composable RowScope.() -> Unit) {
    Row(modifier.fillMaxWidth().padding(vertical = 7.dp), verticalAlignment = Alignment.CenterVertically) {
        Column(Modifier.weight(1f).padding(end = 12.dp)) {
            Text(label, style = MaterialTheme.typography.bodyMedium, color = Vlc.Fg2)
            if (detail != null) Text(detail, style = MaterialTheme.typography.bodySmall, color = Vlc.Hint)
        }
        control()
    }
}

@Composable
fun VlcTextField(
    value: String,
    onValueChange: (String) -> Unit,
    placeholder: String,
    modifier: Modifier = Modifier,
    keyboardType: KeyboardType = KeyboardType.Text,
    onDone: (() -> Unit)? = null,
    singleLine: Boolean = true,
) {
    if (LocalTv.current) {
        TvTextField(value, onValueChange, placeholder, modifier, keyboardType, onDone, singleLine)
        return
    }
    val frame = rememberFocusFrame()
    Box(
        modifier
            .tvRing(frame, 6.dp)
            .clip(RoundedCornerShape(6.dp))
            .background(Vlc.Raised)
            .padding(horizontal = 12.dp, vertical = 12.dp)
    ) {
        if (value.isEmpty()) Text(placeholder, style = MaterialTheme.typography.bodyMedium, color = Vlc.Hint, maxLines = 1)
        BasicTextField(
            value = value,
            onValueChange = onValueChange,
            singleLine = singleLine,
            textStyle = MaterialTheme.typography.bodyMedium.merge(TextStyle(color = Vlc.Fg)),
            cursorBrush = SolidColor(Vlc.Accent),
            keyboardOptions = KeyboardOptions(keyboardType = keyboardType, imeAction = if (onDone != null) ImeAction.Done else ImeAction.Default),
            keyboardActions = KeyboardActions(onDone = { onDone?.invoke() }),
            modifier = Modifier.fillMaxWidth().onFocusChanged { frame.held = it.isFocused },
        )
    }
}

/**
 * The same field for a remote: moving over it only highlights it, OK opens the keyboard, and Done, Back or
 * closing the keyboard gives the highlight back. Otherwise every pass over a field would throw up the keyboard.
 */
@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun TvTextField(
    value: String,
    onValueChange: (String) -> Unit,
    placeholder: String,
    modifier: Modifier,
    keyboardType: KeyboardType,
    onDone: (() -> Unit)?,
    singleLine: Boolean,
) {
    var editing by remember { mutableStateOf(false) }
    val frame = rememberFocusFrame()
    val box = remember { FocusRequester() }
    val field = remember { FocusRequester() }
    val keyboard = LocalSoftwareKeyboardController.current
    val focus = LocalFocusManager.current
    val stop = {
        keyboard?.hide()
        runCatching { box.requestFocus() }
        editing = false
    }
    LaunchedEffect(editing) {
        if (!editing) return@LaunchedEffect
        runCatching { field.requestFocus() }
        keyboard?.show()
    }
    val imeVisible = WindowInsets.isImeVisible
    var imeWasVisible by remember { mutableStateOf(false) }
    LaunchedEffect(imeVisible) {
        if (editing && imeWasVisible && !imeVisible) stop()
        imeWasVisible = imeVisible
    }
    Box(
        modifier
            .tvItem(frame, 1f).tvRing(frame, 6.dp)
            .focusRequester(box)
            .clip(RoundedCornerShape(6.dp))
            .background(if (editing) Vlc.AccentDeep else Vlc.Raised)
            .clickableNoRipple { editing = true }
            .padding(horizontal = 12.dp, vertical = 12.dp)
    ) {
        if (value.isEmpty()) Text(placeholder, style = MaterialTheme.typography.bodyMedium, color = Vlc.Hint, maxLines = 1, overflow = TextOverflow.Ellipsis)
        BasicTextField(
            value = value,
            onValueChange = onValueChange,
            singleLine = singleLine,
            textStyle = MaterialTheme.typography.bodyMedium.merge(TextStyle(color = Vlc.Fg)),
            cursorBrush = SolidColor(Vlc.Accent),
            keyboardOptions = KeyboardOptions(keyboardType = keyboardType, imeAction = ImeAction.Done),
            keyboardActions = KeyboardActions(onDone = { stop(); onDone?.invoke() }),
            modifier = Modifier
                .fillMaxWidth()
                .focusRequester(field)
                .focusProperties { canFocus = editing }
                .onFocusChanged { frame.held = it.isFocused }
                .onPreviewKeyEvent { e ->
                    val move = when (e.key) {
                        Key.DirectionUp -> FocusDirection.Up
                        Key.DirectionDown -> FocusDirection.Down
                        Key.Back -> null
                        else -> return@onPreviewKeyEvent false
                    }
                    if (e.type == KeyEventType.KeyDown) {
                        stop()
                        if (move != null) focus.moveFocus(move)
                    }
                    true
                },
        )
    }
}

@Composable
fun VlcButton(label: String, onClick: () -> Unit, modifier: Modifier = Modifier, primary: Boolean = true, @DrawableRes icon: Int? = null, first: Boolean = false) {
    Row(
        modifier
            .tvFocus(6.dp, first = first)
            .height(42.dp)
            .clip(RoundedCornerShape(6.dp))
            .background(if (primary) Vlc.Accent else Vlc.Raised)
            .clickableNoRipple(onClick)
            .padding(horizontal = 16.dp),
        horizontalArrangement = Arrangement.Center,
        verticalAlignment = Alignment.CenterVertically,
    ) {
        if (icon != null) {
            VIcon(icon, null, size = 18.dp, tint = if (primary) Vlc.OnAccent else Color.Unspecified)
            Spacer(Modifier.width(8.dp))
        }
        Text(label, style = MaterialTheme.typography.labelLarge, color = if (primary) Vlc.OnAccent else Vlc.Fg)
    }
}

/** Desktop-style dialog: dark raised field, title, content, then the actions on the right. */
@Composable
fun VlcDialog(
    title: String,
    onDismiss: () -> Unit,
    confirmLabel: String? = null,
    onConfirm: () -> Unit = {},
    dismissLabel: String = "Cancel",
    content: @Composable ColumnScope.() -> Unit,
) {
    val tv = LocalTv.current
    Dialog(onDismissRequest = onDismiss, properties = DialogProperties(usePlatformDefaultWidth = !tv)) { TvFocusScope {
        Column(
            Modifier
                .then(if (tv) Modifier.width(420.dp) else Modifier.fillMaxWidth())
                .clip(RoundedCornerShape(10.dp))
                .background(Vlc.Surface)
                .padding(20.dp)
        ) {
            Text(title, style = MaterialTheme.typography.titleMedium, color = Vlc.Fg)
            Spacer(Modifier.height(16.dp))
            content()
            Spacer(Modifier.height(20.dp))
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp, Alignment.End)) {
                VlcButton(if (confirmLabel == null) "Close" else dismissLabel, onDismiss, primary = false)
                if (confirmLabel != null) VlcButton(confirmLabel, onConfirm)
            }
        }
    } }
}

/** Bottom sheet styled as a desktop menu (the long-press menu and other pickers). */
@Composable
fun MenuSheet(
    onDismiss: () -> Unit,
    header: (@Composable () -> Unit)? = null,
    /** Nothing in the sheet takes focus: on TV it gets a Close button, and Up and Down scroll it. */
    readOnly: Boolean = false,
    content: @Composable ColumnScope.() -> Unit,
) {
    if (LocalTv.current) {
        TvSidePanel(onDismiss, header, readOnly, content)
        return
    }
    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        containerColor = Vlc.Raised,
        contentColor = Vlc.Fg,
        shape = RoundedCornerShape(topStart = 12.dp, topEnd = 12.dp),
        dragHandle = { Box(Modifier.padding(top = 10.dp, bottom = 6.dp).width(36.dp).height(4.dp).clip(RoundedCornerShape(2.dp)).background(Vlc.Line)) },
    ) {
        Column(
            Modifier
                .fillMaxWidth()
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 8.dp)
                .padding(bottom = 12.dp)
                .navigationBarsPadding()
        ) {
            if (header != null) {
                Box(Modifier.padding(horizontal = 14.dp, vertical = 8.dp)) { header() }
                Spacer(Modifier.height(6.dp))
            }
            content()
        }
    }
}

/** A sheet on TV: a panel down the right edge, where menus are one glance from the picture. */
@Composable
private fun TvSidePanel(onDismiss: () -> Unit, header: (@Composable () -> Unit)?, readOnly: Boolean, content: @Composable ColumnScope.() -> Unit) {
    val scroll = rememberScrollState()
    val scope = rememberCoroutineScope()
    Dialog(onDismissRequest = onDismiss, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        TvFocusScope(modifier = Modifier.fillMaxSize()) {
            Column(
                Modifier.align(Alignment.CenterEnd).width(if (readOnly) 400.dp else 340.dp).fillMaxHeight().background(Vlc.Raised)
                    .padding(start = 12.dp, end = TvMarginX - 12.dp, top = TvMarginY, bottom = TvMarginY)
            ) {
                if (header != null) {
                    Box(Modifier.padding(horizontal = 14.dp, vertical = 8.dp)) { header() }
                    Spacer(Modifier.height(6.dp))
                }
                Column(Modifier.weight(1f).verticalScroll(scroll), content = content)
                if (readOnly) VlcButton(
                    "Close", onDismiss,
                    Modifier.padding(start = 14.dp, end = 14.dp, top = 12.dp, bottom = 4.dp).fillMaxWidth().onKeyEvent { e ->
                        val by = when (e.key) { Key.DirectionDown -> 160f; Key.DirectionUp -> -160f; else -> return@onKeyEvent false }
                        if (e.type == KeyEventType.KeyDown) scope.launch { scroll.animateScrollBy(by) }
                        true
                    },
                )
            }
        }
    }
}