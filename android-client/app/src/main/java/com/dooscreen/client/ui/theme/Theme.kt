package com.dooscreen.client.ui.theme

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color

// Pure OLED Jet Black & Monochrome White (matches DooScreen Windows Host)
val DooBg = Color(0xFF000000)
val DooSurface = Color(0xFF0A0A0A)
private val DooSurfaceSubtle = Color(0xFF141414)
val DooBorder = Color(0xFF1F1F1F)
val DooAccent = Color(0xFFFFFFFF)
val DooOnAccent = Color(0xFF000000)
val DooTextPrimary = Color(0xFFFFFFFF)
val DooTextSecondary = Color(0xFFA3A3A3)
val DooSuccess = Color(0xFF3FB950)
val DooWarning = Color(0xFFD29922)
val DooDanger = Color(0xFFF85149)

private val DarkScheme = darkColorScheme(
    primary = DooAccent,
    onPrimary = DooOnAccent,
    background = DooBg,
    onBackground = DooTextPrimary,
    surface = DooSurface,
    onSurface = DooTextPrimary,
    surfaceVariant = DooSurfaceSubtle,
    onSurfaceVariant = DooTextSecondary,
    outline = DooBorder
)

@Composable
fun DooScreenTheme(content: @Composable () -> Unit) {
    MaterialTheme(colorScheme = DarkScheme, content = content)
}
