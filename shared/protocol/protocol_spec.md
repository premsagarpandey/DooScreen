# DooScreen Transport Protocol Specification (`DSTP/1`)

- **Protocol Identifier**: `DSTP`
- **Magic Header**: `0x44 0x53 0x54 0x50` (ASCII `"DSTP"`)
- **Current Version**: `1` (`0x01`)
- **Byte Order**: Big-Endian (Network Byte Order) for all multi-byte header integers.
- **Payload Encoding**:
  - Control/JSON messages: UTF-8 JSON (strictly bounded).
  - `VIDEO_FRAME` (binary hot path): compact binary sub-header + H.264 Annex-B access unit (SPS/PPS/IDR/P-slice) with zero Base64 overhead.
- **Transport**: Physical USB only via ADB (`adb -s <serial> reverse tcp:<port> tcp:<port>` loopback-only tunnel, with optional `adb forward tcp:<port> localabstract:dooscreen` support). Host socket binds strictly to `127.0.0.1` — never `0.0.0.0` or any LAN/Wi-Fi interface. Android client strictly rejects any target address other than `127.0.0.1`.

## Frame Header (28 bytes fixed)

| Offset | Size (bytes) | Field | Description |
|---:|---:|---|---|
| 0 | 4 | `Magic` | ASCII `"DSTP"` (`0x44, 0x53, 0x54, 0x50`) |
| 4 | 1 | `Version` | Protocol version (`1`) |
| 5 | 1 | `MessageType` | Enum byte (`0x01`–`0x0E`, see `message_types.json`) |
| 6 | 2 | `Flags` | Bitmask (`0x0001` = Keyframe/IDR, `0x0002` = CodecConfig/SPS+PPS, `0x0004` = EndOfStream, `0x0008` = RequiresAck) |
| 8 | 4 | `SessionId` | Unsigned 32-bit random session identifier assigned during handshake (`0` permitted only on `HELLO`) |
| 12 | 4 | `SequenceNumber` | Monotonic unsigned 32-bit per-direction sequence number |
| 16 | 8 | `TimestampUs` | Signed 64-bit monotonic timestamp in microseconds (capture/origin time) |
| 24 | 4 | `PayloadLength` | Exact length of payload following header in bytes |

## Validation & Security Limits

Receivers **must** reject and terminate the session immediately if any check fails:
1. `Magic != "DSTP"` → protocol error.
2. `Version != 1` → version mismatch (`ERROR` + close).
3. `MessageType` unknown → protocol error.
4. `PayloadLength > MaxPayloadSize`:
   - Control JSON messages: `65_536` bytes (64 KiB) max.
   - `VIDEO_FRAME` messages: `4_194_304` bytes (4 MiB) max.
   - `PING` / `PONG`: `256` bytes max.
5. **Stale session check**: After `HELLO` completes, any frame whose `SessionId != activeSessionId` is dropped or closes the session.
6. **Bounded allocation**: Payload buffer is allocated only after `PayloadLength` passes validation against the message-type cap. No unbounded `MemoryStream` growth.
7. **Frame ordering**: Receivers track `lastVideoSequence`; out-of-order video frames are discarded rather than buffered indefinitely. Bounded decode queue drops stale non-keyframes under backpressure and requests an IDR recovery frame if needed.

## `VIDEO_FRAME` Binary Payload Layout

| Offset | Size (bytes) | Field | Description |
|---:|---:|---|---|
| 0 | 2 | `FrameWidth` | Encoded frame width in pixels |
| 2 | 2 | `FrameHeight` | Encoded frame height in pixels |
| 4 | 4 | `FrameFlags` | Reserved / duplicate flags (`0x01` = IDR, `0x02` = SPS/PPS config) |
| 8 | `N` | `AnnexBData` | Raw H.264 Annex-B byte stream (`00 00 00 01 ...`) |

## Message Catalog

| Code | Name | Direction | Payload |
|---:|---|---|---|
| `0x01` | `HELLO` | Both | JSON: `{ clientRole, appVersion, protocolVersion, nonce }` |
| `0x02` | `DEVICE_INFO` | Both | JSON: `{ deviceName, manufacturer, model, osVersion, architecture, usbMode, screenWidth, screenHeight, refreshRateHz, densityDpi, hardwareCodecs }` |
| `0x03` | `AUTH_STATUS` | Host→Client | JSON: `{ authorized, usbSerialMasked, reason }` |
| `0x04` | `CAPABILITIES` | Both | JSON: `{ maxWidth, maxHeight, maxFps, supportedCodecs, supportsTouchInput, supportsKeyboardInput, supportsRotation }` |
| `0x05` | `START_DISPLAY` | Both | JSON: `{ requestedWidth, requestedHeight, requestedFps, bitrateBps, profile, scaleMode }` |
| `0x06` | `STOP_DISPLAY` | Both | JSON: `{ reason }` |
| `0x07` | `DISPLAY_CONFIG` | Host→Client | JSON: `{ monitorDeviceName, width, height, refreshRateHz, dpiScale, virtualDisplayActive, driverName }` |
| `0x08` | `VIDEO_CONFIG` | Host→Client | JSON: `{ codec, width, height, fps, bitrateBps, encoderName, isHardwareAccelerated, colorFormat, profile }` |
| `0x09` | `VIDEO_FRAME` | Host→Client | Binary `VIDEO_FRAME` payload (H.264 Annex-B) |
| `0x0A` | `INPUT_EVENT` | Client→Host | JSON: `{ inputType, normalizedX, normalizedY, button, wheelDelta, keyCode, modifiers, pressure }` |
| `0x0B` | `PING` | Both | JSON or empty: `{ echoTimestampUs }` |
| `0x0C` | `PONG` | Both | JSON or empty: `{ echoTimestampUs }` |
| `0x0D` | `ERROR` | Both | JSON: `{ code, message, fatal }` |
| `0x0E` | `DISCONNECT` | Both | JSON: `{ reason }` |

## Session Lifecycle

1. Physical USB cable connected → Windows detects authorized ADB device.
2. Host configures USB-only tunnel (`adb -s <serial> reverse tcp:<port> tcp:<port>`) and listens strictly on `127.0.0.1:<port>`.
3. Android client connects to `127.0.0.1:<port>` (or accepts on loopback/USB tunnel).
4. Both exchange `HELLO`, `DEVICE_INFO`, `AUTH_STATUS`, and `CAPABILITIES`. Host assigns `SessionId`.
5. Host verifies an **independent virtual extended display** is active (never primary laptop display!).
6. Host sends `DISPLAY_CONFIG`, `VIDEO_CONFIG`, then `START_DISPLAY`.
7. Host streams `VIDEO_FRAME` (SPS/PPS config + IDR keyframe first, then P-frames).
8. Optional `INPUT_EVENT` flows Client→Host only if user explicitly enabled input forwarding on Host.
9. `PING`/`PONG` heartbeat runs every 2 seconds; 6-second timeout triggers safe teardown and reconnection attempt.
10. Either side sends `DISCONNECT` on manual stop/exit, disposes encoder/decoder/display session, and removes tunnel.
