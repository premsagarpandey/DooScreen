package com.dooscreen.client.ui

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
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
import androidx.compose.ui.text.font.FontFamily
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
        ClientConnectionState.STREAMING -> "Active"
        ClientConnectionState.CONNECTED_WAITING_DISPLAY -> "Connected"
        ClientConnectionState.CONNECTING -> "Connecting"
        ClientConnectionState.ERROR -> "Error"
        ClientConnectionState.DISCONNECTED -> "Disconnected"
    }

    val orientLabel = when (state.orientation) {
        "Landscape" -> "Normal"
        "ReverseLandscape" -> "180°"
        else -> "Auto"
    }
    var showAboutSheet by remember { mutableStateOf(false) }

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(DooBg)
            .padding(horizontal = 28.dp, vertical = 20.dp)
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
                    DooScreenLogo(modifier = Modifier.size(30.dp))
                    Spacer(Modifier.width(10.dp))
                    Column {
                        Text("DooScreen", fontSize = 19.sp, fontWeight = FontWeight.SemiBold, color = DooTextPrimary)
                        Text("USB extended display · DSTP/2", fontSize = 11.5.sp, fontFamily = FontFamily.Monospace, color = DooTextSecondary)
                    }
                }

                Spacer(Modifier.height(20.dp))

                Row(verticalAlignment = Alignment.CenterVertically) {
                    Box(
                        modifier = Modifier
                            .size(7.dp)
                            .clip(CircleShape)
                            .background(dotColor)
                    )
                    Spacer(Modifier.width(8.dp))
                    Text(headline, fontSize = 14.sp, fontWeight = FontWeight.SemiBold, color = DooTextPrimary)
                }

                Spacer(Modifier.height(4.dp))
                Text(state.statusDetail, fontSize = 12.5.sp, color = DooTextSecondary)

                val pCode = state.pairingCode
                if (pCode != null && pCode.length == 6) {
                    Spacer(Modifier.height(14.dp))
                    Column(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(5.dp))
                            .background(DooSurface)
                            .border(1.dp, Color(0xFF404040), RoundedCornerShape(5.dp))
                            .padding(14.dp),
                        verticalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        Text("Verify pairing code · ${state.pairingHostLabel ?: "Windows host"}", fontSize = 12.sp, color = DooTextSecondary)
                        Text(
                            "${pCode.substring(0, 3)} ${pCode.substring(3, 6)}",
                            fontSize = 22.sp,
                            fontWeight = FontWeight.SemiBold,
                            fontFamily = FontFamily.Monospace,
                            color = DooTextPrimary,
                            letterSpacing = 2.sp
                        )
                        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            Button(
                                onClick = onApprovePairing,
                                colors = ButtonDefaults.buttonColors(containerColor = DooAccent, contentColor = DooOnAccent),
                                shape = RoundedCornerShape(4.dp)
                            ) {
                                Text("Match", fontWeight = FontWeight.SemiBold, fontSize = 12.5.sp)
                            }
                            OutlinedButton(onClick = onRejectPairing, shape = RoundedCornerShape(4.dp)) {
                                Text("Reject", color = DooTextPrimary, fontSize = 12.5.sp)
                            }
                        }
                    }
                }

                Spacer(Modifier.height(20.dp))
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
                            shape = RoundedCornerShape(4.dp)
                        ) {
                            Text("Connect", fontWeight = FontWeight.SemiBold, fontSize = 12.5.sp)
                        }
                    } else {
                        OutlinedButton(onClick = onDisconnect, shape = RoundedCornerShape(4.dp)) {
                            Text("Disconnect", color = DooTextPrimary, fontSize = 12.5.sp)
                        }
                    }
                    OutlinedButton(onClick = onOpenUsbTethering, shape = RoundedCornerShape(4.dp)) {
                        Text("USB tethering", color = DooTextPrimary, fontSize = 12.5.sp)
                    }
                    OutlinedButton(onClick = { onToggleSettings(true) }, shape = RoundedCornerShape(4.dp)) {
                        Text("Options", color = DooTextPrimary, fontSize = 12.5.sp)
                    }
                    OutlinedButton(onClick = { showAboutSheet = true }, shape = RoundedCornerShape(4.dp)) {
                        Text("About", color = DooTextPrimary, fontSize = 12.5.sp)
                    }
                }
            }

            Column(
                modifier = Modifier
                    .weight(0.95f)
                    .clip(RoundedCornerShape(5.dp))
                    .background(DooSurface)
                    .border(1.dp, DooBorder, RoundedCornerShape(5.dp))
            ) {
                MetaRow("Hardware", state.deviceSummary)
                HorizontalDivider(color = Color(0xFF171717), modifier = Modifier.padding(horizontal = 14.dp))
                MetaRow("Decoder", state.decoderName)
                HorizontalDivider(color = Color(0xFF171717), modifier = Modifier.padding(horizontal = 14.dp))
                MetaRow("Output", "${state.scaleMode.name} · $orientLabel")
                HorizontalDivider(color = Color(0xFF171717), modifier = Modifier.padding(horizontal = 14.dp))
                MetaRow("Transport", "USB · AES-256-GCM")
            }
        }
    }

    if (state.showSettings) {
        ModalBottomSheet(onDismissRequest = { onToggleSettings(false) }, containerColor = DooSurface) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .verticalScroll(rememberScrollState())
                    .padding(horizontal = 24.dp, vertical = 8.dp),
                verticalArrangement = Arrangement.spacedBy(12.dp)
            ) {
                Text("Options", fontSize = 16.sp, fontWeight = FontWeight.SemiBold, color = DooTextPrimary)

                SettingToggleRow("Immersive full screen", state.immersiveFullScreen, onSetImmersiveFullScreen)
                SettingToggleRow("Keep screen awake while streaming", state.keepScreenOn, onSetKeepScreenOn)
                SettingToggleRow("Show status overlay", state.showOverlay) { onToggleOverlay() }

                HorizontalDivider(color = Color(0xFF1E1E1E))

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text("Scaling", fontSize = 13.5.sp, color = DooTextPrimary)
                    OutlinedButton(onClick = onCycleScaleMode, shape = RoundedCornerShape(4.dp)) {
                        Text(state.scaleMode.name, color = DooTextPrimary, fontSize = 12.5.sp)
                    }
                }

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text("Orientation", fontSize = 13.5.sp, color = DooTextPrimary)
                    OutlinedButton(onClick = onCycleOrientation, shape = RoundedCornerShape(4.dp)) {
                        Text(orientLabel, color = DooTextPrimary, fontSize = 12.5.sp)
                    }
                }

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text("Trusted hosts (${state.pairedHostCount})", fontSize = 13.5.sp, color = DooTextPrimary)
                        Text("Android Keystore AES-256-GCM", fontSize = 11.5.sp, color = DooTextSecondary)
                    }
                    OutlinedButton(onClick = onForgetPairedHosts, shape = RoundedCornerShape(4.dp)) {
                        Text("Forget", color = DooTextPrimary, fontSize = 12.5.sp)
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
                    .padding(horizontal = 24.dp, vertical = 8.dp)
            ) {
                Text("About", fontSize = 16.sp, fontWeight = FontWeight.SemiBold, color = DooTextPrimary)
                Spacer(Modifier.height(10.dp))

                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(5.dp))
                        .background(DooBg)
                        .border(1.dp, DooBorder, RoundedCornerShape(5.dp))
                ) {
                    MetaRow("Version", "1.0.0")
                    HorizontalDivider(color = Color(0xFF171717), modifier = Modifier.padding(horizontal = 14.dp))
                    MetaRow("Protocol", "DSTP/2 · ECDH P-256 / AES-256-GCM")
                    HorizontalDivider(color = Color(0xFF171717), modifier = Modifier.padding(horizontal = 14.dp))
                    MetaRow("License", "MIT License")
                }

                Spacer(Modifier.height(14.dp))
                Text("Developer", fontSize = 12.sp, fontWeight = FontWeight.SemiBold, color = Color(0xFF737373))
                Spacer(Modifier.height(6.dp))

                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(5.dp))
                        .background(DooBg)
                        .border(1.dp, DooBorder, RoundedCornerShape(5.dp))
                ) {
                    MetaRow("Author", "Prem Sagar Pandey")
                    HorizontalDivider(color = Color(0xFF171717), modifier = Modifier.padding(horizontal = 14.dp))
                    LinkRow("Website", "https://premsagarpandey.is-a.dev") { onOpenDeveloperLink("website") }
                    HorizontalDivider(color = Color(0xFF171717), modifier = Modifier.padding(horizontal = 14.dp))
                    LinkRow("Email", "premsagarpandeycse@gmail.com") { onOpenDeveloperLink("email") }
                    HorizontalDivider(color = Color(0xFF171717), modifier = Modifier.padding(horizontal = 14.dp))
                    LinkRow("GitHub", "github.com/premsagarpandey") { onOpenDeveloperLink("github") }
                    HorizontalDivider(color = Color(0xFF171717), modifier = Modifier.padding(horizontal = 14.dp))
                    LinkRow("LinkedIn", "linkedin.com/in/prem-sagar-pandey-2b0022382") { onOpenDeveloperLink("linkedin") }
                }
                Spacer(Modifier.height(16.dp))
            }
        }
    }
}

@Composable
private fun MetaRow(label: String, value: String) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = 14.dp, vertical = 10.dp),
        horizontalArrangement = Arrangement.spacedBy(12.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Text(label, fontSize = 11.5.sp, color = Color(0xFF737373), modifier = Modifier.width(74.dp))
        Text(value, fontSize = 12.sp, fontFamily = FontFamily.Monospace, color = DooTextPrimary)
    }
}

@Composable
private fun LinkRow(label: String, value: String, onClick: () -> Unit) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clickable { onClick() }
            .padding(horizontal = 14.dp, vertical = 11.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Text(label, fontSize = 11.5.sp, color = Color(0xFF737373), modifier = Modifier.width(74.dp))
        Text(value, fontSize = 12.sp, fontFamily = FontFamily.Monospace, color = DooTextPrimary, modifier = Modifier.weight(1f))
        Text("↗", fontSize = 12.sp, color = Color(0xFF737373))
    }
}

@Composable
private fun SettingToggleRow(label: String, checked: Boolean, onCheckedChange: (Boolean) -> Unit) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically
    ) {
        Text(label, fontSize = 13.5.sp, color = DooTextPrimary, modifier = Modifier.weight(1f))
        Switch(
            checked = checked,
            onCheckedChange = onCheckedChange,
            colors = SwitchDefaults.colors(
                checkedThumbColor = DooOnAccent,
                checkedTrackColor = DooAccent,
                uncheckedThumbColor = Color(0xFF808080),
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
            cornerRadius = CornerRadius(w * 0.06f, w * 0.06f),
            style = Stroke(width = w * 0.065f)
        )
        drawRoundRect(
            color = DooBg,
            topLeft = Offset(w * 0.42f, h * 0.36f),
            size = Size(w * 0.48f, h * 0.36f),
            cornerRadius = CornerRadius(w * 0.05f, w * 0.05f)
        )
        drawRoundRect(
            color = DooTextPrimary,
            topLeft = Offset(w * 0.42f, h * 0.36f),
            size = Size(w * 0.48f, h * 0.36f),
            cornerRadius = CornerRadius(w * 0.05f, w * 0.05f),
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
