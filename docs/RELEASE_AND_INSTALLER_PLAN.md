# DooScreen — One-Click Beginner Installer & Open-Source Release Plan

> **Saved:** 2026-12-27  
> **Status:** PLANNED (DO NOT EXECUTE YET — user wants to fully test the app and fix any remaining issues first before building the installer or pushing to GitHub).

> [!IMPORTANT]
> **Standing Reminder Before Any GitHub Push / Release / Download Work:**  
> Before pushing to GitHub, creating a release, or building public download packages, **always ask the user first what they want to do and remind them about this saved plan** (unless the user explicitly tells us to stop reminding them).

---

## Goal: Single Download (`DooScreen-Setup.exe`) for Total Beginners
A first-time user downloads **one file** (`DooScreen-Setup.exe`), double-clicks it, clicks **Next → Yes (Windows UAC) → Finish**, and the laptop side is completely ready — no `.NET` hunting, no manual XML copying, no confusing driver setup.

---

## Phase 1 — Self-Contained Windows Build (Zero `.NET` Install)
- Publish `DooScreen.Host` with **`--self-contained true`** (`.NET 8` runtime bundled inside; ~`60–70 MB`).
- Remove any hardcoded local fallback path (e.g. `C:\DooScreen\...`) so everything resolves cleanly relative to `AppContext.BaseDirectory`.
- **Privacy boundary preserved:** Setup only prepares/downloads the driver once during installation; the installed `DooScreen.Host.exe` remains **100% offline, USB-only, zero telemetry, zero LAN listener**.

---

## Phase 2 — Real Windows Installer (`DooScreen-Setup.exe` via Inno Setup)
Create `installer/DooScreen.iss` using free, open-source **Inno Setup** to handle:
1. Clean install (per-user or `Program Files`), **Desktop shortcut**, **Start Menu shortcut**, and **Windows Settings → Apps uninstaller**.
2. **Automatic Virtual Display Driver (`MttVDD`) setup:**
   - Check first whether a compatible `MttVDD` adapter is already installed.
   - If missing, offer a single clear checkbox during setup that downloads from the official `VirtualDrivers/Virtual-Display-Driver` release with **pinned SHA-256 verification** + **`Authenticode` signature check** (or optional offline bundle after verifying MIT redistribution terms).
   - Install via Microsoft-signed `devcon.exe` with **one explicit Windows UAC `Yes` prompt**.
   - Automatically copy universal presets from `driver/integration/vdd_settings.dooscreen.xml` (16:9, 18:9, 19:9, 19.5:9, 20:9, 20.5:9, 21:9, and 16:10 tablets) to `C:\VirtualDisplayDriver\vdd_settings.xml`.
   - **Never:** disable Secure Boot, enable `testsigning`, inject root certificates, or install silently without consent.

---

## Phase 3 — Beginner-Proof Phone App Delivery
- **Zero-cost open-source option:** Bundle the slim signed **`DooScreen-release.apk` (`0.88 MB`)** inside `DooScreen-Setup.exe`. First-Run Wizard provides:
  - An official GitHub Release link / **QR code** (scan with phone camera → download → install).
  - Optional 1-click **`Install via USB`** (only if ADB is enabled).
- **Best long-term option (zero "Unknown sources" prompt):** Publish on **Google Play Store** or **F-Droid**, then display the store QR code directly in the First-Run Wizard.

---

## Phase 4 — 3-Step Visual First-Run Wizard (First Launch Only)
Show 3 simple cards only on first run (with *Skip / Don't show again*):
1. **Display Driver:** Auto green check (`Ready`) or one **`Install driver`** button.
2. **Phone App:** QR code / release link + **`Copy APK`** helper.
3. **Connect:** Visual illustration — *Plug in USB cable → Open DooScreen on phone → Turn on USB tethering → Done.*

---

## Phase 5 — Public Open-Source Hygiene & GitHub Actions CI
- Write clean **Hindi + English `README.md`** with screenshots and troubleshooting.
- Add **GitHub Actions workflow** triggered on version tags (e.g. `v1.0.0`) to build and publish:
  - `DooScreen-Setup.exe` (self-contained + Inno Setup)
  - Signed `DooScreen-release.apk` (via **GitHub Secrets** — never commit the local keystore!)
  - `SHA256SUMS.txt`
- **Security & License Checklist before any GitHub push:**
  - Verify `LICENSE` and `driver/LICENSE_REVIEW.md` (`MttVDD` MIT attribution; prefer official download over committing third-party binaries).
  - Confirm **no** private signing keystore, `keystore.secret`, logs, unmasked ADB serials, or `artifacts/` binaries are committed to git.
  - Keep `.gitignore` covering `%LOCALAPPDATA%\DooScreenTools\signing\` (already outside repo), `local.properties`, `bin/`, `obj/`, `build/`.

---

## Honest Long-Term Milestone (Zero-Tap USB, No `USB Tethering` Toggle)
- When funding / community sponsorship makes it possible, obtain an **EV Code Signing Certificate + Microsoft Partner Center WHCP Attestation** to sign:
  1. First-party **IddCx** virtual display driver (replacing third-party `MttVDD`).
  2. **`driver/integration/dooscreen_aoa_winusb.inf`** — activates the **already-implemented `AOA 2.0` (`UsbAccessory` + `WinUSB`)** code so users get true zero-tap, zero-Developer-Mode, zero-USB-Tethering plug-and-play.
- **Note:** Do NOT use `daynix/UsbDk 1.0.22` on Windows 11 24H2 / Build `26300` due to confirmed boot-loop / USB-lockout reports.

---

## Current Ready Baseline (As of 2026-12-27)
- Windows Host portable build: `3.6 MB` (`0` warnings, `0` errors, `17/17` xUnit tests pass, `0.23%` CPU live streaming @ `1070×480@60Hz, 3.50 Mbps`).
- Android signed Release APK: `0.88 MB` (R8 shrunk, v2 verified via `apksigner`, live verified on `vivo I2404` Android 16).
- Portable ZIP package: `artifacts/DooScreen-Portable.zip` (`2.21 MB`).
- Live verified transports: **Zero-Developer-Mode USB Tethering (`RNDIS`, `7 ms` connect)** + **ADB USB reverse loopback**.
- Built & standing by: **AOA 2.0 (`AoaWinUsbTransport.cs` + `accessory_filter.xml` + `dooscreen_aoa_winusb.inf`)**.
- Static Offline & Privacy Audit: **PASS**.
