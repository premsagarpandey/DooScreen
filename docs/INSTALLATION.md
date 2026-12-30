# DooScreen Installation Guide

## Windows Host (Samsung Galaxy Book 4 / Windows 11 x64)

### Option 1 — Portable Build (from source)
1. Ensure .NET 8 Desktop Runtime (already present on this machine: 8.0.16) or self-contained publish output.
2. Build:
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\build-windows.ps1
   ```
3. Launch `artifacts\windows-host\DooScreen.Host.exe`.
4. Optionally enable **Launch at Windows startup** inside Settings (writes only a standard `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` entry — no admin required).

### Option 2 — Installer (`DooScreen.iss`)
If Inno Setup 6 (`iscc.exe`) is installed, run:
```powershell
iscc windows-host\DooScreen.Installer\DooScreen.iss
```
Uninstalling removes DooScreen Host binaries, shortcuts, and its `HKCU\...\Run` entry. It does **not** touch system display drivers you installed separately unless you explicitly uninstall them.

## Virtual Display Driver
Follow [DRIVER_SETUP.md](DRIVER_SETUP.md). DooScreen does not bundle or silently install any kernel/user-mode driver.

## Android Client (iQOO Z10x / Android 8.0–15+)

### Build Debug APK
```powershell
powershell -ExecutionPolicy Bypass -File scripts\build-android.ps1
```
Output: `artifacts\android\DooScreen-debug.apk`.

### Install via USB (after enabling USB debugging)
```powershell
adb install -r artifacts\android\DooScreen-debug.apk
```

### Release APK
Configure your own local release keystore (never committed to source control) via environment variables `DOOSCREEN_KEYSTORE`, `DOOSCREEN_KEYSTORE_PASSWORD`, `DOOSCREEN_KEY_ALIAS`, `DOOSCREEN_KEY_PASSWORD` and run:
```powershell
android-client\gradlew.bat -p android-client assembleRelease
```

## Uninstalling DooScreen
- **Windows**: Uninstall via **Settings → Apps → Installed apps → DooScreen** (or delete portable folder and remove startup entry in Settings).
- **Android**: Uninstall **DooScreen** from app settings or `adb uninstall com.dooscreen.client`.
- **Optional**: Disable USB debugging and revoke authorizations on your phone (see [USB_SETUP.md](USB_SETUP.md)).
