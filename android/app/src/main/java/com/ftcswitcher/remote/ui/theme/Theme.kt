package com.ftcswitcher.remote.ui.theme

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Typography
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.sp

object FtcColors {
    val Bg = Color(0xFF0B101B)
    val Surface = Color(0xFF121929)
    val Card = Color(0xFF172033)
    val CardAlt = Color(0xFF1D2840)
    val Border = Color(0xFF26334D)
    val Text = Color(0xFFEEF2FF)
    val Muted = Color(0xFF94A3B8)
    val TextSub = Color(0xFF94A3B8)
    val TextDim = Color(0xFF64748B)
    val Accent = Color(0xFF3B82F6)
    val Ag = Color(0xFF8B5CF6)
    val AgSoft = Color(0xFFC4B5FD)
    val Cx = Color(0xFF10B981)
    val CxSoft = Color(0xFF34D399)
    val Fast = Color(0xFF06B6D4)
    val FastSoft = Color(0xFF67E8F9)
    val Warn = Color(0xFFF59E0B)
    val WarnSoft = Color(0xFFFBBF24)
    val Err = Color(0xFFEF4444)
    val ErrSoft = Color(0xFFFCA5A5)
    val CodeBg = Color(0xFF0F172A)
}

private val FtcDarkScheme = darkColorScheme(
    primary = FtcColors.Accent,
    onPrimary = Color.White,
    secondary = FtcColors.Ag,
    onSecondary = Color.White,
    tertiary = FtcColors.Cx,
    onTertiary = Color(0xFF052E16),
    background = FtcColors.Bg,
    onBackground = FtcColors.Text,
    surface = FtcColors.Surface,
    onSurface = FtcColors.Text,
    surfaceVariant = FtcColors.Card,
    onSurfaceVariant = FtcColors.Muted,
    outline = FtcColors.Border,
    error = FtcColors.Err,
    onError = Color.White
)

private val FtcTypography = Typography(
    titleLarge = TextStyle(fontSize = 20.sp, fontWeight = FontWeight.Bold, color = FtcColors.Text),
    titleMedium = TextStyle(fontSize = 15.5.sp, fontWeight = FontWeight.Bold, color = FtcColors.Text),
    bodyMedium = TextStyle(fontSize = 13.5.sp, lineHeight = 20.sp, color = FtcColors.Text),
    bodySmall = TextStyle(fontSize = 12.sp, lineHeight = 17.sp, color = FtcColors.Muted),
    labelMedium = TextStyle(fontSize = 11.5.sp, fontWeight = FontWeight.SemiBold, color = FtcColors.Text)
)

@Composable
fun FtcRemoteTheme(content: @Composable () -> Unit) {
    MaterialTheme(
        colorScheme = FtcDarkScheme,
        typography = FtcTypography,
        content = content
    )
}
