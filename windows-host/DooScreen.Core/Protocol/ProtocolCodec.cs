using System.Buffers.Binary;
using System.Text.Json;

namespace DooScreen.Core.Protocol;

public sealed class ProtocolViolationException : Exception
{
    public string Code { get; }
    public ProtocolViolationException(string code, string message) : base(message) => Code = code;
}

public static class ProtocolCodec
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = false,
        WriteIndented = false
    };

    public static int GetMaxPayloadLength(MessageType type) => type switch
    {
        MessageType.VideoFrame => ProtocolConstants.MaxVideoPayloadBytes,
        MessageType.Ping or MessageType.Pong or MessageType.RequestKeyframe => ProtocolConstants.MaxPingPayloadBytes,
        MessageType.Hello
            or MessageType.DeviceInfo
            or MessageType.AuthStatus
            or MessageType.Capabilities
            or MessageType.StartDisplay
            or MessageType.StopDisplay
            or MessageType.DisplayConfig
            or MessageType.VideoConfig
            or MessageType.InputEvent
            or MessageType.Error
            or MessageType.Disconnect
            or MessageType.PairProof
            or MessageType.PairConfirm
            or MessageType.PairCommit => ProtocolConstants.MaxControlPayloadBytes,
        _ => throw new ProtocolViolationException("UNKNOWN_TYPE", $"Unknown DSTP message type 0x{(byte)type:X2}.")
    };

    public static void WriteHeader(Span<byte> destination, MessageType type, FrameFlags flags, uint sessionId, uint sequenceNumber, long timestampUs, int payloadLength)
    {
        if (destination.Length < ProtocolConstants.HeaderSizeBytes)
            throw new ArgumentException("Destination buffer is smaller than header size.", nameof(destination));

        int maxPayload = GetMaxPayloadLength(type);
        if (payloadLength < 0 || payloadLength > maxPayload)
            throw new ProtocolViolationException("PAYLOAD_TOO_LARGE", $"Payload length {payloadLength} exceeds cap {maxPayload} for {type}.");

        destination[0] = ProtocolConstants.Magic0;
        destination[1] = ProtocolConstants.Magic1;
        destination[2] = ProtocolConstants.Magic2;
        destination[3] = ProtocolConstants.Magic3;
        destination[4] = ProtocolConstants.Version;
        destination[5] = (byte)type;
        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(6, 2), (ushort)flags);
        BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(8, 4), sessionId);
        BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(12, 4), sequenceNumber);
        BinaryPrimitives.WriteInt64BigEndian(destination.Slice(16, 8), timestampUs);
        BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(24, 4), (uint)payloadLength);
    }

    public static byte[] EncodeFrame(MessageType type, FrameFlags flags, uint sessionId, uint sequenceNumber, long timestampUs, ReadOnlySpan<byte> payload, DstpSessionCrypto? crypto = null)
    {
        if (crypto is null)
        {
            var buffer = new byte[ProtocolConstants.HeaderSizeBytes + payload.Length];
            WriteHeader(buffer, type, flags, sessionId, sequenceNumber, timestampUs, payload.Length);
            payload.CopyTo(buffer.AsSpan(ProtocolConstants.HeaderSizeBytes));
            return buffer;
        }

        int wireLen = payload.Length + DstpSessionCrypto.OverheadBytes;
        var encBuffer = new byte[ProtocolConstants.HeaderSizeBytes + wireLen];
        WriteHeader(encBuffer, type, flags | FrameFlags.Encrypted, sessionId, sequenceNumber, timestampUs, wireLen);
        crypto.EncryptInto(
            encBuffer.AsSpan(0, ProtocolConstants.HeaderSizeBytes),
            payload,
            encBuffer.AsSpan(ProtocolConstants.HeaderSizeBytes, wireLen));
        return encBuffer;
    }

    public static byte[] EncodeJson<T>(MessageType type, uint sessionId, uint sequenceNumber, long timestampUs, T value, FrameFlags flags = FrameFlags.None, DstpSessionCrypto? crypto = null)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        return EncodeFrame(type, flags, sessionId, sequenceNumber, timestampUs, json, crypto);
    }

    public static byte[] EncodeVideoFrame(uint sessionId, uint sequenceNumber, long timestampUs, int width, int height, FrameFlags flags, ReadOnlySpan<byte> annexBData, DstpSessionCrypto? crypto = null)
    {
        if (width <= 0 || width > 8192 || height <= 0 || height > 8192)
            throw new ProtocolViolationException("INVALID_DIMENSIONS", $"Invalid video frame dimensions {width}x{height}.");

        int payloadLen = ProtocolConstants.VideoSubHeaderSizeBytes + annexBData.Length;
        if (payloadLen > ProtocolConstants.MaxVideoPayloadBytes)
            throw new ProtocolViolationException("VIDEO_TOO_LARGE", $"Encoded video frame {payloadLen} bytes exceeds {ProtocolConstants.MaxVideoPayloadBytes} cap.");

        if (crypto is null)
        {
            var packet = new byte[ProtocolConstants.HeaderSizeBytes + payloadLen];
            WriteHeader(packet, MessageType.VideoFrame, flags, sessionId, sequenceNumber, timestampUs, payloadLen);
            var sub = packet.AsSpan(ProtocolConstants.HeaderSizeBytes, ProtocolConstants.VideoSubHeaderSizeBytes);
            BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(0, 2), (ushort)width);
            BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(2, 2), (ushort)height);
            BinaryPrimitives.WriteUInt32BigEndian(sub.Slice(4, 4), (uint)flags);
            annexBData.CopyTo(packet.AsSpan(ProtocolConstants.HeaderSizeBytes + ProtocolConstants.VideoSubHeaderSizeBytes));
            return packet;
        }

        // Write plaintext into temporary span or pooled array? Use ArrayPool so zero GC spikes at 60 fps!
        byte[] plain = System.Buffers.ArrayPool<byte>.Shared.Rent(payloadLen);
        try
        {
            var sub = plain.AsSpan(0, ProtocolConstants.VideoSubHeaderSizeBytes);
            BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(0, 2), (ushort)width);
            BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(2, 2), (ushort)height);
            BinaryPrimitives.WriteUInt32BigEndian(sub.Slice(4, 4), (uint)flags);
            annexBData.CopyTo(plain.AsSpan(ProtocolConstants.VideoSubHeaderSizeBytes, annexBData.Length));
            return EncodeFrame(MessageType.VideoFrame, flags, sessionId, sequenceNumber, timestampUs, plain.AsSpan(0, payloadLen), crypto);
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(plain);
        }
    }

    public static T DecodeJson<T>(byte[] payload)
    {
        if (payload.Length > ProtocolConstants.MaxControlPayloadBytes)
            throw new ProtocolViolationException("PAYLOAD_TOO_LARGE", $"Control JSON length {payload.Length} exceeds limit.");

        try
        {
            return JsonSerializer.Deserialize<T>(payload, JsonOptions)
                   ?? throw new ProtocolViolationException("MALFORMED_JSON", $"Failed to deserialize {typeof(T).Name}.");
        }
        catch (JsonException ex)
        {
            throw new ProtocolViolationException("MALFORMED_JSON", $"Invalid JSON for {typeof(T).Name}: {ex.Message}");
        }
    }

    public static VideoFramePayload DecodeVideoFrame(byte[] payload)
    {
        if (payload.Length < ProtocolConstants.VideoSubHeaderSizeBytes)
            throw new ProtocolViolationException("TRUNCATED_VIDEO", "Video payload is shorter than sub-header.");

        ReadOnlySpan<byte> span = payload;
        int width = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(0, 2));
        int height = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(2, 2));
        uint frameFlags = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(4, 4));
        if (width == 0 || width > 8192 || height == 0 || height > 8192)
            throw new ProtocolViolationException("INVALID_DIMENSIONS", $"Received invalid video dimensions {width}x{height}.");

        byte[] data = new byte[payload.Length - ProtocolConstants.VideoSubHeaderSizeBytes];
        Buffer.BlockCopy(payload, ProtocolConstants.VideoSubHeaderSizeBytes, data, 0, data.Length);
        return new VideoFramePayload(width, height, frameFlags, data);
    }

    public static async ValueTask<ProtocolFrame?> ReadFrameAsync(
        Stream stream,
        uint? expectedSessionId,
        CancellationToken cancellationToken,
        DstpSessionCrypto? crypto = null)
    {
        var header = new byte[ProtocolConstants.HeaderSizeBytes];
        bool hasHeader = await ReadExactOrEofAsync(stream, header, cancellationToken).ConfigureAwait(false);
        if (!hasHeader)
            return null;

        if (header[0] != ProtocolConstants.Magic0 ||
            header[1] != ProtocolConstants.Magic1 ||
            header[2] != ProtocolConstants.Magic2 ||
            header[3] != ProtocolConstants.Magic3)
        {
            throw new ProtocolViolationException("BAD_MAGIC", "Invalid DSTP frame magic header.");
        }

        byte version = header[4];
        if (version != ProtocolConstants.Version)
            throw new ProtocolViolationException("BAD_VERSION", $"Unsupported DSTP version {version}; expected {ProtocolConstants.Version}.");

        byte rawType = header[5];
        if (!Enum.IsDefined(typeof(MessageType), rawType))
            throw new ProtocolViolationException("UNKNOWN_TYPE", $"Unknown DSTP message type 0x{rawType:X2}.");

        var type = (MessageType)rawType;
        var flags = (FrameFlags)BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(6, 2));
        uint sessionId = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8, 4));
        uint sequence = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(12, 4));
        long timestampUs = BinaryPrimitives.ReadInt64BigEndian(header.AsSpan(16, 8));
        uint payloadLengthRaw = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(24, 4));

        int maxPayload = GetMaxPayloadLength(type) + (crypto is not null ? DstpSessionCrypto.OverheadBytes : 0);
        if (payloadLengthRaw > maxPayload)
            throw new ProtocolViolationException("PAYLOAD_TOO_LARGE", $"Frame payload {payloadLengthRaw} exceeds max {maxPayload} for {type}.");

        if (expectedSessionId.HasValue && expectedSessionId.Value != 0 && type != MessageType.Hello && sessionId != expectedSessionId.Value)
            throw new ProtocolViolationException("STALE_SESSION", $"Frame session {sessionId} does not match active session {expectedSessionId.Value}.");

        var payload = payloadLengthRaw == 0 ? Array.Empty<byte>() : new byte[payloadLengthRaw];
        if (payload.Length > 0)
        {
            bool complete = await ReadExactAsync(stream, payload, cancellationToken).ConfigureAwait(false);
            if (!complete)
                throw new ProtocolViolationException("TRUNCATED_PAYLOAD", $"Unexpected EOF while reading {payload.Length} bytes for {type}.");
        }

        if (crypto is not null)
        {
            if (!flags.HasFlag(FrameFlags.Encrypted))
                throw new ProtocolViolationException("UNENCRYPTED_FRAME", $"Expected encrypted frame for {type}.");
            payload = crypto.Decrypt(header, payload);
        }

        return new ProtocolFrame(version, type, flags, sessionId, sequence, timestampUs, payload);
    }

    private static async ValueTask<bool> ReadExactOrEofAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int readFirst = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
        if (readFirst == 0)
            return false;

        int offset = readFirst;
        while (offset < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (n == 0)
                throw new ProtocolViolationException("TRUNCATED_HEADER", "Unexpected EOF inside DSTP frame header.");
            offset += n;
        }
        return true;
    }

    private static async ValueTask<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (n == 0)
                return false;
            offset += n;
        }
        return true;
    }

    public static long GetTimestampMicroseconds() =>
        System.Diagnostics.Stopwatch.GetTimestamp() * 1_000_000L / System.Diagnostics.Stopwatch.Frequency;
}
