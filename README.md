# DooScreen

**Genuine USB-powered, end-to-end encrypted extended Windows display for Android — offline, private, low-latency.**

DooScreen turns an Android smartphone or tablet (tested on **iQOO Z10x / vivo I2404** and **Nothing A001** running Android 16 connected to a **Samsung Galaxy Book 4** running Windows 11) into a genuine, independent secondary Windows monitor over a **physical USB cable only**.

> **DooScreen is NOT screen mirroring.**
> If no real independent virtual extended display is installed and active in Windows Display Settings (`Win + P → Extend`), DooScreen explicitly refuses to capture your primary laptop display.

## Key Features

- **Zero-Developer-Mode USB Tethering (primary)** — works over `RNDIS` / `NCM` / `ECM` without enabling Developer Options or USB Debugging (keeps UPI, Banking, and DigiLocker working normally).
- **Optional ADB USB Reverse (`127.0.0.1`)** — automatic fallback when USB Debugging is enabled. Wireless ADB is explicitly blocked.
- **End-to-End Encrypted (`DSTP/2`)** — ephemeral **ECDH P-256 + HKDF-SHA256 + AES-256-GCM** with 1-time 6-digit SAS pairing, Windows **DPAPI** / **Android Keystore** key storage, strict monotonic anti-replay counters, AAD-bound headers, and zero downgrade (`~1.46 µs/frame` via AES-NI).
- **Low-Latency Hardware Video Pipeline** — DXGI Desktop Duplication (virtual monitor only) → Intel Quick Sync Video H.264 MFT (with SW fallback) → Android `MediaCodec` (`KEY_PRIORITY=0` realtime) → `SurfaceView`.
- **Smooth Auto-Close** — closing the Windows Host sends an encrypted `HOST_APP_CLOSED` signal so the phone app exits cleanly and saves battery.
- **Clean OLED Jet Black UI** — minimal Windows 11 WPF Host and Kotlin Jetpack Compose Android app with live `Left | Right` positioning, `Fit | Fill`, `Flip 180°`, cursor highlight modes, and separate taskbar toggles.
- **Input Injection Disabled** — touch/keyboard forwarding from phone to laptop is removed and unconditionally ignored on the Host.

## Architecture

- **`windows-host/`** (.NET 8, C#, WPF, MVVM, DI)
  - `DooScreen.Core`: `DSTP/2` protocol, `DstpSessionCrypto` (ECDH P-256 + AES-256-GCM), validation, settings, adaptive bitrate controller, offline logger.
  - `DooScreen.Usb`: Physical-USB-only `AdbManager` (`ArgumentList`, allowlist validation), `UsbTetherDetector` (private RFC1918 same-subnet checks), `AoaWinUsbTransport`, `PairingStore` (DPAPI), and encrypted `LoopbackSessionServer`.
  - `DooScreen.DisplayDriver`: Win32 display topology & CCD manager, `MttVddProvider` (read-only pipe check), Authenticode inspector, `TaskbarSettingsService`, `WindowRescueService`.
  - `DooScreen.Encoder`: DXGI virtual monitor capture with real cursor compositing, BGRA → NV12 fast path, Media Foundation H.264 encoder, drift-free deadline pacing.
  - `DooScreen.Input`: Coordinate mapper & disabled-by-default injector module.
  - `DooScreen.Host`: Lightweight WPF desktop app (`~0.05%` idle streaming CPU, pure Jet Black & Light themes).
  - `DooScreen.Tests`: 40+ automated xUnit unit, security, crypto, and loopback integration tests.
- **`android-client/`** (Kotlin, Jetpack Compose, Material 3, MediaCodec, SurfaceView)
  - Strict USB-only networking (`rndis*`/`ncm*`/`ecm*`/`usb*` private subnet or `127.0.0.1`), `allowBackup="false"`, `usesCleartextTraffic="false"`.
  - Hardware H.264 decoding with `REQUEST_KEYFRAME` recovery and smart `setOutputSurface()` swaps.
  - `0.90 MB` R8-shrunk release APK with zero analytics, ads, cloud, or tracking SDKs.
- **`shared/protocol/`**: `DSTP` protocol specification and constants.
- **`driver/`**: Licensing, signing review, `vdd_settings.dooscreen.xml`, and `dooscreen_aoa_winusb.inf` template.
- **`scripts/`**: Build, environment check, portable packaging (`package-portable.ps1`), guided VDD setup, portable install/uninstall, and `offline-audit.ps1`.

## Privacy & Offline Guarantee

- **Zero** cloud servers, accounts, analytics, telemetry, ads, Wi-Fi, Bluetooth, or Wireless ADB.
- Run `powershell -ExecutionPolicy Bypass -File scripts\offline-audit.ps1` to statically verify the repo.
- See [SECURITY.md](SECURITY.md) and [docs/PRIVACY.md](docs/PRIVACY.md) for full details and honest threat-model notes.

## Quick Start

1. Check environment: `powershell -ExecutionPolicy Bypass -File scripts\check-environment.ps1`
2. Build & test Windows Host: `powershell -ExecutionPolicy Bypass -File scripts\build-windows.ps1`
3. Build & test Android Client: `powershell -ExecutionPolicy Bypass -File scripts\build-android.ps1`
4. Read [docs/DRIVER_SETUP.md](docs/DRIVER_SETUP.md) for virtual display driver setup (`MttVDD`, MIT — not bundled).
5. Read [docs/USB_SETUP.md](docs/USB_SETUP.md) for USB Tethering or optional ADB setup.
6. Track verified status in [PROJECT_STATUS.md](PROJECT_STATUS.md).

## About Developer

**Prem Sagar Pandey**

- **Website:** https://premsagarpandey.is-a.dev
- **Email:** premsagarpandeycse@gmail.com
- **GitHub:** https://github.com/premsagarpandey
- **LinkedIn:** https://www.linkedin.com/in/prem-sagar-pandey-2b0022382/

## License

Original DooScreen source code is licensed under the [MIT License](LICENSE). Third-party components and external driver licensing are reviewed in [driver/LICENSE_REVIEW.md](driver/LICENSE_REVIEW.md).
