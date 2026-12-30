# DooScreen — Roadmap & TODO

## Completed / In Progress (Current Session)
- [x] Environment inspection (Windows 11 Build 26300, i5-1335U, Iris Xe, 16 GB RAM)
- [x] User-scope build toolchain setup (.NET 8.0.428 SDK, JDK 17, Android SDK API 35, Gradle 8.9, ADB 37.0.4)
- [x] IDD driver research & licensing review (`driver/LICENSE_REVIEW.md`)
- [x] `DSTP/1` wire protocol specification (`shared/protocol/`)
- [x] Security, Privacy, Architecture, USB Setup, Driver Setup, Installation, Test Plan, Troubleshooting docs
- [ ] Windows solution (`DooScreen.Core`, `Usb`, `DisplayDriver`, `Encoder`, `Input`, `Host`, `Tests`, `Installer`)
- [ ] Android client (`android-client/` Kotlin + Jetpack Compose + MediaCodec + SurfaceView + unit tests)
- [ ] Build verification, automated tests, offline audit, and runtime launch check

## Next Actions (Requires Physical Hardware / User Approval)
- [ ] User decision: approve installing `VirtualDrivers/Virtual-Display-Driver` (via `scripts/install-vdd-guided.ps1` after inspecting its signature) OR pursue first-party Microsoft Attestation-signed IddCx driver.
- [ ] Connect iQOO Z10x via USB-A to USB-C data cable, enable USB debugging, authorize laptop.
- [ ] Execute physical tests H1–H14 from `docs/TEST_PLAN.md` and record real USB 2.0 throughput, Intel Quick Sync encode latency, MediaCodec decode latency, frame drops, CPU/RAM usage.
- [ ] Tune 1600×900 / 1920×1080 / 60 FPS profiles and iQOO Z10x native 2408×1080 preset based on measured hardware data.
- [ ] Configure local release keystore for signed Android release APK.
- [ ] Add Inno Setup compilation step once `iscc` is installed.
- [ ] Build first-party Microsoft Attestation-signed DooScreen IddCx driver (long-term product release, requires WDK + EV cert + Partner Center).
