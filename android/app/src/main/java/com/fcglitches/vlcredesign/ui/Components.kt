package com.fcglitches.vlcredesign.ui

import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.fcglitches.vlcredesign.R
import com.fcglitches.vlcredesign.library.MediaEntry
import com.fcglitches.vlcredesign.library.rememberThumbnail
import java.util.Locale

@Composable
fun Cone(modifier: Modifier = Modifier, tint: Color = Vlc.Accent) {
    Icon(painterResource(R.drawable.ic_notification), contentDescription = null, tint = tint, modifier = modifier)
}

/**
 * Video frame or album art. While it loads (or when there is none) the box shows a
 * tinted placeholder whose hue is derived from the title, so neighbouring placeholders differ.
 */
@Composable
fun Thumb(
    entry: MediaEntry?,
    modifier: Modifier = Modifier,
    shape: Shape = RoundedCornerShape(14.dp),
    overlay: @Composable BoxScope.() -> Unit = {},
) {
    val image = rememberThumbnail(entry)
    Box(modifier.clip(shape).background(placeholderBrush(entry?.title.orEmpty()))) {
        if (image != null) {
            Image(image, contentDescription = null, contentScale = ContentScale.Crop, modifier = Modifier.fillMaxSize())
        } else {
            Icon(
                painterResource(if (entry?.isVideo == false) R.drawable.vlc_ui_music else R.drawable.vlc_ui_video),
                contentDescription = null,
                tint = Color.White.copy(alpha = 0.22f),
                modifier = Modifier.align(Alignment.Center).size(30.dp),
            )
        }
        overlay()
    }
}

fun placeholderBrush(seed: String): Brush {
    val hue = ((seed.hashCode() and 0x7fffffff) % 360).toFloat()
    return Brush.linearGradient(
        listOf(Color.hsl(hue, 0.35f, 0.16f), Color.hsl((hue + 40) % 360, 0.30f, 0.09f))
    )
}

/** Accent fill along the bottom edge of a thumbnail showing how far in the viewer got. */
@Composable
fun BoxScope.WatchProgress(progress: Float, height: Dp = 3.dp) {
    Box(
        Modifier
            .align(Alignment.BottomStart)
            .fillMaxWidth()
            .height(height)
            .background(Color.Black.copy(alpha = 0.55f))
    ) {
        Box(Modifier.fillMaxWidth(progress.coerceIn(0f, 1f)).height(height).background(Vlc.Accent))
    }
}

@Composable
fun BoxScope.DurationBadge(text: String) {
    Text(
        text,
        style = MaterialTheme.typography.labelSmall,
        color = Color.White,
        modifier = Modifier
            .align(Alignment.BottomEnd)
            .padding(6.dp)
            .clip(RoundedCornerShape(6.dp))
            .background(Color.Black.copy(alpha = 0.7f))
            .padding(horizontal = 6.dp, vertical = 2.dp),
    )
}

@Composable
fun SectionHeader(title: String, modifier: Modifier = Modifier, trailing: @Composable () -> Unit = {}) {
    Row(modifier.fillMaxWidth().padding(sidePadding()), verticalAlignment = Alignment.CenterVertically) {
        Text(title, style = MaterialTheme.typography.titleLarge, color = Vlc.Fg)
        Spacer(Modifier.weight(1f))
        trailing()
    }
}

@Composable
fun Pill(text: String, selected: Boolean, onClick: () -> Unit, modifier: Modifier = Modifier) {
    Text(
        text,
        style = MaterialTheme.typography.labelLarge.copy(fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Medium),
        color = if (selected) Vlc.Accent else Vlc.Fg2,
        modifier = modifier
            .tvFocus(6.dp)
            .clip(RoundedCornerShape(6.dp))
            .background(if (selected) Vlc.AccentDeep else Vlc.Raised)
            .clickableNoRipple(onClick)
            .padding(horizontal = 16.dp, vertical = 9.dp),
    )
}

fun formatTime(ms: Long): String {
    val total = (ms.coerceAtLeast(0) / 1000)
    val h = total / 3600
    val m = (total % 3600) / 60
    val s = total % 60
    return if (h > 0) String.format(Locale.US, "%d:%02d:%02d", h, m, s) else String.format(Locale.US, "%d:%02d", m, s)
}

/** Desktop clock format, always with hours: 00:00:17. */
fun formatClock(ms: Long): String {
    val total = (ms.coerceAtLeast(0) / 1000)
    return String.format(Locale.US, "%02d:%02d:%02d", total / 3600, (total % 3600) / 60, total % 60)
}

/** Parses "1:02:03", "62:03" or "3723" (seconds) into milliseconds. */
fun parseClock(text: String): Long? {
    val parts = text.trim().split(':').map { it.trim().toLongOrNull() ?: return null }
    if (parts.isEmpty() || parts.size > 3) return null
    return parts.fold(0L) { acc, p -> acc * 60 + p } * 1000
}

/** "12 min left", "1 h 4 min left". */
fun formatLeft(ms: Long): String {
    val minutes = ((ms + 59_999) / 60_000).coerceAtLeast(1)
    return if (minutes >= 60) "${minutes / 60} h ${minutes % 60} min left" else "$minutes min left"
}

fun formatSize(bytes: Long): String = when {
    bytes >= 1L shl 30 -> String.format(Locale.US, "%.1f GB", bytes / (1L shl 30).toDouble())
    bytes >= 1L shl 20 -> String.format(Locale.US, "%.0f MB", bytes / (1L shl 20).toDouble())
    else -> "${bytes / 1024} KB"
}
