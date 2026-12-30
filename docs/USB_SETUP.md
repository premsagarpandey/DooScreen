# USB Setup Guide — iQOO Z10x + Samsung Galaxy Book 4

## Prerequisites

1. A **USB-A to USB-C data cable** (not a charge-only cable).
2. **DooScreen Host** installed/running on Windows 11.
3. **DooScreen Client APK** installed on the iQOO Z10x.

## One-Time Android Setup

1. Open **Settings → About phone → Software information**.
2. Tap **Build number** (or Software version on FuntouchOS/OriginOS) 7 times to enable **Developer options**.
3. Open **Settings → System → Developer options**.
4. Enable **USB debugging**. *(Read the security disclosure in [../SECURITY.md](../SECURITY.md) first.)*
5. **Do NOT enable Wireless debugging.** DooScreen is strictly USB-only.
6. Connect the iQOO Z10x to your Samsung Galaxy Book 4 USB-A port using your USB data cable.
7. When prompted **"Allow USB debugging?"**, confirm the RSA fingerprint belongs to your laptop, optionally check "Always allow from this computer", and tap **Allow**.
8. Set USB mode to **File Transfer** or **No data transfer / Charging** (whichever keeps ADB active on your iQOO FuntouchOS/OriginOS build — test both if the device disconnects).

## Everyday Connection

1. Ensure DooScreen Host is running (or in the system tray).
2. Plug the USB cable into both devices.
3. DooScreen detects the authorized device, sets up `adb reverse tcp:27183 tcp:27183`, activates the virtual monitor (when driver is installed), and waits for the Android client (or launches it if "Auto-open app on connect" is enabled).
4. Open **DooScreen** on the phone and tap **Connect** if Android blocks automatic foreground launch.
5. Landscape immersive monitor mode begins automatically once the extended virtual display is active.

## Turning Off USB Debugging After Use

1. Open **Settings → System → Developer options**.
2. Toggle **USB debugging** to **Off**.
3. To revoke trusted host keys: tap **Revoke USB debugging authorizations**.
