namespace DooScreen.Core.Protocol;

public static class ProtocolConstants
{
    public const byte Magic0 = (byte)'D';
    public const byte Magic1 = (byte)'S';
    public const byte Magic2 = (byte)'T';
    public const byte Magic3 = (byte)'P';

    public const byte Version = 2;
    public const int HeaderSizeBytes = 28;
    public const int VideoSubHeaderSizeBytes = 8;
    public const int DefaultLoopbackPort = 27183;
    public const int DefaultUsbTetherPort = 27184;

    public const int MaxControlPayloadBytes = 65_536;
    public const int MaxVideoPayloadBytes = 4_194_304;
    public const int MaxPingPayloadBytes = 256;

    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromSeconds(7);
}

public enum MessageType : byte
{
    Hello = 0x01,
    DeviceInfo = 0x02,
    AuthStatus = 0x03,
    Capabilities = 0x04,
    StartDisplay = 0x05,
    StopDisplay = 0x06,
    DisplayConfig = 0x07,
    VideoConfig = 0x08,
    VideoFrame = 0x09,
    InputEvent = 0x0A,
    Ping = 0x0B,
    Pong = 0x0C,
    Error = 0x0D,
    Disconnect = 0x0E,
    RequestKeyframe = 0x0F,
    PairProof = 0x10,
    PairConfirm = 0x11,
    PairCommit = 0x12
}

[Flags]
public enum FrameFlags : ushort
{
    None = 0x0000,
    Keyframe = 0x0001,
    CodecConfig = 0x0002,
    EndOfStream = 0x0004,
    RequiresAck = 0x0008,
    Encrypted = 0x0010
}
