# Windows Virtual Display Driver Setup Guide

## Why a Driver Is Required

Windows cannot create an independent extended monitor (one that appears in **Settings → System → Display** with **Extend these displays**) using ordinary application windows alone. A real **Indirect Display Driver (IDD)** built on Microsoft's **IddCx** framework is required.

DooScreen **never**:
- disables Secure Boot,
- enables Windows Test Signing mode,
- silently installs drivers,
- silently imports certificates into Trusted Root / Trusted Publishers, or
- substitutes screen mirroring of your primary laptop monitor.

## Current Options (See Also [../driver/LICENSE_REVIEW.md](../driver/LICENSE_REVIEW.md))

### Option A — User-Approved External Open-Source Driver: `VirtualDrivers/Virtual-Display-Driver` (MIT)

DooScreen includes a real adapter (`MttVddProvider`) that detects and communicates with `VirtualDrivers/Virtual-Display-Driver` via its named pipe (`\\.\pipe\MTTVirtualDisplayPipe`) and XML settings preset (`driver/integration/vdd_settings.dooscreen.xml`).

To review and install manually (requires your explicit administrator approval):
1. Review the upstream project and releases: `https://github.com/VirtualDrivers/Virtual-Display-Driver`
2. Inspect the downloaded `.cat` signature **before** approving installation:
   ```powershell
   Get-AuthenticodeSignature path\to\mttvdd.cat | Format-List Status, SignerCertificate, StatusMessage
   ```
3. You may run the guided interactive helper script (it prints what it checks and asks explicit confirmation before invoking `winget` or copying settings):
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\install-vdd-guided.ps1
   ```
4. Configure Windows Display Settings:
   - Press **Win + P** → choose **Extend**.
   - Open **Settings → System → Display** and verify the new virtual monitor appears independently alongside your laptop screen.
   - Drag the virtual monitor left/right to match where you place your phone on your desk.
5. Open DooScreen Host → click **Refresh** → Driver Status will change to **Ready** and Virtual Monitor Status to **Extended (Active)**.

> **Important Signing Disclosure**: Open-source drivers signed via third-party CAs (such as SignPath Foundation) rather than Microsoft Partner Center Hardware Attestation Signing may trigger Windows signature trust prompts or fail to load on strict Windows 11 policies without explicit trust. Never disable Secure Boot or enable permanent test-signing.

### Option B — Future First-Party Microsoft Attestation-Signed DooScreen IDD

See [../driver/integration/IDDCX_INTEGRATION_SPEC.md](../driver/integration/IDDCX_INTEGRATION_SPEC.md) for the exact engineering roadmap using Visual Studio + WDK + EV Code Signing Cert + Microsoft Partner Center Attestation Signing.

## Removing the External Driver

If you installed `VirtualDrivers/Virtual-Display-Driver` via `winget`:
```powershell
winget uninstall --id VirtualDrivers.Virtual-Display-Driver
```
Or remove it cleanly via Windows **Device Manager → Display adapters → Virtual Display Driver → Uninstall device** (check "Delete the driver software for this device" if desired).
