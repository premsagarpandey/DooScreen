# DooScreen — IddCx Virtual Display Driver Integration Specification

## Architecture Role

DooScreen separates virtual monitor management from capture, encoding, USB transport, and UI via `IVirtualDisplayProvider`:

```
DooScreen.Host
    └── IVirtualDisplayProvider (DooScreen.DisplayDriver)
            ├── MttVddProvider            (external user-approved VirtualDrivers/Virtual-Display-Driver via named pipe)
            ├── ExternalDriverDetector    (read-only detection for Parsec VDD, SudoVDA, IddSampleDriver, custom IDD)
            └── WindowsCcdDisplayManager  (Win32 CCD QueryDisplayConfig / SetDisplayConfig / EnumDisplayDevices)
```

## Critical Invariant: No Silent Mirroring

Before `ScreenCaptureSession` may capture a single frame, `DisplayTargetValidator` verifies:
1. At least **two** active display outputs exist in Windows (`QueryDisplayConfig` / `EnumDisplayDevices`).
2. The target output is **NOT** the primary display (`(StateFlags & DISPLAY_DEVICE_PRIMARY_DEVICE) == 0`).
3. The target output belongs to a **virtual/indirect display adapter** (or an explicitly user-selected non-primary display in Diagnostics override mode).
4. Its desktop bounds do not overlap the primary monitor's origin (confirming **Extend** mode, not **Duplicate/Clone** mode).

If any check fails, streaming is **blocked** and the UI reports the exact missing prerequisite.

## External Provider: `VirtualDrivers/Virtual-Display-Driver` (MttVDD)

- **Repository**: `https://github.com/VirtualDrivers/Virtual-Display-Driver` (MIT License)
- **Control Pipe**: `\\.\pipe\MTTVirtualDisplayPipe` (UTF-8/text command interface)
- **Config File**: `C:\VirtualDisplayDriver\vdd_settings.xml`
- **Supported Commands used by `MttVddProvider`** (only when pipe exists and responds to `PING`):
  - `PING` — verify driver service/control pipe liveness.
  - `SETDISPLAYCOUNT <n>` — set active virtual monitor count (e.g., `1` when starting, `0` when stopping if supported).
  - `RELOAD_DRIVER` — request configuration reload after explicit user approval to write `vdd_settings.xml`.
- **Sample Preset**: See `vdd_settings.dooscreen.xml` (1280×720@30/60, 1600×900@30/60, 1920×1080@30/60, 2408×1080@60 for iQOO Z10x native aspect ratio).

## Future First-Party Signed DooScreen IDD Path

To ship a self-contained, zero-third-party-install DooScreen driver in a future release:
1. Install Visual Studio 2022 + Windows 11 SDK + matching WDK.
2. Fork Microsoft's MS-PL `Windows-driver-samples/video/IndirectDisplay/IddSampleDriver` (retaining MS-PL copyright & license notices).
3. Replace sample hardware ID (`ROOT\IddSampleDriver`) with a unique DooScreen ID (`ROOT\DooScreenIdd`).
4. Add a hardened named pipe (`\\.\pipe\DooScreenIddControl`) restricted via SDDL ACL to `SYSTEM` and authenticated local interactive user (no `Everyone` write access).
5. Support dynamic `IddCxMonitorArrival` / `IddCxMonitorDeparture`, EDID synthesis matching the connected Android phone's aspect ratio (e.g., 2408×1080 for iQOO Z10x), and swap-chain handoff to D3D11/Media Foundation.
6. Obtain an EV Code Signing Certificate and enroll in Microsoft Partner Center Hardware Developer Program.
7. Package `.inf`, `.cat`, `.dll` into a `.cab` and submit for **Microsoft Attestation Signing** (WHCP). Verify signature chains to Microsoft root with `signtool verify /kp` and `Get-AuthenticodeSignature`.
8. Install exclusively through an explicit UAC-prompted installer step using `pnputil /add-driver ... /install` — never silently.
