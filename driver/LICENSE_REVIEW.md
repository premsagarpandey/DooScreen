# DooScreen — Windows Virtual Display Driver License & Signing Review

> Last verified: 2026-12-27

A genuine extended Windows display (one that appears in Windows Display Settings and supports **Extend these displays**) requires a Windows **Indirect Display Driver (IDD)** built on Microsoft's **IddCx** (Indirect Display Driver Class eXtension, UMDF 2).

DooScreen does **not** silently install unsigned drivers, disable Secure Boot, enable test-signing mode, or bundle third-party proprietary driver binaries.

## Evaluated Options

| Option | Architecture | Source License | Signing Status | Redistribution Rights | DooScreen Decision |
|---|---|---|---|---|---|
| **Microsoft `Windows-driver-samples/video/IndirectDisplay` (`IddSampleDriver`)** | UMDF 2 / IddCx | MS-PL | Unsigned reference source only. Production signing requires Windows Hardware Developer Program (WHCP / Attestation Signing) with an EV Code Signing Certificate. | Source may be modified & redistributed under MS-PL terms with notices preserved. | **Architectural reference** for future first-party signed DooScreen IDD. Cannot load on retail Windows 11 without Microsoft Attestation Signing or Test Signing. |
| **`VirtualDrivers/Virtual-Display-Driver` (MttVDD)** | UMDF 2 / IddCx | MIT (MS sample portions MS-PL) | Releases use SignPath.io / SignPath Foundation Authenticode signing. Note: Windows 11 driver trust enforcement may still require Microsoft Attestation Signing or explicit local trust depending on build/policy. **Always inspect `.cat` signatures with `Get-AuthenticodeSignature` before trusting.** | MIT permits integration/modification with notice; SignPath OSS rules apply to SignPath-signed binaries (do not misrepresent publisher). | **Primary user-approved external provider adapter** (`MttVddProvider`) via `\\.\pipe\MTTVirtualDisplayPipe` & `vdd_settings.xml`. **Not bundled** in DooScreen binaries; user installs explicitly if approved. |
| **`SudoMaker/SudoVDA`** | UMDF 2 / IddCx | MIT / CC0 (MS sample portions MS-PL) | Self-signed (`CN=sudovda@su.mk`), **NOT** Microsoft Attestation signed. Its installer imports a self-signed root cert into Trusted Root & Trusted Publishers. | Permissive source license; self-signed root cert is unacceptable to install silently. | **Detected if already installed**, not bundled, not installed by DooScreen. |
| **Parsec Virtual Display Driver (`parsec-vdd` / `ParsecVDisplay`)** | UMDF 2 / IddCx | **Proprietary** (Parsec Cloud, Inc.); community wrapper `nomi-san/parsec-vdd` is MIT. | Signed by Parsec for Parsec host environments. | **Redistribution of driver binaries is NOT permitted** without written permission from Parsec Cloud, Inc. | **Detected if already installed**, strictly **never bundled or downloaded** by DooScreen. |
| **FOLD / PocketDisplay** | Closed/commercial Android-Windows display utilities | Proprietary | Vendor-managed | Not redistributable. | Not usable as an open/offline driver dependency. |

## Important Technical Reality on Windows 11 Driver Signing

- Standard Authenticode certificates (even commercial OV/EV certs or SignPath Foundation certs) used alone **do not** satisfy Microsoft Kernel/PnP Driver Attestation policies on locked-down retail Windows 11 builds when `PnpLockdown=1` or Secure Boot/HVCI enforces Microsoft-rooted driver catalogs (`.cat`).
- A **first-party production DooScreen IDD** requires:
  1. Visual Studio + Windows Driver Kit (WDK) matching Windows 11 SDK.
  2. Compiling an IddCx UMDF 2 driver based on MS-PL `IndirectDisplay` (with custom DooScreen Hardware ID & named pipe IPC).
  3. An Extended Validation (EV) Code Signing Certificate and registration in the Microsoft Partner Center Hardware Developer Program.
  4. Submitting the driver `.cab` package for **Microsoft Attestation Signing** (returning a Microsoft-signed `.cat` that installs cleanly on retail Windows 11 with Secure Boot enabled and zero test-signing).
- DooScreen **never** claims a driver is Microsoft-signed unless `WinVerifyTrust` / `Get-AuthenticodeSignature` actually verifies the catalog signature on the local system.
