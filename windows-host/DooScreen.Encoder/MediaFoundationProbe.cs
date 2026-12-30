using System.Runtime.InteropServices;
using DooScreen.Core.Services;
using Vortice.MediaFoundation;

namespace DooScreen.Encoder;

/// <summary>
/// Queries real Windows Media Foundation H.264 encoder MFTs (hardware Quick Sync + software fallback).
/// </summary>
public static class MediaFoundationProbe
{
    private static readonly object InitLock = new();
    private static bool _mfStarted;

    public static void EnsureInitialized()
    {
        lock (InitLock)
        {
            if (_mfStarted) return;
            MediaFactory.MFStartup(true);
            _mfStarted = true;
        }
    }

    public static IReadOnlyList<EncoderCapabilityInfo> EnumerateH264Encoders(OfflineLogger? logger = null)
    {
        var results = new List<EncoderCapabilityInfo>();
        try
        {
            EnsureInitialized();
            var outputType = new RegisterTypeInfo
            {
                GuidMajorType = MediaTypeGuids.Video,
                GuidSubtype = VideoFormatGuids.H264
            };

            // Enumerate hardware MFTs (Intel Quick Sync Video, NVENC, AMF) first, then sync/software MFTs.
            EnumerateBucket(outputType, (uint)(EnumFlag.EnumFlagHardware | EnumFlag.EnumFlagAsyncmft | EnumFlag.EnumFlagSortandfilter), isHardware: true, isAsync: true, results);
            EnumerateBucket(outputType, (uint)(EnumFlag.EnumFlagSyncmft | EnumFlag.EnumFlagSortandfilter), isHardware: false, isAsync: false, results);

            logger?.Info("Encoder", $"Found {results.Count} Media Foundation H.264 encoder(s): " +
                string.Join(", ", results.Select(r => $"{r.FriendlyName} [{(r.IsHardwareAccelerated ? "HW" : "SW")}]")));
        }
        catch (Exception ex)
        {
            logger?.Warning("Encoder", $"Media Foundation H.264 probe failed: {ex.Message}");
        }
        return results;
    }

    private static void EnumerateBucket(
        RegisterTypeInfo outputType,
        uint flags,
        bool isHardware,
        bool isAsync,
        List<EncoderCapabilityInfo> destination)
    {
        try
        {
            var activates = MediaFactory.MFTEnumEx(
                TransformCategoryGuids.VideoEncoder,
                flags,
                null,
                outputType);

            foreach (var act in activates)
            {
                try
                {
                    string name = act.GetString(TransformAttributeKeys.MftFriendlyNameAttribute) ?? "Unknown H.264 MFT";
                    Guid clsid = Guid.Empty;
                    try { clsid = act.GetGUID(TransformAttributeKeys.MftTransformClsidAttribute); } catch { }

                    bool isQsv = name.Contains("Intel", StringComparison.OrdinalIgnoreCase) ||
                                 name.Contains("Quick Sync", StringComparison.OrdinalIgnoreCase) ||
                                 name.Contains("QSV", StringComparison.OrdinalIgnoreCase);

                    if (!destination.Any(d => string.Equals(d.FriendlyName, name, StringComparison.OrdinalIgnoreCase)))
                        destination.Add(new EncoderCapabilityInfo(name, isHardware, isQsv, isAsync, clsid));
                }
                finally
                {
                    act.Dispose();
                }
            }
        }
        catch (COMException)
        {
            // No MFTs in this category on the system.
        }
    }
}
