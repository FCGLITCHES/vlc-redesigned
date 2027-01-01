package com.fcglitches.vlcredesign.ui

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Typography
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.Font
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.sp
import com.fcglitches.vlcredesign.R

/** Palette from the desktop app's Themes/Tokens.xaml (dark theme), names kept close to the token roles. */
object Vlc {
    /** Background B2: window and page background. */
    val Bg = Color(0xFF090909)
    /** Background B1: bars, panels and the player control strip. */
    val Surface = Color(0xFF0E0E0E)
    /** Background A3: menus, sidebar, fields and tiles. */
    val Raised = Color(0xFF1B1B1B)
    /** Background A4. */
    val Raised2 = Color(0xFF191919)
    /** Hover / pressed overlay. */
    val Hover = Color(0x0FFFFFFF)
    val Accent = Color(0xFFD37918)
    /** Second tone of the two-tone icons. */
    val AccentDim = Color(0xFFAB6314)
    /** Accent Bright token: the dark amber fill behind selected items and seek progress. */
    val AccentDeep = Color(0xFF371F06)
    val OnAccent = Color(0xFF161616)
    /** Foreground Bright: headings and the current item. */
    val Fg = Color(0xFFEAEAEA)
    /** Foreground A1: body text and labels. */
    val Fg2 = Color(0xFF969696)
    /** Foreground A3: hints, disabled and tertiary text. */
    val Fg3 = Color(0xFF6B6B6B)
    /** Small print: A3 in the hand, one step brighter across a room. */
    val Hint: Color @Composable get() = if (LocalTv.current) Fg2 else Fg3
    /** Icon stroke colour (Foreground A2). */
    val Icon = Color(0xFF8F8F8F)
    val Line = Color(0xFF373737)
    val Line2 = Color(0xFF222222)
    /** Play/pause pill on the control strip. */
    val Pill = Color(0xFF8F8F8F)
    /** Statistics overlay field. */
    val Stats = Color(0xD94D0B0B)
}

val Inter = FontFamily(
    Font(R.font.inter_regular, FontWeight.Normal),
    Font(R.font.inter_medium, FontWeight.Medium),
    Font(R.font.inter_semibold, FontWeight.SemiBold),
    Font(R.font.inter_semibold, FontWeight.Bold),
)

private val base = Typography()

private fun TextStyle.inter() = copy(fontFamily = Inter)

private val VlcTypography = Typography(
    displaySmall = base.displaySmall.inter().copy(fontWeight = FontWeight.SemiBold),
    headlineMedium = base.headlineMedium.inter().copy(fontWeight = FontWeight.SemiBold, fontSize = 26.sp),
    headlineSmall = base.headlineSmall.inter().copy(fontWeight = FontWeight.SemiBold),
    titleLarge = base.titleLarge.inter().copy(fontWeight = FontWeight.SemiBold, fontSize = 20.sp),
    titleMedium = base.titleMedium.inter().copy(fontWeight = FontWeight.Medium),
    titleSmall = base.titleSmall.inter().copy(fontWeight = FontWeight.Medium),
    bodyLarge = base.bodyLarge.inter(),
    bodyMedium = base.bodyMedium.inter(),
    bodySmall = base.bodySmall.inter(),
    labelLarge = base.labelLarge.inter().copy(fontWeight = FontWeight.Medium),
    labelMedium = base.labelMedium.inter().copy(fontWeight = FontWeight.Medium),
    labelSmall = base.labelSmall.inter().copy(fontWeight = FontWeight.Medium),
)

@Composable
fun VlcTheme(content: @Composable () -> Unit) {
    MaterialTheme(
        colorScheme = darkColorScheme(
            primary = Vlc.Accent,
            onPrimary = Vlc.OnAccent,
            primaryContainer = Vlc.AccentDeep,
            onPrimaryContainer = Vlc.Accent,
            secondaryContainer = Vlc.AccentDeep,
            onSecondaryContainer = Vlc.Accent,
            background = Vlc.Bg,
            onBackground = Vlc.Fg,
            surface = Vlc.Surface,
            onSurface = Vlc.Fg,
            surfaceVariant = Vlc.Raised,
            onSurfaceVariant = Vlc.Fg2,
            surfaceContainerLowest = Vlc.Bg,
            surfaceContainerLow = Vlc.Surface,
            surfaceContainer = Vlc.Raised,
            surfaceContainerHigh = Vlc.Raised,
            surfaceContainerHighest = Vlc.Line2,
            outline = Vlc.Line,
            outlineVariant = Vlc.Line2,
        ),
        typography = VlcTypography,
        content = content,
    )
}
