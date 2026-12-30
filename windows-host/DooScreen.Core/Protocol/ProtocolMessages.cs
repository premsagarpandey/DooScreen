using System.Text.Json.Serialization;

namespace DooScreen.Core.Protocol;

public sealed record ProtocolFrame(
    byte Version,
    MessageType Type,
    FrameFlags Flags,
    uint SessionId,
    uint SequenceNumber,
    long TimestampUs,
    byte[] Payload);

public sealed record HelloMessage(
    [property: JsonPropertyName("clientRole")] string ClientRole,
    [property: JsonPropertyName("appVersion")] string AppVersion,
    [property: JsonPropertyName("protocolVersion")] int ProtocolVersion,
    [property: JsonPropertyName("nonce")] string Nonce,
    [property: JsonPropertyName("ephemeralPubKeySpkiB64")] string EphemeralPubKeySpkiB64 = "",
    [property: JsonPropertyName("randomNonceB64")] string RandomNonceB64 = "",
    [property: JsonPropertyName("deviceId")] string DeviceId = "",
    [property: JsonPropertyName("deviceLabel")] string DeviceLabel = "");

public sealed record PairProofMessage(
    [property: JsonPropertyName("proofHex")] string ProofHex);

public sealed record PairConfirmMessage(
    [property: JsonPropertyName("accepted")] bool Accepted);

public sealed record PairCommitMessage(
    [property: JsonPropertyName("pairingKeyB64")] string PairingKeyB64);

public sealed record DeviceInfoMessage(
    [property: JsonPropertyName("deviceName")] string DeviceName,
    [property: JsonPropertyName("manufacturer")] string Manufacturer,
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("osVersion")] string OsVersion,
    [property: JsonPropertyName("architecture")] string Architecture,
    [property: JsonPropertyName("usbMode")] string UsbMode,
    [property: JsonPropertyName("screenWidth")] int ScreenWidth,
    [property: JsonPropertyName("screenHeight")] int ScreenHeight,
    [property: JsonPropertyName("refreshRateHz")] double RefreshRateHz,
    [property: JsonPropertyName("densityDpi")] int DensityDpi,
    [property: JsonPropertyName("hardwareCodecs")] string[] HardwareCodecs);

public sealed record AuthStatusMessage(
    [property: JsonPropertyName("authorized")] bool Authorized,
    [property: JsonPropertyName("usbSerialMasked")] string UsbSerialMasked,
    [property: JsonPropertyName("reason")] string Reason);

public sealed record CapabilitiesMessage(
    [property: JsonPropertyName("maxWidth")] int MaxWidth,
    [property: JsonPropertyName("maxHeight")] int MaxHeight,
    [property: JsonPropertyName("maxFps")] int MaxFps,
    [property: JsonPropertyName("supportedCodecs")] string[] SupportedCodecs,
    [property: JsonPropertyName("supportsTouchInput")] bool SupportsTouchInput,
    [property: JsonPropertyName("supportsKeyboardInput")] bool SupportsKeyboardInput,
    [property: JsonPropertyName("supportsRotation")] bool SupportsRotation);

public sealed record StartDisplayMessage(
    [property: JsonPropertyName("requestedWidth")] int RequestedWidth,
    [property: JsonPropertyName("requestedHeight")] int RequestedHeight,
    [property: JsonPropertyName("requestedFps")] int RequestedFps,
    [property: JsonPropertyName("bitrateBps")] int BitrateBps,
    [property: JsonPropertyName("profile")] string Profile,
    [property: JsonPropertyName("scaleMode")] string ScaleMode,
    [property: JsonPropertyName("immersiveFullScreen")] bool ImmersiveFullScreen = true,
    [property: JsonPropertyName("orientation")] string Orientation = "Auto");

public sealed record StopDisplayMessage(
    [property: JsonPropertyName("reason")] string Reason);

public sealed record DisplayConfigMessage(
    [property: JsonPropertyName("monitorDeviceName")] string MonitorDeviceName,
    [property: JsonPropertyName("width")] int Width,
    [property: JsonPropertyName("height")] int Height,
    [property: JsonPropertyName("refreshRateHz")] int RefreshRateHz,
    [property: JsonPropertyName("dpiScale")] double DpiScale,
    [property: JsonPropertyName("virtualDisplayActive")] bool VirtualDisplayActive,
    [property: JsonPropertyName("driverName")] string DriverName);

public sealed record VideoConfigMessage(
    [property: JsonPropertyName("codec")] string Codec,
    [property: JsonPropertyName("width")] int Width,
    [property: JsonPropertyName("height")] int Height,
    [property: JsonPropertyName("fps")] int Fps,
    [property: JsonPropertyName("bitrateBps")] int BitrateBps,
    [property: JsonPropertyName("encoderName")] string EncoderName,
    [property: JsonPropertyName("isHardwareAccelerated")] bool IsHardwareAccelerated,
    [property: JsonPropertyName("colorFormat")] string ColorFormat,
    [property: JsonPropertyName("profile")] string Profile);

public sealed record VideoFramePayload(
    int Width,
    int Height,
    uint FrameFlags,
    byte[] AnnexBData);

public sealed record InputEventMessage(
    [property: JsonPropertyName("inputType")] string InputType,
    [property: JsonPropertyName("normalizedX")] double NormalizedX,
    [property: JsonPropertyName("normalizedY")] double NormalizedY,
    [property: JsonPropertyName("button")] int Button,
    [property: JsonPropertyName("wheelDelta")] int WheelDelta,
    [property: JsonPropertyName("keyCode")] int KeyCode,
    [property: JsonPropertyName("modifiers")] int Modifiers,
    [property: JsonPropertyName("pressure")] double Pressure);

public sealed record PingPongMessage(
    [property: JsonPropertyName("echoTimestampUs")] long EchoTimestampUs);

public sealed record ErrorMessage(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("fatal")] bool Fatal);

public sealed record DisconnectMessage(
    [property: JsonPropertyName("reason")] string Reason);
