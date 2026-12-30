# Security Policy & Threat Model — DooScreen

## Security Boundaries

DooScreen processes live frame buffers from the **virtual extended monitor only** (never your primary laptop screen). The following invariants are enforced directly in code:

1. **Physical USB Only — Zero Wi-Fi, Bluetooth, LAN, or Cloud Exposure**
   - DooScreen supports three offline physical-USB transports (never `0.0.0.0`, `::`, Wi-Fi, Bluetooth, or remote servers):
     - **USB Tethering (`RNDIS` / `NCM` / `ECM`) — primary, no Developer Mode needed**:
       - Windows Host binds its outbound TCP socket strictly to the private RFC1918 IPv4 address of the physical USB tether adapter (`UsbTetherDetector` explicitly excludes Wi-Fi, Bluetooth, PCIe Ethernet, VPN, WSL, Hyper-V, VMware, VirtualBox, and verifies `IsSameSubnet` using the adapter's real IPv4 mask).
       - Android `UsbSessionClient` binds its listener strictly to the `rndis*` / `usb*` / `ncm*` / `ecm*` interface IPv4 address (never `wlan*`, `rmnet*`, `ccmni*`, `p2p*`, `tun*`, `bt*`) and rejects any accepted peer outside the USB interface's private RFC1918 subnet prefix.
     - **ADB Reverse Loopback (`127.0.0.1:27183`) — optional fallback when USB Debugging is ON**:
       - Windows Host listens strictly on `IPAddress.Loopback` (`127.0.0.1`) and rejects non-loopback connections.
       - Android connects strictly to literal `127.0.0.1` with zero DNS resolution.
       - `AdbManager` rejects Wireless ADB, IPv4, mDNS, and emulator serials.
     - **AOA 2.0 (`WinUSB`) — built, requires a signed Windows WinUSB driver to activate automatically**:
       - Uses direct USB bulk IN/OUT pipes (`VID 0x18D1`, `PID 0x2D00–0x2D05`). Does NOT bundle or install unsigned drivers or `UsbDk`.
   - Android `network_security_config.xml` sets `cleartextTrafficPermitted="false"`, `android:usesCleartextTraffic="false"`, and `android:allowBackup="false"`.
   - Android dynamically registers its USB detach receiver with `RECEIVER_NOT_EXPORTED` on Android 13+.

2. **End-to-End Encrypted Session (`DSTP/2` — ECDH P-256 + AES-256-GCM)**
   - After the initial `HELLO` public-key exchange, **every single frame** (pairing proofs, device info, display/video configs, H.264 video frames, pings, disconnects) is encrypted with **AES-256-GCM** using hardware acceleration (Windows CNG AES-NI / Android ARMv8 Crypto Extensions).
   - **Forward secrecy**: Each session generates fresh ephemeral **ECDH P-256** keypairs (`secp256r1`) + 16-byte random nonces, derived via **RFC 5869 HKDF-SHA256** into independent Host→Client and Client→Host 256-bit keys plus a 256-bit auth key.
   - **Anti-tamper & anti-replay**: Every frame uses direction-separated deterministic 96-bit nonces, passes the 28-byte DSTP header as AES-GCM **Associated Data (AAD)**, and enforces strictly increasing 64-bit frame counters (`REPLAY_DETECTED`, `AUTH_TAG_FAILED`, `UNENCRYPTED_FRAME`).
   - **One-time 6-digit SAS pairing**: First-time connections show a matching 6-digit verification code on both laptop and phone — zero video frames or device details are sent until **both** sides tap `Match`. Once paired, the 32-byte persistent key is stored encrypted at rest (**Windows DPAPI `CurrentUser`** in `%APPDATA%\DooScreen\paired_devices.json`; **Android Keystore AES-256-GCM master key** in app-private `SharedPreferences`), so future USB connections resume automatically with zero taps.
   - **Zero downgrade**: `DSTP/2` rejects unencrypted `DSTP/1` clients immediately (`BAD_VERSION`).
   - Users can clear paired keys anytime via **Forget paired phones** (Windows) / **Forget** (Android).

3. **Command, Path & Session Hijack Hardening**
   - `AdbManager` uses `ProcessStartInfo.ArgumentList` (never concatenated/interpolated shell strings) and `UseShellExecute = false`.
   - `IsSafeCustomAdbPath` rejects UNC/network paths (`\\server\...` — prevents SMB NTLM leaks or remote execution) and requires the exact filename `adb.exe` if overridden in `settings.json`.
   - `IsPhysicalUsbSerial` enforces a strict allowlist regex (`^[A-Za-z0-9._-]{4,64}$`, cannot start with `-`), rejecting shell metacharacters, quotes, spaces, Wireless ADB (`:`), mDNS, and emulator targets.
   - `IsValidPackageName`, `IsValidComponentName`, and `.apk` path validation reject malformed or injected arguments before invoking `adb.exe`.
   - Both Host (`LoopbackSessionServer`) and Android (`UsbSessionClient`) **reject concurrent second connections while a session is active**, preventing rogue local processes from hijacking/replacing a live session.
   - `AoaWinUsbTransport` caps `SetupDiGetDeviceInterfaceDetailW` buffer allocations (`6..4096` bytes), bounds string reads, and aborts WinUSB pipes + waits for active calls before freeing handles on disconnect.
   - `MttVddProvider` contains zero named-pipe write code (read-only presence check only).
   - `MainViewModel.OpenLogsFolder` invokes `explorer.exe` via `ArgumentList`.
   - **Note on local malware**: Even if another app runs on the same PC/phone and races to connect to `127.0.0.1:27183` or `<usb-tether-ip>:27184` first, it **cannot** read video frames or impersonate a paired device without knowing the DPAPI/Keystore-protected 32-byte pairing key or obtaining physical confirmation (`Match`) on both screens.

4. **Protocol Hardening (`DSTP/1`)**
   - Fixed 28-byte big-endian header with `"DSTP"` magic and version `1`.
   - Strict payload size caps enforced *before* buffer allocation (`64 KiB` control, `4 MiB` video, `256 B` ping/pong).
   - Pre-`HELLO` frame enforcement: both Host and Android reject any non-`HELLO` frame (except `ERROR`/`DISCONNECT`) before the initial handshake completes.
   - `SessionId` validation after handshake; stale-session frames are rejected immediately.
   - Malformed JSON raises `ProtocolViolationException("MALFORMED_JSON")` cleanly on both Windows (`JsonException`) and Android (`JSONException`) instead of crashing.
   - Android `H264Decoder` rejects invalid dimensions outside `16..4096` and caps `KEY_MAX_INPUT_SIZE` at `4 MiB`.
   - Bounded frame queues with stale non-keyframe dropping prevent unbounded memory growth / OOM.
   - Zero dynamic deserialization (`System.Text.Json` strongly-typed records only).

5. **Input Injection Disabled**
   - Touch/mouse/keyboard input forwarding from phone to laptop is **removed from the UI and unconditionally ignored** in `HostOrchestrator.OnInputEventReceived`.

6. **Windows Driver Integrity**
   - Never disables Secure Boot or Windows Driver Signature Enforcement.
   - Never enables `testsigning`.
   - Never silently installs drivers, `UsbDk`, or modifies `Trusted Root Certification Authorities` / `Trusted Publishers`.
   - Verifies real catalog/binary Authenticode signatures via Win32/X509 APIs and honestly discloses when an external driver (`MttVDD`) uses SignPath Foundation rather than Microsoft WHCP.

7. **Logging Hygiene & Open-Source Repo Safety**
   - Logs contain operational metadata only (state transitions, dimensions, frame counts, adapter names, masked serials such as `AB12****EF`, and error codes).
   - Never logs frame pixels, screenshots, keystrokes, raw USB serials, or exact USB tether IP addresses in info logs.
   - `.gitignore` excludes `artifacts/`, `**/bin/`, `**/obj/`, `**/build/`, `.gradle/`, `.kotlin/`, `local.properties`, `*.apk`, `*.jks`, `*.keystore`, `*.secret`, `*.pfx`, `*.p12`, `*.pem`, `*.key`, and `*.log`.
   - **Never commit** Android signing keystores or passwords (`%LOCALAPPDATA%\DooScreenTools\signing\` lives strictly outside the repository).

## USB Debugging Risk Disclosure (Only If Using Optional ADB Mode)

USB Tethering mode does **not** require Developer Options or USB Debugging. If you choose to use the optional ADB fallback mode instead, be aware that enabling **USB debugging** grants an **authorized** connected computer powerful device control:

- **Only authorize computers you physically own and trust.**
- **Disable USB debugging when not using ADB mode** (Settings → Developer options → USB debugging → Off).
- **Revoke authorizations if needed**: Settings → Developer options → **Revoke USB debugging authorizations**.

## Auditing & Reporting Vulnerabilities

Run `scripts\offline-audit.ps1` to statically verify zero wildcard binds, zero external HTTP/telemetry SDKs, zero wireless ADB commands, zero signature bypasses, zero committed signing keys, and zero interpolated `ProcessStartInfo.Arguments` strings.

If you discover a security issue when reviewing the open-source code, please report it responsibly without publishing exploit details or personal device logs.
