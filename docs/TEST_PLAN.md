# DooScreen Acceptance Test Plan

Never mark a hardware-dependent test as PASS until physically executed on the **Samsung Galaxy Book 4** + **iQOO Z10x** + USB-A to USB-C data cable.

## Automated Software Verification (Executable Without Phone/Driver)

| ID | Test | Tool | Expected |
|---|---|---|---|
| A1 | `DSTP/1` header/payload round-trip, magic/version rejection, oversized payload cap, stale session drop | `DooScreen.Tests` (xUnit) | Pass |
| A2 | Input coordinate mapping (Fit/Fill, letterboxing, 16:9→2408×1080, rotation, clamping, consent gate) | `DooScreen.Tests` (xUnit) | Pass |
| A3 | Adaptive bitrate & FPS controller under drop/queue pressure | `DooScreen.Tests` (xUnit) | Pass |
| A4 | Wireless ADB serial rejection (`192.168.1.5:5555`, `adb-tls-connect`), USB serial masking & parsing | `DooScreen.Tests` (xUnit) | Pass |
| A5 | Display target validator blocks primary display & duplicate/clone mode (anti-mirror invariant) | `DooScreen.Tests` (xUnit) | Pass |
| A6 | Loopback-only `DSTP/1` TCP session round-trip (HELLO → CAPABILITIES → START_DISPLAY → VIDEO_FRAME → PING/PONG → DISCONNECT) | `DooScreen.Tests` (xUnit) | Pass |
| A7 | Android `ProtocolCodecTest` + `TouchInputMapperTest` | JUnit (`gradlew testDebugUnitTest`) | Pass |
| A8 | Offline static audit (no non-loopback server binds, no external analytics/telemetry URLs) | `scripts\offline-audit.ps1` | Pass |
| A9 | Windows Host compiles, launches cleanly, UI state reflects real disconnected/no-driver backend | `dotnet build` / runtime launch check | Pass |
| A10 | Android Debug APK compiles cleanly | `gradlew assembleDebug` | Pass |

## Physical Hardware Acceptance Tests (Pending Phone + Approved Driver)

| ID | Test | Preconditions | Status |
|---|---|---|---|
| H1 | Windows Host detects iQOO Z10x via USB-A to USB-C cable | USB debugging enabled | **PENDING HARDWARE** |
| H2 | Unauthorized prompt handled properly before user taps Allow | Unpaired phone | **PENDING HARDWARE** |
| H3 | Authorized `adb reverse` USB session established with **Wi-Fi OFF & Mobile Data OFF** | Airplane mode + USB | **PENDING HARDWARE** |
| H4 | Real virtual display driver installed & signature verified | User approves driver install | **PENDING DRIVER APPROVAL** |
| H5 | Windows Display Settings lists virtual monitor independently | Driver active | **PENDING DRIVER APPROVAL** |
| H6 | Extend mode active (`Win + P` → Extend), both displays have distinct bounds | Driver active | **PENDING DRIVER APPROVAL** |
| H7 | Drag VS Code / Terminal window from laptop screen onto phone screen | H3 + H6 | **PENDING HARDWARE + DRIVER** |
| H8 | Different apps run simultaneously on laptop and phone (NOT mirroring) | H7 | **PENDING HARDWARE + DRIVER** |
| H9 | Intel Quick Sync H.264 HW encoder active & measured CPU/RAM/FPS/latency at 1280×720@30fps | H7 | **PENDING HARDWARE + DRIVER** |
| H10 | Higher profile stability test (1600×900, 1920×1080, 60 FPS) & real USB 2.0 throughput measurement | H9 | **PENDING HARDWARE + DRIVER** |
| H11 | Unplug USB cable mid-stream → safe teardown, zero hang/crash | H7 | **PENDING HARDWARE + DRIVER** |
| H12 | Replug USB cable → auto-detect, reconnect, resume display | H11 | **PENDING HARDWARE + DRIVER** |
| H13 | Optional touch/tap/long-press/drag coordinate accuracy inside virtual display | H7 + Input enabled | **PENDING HARDWARE + DRIVER** |
| H14 | Offline verification: Wireshark / `netstat -ano` confirms zero external/LAN connections | H7 + Airplane mode | **PENDING HARDWARE + DRIVER** |
