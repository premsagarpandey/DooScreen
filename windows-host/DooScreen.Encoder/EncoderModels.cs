namespace DooScreen.Encoder;

public sealed record EncoderCapabilityInfo(
    string FriendlyName,
    bool IsHardwareAccelerated,
    bool IsIntelQuickSync,
    bool IsAsyncMft,
    Guid Clsid);

public sealed record EncodedVideoPacket(
    int Width,
    int Height,
    long TimestampUs,
    bool IsKeyframe,
    bool HasCodecConfig,
    byte[] AnnexBData,
    double EncodeLatencyMs);

public static class AnnexBParser
{
    /// <summary>
    /// Scans an H.264 Annex-B byte buffer for NAL unit types (1=non-IDR slice, 5=IDR, 7=SPS, 8=PPS).
    /// Marks HasCodecConfig true ONLY when SPS/PPS are present WITHOUT a VCL video slice (1 or 5),
    /// because Android MediaCodec expects BUFFER_FLAG_CODEC_CONFIG strictly on standalone config buffers.
    /// </summary>
    public static (bool IsKeyframe, bool HasCodecConfig) InspectNalUnits(ReadOnlySpan<byte> data)
    {
        bool isIdr = false;
        bool hasNonIdrSlice = false;
        bool hasSpsOrPps = false;

        int i = 0;
        while (i + 3 < data.Length)
        {
            int startCodeLen = 0;
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1)
                startCodeLen = 3;
            else if (i + 4 < data.Length && data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 0 && data[i + 3] == 1)
                startCodeLen = 4;

            if (startCodeLen > 0)
            {
                int nalIdx = i + startCodeLen;
                if (nalIdx < data.Length)
                {
                    int nalType = data[nalIdx] & 0x1F;
                    if (nalType == 5) isIdr = true;
                    else if (nalType == 1) hasNonIdrSlice = true;
                    else if (nalType == 7 || nalType == 8) hasSpsOrPps = true;
                }
                i = nalIdx + 1;
            }
            else
            {
                i++;
            }
        }

        bool hasSlice = isIdr || hasNonIdrSlice;
        return (isIdr, hasSpsOrPps && !hasSlice);
    }
}
