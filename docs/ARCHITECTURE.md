# DooScreen Architecture

## End-to-End Pipeline

```
+----------------------------------------------------------------------+
| WINDOWS HOST (Samsung Galaxy Book 4 — Windows 11, i5-1335U, Iris Xe) |
|                                                                      |
|  [Virtual Display Driver (IddCx)]  <--- MttVddProvider (named pipe)  |
|          | (Windows Extended Monitor, e.g. \\.\DISPLAY2)             |
|          v                                                           |
|  [DisplayTargetValidator]  (CCD QueryDisplayConfig: MUST be          |
|          |                  non-primary + Extend mode, else BLOCK)   |
|          v                                                           |
|  [DxgiVirtualMonitorCapture]  (IDXGIOutput1::DuplicateOutput on      |
|          |                     exact virtual monitor IDXGIOutput)    |
|          v                                                           |
|  [D3D11 VideoProcessorBlt]    (GPU BGRA -> NV12, zero CPU pixel copy)|
|          v                                                           |
|  [MediaFoundationH264Encoder] (Prefer Intel QSV HW MFT; SW fallback) |
|          | (H.264 Annex-B: SPS/PPS + IDR/P-frames + Adaptive Bitrate)|
|          v                                                           |
|  [DSTP/1 Framed Session]  <-->  [TcpListener 127.0.0.1:27183]        |
|                                         |                            |
|  [InputInjector (opt-in)]  <-- INPUT_EVENT  (bounded, consented)     |
+-----------------------------------------|----------------------------+
                                          |
                        adb -s <serial> reverse tcp:27183 tcp:27183
                            (PHYSICAL USB-A to USB-C CABLE ONLY)
                                          |
+-----------------------------------------|----------------------------+
| ANDROID CLIENT (iQOO Z10x — Android 15, USB 2.0 OTG, 2408x1080)     |
|                                         v                            |
|  [UsbSessionClient]  (connects strictly to 127.0.0.1:27183)          |
|          |                                                           |
|          v                                                           |
|  [ProtocolCodec DSTP/1] (validates magic/version/caps/sessionId)     |
|          |                                                           |
|          v                                                           |
|  [Bounded Frame Queue]  (drops stale non-IDR frames under pressure)  |
|          |                                                           |
|          v                                                           |
|  [MediaCodec H.264 HW Decoder] -> [SurfaceView (Immersive Landscape)]|
|          |                                                           |
|  [TouchInputMapper] -> optional INPUT_EVENT back over USB            |
+----------------------------------------------------------------------+
```

## Module Responsibilities

1. **`DooScreen.Core`**: Zero UI/Win32 driver coupling. Protocol codec, strongly typed messages, quality profiles (`Auto`, `Performance`, `Balanced`, `HighQuality`), adaptive bitrate heuristics, settings persistence, structured offline logger, diagnostics snapshot model, and service interfaces.
2. **`DooScreen.Usb`**: Discovers physical Android devices via `adb devices -l`, strictly excludes TCP/Wi-Fi serials, monitors USB arrival/removal via WMI (`Win32_DeviceChangeEvent` / polling fallback), manages `adb reverse` tunnels, hosts loopback-only `TcpListener`, verifies peer loopback address, manages `HELLO` handshake and `PING`/`PONG` heartbeat.
3. **`DooScreen.DisplayDriver`**: Queries Windows display topology using native Win32 CCD (`GetDisplayConfigBufferSizes`, `QueryDisplayConfig`, `SetDisplayConfig`) and `EnumDisplayDevices`. Inspects PnP display adapters & Authenticode signatures. Communicates with an installed external `VirtualDrivers/Virtual-Display-Driver` via `\\.\pipe\MTTVirtualDisplayPipe` without bundling third-party drivers.
4. **`DooScreen.Encoder`**: Captures only the validated virtual monitor via DXGI Desktop Duplication (`Vortice.DXGI` + `Vortice.Direct3D11`). Converts BGRA→NV12 on GPU using `ID3D11VideoProcessor`. Encodes H.264 Annex-B using Windows Media Foundation (`Vortice.MediaFoundation`), enumerating hardware MFTs first (`MFT_ENUM_FLAG_HARDWARE` — picks Intel Quick Sync Video H.264 Encoder on Iris Xe) with clean fallback to Microsoft H.264 Video Encoder MFT (software). Includes bounded async output queue, keyframe-on-demand recovery, and adaptive quality control based on measured USB throughput and queue pressure.
5. **`DooScreen.Input`**: Maps normalized touch coordinates `[0..1]` onto the virtual monitor's virtual desktop rectangle accounting for resolution, letterbox/crop scaling (`Fit` vs `Fill`), rotation, and multi-monitor coordinate scaling (`SendInput` with `MOUSEEVENTF_VIRTUALDESK | MOUSEEVENTF_ABSOLUTE`). Strictly gated behind explicit user opt-in.
6. **`DooScreen.Host`**: WPF (.NET 8) desktop shell using clean MVVM, DI (`Microsoft.Extensions.DependencyInjection`), Light/Dark theme dictionaries, real-time Diagnostics, System Tray (`Shell_NotifyIconW` — no WinForms conflict), and single-instance mutex.
7. **`android-client`**: Kotlin + Jetpack Compose + Material 3 + `SurfaceView` + `MediaCodec` with zero third-party networking/tracking libraries.

## Performance Target Progression (USB 2.0 ~30–40 MB/s practical max)

| Profile | Initial Target | FPS | Target Bitrate | Notes |
|---|---:|---:|---:|---|
| Performance | 1024×576 / 1280×720 | 30 | 2.5 Mbps | Lowest latency & minimal USB load |
| Balanced (Default) | 1280×720 | 30 | 4.5 Mbps | Primary milestone target for USB 2.0 |
| High Quality | 1600×900 / 1920×1080 | 30–60 | 8–12 Mbps | Used only when encoder + USB throughput sustain it |
| Auto | Dynamic | 30–60 | 2–12 Mbps | Adjusts bitrate/FPS dynamically from queue pressure & measured throughput |

Note: At 1280×720@30fps 4.5 Mbps ≈ 0.56 MB/s — well within USB 2.0 practical throughput, leaving wide headroom for bursty IDR keyframes and minimal buffering latency. Real hardware throughput must be measured on the actual iQOO Z10x cable before locking higher profiles.
