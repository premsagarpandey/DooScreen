package com.dooscreen.client.transport

import android.hardware.usb.UsbAccessory
import android.hardware.usb.UsbManager
import android.os.ParcelFileDescriptor
import android.util.Log
import com.dooscreen.client.BuildConfig
import com.dooscreen.client.protocol.DstpSessionCrypto
import com.dooscreen.client.protocol.MessageType
import com.dooscreen.client.protocol.ProtocolCodec
import com.dooscreen.client.protocol.ProtocolConstants
import com.dooscreen.client.protocol.ProtocolViolationException
import com.dooscreen.client.protocol.VideoFramePayload
import com.dooscreen.client.util.DeviceHardwareCapabilities
import java.security.KeyPair
import java.util.Base64
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import org.json.JSONArray
import org.json.JSONException
import org.json.JSONObject
import java.io.BufferedInputStream
import java.io.FileInputStream
import java.io.FileOutputStream
import java.io.InputStream
import java.io.OutputStream
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.ServerSocket
import java.net.Socket
import java.security.SecureRandom
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong

sealed interface SessionEvent {
    data class Connecting(val detail: String) : SessionEvent
    data class PairingRequired(val hostLabel: String, val sasCode: String) : SessionEvent
    data class Connected(val sessionId: Long) : SessionEvent
    data class DisplayConfigChanged(
        val monitorDeviceName: String,
        val width: Int,
        val height: Int,
        val refreshRateHz: Int,
        val driverName: String
    ) : SessionEvent
    data class VideoConfigChanged(
        val width: Int,
        val height: Int,
        val fps: Int,
        val bitrateBps: Int,
        val encoderName: String,
        val isHardware: Boolean
    ) : SessionEvent
    data class StreamStarted(
        val width: Int,
        val height: Int,
        val fps: Int,
        val immersiveFullScreen: Boolean = true,
        val scaleMode: String = "Fit",
        val orientation: String = "Auto"
    ) : SessionEvent
    data class StreamStopped(val reason: String) : SessionEvent
    data class ErrorNotice(val code: String, val message: String, val fatal: Boolean) : SessionEvent
    data class Disconnected(val reason: String) : SessionEvent
    data object HostAppClosed : SessionEvent
}

data class QueuedVideoFrame(
    val payload: VideoFramePayload,
    val flags: Int,
    val timestampUs: Long
)

/**
 * Dual-mode USB-only DSTP/1 client:
 * 1. USB Tethering (RNDIS / NCM / ECM) listener strictly bound to the phone's USB tether IPv4
 *    address (ZERO Developer Options / ZERO USB Debugging needed — UPI & DigiLocker stay safe!).
 * 2. ADB reverse loopback (127.0.0.1) fallback when USB Debugging is enabled.
 * Strictly refuses Wi-Fi (wlan*), mobile data (rmnet*), Bluetooth, and external addresses.
 */
class UsbSessionClient(
    private val port: Int = ProtocolConstants.DEFAULT_LOOPBACK_PORT,
    private val tetherPort: Int = ProtocolConstants.DEFAULT_USB_TETHER_PORT,
    private val capabilities: DeviceHardwareCapabilities,
    private val pairingStore: PairingStore,
    private val onEvent: (SessionEvent) -> Unit,
    private val onVideoFrame: (QueuedVideoFrame) -> Unit
) {
    private data class OutgoingFrame(
        val type: MessageType,
        val flags: Int,
        val sessionId: Long,
        val seq: Long,
        val timestampUs: Long,
        val json: String,
        val encrypt: Boolean
    )

    private val tag = "DooScreenUSB"
    @Volatile private var activeSendQueue: ArrayBlockingQueue<OutgoingFrame>? = null
    private val seq = AtomicLong(0)
    private val lastKeyframeReqNs = AtomicLong(0L)
    private val inSession = AtomicBoolean(false)
    @Volatile private var sessionId: Long = 0L
    @Volatile private var sessionCrypto: DstpSessionCrypto? = null
    @Volatile private var isAuthenticated: Boolean = false
    @Volatile private var localPairApproved: Boolean = false
    @Volatile private var remotePairApproved: Boolean = false
    @Volatile private var pendingHostId: String = ""
    @Volatile private var pendingHostLabel: String = ""
    @Volatile private var savedHostKey: ByteArray? = null
    @Volatile private var activeSocket: Socket? = null
    @Volatile private var activeCloser: (() -> Unit)? = null
    @Volatile private var activeOpen = false
    @Volatile private var activeUsbMode: String = "USB-AOA-2.0"
    @Volatile private var tetherServer: ServerSocket? = null
    private var workerJob: Job? = null
    private var tetherJob: Job? = null
    private var aoaJob: Job? = null
    @Volatile private var manualDisconnect = false

    val isRunning: Boolean get() = workerJob?.isActive == true || tetherJob?.isActive == true || aoaJob?.isActive == true
    val pairedHostCount: Int get() = pairingStore.pairedHostCount

    fun approvePairing() {
        if (!activeOpen || sessionCrypto == null || isAuthenticated) return
        localPairApproved = true
        enqueueControl(MessageType.PAIR_CONFIRM, JSONObject().put("accepted", true).toString())
    }

    fun rejectPairing() {
        if (!activeOpen) return
        if (sessionCrypto != null) {
            enqueueControl(MessageType.PAIR_CONFIRM, JSONObject().put("accepted", false).toString())
        }
        closeActiveTransport()
        onEvent(SessionEvent.Disconnected("Pairing cancelled."))
    }

    fun requestKeyframe() {
        if (!activeOpen || !isAuthenticated) return
        val now = System.nanoTime()
        val prev = lastKeyframeReqNs.get()
        if (prev != 0L && (now - prev) < 400_000_000L) return
        if (lastKeyframeReqNs.compareAndSet(prev, now)) {
            enqueueControl(MessageType.REQUEST_KEYFRAME, "{}")
        }
    }

    fun forgetPairedHosts() {
        pairingStore.clearAllHosts()
        if (activeOpen) {
            closeActiveTransport()
            onEvent(SessionEvent.Disconnected("Paired laptops cleared."))
        }
    }

    fun start(scope: CoroutineScope, autoReconnect: Boolean = true) {
        if (isRunning) return
        manualDisconnect = false

        // 1. Primary consumer path: Zero-Developer-Mode USB Tethering (RNDIS / NCM / ECM).
        tetherJob = scope.launch(Dispatchers.IO) {
            runTetherListenerLoop(this, autoReconnect)
        }

        // 2. Fallback path: ADB USB reverse loopback (127.0.0.1) if USB Debugging is on.
        workerJob = scope.launch(Dispatchers.IO) {
            do {
                try {
                    if (!inSession.get()) {
                        runLoopbackSession(this)
                    } else {
                        delay(1500)
                    }
                } catch (_: CancellationException) {
                    break
                } catch (_: Exception) {
                    // Normal when Developer Mode / ADB is OFF — USB tethering listener handles it.
                }

                if (!manualDisconnect && autoReconnect && isActive && !inSession.get()) {
                    delay(2000)
                }
            } while (!manualDisconnect && autoReconnect && isActive)
        }
    }

    fun attachAccessory(scope: CoroutineScope, usbManager: UsbManager, accessory: UsbAccessory) {
        if (!inSession.compareAndSet(false, true)) return
        manualDisconnect = false
        aoaJob?.cancel()
        aoaJob = scope.launch(Dispatchers.IO) {
            var pfd: ParcelFileDescriptor? = null
            try {
                pfd = usbManager.openAccessory(accessory)
                if (pfd == null) {
                    onEvent(SessionEvent.ErrorNotice("AOA_OPEN_FAILED", "Could not open USB accessory permission.", fatal = false))
                    return@launch
                }
                val fd = pfd.fileDescriptor
                // 64 KB buffer prevents Android AOA FileInputStream from dropping trailing bulk packet bytes.
                val input = BufferedInputStream(FileInputStream(fd), 64 * 1024)
                val output = FileOutputStream(fd)
                activeUsbMode = "USB-AOA-2.0"
                activeOpen = true
                activeCloser = {
                    try { input.close() } catch (_: Throwable) {}
                    try { output.close() } catch (_: Throwable) {}
                    try { pfd.close() } catch (_: Throwable) {}
                }
                onEvent(SessionEvent.Connecting("Connected via USB Accessory (no Developer Mode needed)..."))
                runConnectedStreams(this, input, output)
            } catch (_: CancellationException) {
                // Normal shutdown
            } catch (ex: Exception) {
                Log.d(tag, "AOA session ended: ${ex.message}")
                onEvent(SessionEvent.Disconnected(ex.message ?: "USB accessory disconnected."))
            } finally {
                activeOpen = false
                try { pfd?.close() } catch (_: Throwable) {}
                closeActiveTransport()
                inSession.set(false)
            }
        }
    }

    fun disconnect(reason: String = "Disconnected by user.") {
        manualDisconnect = true
        if (sessionId != 0L) {
            val json = JSONObject().put("reason", reason).toString()
            enqueueControl(MessageType.DISCONNECT, json)
        }
        workerJob?.cancel()
        tetherJob?.cancel()
        aoaJob?.cancel()
        workerJob = null
        tetherJob = null
        aoaJob = null
        closeTetherServer()
        closeActiveTransport()
        onEvent(SessionEvent.Disconnected(reason))
    }

    private data class UsbTetherEndpoint(val address: Inet4Address, val prefixLength: Int)

    private suspend fun runTetherListenerLoop(scope: CoroutineScope, autoReconnect: Boolean) {
        do {
            val usbEp = findUsbTetherEndpoint()
            if (usbEp == null) {
                if (!inSession.get()) {
                    onEvent(SessionEvent.Connecting("Connect USB cable and turn on USB tethering (no Developer Mode needed)."))
                }
                delay(2000)
                continue
            }
            val usbAddr = usbEp.address

            var server: ServerSocket? = null
            try {
                // STRICT USB-ONLY BIND: bind exclusively to the rndis/ncm/usb interface IPv4 address.
                server = ServerSocket()
                server.reuseAddress = true
                server.bind(InetSocketAddress(usbAddr, tetherPort), 1)
                server.soTimeout = 2500
                tetherServer = server
                if (!inSession.get()) {
                    onEvent(SessionEvent.Connecting("USB tethering ready — waiting for DooScreen on laptop..."))
                }

                while (!manualDisconnect && scope.isActive) {
                    val currentEp = findUsbTetherEndpoint()
                    if (currentEp == null || currentEp.address.hostAddress != usbAddr.hostAddress) {
                        break
                    }
                    val socket = try {
                        server.accept()
                    } catch (_: java.net.SocketTimeoutException) {
                        continue
                    }

                    val remoteAddr = socket.inetAddress
                    if (remoteAddr !is Inet4Address || !isPrivateSameSubnet(usbAddr, remoteAddr, usbEp.prefixLength)) {
                        Log.w(tag, "Rejected non-USB or out-of-subnet peer connection attempt.")
                        try { socket.close() } catch (_: Throwable) {}
                        continue
                    }

                    if (!inSession.compareAndSet(false, true)) {
                        try { socket.close() } catch (_: Throwable) {}
                        continue
                    }

                    activeUsbMode = "USB-Tethering-Direct"
                    try {
                        socket.tcpNoDelay = true
                        socket.receiveBufferSize = 96 * 1024
                        socket.soTimeout = 15_000
                        runConnectedSocket(scope, socket)
                    } catch (ex: Exception) {
                        Log.i(tag, "USB tethering session ended: ${ex.javaClass.simpleName}: ${ex.message}")
                        onEvent(SessionEvent.Disconnected(ex.message ?: "USB tethering session ended."))
                    } finally {
                        inSession.set(false)
                    }
                }
            } catch (_: CancellationException) {
                break
            } catch (ex: Exception) {
                Log.d(tag, "USB tether listener note: ${ex.message}")
                delay(1500)
            } finally {
                try { server?.close() } catch (_: Throwable) {}
                if (tetherServer === server) tetherServer = null
            }
        } while (!manualDisconnect && autoReconnect && scope.isActive)
    }

    private suspend fun runLoopbackSession(scope: CoroutineScope) {
        val loopback = InetAddress.getByAddress(byteArrayOf(127, 0, 0, 1))
        require(loopback.isLoopbackAddress) { "Refusing non-loopback target address." }

        val socket = Socket()
        socket.tcpNoDelay = true
        socket.receiveBufferSize = 96 * 1024
        socket.soTimeout = 15_000
        socket.connect(InetSocketAddress(loopback, port), 1500)

        if (!inSession.compareAndSet(false, true)) {
            try { socket.close() } catch (_: Throwable) {}
            return
        }

        activeUsbMode = "USB-ADB-Reverse-Loopback"
        try {
            runConnectedSocket(scope, socket)
        } finally {
            inSession.set(false)
        }
    }

    private suspend fun runConnectedSocket(scope: CoroutineScope, socket: Socket) {
        activeSocket = socket
        activeOpen = true
        activeCloser = {
            try { socket.close() } catch (_: Throwable) {}
        }
        val input = BufferedInputStream(socket.getInputStream(), 64 * 1024)
        val output = socket.getOutputStream()
        runConnectedStreams(scope, input, output)
    }

    private suspend fun runConnectedStreams(scope: CoroutineScope, input: InputStream, output: OutputStream) {
        val localQueue = ArrayBlockingQueue<OutgoingFrame>(64)
        activeSendQueue = localQueue
        seq.set(0)
        sessionId = 0L
        sessionCrypto = null
        isAuthenticated = false
        localPairApproved = false
        remotePairApproved = false
        pendingHostId = ""
        pendingHostLabel = ""
        savedHostKey = null
        lastKeyframeReqNs.set(0L)

        val writerJob = scope.launch(Dispatchers.IO) {
            writerLoop(output, localQueue)
        }

        try {
            while (scope.isActive && activeOpen) {
                val frame = ProtocolCodec.readFrame(input, if (sessionId != 0L) sessionId else null, sessionCrypto) ?: break
                handleFrame(frame.type, frame.sessionId, frame.flags, frame.timestampUs, frame.payload)
            }
            Log.i(tag, "Stream reader ended cleanly (EOF or disconnect).")
        } catch (ex: ProtocolViolationException) {
            Log.w(tag, "Protocol violation ${ex.code}: ${ex.message}")
            onEvent(SessionEvent.ErrorNotice(ex.code, ex.message ?: "Protocol error", fatal = true))
            onEvent(SessionEvent.Disconnected("Protocol error: ${ex.code}"))
        } finally {
            writerJob.cancel()
            if (activeSendQueue === localQueue) activeSendQueue = null
            closeActiveTransport()
        }
    }

    private fun findUsbTetherEndpoint(): UsbTetherEndpoint? {
        return try {
            val ifaces = NetworkInterface.getNetworkInterfaces() ?: return null
            for (iface in ifaces) {
                if (!iface.isUp || iface.isLoopback) continue
                val n = iface.name.lowercase()
                // Strictly allow USB tethering interfaces only (never wlan*, rmnet*, ccmni*, p2p*, tun*, bt*).
                val isUsbTether = n.startsWith("rndis") || n.startsWith("usb") || n.startsWith("ncm") || n.startsWith("ecm")
                if (!isUsbTether) continue

                for (ifAddr in iface.interfaceAddresses) {
                    val addr = ifAddr.address
                    if (addr is Inet4Address && isPrivateRfc1918(addr)) {
                        val prefix = ifAddr.networkPrefixLength.toInt().coerceIn(8, 30)
                        return UsbTetherEndpoint(addr, prefix)
                    }
                }
            }
            null
        } catch (_: Throwable) {
            null
        }
    }

    private fun isPrivateRfc1918(addr: Inet4Address): Boolean {
        if (addr.isLoopbackAddress || addr.isLinkLocalAddress || addr.isMulticastAddress || addr.isAnyLocalAddress) {
            return false
        }
        val b = addr.address
        val b0 = b[0].toInt() and 0xFF
        val b1 = b[1].toInt() and 0xFF
        return b0 == 10 || (b0 == 172 && b1 in 16..31) || (b0 == 192 && b1 == 168)
    }

    private fun isPrivateSameSubnet(local: Inet4Address, peer: Inet4Address, prefixLength: Int): Boolean {
        if (!isPrivateRfc1918(peer) || local == peer) return false
        val safePrefix = prefixLength.coerceIn(8, 30)
        val mask = (-1) shl (32 - safePrefix)
        val localInt = java.nio.ByteBuffer.wrap(local.address).int
        val peerInt = java.nio.ByteBuffer.wrap(peer.address).int
        return (localInt and mask) == (peerInt and mask)
    }

    private fun handleFrame(type: MessageType, frameSessionId: Long, flags: Int, timestampUs: Long, payload: ByteArray) {
        if (sessionId == 0L && type != MessageType.HELLO && type != MessageType.ERROR && type != MessageType.DISCONNECT) {
            throw ProtocolViolationException("EXPECTED_HELLO", "Received $type before HELLO handshake.")
        }
        if (sessionId != 0L && !isAuthenticated &&
            type != MessageType.PAIR_PROOF && type != MessageType.PAIR_CONFIRM && type != MessageType.PAIR_COMMIT &&
            type != MessageType.PING && type != MessageType.PONG && type != MessageType.DISCONNECT && type != MessageType.ERROR
        ) {
            throw ProtocolViolationException("PAIRING_REQUIRED", "Received $type before pairing completed.")
        }
        try {
            handleFrameInternal(type, frameSessionId, flags, timestampUs, payload)
        } catch (ex: JSONException) {
            throw ProtocolViolationException("MALFORMED_JSON", "Invalid JSON payload for $type: ${ex.message}")
        }
    }

    private fun handleFrameInternal(type: MessageType, frameSessionId: Long, flags: Int, timestampUs: Long, payload: ByteArray) {
        when (type) {
            MessageType.HELLO -> {
                if (sessionId != 0L) throw ProtocolViolationException("DUPLICATE_HELLO", "Unexpected duplicate HELLO.")
                val obj = JSONObject(payload.toString(Charsets.UTF_8))
                val version = obj.optInt("protocolVersion", -1)
                if (version != ProtocolConstants.VERSION.toInt()) {
                    throw ProtocolViolationException("BAD_VERSION", "Host protocol v$version unsupported.")
                }
                val hostPubB64 = obj.optString("ephemeralPubKeySpkiB64", "")
                val hostNonceB64 = obj.optString("randomNonceB64", "")
                val hostId = obj.optString("deviceId", "")
                val hostLabel = obj.optString("deviceLabel", "Windows laptop").ifBlank { "Windows laptop" }
                if (hostPubB64.isBlank() || hostNonceB64.isBlank() || hostId.isBlank()) {
                    throw ProtocolViolationException("BAD_KEY_EXCHANGE", "Missing DSTP/2 ECDH fields in host HELLO.")
                }
                val hostNonce = try {
                    Base64.getDecoder().decode(hostNonceB64)
                } catch (_: IllegalArgumentException) {
                    throw ProtocolViolationException("BAD_KEY_EXCHANGE", "Malformed host nonce.")
                }

                val (clientKp, clientPubB64, clientNonce) = DstpSessionCrypto.generateEphemeral()
                val clientId = pairingStore.clientId
                val derived = DstpSessionCrypto.derive(
                    isHost = false,
                    localKeyPair = clientKp,
                    hostPubSpkiB64 = hostPubB64,
                    clientPubSpkiB64 = clientPubB64,
                    hostNonce16 = hostNonce,
                    clientNonce16 = clientNonce,
                    hostDeviceId = hostId,
                    clientDeviceId = clientId
                )

                sessionId = frameSessionId
                pendingHostId = hostId
                pendingHostLabel = hostLabel
                // Send plaintext DSTP/2 HELLO BEFORE activating sessionCrypto on outgoing control queue.
                sendClientHello(clientPubB64, Base64.getEncoder().encodeToString(clientNonce), clientId)

                sessionCrypto = derived
                val hostKey = pairingStore.getHostKey(hostId)
                savedHostKey = hostKey
                val myProof = if (hostKey != null) derived.computePairingProofHex(hostKey, "android") else ""
                enqueueControl(MessageType.PAIR_PROOF, JSONObject().put("proofHex", myProof).toString())
            }

            MessageType.PAIR_PROOF -> {
                val obj = JSONObject(payload.toString(Charsets.UTF_8))
                val proofHex = obj.optString("proofHex", "")
                val hostKey = savedHostKey
                val crypto = sessionCrypto ?: return
                if (hostKey != null && crypto.verifyPairingProofHex(hostKey, "host", proofHex)) {
                    hostKey.fill(0)
                    savedHostKey = null
                    completeAuthentication()
                } else {
                    hostKey?.fill(0)
                    savedHostKey = null
                    onEvent(SessionEvent.PairingRequired(pendingHostLabel, crypto.sasCode))
                }
            }

            MessageType.PAIR_CONFIRM -> {
                val accepted = JSONObject(payload.toString(Charsets.UTF_8)).optBoolean("accepted", false)
                if (!accepted) {
                    onEvent(SessionEvent.Disconnected("Laptop rejected pairing."))
                    closeSocket()
                    return
                }
                remotePairApproved = true
            }

            MessageType.PAIR_COMMIT -> {
                if (!localPairApproved || !remotePairApproved) {
                    throw ProtocolViolationException("UNAPPROVED_COMMIT", "Received pairing key before both sides approved.")
                }
                val b64 = JSONObject(payload.toString(Charsets.UTF_8)).optString("pairingKeyB64", "")
                val keyBytes = try {
                    Base64.getDecoder().decode(b64)
                } catch (_: IllegalArgumentException) {
                    throw ProtocolViolationException("BAD_PAIR_KEY", "Malformed pairing key.")
                }
                if (keyBytes.size != 32) {
                    throw ProtocolViolationException("BAD_PAIR_KEY", "Invalid pairing key length.")
                }
                pairingStore.saveHostKey(pendingHostId, pendingHostLabel, keyBytes)
                keyBytes.fill(0)
                completeAuthentication()
            }

            MessageType.DISPLAY_CONFIG -> {
                val obj = JSONObject(payload.toString(Charsets.UTF_8))
                onEvent(
                    SessionEvent.DisplayConfigChanged(
                        monitorDeviceName = obj.optString("monitorDeviceName", "Virtual Display"),
                        width = obj.optInt("width", 1280),
                        height = obj.optInt("height", 720),
                        refreshRateHz = obj.optInt("refreshRateHz", 30),
                        driverName = obj.optString("driverName", "Indirect Display")
                    )
                )
            }

            MessageType.VIDEO_CONFIG -> {
                val obj = JSONObject(payload.toString(Charsets.UTF_8))
                onEvent(
                    SessionEvent.VideoConfigChanged(
                        width = obj.optInt("width", 1280),
                        height = obj.optInt("height", 720),
                        fps = obj.optInt("fps", 30),
                        bitrateBps = obj.optInt("bitrateBps", 4_500_000),
                        encoderName = obj.optString("encoderName", "Unknown"),
                        isHardware = obj.optBoolean("isHardwareAccelerated", false)
                    )
                )
            }

            MessageType.START_DISPLAY -> {
                val obj = JSONObject(payload.toString(Charsets.UTF_8))
                onEvent(
                    SessionEvent.StreamStarted(
                        width = obj.optInt("requestedWidth", 1280),
                        height = obj.optInt("requestedHeight", 720),
                        fps = obj.optInt("requestedFps", 30),
                        immersiveFullScreen = obj.optBoolean("immersiveFullScreen", true),
                        scaleMode = obj.optString("scaleMode", "Fit"),
                        orientation = obj.optString("orientation", "Auto")
                    )
                )
            }

            MessageType.STOP_DISPLAY -> {
                val reason = JSONObject(payload.toString(Charsets.UTF_8)).optString("reason", "Stopped by host.")
                onEvent(SessionEvent.StreamStopped(reason))
            }

            MessageType.VIDEO_FRAME -> {
                val video = ProtocolCodec.decodeVideoFrame(payload)
                onVideoFrame(QueuedVideoFrame(video, flags, timestampUs))
            }

            MessageType.PING -> {
                val obj = if (payload.isNotEmpty()) JSONObject(payload.toString(Charsets.UTF_8))
                else JSONObject().put("echoTimestampUs", timestampUs)
                enqueueControl(MessageType.PONG, obj.toString())
            }

            MessageType.PONG -> Unit

            MessageType.ERROR -> {
                val obj = JSONObject(payload.toString(Charsets.UTF_8))
                onEvent(
                    SessionEvent.ErrorNotice(
                        code = obj.optString("code", "ERROR"),
                        message = obj.optString("message", "Unknown host error"),
                        fatal = obj.optBoolean("fatal", false)
                    )
                )
            }

            MessageType.DISCONNECT -> {
                val reason = JSONObject(payload.toString(Charsets.UTF_8)).optString("reason", "Host disconnected.")
                if (reason == "HOST_APP_CLOSED") {
                    manualDisconnect = true
                    workerJob?.cancel()
                    tetherJob?.cancel()
                    aoaJob?.cancel()
                    closeTetherServer()
                    onEvent(SessionEvent.HostAppClosed)
                    closeSocket()
                } else {
                    onEvent(SessionEvent.Disconnected(reason))
                    closeSocket()
                }
            }

            else -> Log.d(tag, "Ignored message type: $type")
        }
    }

    private val secureRandom = SecureRandom()

    private fun sendClientHello(pubSpkiB64: String, clientNonceB64: String, clientId: String) {
        val nonceBytes = ByteArray(8)
        secureRandom.nextBytes(nonceBytes)
        val nonceHex = nonceBytes.joinToString("") { "%02x".format(it) }
        val hello = JSONObject()
            .put("clientRole", "android")
            .put("appVersion", BuildConfig.VERSION_NAME)
            .put("protocolVersion", ProtocolConstants.VERSION.toInt())
            .put("nonce", nonceHex)
            .put("ephemeralPubKeySpkiB64", pubSpkiB64)
            .put("randomNonceB64", clientNonceB64)
            .put("deviceId", clientId)
            .put("deviceLabel", capabilities.deviceName)
            .toString()
        activeSendQueue?.offer(
            OutgoingFrame(
                type = MessageType.HELLO,
                flags = ProtocolConstants.FLAG_NONE,
                sessionId = sessionId,
                seq = seq.incrementAndGet(),
                timestampUs = System.nanoTime() / 1000L,
                json = hello,
                encrypt = false
            )
        )
    }

    private fun completeAuthentication() {
        if (isAuthenticated) return
        isAuthenticated = true
        sendDeviceInfo()
        onEvent(SessionEvent.Connected(sessionId))
    }

    private fun sendDeviceInfo() {
        val codecs = JSONArray(capabilities.hardwareAvcDecoders)
        val info = JSONObject()
            .put("deviceName", capabilities.deviceName)
            .put("manufacturer", capabilities.manufacturer)
            .put("model", capabilities.model)
            .put("osVersion", capabilities.osVersion)
            .put("architecture", capabilities.architecture)
            .put("usbMode", activeUsbMode)
            .put("screenWidth", capabilities.screenWidth)
            .put("screenHeight", capabilities.screenHeight)
            .put("refreshRateHz", capabilities.refreshRateHz)
            .put("densityDpi", capabilities.densityDpi)
            .put("hardwareCodecs", codecs)
            .toString()
        enqueueControl(MessageType.DEVICE_INFO, info)
    }

    private fun enqueueControl(type: MessageType, json: String) {
        activeSendQueue?.offer(
            OutgoingFrame(
                type = type,
                flags = ProtocolConstants.FLAG_NONE,
                sessionId = sessionId,
                seq = seq.incrementAndGet(),
                timestampUs = System.nanoTime() / 1000L,
                json = json,
                encrypt = true
            )
        )
    }

    private suspend fun writerLoop(output: OutputStream, queue: ArrayBlockingQueue<OutgoingFrame>) {
        while (activeOpen && activeSendQueue === queue) {
            // Blocking poll wakes instantly on outgoing control packets and sleeps cleanly when idle (4 wakeups/s vs 250/s).
            val item = try {
                queue.poll(250, TimeUnit.MILLISECONDS)
            } catch (_: InterruptedException) {
                break
            }
            if (item != null) {
                try {
                    // Encrypt strictly on the single writer thread so txCounter stays 100% monotonic on the wire.
                    val crypto = if (item.encrypt) sessionCrypto else null
                    if (item.encrypt && crypto == null) continue
                    val packet = ProtocolCodec.encodeUtf8Json(
                        type = item.type,
                        sessionId = item.sessionId,
                        sequenceNumber = item.seq,
                        timestampUs = item.timestampUs,
                        json = item.json,
                        flags = item.flags,
                        crypto = crypto
                    )
                    output.write(packet)
                    output.flush()
                } catch (_: Throwable) {
                    break
                }
            }
        }
    }

    private fun closeTetherServer() {
        try { tetherServer?.close() } catch (_: Throwable) {}
        tetherServer = null
    }

    private fun closeSocket() = closeActiveTransport()

    private fun closeActiveTransport() {
        activeOpen = false
        sessionId = 0L
        isAuthenticated = false
        localPairApproved = false
        remotePairApproved = false
        pendingHostId = ""
        pendingHostLabel = ""
        savedHostKey?.fill(0)
        savedHostKey = null
        try { sessionCrypto?.close() } catch (_: Throwable) {}
        sessionCrypto = null
        val closer = activeCloser
        activeCloser = null
        try { closer?.invoke() } catch (_: Throwable) {}
        try { activeSocket?.close() } catch (_: Throwable) {}
        activeSocket = null
    }
}
