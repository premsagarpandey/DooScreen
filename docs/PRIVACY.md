# Privacy Policy & Data Inventory — DooScreen

DooScreen is a **100% offline, physical USB** application. It has no servers, no user accounts, no cloud features, no analytics, no telemetry, no crash reporters, no advertisements, and no third-party tracking SDKs.

## What Data Is Processed (In Memory Only, Local USB Session)

| Data | Where Processed | Stored? | Transmitted Externally? |
|---|---|---|---|
| Pixels of the **virtual extended monitor only** (never your primary laptop screen) | Captured via DXGI on laptop → encoded to H.264 → sent over physical USB (USB Tethering private interface, ADB `127.0.0.1` loopback, or AOA 2.0) → decoded by Android `MediaCodec` → rendered to `SurfaceView` | **Never** written to disk | **Never** |
| Device hardware info (model, OS version, screen dimensions, refresh rate, hardware codec names) | Exchanged in `DEVICE_INFO` / `CAPABILITIES` over USB during session handshake | Not uploaded; shown in UI | **Never** |
| Masked USB device identifier (e.g., `AB12****EF`, ADB mode only) | Displayed in Host UI & local logs | Optional in local rotating log | **Never** |
| Touch/pointer/keyboard input from phone | **Not collected / disabled** (`HostOrchestrator` unconditionally ignores `INPUT_EVENT` packets) | **Never** | **Never** |

## What Is Stored Locally on Disk

- **Windows Host**:
  - `%APPDATA%\DooScreen\settings.json` (theme, quality profile, resolution/FPS preferences, monitor position, display/taskbar options).
  - `%APPDATA%\DooScreen\paired_devices.json` (written **only** when pairing/forgetting a phone — stores random device ID, friendly label, and **Windows DPAPI `CurrentUser`-encrypted** pairing key; zero plaintext secrets).
  - `%LOCALAPPDATA%\DooScreen\logs\dooscreen-host.log` (local rotating text log, max 2 MB + `.old` backup, zero screen content, zero keystrokes, zero unmasked serials).
- **Android Client**:
  - App-private `SharedPreferences` (`dooscreen_prefs`: scale mode Fit/Fill, orientation, keep-screen-on, immersive full-screen toggle, overlay visibility; `dooscreen_pairing`: random client ID + **Android Keystore AES-256-GCM wrapped** host pairing key).
  - `android:allowBackup="false"` prevents automatic cloud backup of app preferences or keys. Zero external storage access.

## Android Permissions Explained

| Permission | Reason |
|---|---|
| `android.permission.INTERNET` | Required by Android's Linux kernel `inet` group for local TCP sockets used by **USB Tethering (`rndis*`/`ncm*`/`ecm*`/`usb*` private subnet only)** and **ADB reverse (`127.0.0.1` loopback)**. DooScreen rejects Wi-Fi/mobile-data/Bluetooth/external peers in code, performs zero DNS lookups, blocks cleartext HTTP globally, and contains zero HTTP/HTTPS/analytics libraries. |

No `ACCESS_WIFI_STATE`, `BLUETOOTH`, `CAMERA`, `RECORD_AUDIO`, `READ_CONTACTS`, `LOCATION`, `READ_MEDIA_*`, `POST_NOTIFICATIONS`, or `SYSTEM_ALERT_WINDOW` permissions are requested.

## Offline Verification

DooScreen continues working completely when:
- Wi-Fi is turned off
- Mobile data / Airplane Mode is turned on
- Internet is disconnected
- No external server is reachable

Run `scripts\offline-audit.ps1` to statically verify zero external URLs, zero telemetry SDKs, zero wildcard binds, and zero committed secrets exist in the repository.
