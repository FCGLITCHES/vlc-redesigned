package com.fcglitches.vlcredesign.ui

import androidx.annotation.DrawableRes
import androidx.compose.foundation.background
import androidx.compose.foundation.focusGroup
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.IntrinsicSize
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveableStateHolder
import androidx.compose.runtime.setValue
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusProperties
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.fcglitches.vlcredesign.AppViewModel
import com.fcglitches.vlcredesign.R
import com.fcglitches.vlcredesign.Route
import com.fcglitches.vlcredesign.Tab
import com.fcglitches.vlcredesign.Updater

/** One name per place the viewer can be: a tab, a folder inside Videos, or a screen on top of either. */
private fun screenName(vm: AppViewModel): String =
    if (vm.stack.isEmpty()) "${vm.tab}:${if (vm.tab == Tab.Videos) vm.videoFolder else ""}" else "${vm.tab}/${vm.stack.size}:${vm.stack.last()}"

/** The television layout around the shared screens: the desktop sidebar on the left, what is playing underneath. */
@Composable
fun TvShell(vm: AppViewModel, hidden: Boolean, onOpenFile: (() -> Unit)?, screen: @Composable (PaddingValues) -> Unit) {
    val saved = rememberSaveableStateHolder()
    val name = screenName(vm)
    var railFocused by remember { mutableStateOf(false) }
    var barFocused by remember { mutableStateOf(false) }
    val selected = remember { FocusRequester() }

    // Screens that were left with Back start fresh next time; the ones underneath keep their place.
    val visited = remember { ArrayList<String>() }
    LaunchedEffect(name) {
        val at = visited.indexOf(name)
        if (at >= 0) {
            visited.drop(at + 1).filter { "/" in it }.forEach { saved.removeState(it); vm.focusMemory.forget(it) }
            while (visited.size > at + 1) visited.removeAt(visited.lastIndex)
        } else visited.add(name)
    }
    if (hidden) return

    Row(Modifier.fillMaxSize().onPreviewKeyEvent { if (it.type == KeyEventType.KeyDown) vm.focusMemory.presses++; false }) {
        Rail(vm, selected, onOpenFile, Modifier.onFocusChanged { railFocused = it.hasFocus })
        Column(Modifier.weight(1f).fillMaxHeight()) {
            TvFocusScope(
                screen = name,
                modifier = Modifier.weight(1f).fillMaxWidth(),
                memory = vm.focusMemory,
                fallback = selected,
                elsewhere = { railFocused || barFocused },
                propagateMinConstraints = true,
            ) {
                saved.SaveableStateProvider(name) {
                    val playing = vm.player.hasMedia
                    screen(PaddingValues(top = TvMarginY - 8.dp, bottom = if (playing) 0.dp else TvMarginY - 8.dp))
                }
            }
            if (vm.player.hasMedia) {
                Box(
                    Modifier.padding(start = TvGap, end = TvMarginX, top = 8.dp, bottom = TvMarginY)
                        .onFocusChanged { barFocused = it.hasFocus }
                        .clip(RoundedCornerShape(10.dp))
                ) { MiniPlayer(vm, onOpen = { vm.playerOpen = true }) }
            }
        }
    }
}

@Composable
private fun Rail(vm: AppViewModel, selected: FocusRequester, onOpenFile: (() -> Unit)?, modifier: Modifier) {
    var more by remember { mutableStateOf(false) }
    val route = vm.stack.lastOrNull()
    Column(
        modifier
            .fillMaxHeight()
            .background(Vlc.Surface)
            // Only as wide as the longest label.
            .padding(start = TvRailMargin, end = 6.dp, top = TvMarginY, bottom = TvMarginY)
            .width(IntrinsicSize.Max)
            // Left from anywhere lands on the section you are in, not on whatever is level with it.
            .focusProperties { onEnter = { runCatching { selected.requestFocus() } } }
            .focusGroup(),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.SpaceBetween,
    ) {
        VIcon(R.drawable.vlc_logo, null, size = 28.dp)
        RailItem("Search", R.drawable.vlc_ui_search, on = route == Route.Search) { if (route != Route.Search) vm.navigate(Route.Search) }
        Tab.entries.forEach { tab ->
            val on = tab == vm.tab && route != Route.Search
            RailItem(tab.label, tab.icon(on), on, if (tab == vm.tab) Modifier.focusRequester(selected) else Modifier) { vm.selectTab(tab) }
        }
        if (Updater.waiting) RailItem("Update", R.drawable.vlc_ui_refresh, on = route == Route.About) { if (route != Route.About) vm.navigate(Route.About) }
        RailItem("More", R.drawable.vlc_ui_more, on = false) { more = true }
    }
    if (more) MenuSheet(onDismiss = { more = false }, header = { Text("More", style = MaterialTheme.typography.titleLarge, color = Vlc.Fg) }) {
        MoreRows(vm, onOpenFile) { more = false }
    }
}

/** The phone's bottom bar item in a square: the icon in an amber field when it is the current section, outlined when focused. */
@Composable
private fun RailItem(label: String, @DrawableRes icon: Int, on: Boolean, modifier: Modifier = Modifier, onClick: () -> Unit) {
    val focus = rememberFocusFrame()
    Column(
        modifier.fillMaxWidth().tvItem(focus, 1f).clickableNoRipple(onClick),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Box(
            Modifier.tvRing(focus, 6.dp).size(28.dp).clip(RoundedCornerShape(6.dp)).background(if (on) Vlc.AccentDeep else Color.Transparent),
            contentAlignment = Alignment.Center,
        ) { VIcon(icon, null, size = 20.dp, tint = if (on && icon == R.drawable.vlc_ui_search) Vlc.Accent else Color.Unspecified) }
        Spacer(Modifier.height(3.dp))
        Text(label, style = MaterialTheme.typography.labelSmall.copy(letterSpacing = 0.sp, lineHeight = 13.sp), color = if (on) Vlc.Accent else Vlc.Fg2, maxLines = 1, softWrap = false)
    }
}
