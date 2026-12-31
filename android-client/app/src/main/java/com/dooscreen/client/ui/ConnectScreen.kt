package com.dooscreen.client.ui

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.dooscreen.client.ui.theme.DooAccent
import com.dooscreen.client.ui.theme.DooBg
import com.dooscreen.client.ui.theme.DooBorder
import com.dooscreen.client.ui.theme.DooDanger
import com.dooscreen.client.ui.theme.DooOnAccent
import com.dooscreen.client.ui.theme.DooSuccess
import com.dooscreen.client.ui.theme.DooSurface
import com.dooscreen.client.ui.theme.DooTextPrimary
import com.dooscreen.client.ui.theme.DooTextSecondary
import com.dooscreen.client.ui.theme.DooWarning

@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
fun ConnectScreen(
    state: DooScreenUiState,
    onConnect: () -> Unit,
    onDisconnect: () -> Unit,
    onToggleSettings: (Boolean) -> Unit,
    onCycleScaleMode: () -> Unit,
    onCycleOrientation: () -> Unit,
    onSetKeepScreenOn: (Boolean) -> Unit,
    onSetImmersiveFullScreen: (Boolean) -> Unit,
    onToggleOverlay: () -> Unit,
    onOpenUsbTethering: () -> Unit,
    onApprovePairing: () -> Unit,
    onRejectPairing: () -> Unit,
    onForgetPairedHosts: () -> Unit,
    onOpenDeveloperLink: (String) -> Unit
) {
    val dotColor = when (state.connectionState) {
        ClientConnectionState.STREAMING,
        ClientConnectionState.CONNECTED_WAITING_DISPLAY -> DooSuccess
        ClientConnectionState.CONNECTING -> DooWarning
        ClientConnectionState.ERROR -> DooDanger
        ClientConnectionState.DISCONNECTED -> Color(0xFF525252)
    }

    val headline = when (state.connectionState) {
        ClientConnectionState.STREAMING -> "Phone display active"
        ClientConnectionState.CONNECTED_WAITING_DISPLAY -> "Connected via USB"
        ClientConnectionState.CONNECTING -> "Connecting..."
        ClientConnectionState.ERROR -> "Connection issue"
        ClientConnectionState.DISCONNECTED -> "Disconnected"
    }

    val orientLabel = when (state.orientation) {
        "Landscape" -> "Normal"
        "ReverseLandscape" -> "Flip 180°"
        else -> "Auto"
    }
    var showAboutSheet by remember { mutableStateOf(false) }

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(DooBg)
            .padding(horizontal = 32.dp, vertical = 20.dp)
    ) {
        Row(
            modifier = Modifier.fillMaxSize(),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(28.dp)
        ) {
            Column(
                modifier = Modifier.weight(1f),
                verticalArrangement = Arrangement.Center
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    DooScreenLogo(modifier = Modifier.size(40.dp))
                    Spacer(Modifier.width(12.dp))
                    Column {
                        Text("DooScreen", fontSize = 23.sp, fontWeight = FontWeight.SemiBold, color = DooTextPrimary)
                        Text("USB extended display", fontSize = 12.sp, color = DooTextSecondary)
                    }
                }

                Spacer(Modifier.height(22.dp))

                Row(verticalAlignment = Alignment.CenterVertically) {
                    Box(
                        modifier = Modifier
                            .size(8.dp)
                            .clip(CircleShape)
                            .background(dotColor)
                    )
                    Spacer(Modifier.width(9.dp))
                    Text(headline, fontSize = 15.5.sp, fontWeight = FontWeight.Medium, color = DooTextPrimary)
                }

                Spacer(Modifier.height(6.dp))
                Text(state.statusDetail, fontSize = 13.sp, color = DooTextSecondary)

                val pCode = state.pairingCode
                if (pCode != null && pCode.length == 6) {
                    Spacer(Modifier.height(14.dp))
                    Column(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(8.dp))
                            .background(DooSurface)
                            .border(1.dp, DooAccent, RoundedCornerShape(8.dp))
                            .padding(14.dp),
                        verticalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        Text(
                            "Confirm pairing with ${state.pairingHostLabel ?: "laptop"}",
                            fontSize = 12.5.sp,
                            color = DooTextSecondary
                        )
                        Text(
                            "${pCode.substring(0, 3)} ${pCode.substring(3, 6)}",
                            fontSize = 26.sp,
                            fontWeight = FontWeight.SemiBold,
                            color = DooTextPrimary,
                            letterSpacing = 2.sp
                        )
                        FlowRow(
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                    verticalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                            Button(
                                onClick = onApprovePairing,
                                colors = ButtonDefaults.buttonColors(containerColor = DooAccent, contentColor = DooOnAccent),
                                shape = RoundedCornerShape(6.dp)
                            ) {
                                Text("Match", fontWeight = FontWeight.SemiBold)
                            }
                            OutlinedButton(onClick = onRejectPairing, shape = RoundedCornerShape(6.dp)) {
                                Text("Cancel", color = DooTextPrimary)
                            }
                        }
                    }
                }

                Spacer(Modifier.height(22.dp))
                FlowRow(
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                    verticalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    if (state.connectionState == ClientConnectionState.DISCONNECTED ||
                        state.connectionState == ClientConnectionState.ERROR
                    ) {
                        Button(
                            onClick = onConnect,
                            colors = ButtonDefaults.buttonColors(containerColor = DooAccent, contentColor = DooOnAccent),
                            shape = RoundedCornerShape(6.dp)
                        ) {
                            Text("Connect USB", fontWeight = FontWeight.SemiBold)
                        }
                    } else {
                        OutlinedButton(onClick = onDisconnect, shape = RoundedCornerShape(6.dp)) {
                            Text("Disconnect", color = DooTextPrimary)
                        }
                    }
                    OutlinedButton(onClick = onOpenUsbTethering, shape = RoundedCornerShape(6.dp)) {
                        Text("USB tethering", color = DooTextPrimary)
                    }
                    OutlinedButton(onClick = { onToggleSettings(true) }, shape = RoundedCornerShape(6.dp)) {
                        Text("Options", color = DooTextPrimary)
                    }
                    OutlinedButton(onClick = { showAboutSheet = true }, shape = RoundedCornerShape(6.dp)) {
                        Text("About", color = DooTextPrimary)
                    }
                }
            }

            Column(
                modifier = Modifier
                    .weight(0.95f)
                    .clip(RoundedCornerShape(8.dp))
                    .background(DooSurface)
                    .border(1.dp, DooBorder, RoundedCornerShape(8.dp))
                    .padding(18.dp),
                verticalArrangement = Arrangement.spacedBy(11.dp)
            ) {
                Text("Device", fontSize = 12.sp, fontWeight = FontWeight.SemiBold, color = DooTextSecondary)
                StatusRow("Hardware", state.deviceSummary)
                StatusRow("Decoder", state.decoderName)
                StatusRow("Fit / Orientation", "${state.scaleMode.name} · $orientLabel")
                Spacer(Modifier.height(2.dp))
                Text(
                    "Encrypted USB cable only (AES-256-GCM) — no internet, Wi-Fi, or cloud.",
                    fontSize = 11.5.sp,
                    color = DooTextSecondary
                )
            }
        }
    }

    if (state.showSettings) {
        ModalBottomSheet(onDismissRequest = { onToggleSettings(false) }, containerColor = DooSurface) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .verticalScroll(rememberScrollState())
                    .padding(horizontal = 24.dp, vertical = 12.dp),
                verticalArrangement = Arrangement.spacedBy(14.dp)
            ) {
                Text("Options", fontSize = 18.sp, fontWeight = FontWeight.SemiBold, color = DooTextPrimary)

                SettingToggleRow("Full screen (hide clock & battery)", state.immersiveFullScreen, onSetImmersiveFullScreen)
                SettingToggleRow("Keep screen awake while streaming", state.keepScreenOn, onSetKeepScreenOn)
                SettingToggleRow("Show status pill", state.showOverlay) { onToggleOverlay() }

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Column {
                        Text("Screen fit", fontSize = 14.sp, color = DooTextPrimary)
                        Text("Fit shows everything; Fill stretches edge to edge.", fontSize = 12.sp, color = DooTextSecondary)
                    }
                    OutlinedButton(onClick = onCycleScaleMode, shape = RoundedCornerShape(6.dp)) {
                        Text(state.scaleMode.name, color = DooTextPrimary)
                    }
                }

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Column {
                        Text("Rotation", fontSize = 14.sp, color = DooTextPrimary)
                        Text("Flip 180° to keep the USB cable on the comfortable side.", fontSize = 12.sp, color = DooTextSecondary)
                    }
                    OutlinedButton(onClick = onCycleOrientation, shape = RoundedCornerShape(6.dp)) {
                        Text(orientLabel, color = DooTextPrimary)
                    }
                }
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text("Paired laptops (${state.pairedHostCount})", fontSize = 14.sp, color = DooTextPrimary)
                        Text("Keys are stored hardware-protected in Android Keystore.", fontSize = 12.sp, color = DooTextSecondary)
                    }
                    OutlinedButton(onClick = onForgetPairedHosts, shape = RoundedCornerShape(6.dp)) {
                        Text("Forget", color = DooTextPrimary)
                    }
                }
                HorizontalDivider(color = DooBorder)
                Text("About developer", fontSize = 13.sp, fontWeight = FontWeight.SemiBold, color = DooTextSecondary)
                Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
                    Text("Prem Sagar Pandey", fontSize = 14.5.sp, fontWeight = FontWeight.SemiBold, color = DooTextPrimary)
                    Text("premsagarpandey.is-a.dev · premsagarpandeycse@gmail.com", fontSize = 12.sp, color = DooTextSecondary)
                }
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    Button(
                        onClick = { onOpenDeveloperLink("website") },
                        colors = ButtonDefaults.buttonColors(containerColor = DooAccent, contentColor = DooOnAccent),
                        shape = RoundedCornerShape(6.dp)
                    ) {
                        Text("Website", fontWeight = FontWeight.SemiBold, fontSize = 12.5.sp)
                    }
                    OutlinedButton(onClick = { onOpenDeveloperLink("email") }, shape = RoundedCornerShape(6.dp)) {
                        Text("Email", color = DooTextPrimary, fontSize = 12.5.sp)
                    }
                    OutlinedButton(onClick = { onOpenDeveloperLink("github") }, shape = RoundedCornerShape(6.dp)) {
                        Text("GitHub", color = DooTextPrimary, fontSize = 12.5.sp)
                    }
                    OutlinedButton(onClick = { onOpenDeveloperLink("linkedin") }, shape = RoundedCornerShape(6.dp)) {
                        Text("LinkedIn", color = DooTextPrimary, fontSize = 12.5.sp)
                    }
                }
                Spacer(Modifier.height(14.dp))
            }
        }
    }

    if (showAboutSheet) {
        ModalBottomSheet(onDismissRequest = { showAboutSheet = false }, containerColor = DooSurface) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .verticalScroll(rememberScrollState())
                    .padding(horizontal = 24.dp, vertical = 12.dp),
                verticalArrangement = Arrangement.spacedBy(12.dp)
            ) {
                Text("About DooScreen", fontSize = 18.sp, fontWeight = FontWeight.SemiBold, color = DooTextPrimary)
                Text(
                    "Version 1.0.0 · End-to-end encrypted USB extended display (DSTP/2). MIT License.",
                    fontSize = 12.5.sp,
                    color = DooTextSecondary
                )
                HorizontalDivider(color = DooBorder)
                Text("About developer", fontSize = 13.sp, fontWeight = FontWeight.SemiBold, color = DooTextSecondary)
                Text("Prem Sagar Pandey", fontSize = 15.sp, fontWeight = FontWeight.SemiBold, color = DooTextPrimary)
                Text("https://premsagarpandey.is-a.dev", fontSize = 12.5.sp, color = DooTextSecondary)
                Text("premsagarpandeycse@gmail.com", fontSize = 12.5.sp, color = DooTextSecondary)
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    Button(
                        onClick = { onOpenDeveloperLink("website") },
                        colors = ButtonDefaults.buttonColors(containerColor = DooAccent, contentColor = DooOnAccent),
                        shape = RoundedCornerShape(6.dp)
                    ) {
                        Text("Website", fontWeight = FontWeight.SemiBold, fontSize = 12.5.sp)
                    }
                    OutlinedButton(onClick = { onOpenDeveloperLink("email") }, shape = RoundedCornerShape(6.dp)) {
                        Text("Email", color = DooTextPrimary, fontSize = 12.5.sp)
                    }
                    OutlinedButton(onClick = { onOpenDeveloperLink("github") }, shape = RoundedCornerShape(6.dp)) {
                        Text("GitHub", color = DooTextPrimary, fontSize = 12.5.sp)
                    }
                    OutlinedButton(onClick = { onOpenDeveloperLink("linkedin") }, shape = RoundedCornerShape(6.dp)) {
                        Text("LinkedIn", color = DooTextPrimary, fontSize = 12.5.sp)
                    }
                }
                Spacer(Modifier.height(14.dp))
            }
        }
    }
}

@Composable
private fun StatusRow(label: String, value: String) {
    Column {
        Text(label, fontSize = 11.sp, color = Color(0xFF737373))
        Text(value, fontSize = 12.5.sp, color = DooTextPrimary)
    }
}

@Composable
private fun SettingToggleRow(label: String, checked: Boolean, onCheckedChange: (Boolean) -> Unit) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically
    ) {
        Text(label, fontSize = 14.sp, color = DooTextPrimary, modifier = Modifier.weight(1f))
        Switch(
            checked = checked,
            onCheckedChange = onCheckedChange,
            colors = SwitchDefaults.colors(
                checkedThumbColor = DooOnAccent,
                checkedTrackColor = DooAccent,
                uncheckedThumbColor = Color(0xFF8E8E8E),
                uncheckedTrackColor = Color(0xFF141414)
            )
        )
    }
}

@Composable
private fun DooScreenLogo(modifier: Modifier = Modifier) {
    Canvas(modifier = modifier) {
        val w = size.width
        val h = size.height
        drawRoundRect(
            color = DooAccent,
            topLeft = Offset(w * 0.08f, h * 0.16f),
            size = Size(w * 0.56f, h * 0.44f),
            cornerRadius = CornerRadius(w * 0.08f, w * 0.08f),
            style = Stroke(width = w * 0.065f)
        )
        drawRoundRect(
            color = DooBg,
            topLeft = Offset(w * 0.42f, h * 0.36f),
            size = Size(w * 0.48f, h * 0.36f),
            cornerRadius = CornerRadius(w * 0.07f, w * 0.07f)
        )
        drawRoundRect(
            color = DooTextPrimary,
            topLeft = Offset(w * 0.42f, h * 0.36f),
            size = Size(w * 0.48f, h * 0.36f),
            cornerRadius = CornerRadius(w * 0.07f, w * 0.07f),
            style = Stroke(width = w * 0.055f)
        )
        drawLine(
            color = DooTextSecondary,
            start = Offset(w * 0.22f, h * 0.78f),
            end = Offset(w * 0.40f, h * 0.78f),
            strokeWidth = w * 0.065f,
            cap = StrokeCap.Round
        )
    }
}
