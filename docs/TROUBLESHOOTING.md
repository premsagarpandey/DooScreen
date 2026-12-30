# DooScreen Troubleshooting Guide

## Device Not Detected
- Confirm you are using a **data cable**, not a charge-only USB cable.
- On the iQOO Z10x, enable **Developer options → USB debugging**.
- Try switching USB mode on the phone between **File Transfer** and **No data transfer / Charging**.
- Check Windows Host Diagnostics → click **Refresh**.
- Inspect ADB directly:
  ```powershell
  %LOCALAPPDATA%\Android\Sdk\platform-tools\adb.exe devices -l
  ```
- If the device shows **`unauthorized`**, unlock the phone and approve the **"Allow USB debugging?"** dialog.
- If the device shows a Wi-Fi IP (`192.168.x.x:5555`), DooScreen **intentionally ignores it**. Disconnect Wireless debugging and connect via physical USB.

## "No Virtual Display Active" / Start Display Disabled
- This is intentional anti-mirror safety: DooScreen refuses to capture your primary laptop monitor.
- Install and enable a legitimate Windows Indirect Display Driver (see [DRIVER_SETUP.md](DRIVER_SETUP.md)).
- Press **Win + P** and choose **Extend** (not Duplicate / PC screen only).
- Open **Settings → System → Display** and verify a second independent display appears.

## Video Stuttering, High Latency, or Drops
- Switch Quality Profile from **High Quality** to **Balanced** (1280×720@30fps) or **Performance**.
- Check **Diagnostics** in Windows Host:
  - Verify Encoder shows **Hardware (Intel Quick Sync)** rather than Software fallback.
  - Note actual USB throughput and dropped frame count.
- Try a rear/direct USB-A port on the laptop (avoid unpowered USB hubs).

## Android App Does Not Auto-Open on USB Plug-In
- Some Android 15 OEM skins (FuntouchOS / OriginOS) restrict background activity launches.
- Tap the **DooScreen** app icon on your phone (or approve the resume notification) and tap **Connect**.

## Black Screen on Phone After Reconnect
- Disconnect and reconnect in DooScreen Host to trigger a fresh SPS/PPS + IDR keyframe.
- Ensure the phone is unlocked and not in a restricted power-saving mode for DooScreen.
- Check Windows Host Diagnostics logs under `%LOCALAPPDATA%\DooScreen\logs\`.

## Resetting ADB Server
```powershell
adb kill-server
adb start-server
```
*(Never use `adb tcpip 5555` — Wireless ADB is unsupported and blocked.)*
