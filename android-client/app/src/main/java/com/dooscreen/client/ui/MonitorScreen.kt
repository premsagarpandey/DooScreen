package com.dooscreen.client.ui

import android.graphics.PixelFormat
import android.view.Surface
import android.view.SurfaceHolder
import android.view.SurfaceView
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.requiredSize
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import com.dooscreen.client.input.ScaleMode
import com.dooscreen.client.ui.theme.DooDanger
import com.dooscreen.client.ui.theme.DooSuccess
import com.dooscreen.client.ui.theme.DooTextPrimary

@Composable
fun MonitorScreen(
    state: DooScreenUiState,
    onSurfaceAvailable: (Surface) -> Unit,
    onSurfaceDestroyed: () -> Unit,
    onCycleScaleMode: () -> Unit,
    onCycleOrientation: () -> Unit,
    onToggleOverlay: () -> Unit,
    onDisconnect: () -> Unit
) {
    val videoAspect = (state.videoWidth.toFloat() / state.videoHeight.coerceAtLeast(1).toFloat()).coerceIn(0.5f, 3.0f)

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black),
        contentAlignment = Alignment.Center
    ) {
        // Isolated composable so 1 Hz FPS text updates never churn SurfaceView layout.
        VideoSurfaceView(
            scaleMode = state.scaleMode,
            videoAspect = videoAspect,
            onSurfaceAvailable = onSurfaceAvailable,
            onSurfaceDestroyed = onSurfaceDestroyed
        )

        OverlayPill(
            modifier = Modifier
                .align(Alignment.TopEnd)
                .padding(10.dp),
            expanded = state.showOverlay,
            resolutionText = state.resolutionText,
            fpsText = state.fpsText,
            scaleModeLabel = state.scaleMode.name,
            onCycleScaleMode = onCycleScaleMode,
            onCycleOrientation = onCycleOrientation,
            onToggleOverlay = onToggleOverlay,
            onDisconnect = onDisconnect
        )
    }
}

@Composable
private fun VideoSurfaceView(
    scaleMode: ScaleMode,
    videoAspect: Float,
    onSurfaceAvailable: (Surface) -> Unit,
    onSurfaceDestroyed: () -> Unit
) {
    val currentOnAvailable by rememberUpdatedState(onSurfaceAvailable)
    val currentOnDestroyed by rememberUpdatedState(onSurfaceDestroyed)

    // Compute exact aspect-preserving dp size so neither FIT nor FILL ever distorts the desktop.
    BoxWithConstraints(
        modifier = Modifier
            .fillMaxSize()
            .clipToBounds(),
        contentAlignment = Alignment.Center
    ) {
        val safeW = maxWidth.coerceAtLeast(1.dp)
        val safeH = maxHeight.coerceAtLeast(1.dp)
        val containerAspect = (safeW / safeH).coerceIn(0.25f, 4.0f)
        val (targetW, targetH) = if (scaleMode == ScaleMode.FILL) {
            if (containerAspect > videoAspect) {
                safeW to (safeW / videoAspect)
            } else {
                (safeH * videoAspect) to safeH
            }
        } else {
            if (containerAspect > videoAspect) {
                (safeH * videoAspect) to safeH
            } else {
                safeW to (safeW / videoAspect)
            }
        }

        AndroidView(
            modifier = Modifier.requiredSize(width = targetW, height = targetH),
            factory = { context ->
                SurfaceView(context).apply {
                    setZOrderOnTop(false)
                    holder.setFormat(PixelFormat.OPAQUE)
                    holder.addCallback(object : SurfaceHolder.Callback {
                        override fun surfaceCreated(holder: SurfaceHolder) {
                            currentOnAvailable(holder.surface)
                        }

                        override fun surfaceChanged(holder: SurfaceHolder, format: Int, width: Int, height: Int) {
                            currentOnAvailable(holder.surface)
                        }

                        override fun surfaceDestroyed(holder: SurfaceHolder) {
                            currentOnDestroyed()
                        }
                    })
                }
            }
        )
    }
}

@Composable
private fun OverlayPill(
    modifier: Modifier,
    expanded: Boolean,
    resolutionText: String,
    fpsText: String,
    scaleModeLabel: String,
    onCycleScaleMode: () -> Unit,
    onCycleOrientation: () -> Unit,
    onToggleOverlay: () -> Unit,
    onDisconnect: () -> Unit
) {
    if (expanded) {
        Row(
            modifier = modifier
                .clip(RoundedCornerShape(8.dp))
                .background(Color(0xCC000000))
                .border(1.dp, Color(0xFF262626), RoundedCornerShape(8.dp))
                .padding(horizontal = 12.dp, vertical = 6.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(10.dp)
        ) {
            Box(
                modifier = Modifier
                    .size(7.dp)
                    .clip(CircleShape)
                    .background(DooSuccess)
            )
            Text("$resolutionText · $fpsText", color = DooTextPrimary, fontSize = 11.5.sp)
            Text(
                text = scaleModeLabel,
                color = Color.White,
                fontSize = 11.5.sp,
                fontWeight = FontWeight.SemiBold,
                modifier = Modifier.clickable { onCycleScaleMode() }
            )
            Text(
                text = "Flip",
                color = Color(0xFFD4D4D4),
                fontSize = 11.5.sp,
                modifier = Modifier.clickable { onCycleOrientation() }
            )
            Text(
                text = "Hide",
                color = Color(0xFFA3A3A3),
                fontSize = 11.5.sp,
                modifier = Modifier.clickable { onToggleOverlay() }
            )
            Text(
                text = "Disconnect",
                color = DooDanger,
                fontSize = 11.5.sp,
                fontWeight = FontWeight.SemiBold,
                modifier = Modifier.clickable { onDisconnect() }
            )
        }
    } else {
        Box(
            modifier = modifier
                .size(28.dp)
                .clip(CircleShape)
                .background(Color(0x70000000))
                .clickable { onToggleOverlay() },
            contentAlignment = Alignment.Center
        ) {
            Box(
                modifier = Modifier
                    .size(7.dp)
                    .clip(CircleShape)
                    .background(DooSuccess)
            )
        }
    }
}
