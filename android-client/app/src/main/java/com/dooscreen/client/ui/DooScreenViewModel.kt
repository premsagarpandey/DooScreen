package com.dooscreen.client.ui

import android.app.Application
import android.content.Context
import android.hardware.usb.UsbAccessory
import android.hardware.usb.UsbManager
import android.view.Surface
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.dooscreen.client.input.ScaleMode
import com.dooscreen.client.transport.PairingStore
import com.dooscreen.client.transport.SessionEvent
import com.dooscreen.client.transport.UsbSessionClient
import com.dooscreen.client.util.DeviceCapabilities
import com.dooscreen.client.video.H264Decoder
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update

enum class ClientConnectionState {
    DISCONNECTED,
    CONNECTING,
    CONNECTED_WAITING_DISPLAY,
    STREAMING,
    ERROR
}

data class DooScreenUiState(
    val connectionState: ClientConnectionState = ClientConnectionState.DISCONNECTED,
    val statusDetail: String = "Connect USB cable and tap Connect.",
    val monitorName: String? = null,
    val resolutionText: String = "Unavailable",
    val fpsText: String = "Unavailable",
    val decoderName: String = "Unavailable",
    val deviceSummary: String = "",
    val scaleMode: ScaleMode = ScaleMode.FIT,
    val orientation: String = "Auto",
    val keepScreenOn: Boolean = true,
    val immersiveFullScreen: Boolean = true,
    val showOverlay: Boolean = true,
    val enableTouchInput: Boolean = false,
    val showSettings: Boolean = false,
    val videoWidth: Int = 1280,
    val videoHeight: Int = 720,
    val isInMonitorMode: Boolean = false,
    val pairingHostLabel: String? = null,
    val pairingCode: String? = null,
    val pairedHostCount: Int = 0,
    val shouldCloseApp: Boolean = false
)

class DooScreenViewModel(application: Application) : AndroidViewModel(application) {
    private val prefs = application.getSharedPreferences("dooscreen_prefs", Context.MODE_PRIVATE)
    private val pairingStore = PairingStore(application)
    private val capabilities = DeviceCapabilities.detect(application)

    private val _uiState = MutableStateFlow(
        DooScreenUiState(
            deviceSummary = "${capabilities.deviceName} · Android ${capabilities.osVersion} · ${capabilities.screenWidth}×${capabilities.screenHeight}",
            decoderName = capabilities.hardwareAvcDecoders.firstOrNull() ?: "Software fallback",
            scaleMode = ScaleMode.entries.firstOrNull { it.name == prefs.getString("scaleMode", "FIT") } ?: ScaleMode.FIT,
            orientation = prefs.getString("orientation", "Auto") ?: "Auto",
            keepScreenOn = prefs.getBoolean("keepScreenOn", true),
            immersiveFullScreen = prefs.getBoolean("immersiveFullScreen", true),
            showOverlay = prefs.getBoolean("showOverlay", true),
            enableTouchInput = prefs.getBoolean("enableTouchInput", false),
            pairedHostCount = pairingStore.pairedHostCount
        )
    )
    val uiState: StateFlow<DooScreenUiState> = _uiState.asStateFlow()

    private lateinit var client: UsbSessionClient

    private val decoder = H264Decoder(
        onStatsUpdate = { fps, w, h, name ->
            _uiState.update {
                it.copy(
                    fpsText = "%.1f fps".format(fps),
                    resolutionText = "$w × $h",
                    decoderName = name,
                    videoWidth = w,
                    videoHeight = h
                )
            }
        },
        onRequestKeyframe = {
            if (::client.isInitialized) client.requestKeyframe()
        }
    )

    init {
        client = UsbSessionClient(
            capabilities = capabilities,
            pairingStore = pairingStore,
            onEvent = ::handleSessionEvent,
            onVideoFrame = { frame -> decoder.enqueue(frame) }
        )
        connect()
    }

    fun connect() {
        client.start(viewModelScope, autoReconnect = true)
    }

    fun approvePairing() {
        client.approvePairing()
        _uiState.update { it.copy(statusDetail = "Matched — waiting for laptop to click Match...") }
    }

    fun rejectPairing() {
        client.rejectPairing()
        _uiState.update { it.copy(pairingCode = null, pairingHostLabel = null) }
    }

    fun forgetPairedHosts() {
        decoder.stop()
        client.forgetPairedHosts()
        _uiState.update { it.copy(pairedHostCount = 0, pairingCode = null, pairingHostLabel = null) }
    }

    fun attachUsbAccessory(usbManager: UsbManager, accessory: UsbAccessory) {
        if (accessory.manufacturer == "DooScreen" && accessory.model == "ExtendedDisplay") {
            client.attachAccessory(viewModelScope, usbManager, accessory)
        }
    }

    fun disconnect() {
        decoder.stop()
        client.disconnect("Disconnected by user.")
    }

    fun setSettingsVisible(visible: Boolean) {
        _uiState.update { it.copy(showSettings = visible) }
    }

    fun toggleOverlay() {
        _uiState.update {
            val next = !it.showOverlay
            prefs.edit().putBoolean("showOverlay", next).apply()
            it.copy(showOverlay = next)
        }
    }

    fun cycleScaleMode() {
        _uiState.update {
            val next = if (it.scaleMode == ScaleMode.FIT) ScaleMode.FILL else ScaleMode.FIT
            prefs.edit().putString("scaleMode", next.name).apply()
            it.copy(scaleMode = next)
        }
    }

    fun cycleOrientation() {
        _uiState.update {
            val next = when (it.orientation) {
                "Auto" -> "Landscape"
                "Landscape" -> "ReverseLandscape"
                else -> "Auto"
            }
            prefs.edit().putString("orientation", next).apply()
            it.copy(orientation = next)
        }
    }

    fun setKeepScreenOn(enabled: Boolean) {
        prefs.edit().putBoolean("keepScreenOn", enabled).apply()
        _uiState.update { it.copy(keepScreenOn = enabled) }
    }

    fun setImmersiveFullScreen(enabled: Boolean) {
        prefs.edit().putBoolean("immersiveFullScreen", enabled).apply()
        _uiState.update { it.copy(immersiveFullScreen = enabled) }
    }

    fun setTouchInputEnabled(enabled: Boolean) {
        prefs.edit().putBoolean("enableTouchInput", enabled).apply()
        _uiState.update { it.copy(enableTouchInput = enabled) }
    }

    fun onSurfaceAvailable(surface: Surface) {
        val s = _uiState.value
        decoder.attachSurface(surface, s.videoWidth, s.videoHeight)
    }

    fun onSurfaceDestroyed() {
        decoder.detachSurface()
    }

    private fun handleSessionEvent(event: SessionEvent) {
        when (event) {
            is SessionEvent.Connecting -> _uiState.update {
                it.copy(
                    connectionState = ClientConnectionState.CONNECTING,
                    statusDetail = event.detail
                )
            }

            is SessionEvent.PairingRequired -> _uiState.update {
                it.copy(
                    connectionState = ClientConnectionState.CONNECTING,
                    pairingHostLabel = event.hostLabel,
                    pairingCode = event.sasCode,
                    statusDetail = "Verify 6-digit code matches on '${event.hostLabel}'."
                )
            }

            is SessionEvent.Connected -> _uiState.update {
                it.copy(
                    connectionState = ClientConnectionState.CONNECTED_WAITING_DISPLAY,
                    pairingHostLabel = null,
                    pairingCode = null,
                    pairedHostCount = pairingStore.pairedHostCount,
                    statusDetail = "Encrypted USB link ready. Waiting for extended display..."
                )
            }

            is SessionEvent.DisplayConfigChanged -> _uiState.update {
                it.copy(
                    monitorName = "${event.monitorDeviceName} (${event.driverName})",
                    resolutionText = "${event.width} × ${event.height} @ ${event.refreshRateHz} Hz"
                )
            }

            is SessionEvent.VideoConfigChanged -> {
                decoder.setTargetFps(event.fps)
                _uiState.update {
                    it.copy(
                        videoWidth = event.width,
                        videoHeight = event.height,
                        resolutionText = "${event.width} × ${event.height}"
                    )
                }
            }

            is SessionEvent.StreamStarted -> {
                decoder.setTargetFps(event.fps)
                _uiState.update {
                val resolvedScale = if (event.scaleMode.equals("Fill", ignoreCase = true)) ScaleMode.FILL else ScaleMode.FIT
                val resolvedOrient = when (event.orientation) {
                    "Landscape", "ReverseLandscape", "Auto" -> event.orientation
                    else -> it.orientation
                }
                prefs.edit()
                    .putBoolean("immersiveFullScreen", event.immersiveFullScreen)
                    .putString("scaleMode", resolvedScale.name)
                    .putString("orientation", resolvedOrient)
                    .apply()
                it.copy(
                    connectionState = ClientConnectionState.STREAMING,
                    statusDetail = "Extended display active",
                    videoWidth = event.width,
                    videoHeight = event.height,
                    resolutionText = "${event.width} × ${event.height}",
                    immersiveFullScreen = event.immersiveFullScreen,
                    scaleMode = resolvedScale,
                    orientation = resolvedOrient,
                    isInMonitorMode = true
                )
            }
            }

            is SessionEvent.StreamStopped -> {
                decoder.stop()
                _uiState.update {
                    it.copy(
                        connectionState = ClientConnectionState.CONNECTED_WAITING_DISPLAY,
                        statusDetail = event.reason,
                        fpsText = "Unavailable",
                        isInMonitorMode = false
                    )
                }
            }

            is SessionEvent.ErrorNotice -> _uiState.update {
                it.copy(
                    connectionState = if (event.fatal) ClientConnectionState.ERROR else it.connectionState,
                    statusDetail = "${event.code}: ${event.message}"
                )
            }

            is SessionEvent.Disconnected -> {
                decoder.stop()
                _uiState.update {
                    it.copy(
                        connectionState = ClientConnectionState.DISCONNECTED,
                        statusDetail = event.reason,
                        fpsText = "Unavailable",
                        isInMonitorMode = false,
                        pairingCode = null,
                        pairingHostLabel = null
                    )
                }
            }

            SessionEvent.HostAppClosed -> {
                decoder.stop()
                client.disconnect("HOST_APP_CLOSED")
                _uiState.update {
                    it.copy(
                        connectionState = ClientConnectionState.DISCONNECTED,
                        statusDetail = "Laptop closed DooScreen.",
                        fpsText = "Unavailable",
                        isInMonitorMode = false,
                        pairingCode = null,
                        pairingHostLabel = null,
                        shouldCloseApp = true
                    )
                }
            }
        }
    }

    override fun onCleared() {
        decoder.stop()
        client.disconnect("App closed.")
        super.onCleared()
    }
}
