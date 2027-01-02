using System.Diagnostics;
using System.Runtime.InteropServices;
using DooScreen.Core.Services;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace DooScreen.Encoder;

/// <summary>
/// Minimal Windows SDK ICodecAPI COM interop (IID 901db4c7-31ce-41a2-85dc-8fa0bf41b8da)
/// with verified codecapi.h property GUIDs for low-latency H.264 streaming.
/// </summary>
internal static class CodecApiNative
{
    public static readonly Guid IidICodecApi = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");
    public static readonly Guid AVLowLatencyMode = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    public static readonly Guid AVEncCommonRateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    public static readonly Guid AVEncCommonMeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52");
    public static readonly Guid AVEncMPVGOPSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    public static readonly Guid AVEncMPVDefaultBPictureCount = new("8d390aac-dc5c-4200-b57f-814d04babab2");
    public static readonly Guid AVEncVideoForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");
    public static readonly Guid AVEncCommonQualityVsSpeed = new("98332df8-03cd-476b-89fa-3f9e442dec9f");
    public static readonly Guid AVEncCommonMaxBitRate = new("5bc16549-1a5f-4a48-9ec8-d87f357c4b41");
    public static readonly Guid AVEncCommonBufferSize = new("0db96574-b6a4-4c8b-8106-3773de0310cd");
    public const uint H264ProfileBase = 66u;

    [ComImport]
    [Guid("901db4c7-31ce-41a2-85dc-8fa0bf41b8da")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ICodecAPI
    {
        [PreserveSig] int IsSupported([In] ref Guid Api);
        [PreserveSig] int IsModifiable([In] ref Guid Api);
        [PreserveSig] int GetParameterRange([In] ref Guid Api, out object ValueMin, out object ValueMax, out object SteppingDelta);
        [PreserveSig] int GetParameterValues([In] ref Guid Api, out IntPtr Values, out uint ValuesCount);
        [PreserveSig] int GetDefaultValue([In] ref Guid Api, out object Value);
        [PreserveSig] int GetValue([In] ref Guid Api, out object Value);
        [PreserveSig] int SetValue([In] ref Guid Api, [In] ref object Value);
        [PreserveSig] int RegisterForEvent([In] ref Guid Api, IntPtr userData);
        [PreserveSig] int UnregisterForEvent([In] ref Guid Api);
        [PreserveSig] int SetAllDefaults();
        [PreserveSig] int SetValueWithNotify([In] ref Guid Api, [In] ref object Value, out IntPtr ChangedParam, out uint ChangedParamCount);
        [PreserveSig] int SetAllDefaultsWithNotify(out IntPtr ChangedParam, out uint ChangedParamCount);
        [PreserveSig] int GetAllSettings(IntPtr pStream);
        [PreserveSig] int SetAllSettings(IntPtr pStream);
        [PreserveSig] int SetAllSettingsWithNotify(IntPtr pStream, out IntPtr ChangedParam, out uint ChangedParamCount);
    }
}

/// <summary>
/// Windows Media Foundation H.264 encoder wrapper.
/// Prefers Hardware Async MFT (Intel Quick Sync Video H.264 Encoder MFT on Iris Xe)
/// and falls back cleanly to synchronous software H.264 MFT if hardware init fails.
/// Emits raw H.264 Annex-B NAL units.
/// </summary>
public sealed class MediaFoundationH264Encoder : IDisposable
{
    private readonly OfflineLogger _logger;
    private IMFTransform? _transform;
    private IMFMediaEventGenerator? _eventGen;
    private CodecApiNative.ICodecAPI? _codecApi;
    private IMFMediaBuffer? _inputBuffer;
    private IMFSample? _inputSample;
    private int _inputBufferCapacity;
    private IMFMediaBuffer? _outputCallerBuffer;
    private IMFSample? _outputCallerSample;
    private int _outputCallerCapacity;
    private bool _isAsyncMft;
    private bool _pendingOutputProvidedBuffers;
    private int _width;
    private int _height;
    private int _fps;
    private int _bitrateBps;
    private long _frameIndex;
    private bool _disposed;
    private volatile bool _forceKeyframe;
    private long _lastKeyframeTick;

    public string EncoderName { get; private set; } = "Uninitialized";
    public bool IsHardwareAccelerated { get; private set; }
    public int Width => _width;
    public int Height => _height;
    public int Fps => _fps;
    public int BitrateBps => _bitrateBps;

    public MediaFoundationH264Encoder(OfflineLogger logger) => _logger = logger;

    public void Initialize(int width, int height, int fps, int bitrateBps)
    {
        DisposeTransform();
        MediaFoundationProbe.EnsureInitialized();

        _width = width - (width % 2);
        _height = height - (height % 2);
        _fps = Math.Clamp(fps, 15, 60);
        _bitrateBps = Math.Clamp(bitrateBps, 800_000, 20_000_000);
        _frameIndex = 0;
        _forceKeyframe = true;

        var outputTypeInfo = new RegisterTypeInfo
        {
            GuidMajorType = MediaTypeGuids.Video,
            GuidSubtype = VideoFormatGuids.H264
        };

        // 1. Prefer hardware async MFT (Intel Quick Sync Video on Samsung Galaxy Book 4 Iris Xe).
        if (TryInitializeBucket(outputTypeInfo, (uint)(EnumFlag.EnumFlagHardware | EnumFlag.EnumFlagAsyncmft | EnumFlag.EnumFlagSortandfilter), isHardware: true, isAsync: true))
            return;

        // 2. Fallback to synchronous MFT (Microsoft H.264 Video Encoder MFT).
        if (TryInitializeBucket(outputTypeInfo, (uint)(EnumFlag.EnumFlagSyncmft | EnumFlag.EnumFlagSortandfilter), isHardware: false, isAsync: false))
            return;

        throw new InvalidOperationException("No usable Windows Media Foundation H.264 encoder MFT could be initialized.");
    }

    private bool TryInitializeBucket(RegisterTypeInfo outputTypeInfo, uint flags, bool isHardware, bool isAsync)
    {
        IMFActivateCollection activates;
        try
        {
            activates = MediaFactory.MFTEnumEx(TransformCategoryGuids.VideoEncoder, flags, null, outputTypeInfo);
        }
        catch (COMException)
        {
            return false;
        }

        try
        {
            foreach (var act in activates)
            {
                IMFTransform? candidate = null;
                IMFMediaEventGenerator? evGen = null;
                try
                {
                    string name = act.GetString(TransformAttributeKeys.MftFriendlyNameAttribute) ?? "Media Foundation H.264 MFT";
                    candidate = act.ActivateObject<IMFTransform>();

                    bool unlockedAsync = false;
                    if (isAsync)
                    {
                        using var attrs = candidate.Attributes;
                        try
                        {
                            uint isAsyncFlag = attrs.GetUInt32(TransformAttributeKeys.TransformAsync);
                            if (isAsyncFlag != 0)
                            {
                                attrs.Set(TransformAttributeKeys.TransformAsyncUnlock, 1u);
                                evGen = candidate.QueryInterface<IMFMediaEventGenerator>();
                                unlockedAsync = true;
                            }
                        }
                        catch
                        {
                            evGen = null;
                        }

                        if (!unlockedAsync || evGen is null)
                        {
                            evGen?.Dispose();
                            candidate.Dispose();
                            continue;
                        }
                    }

                    ConfigureTransform(candidate, _width, _height, _fps, _bitrateBps);
                    _codecApi = QueryCodecApi(candidate);
                    ApplyLowLatencyCodecSettings();

                    var outStreamInfo = candidate.GetOutputStreamInfo(0);
                    _pendingOutputProvidedBuffers = (outStreamInfo.Flags & 0x00000100) != 0;

                    candidate.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero);
                    candidate.ProcessMessage(TMessageType.MessageNotifyStartOfStream, UIntPtr.Zero);

                    _transform = candidate;
                    _eventGen = evGen;
                    _isAsyncMft = unlockedAsync;
                    EncoderName = name;
                    IsHardwareAccelerated = isHardware ||
                                            name.Contains("Intel", StringComparison.OrdinalIgnoreCase) ||
                                            name.Contains("Quick Sync", StringComparison.OrdinalIgnoreCase);

                    _logger.Info("Encoder", $"Initialized '{EncoderName}' ({(IsHardwareAccelerated ? "Hardware" : "Software")}, {(_isAsyncMft ? "Async" : "Sync")}) at {_width}x{_height}@{_fps}fps, {_bitrateBps / 1_000_000.0:F2} Mbps.");
                    return true;
                }
                catch (Exception ex)
                {
                    _logger.Debug("Encoder", $"Skipped MFT candidate: {ex.Message}");
                    if (_codecApi is not null)
                    {
                        try { Marshal.ReleaseComObject(_codecApi); } catch { }
                        _codecApi = null;
                    }
                    evGen?.Dispose();
                    candidate?.Dispose();
                }
            }
        }
        finally
        {
            foreach (var act in activates)
                try { act.Dispose(); } catch { }
            try { activates.Dispose(); } catch { }
        }

        return false;
    }

    public void UpdateBitrate(int bitrateBps)
    {
        int clamped = Math.Clamp(bitrateBps, 800_000, 20_000_000);
        if (clamped == _bitrateBps || _codecApi is null) return;
        _bitrateBps = clamped;
        TrySetCodecProp(CodecApiNative.AVEncCommonMeanBitRate, (uint)clamped);
    }

    public void RequestKeyframe(bool immediate = false)
    {
        if (immediate)
        {
            _forceKeyframe = true;
            return;
        }
        long now = Stopwatch.GetTimestamp();
        long prev = Volatile.Read(ref _lastKeyframeTick);
        // 400ms cooldown prevents back-to-back IDR storms from clogging USB buffers.
        if (prev == 0 || (double)(now - prev) * 1000.0 / Stopwatch.Frequency >= 400.0)
            _forceKeyframe = true;
    }

    public EncodedVideoPacket? EncodeNv12Frame(byte[] nv12Bytes, long timestampUs)
    {
        if (_transform is null) return null;

        var startTicks = Stopwatch.GetTimestamp();
        if (_forceKeyframe)
        {
            TrySetCodecProp(CodecApiNative.AVEncVideoForceKeyFrame, 1u);
            _forceKeyframe = false;
            Volatile.Write(ref _lastKeyframeTick, startTicks);
        }

        var inputSample = GetOrCreateInputSample(nv12Bytes);

        if (!_isAsyncMft)
        {
            _transform.ProcessInput(0, inputSample, 0);
            return DrainSyncOutput(timestampUs, startTicks);
        }

        // Async hardware MFT (Intel Quick Sync): drain any buffered output AND guarantee inputSample is submitted.
        bool inputSubmitted = false;
        EncodedVideoPacket? latestOutput = null;
        for (int spin = 0; spin < 24; spin++)
        {
            using var ev = _eventGen!.GetEvent(0);
            var type = ev.EventType;
            if (type == MediaEventTypes.TransformNeedInput)
            {
                if (!inputSubmitted)
                {
                    _transform.ProcessInput(0, inputSample, 0);
                    inputSubmitted = true;
                    if (latestOutput is not null)
                        return latestOutput;
                }
                else
                {
                    // Encoder accepted input and needs more frames before emitting next output.
                    return latestOutput;
                }
            }
            else if (type == MediaEventTypes.TransformHaveOutput)
            {
                var pkt = DrainSyncOutput(timestampUs, startTicks);
                if (pkt is not null)
                {
                    latestOutput = pkt;
                    if (inputSubmitted)
                        return latestOutput;
                }
            }
        }
        return latestOutput;
    }

    private IMFSample GetOrCreateInputSample(byte[] nv12Bytes)
    {
        if (_inputBuffer is null || _inputSample is null || _inputBufferCapacity < nv12Bytes.Length)
        {
            _inputSample?.Dispose();
            _inputBuffer?.Dispose();
            _inputBuffer = MediaFactory.MFCreateMemoryBuffer(nv12Bytes.Length);
            _inputSample = MediaFactory.MFCreateSample();
            _inputSample.AddBuffer(_inputBuffer);
            _inputBufferCapacity = nv12Bytes.Length;
        }

        long durationHns = 10_000_000L / _fps;
        long sampleTimeHns = _frameIndex++ * durationHns;

        _inputBuffer.Lock(out IntPtr dstPtr, out int maxLen, out _);
        try
        {
            Marshal.Copy(nv12Bytes, 0, dstPtr, Math.Min(nv12Bytes.Length, maxLen));
        }
        finally
        {
            _inputBuffer.Unlock();
        }
        _inputBuffer.CurrentLength = nv12Bytes.Length;
        _inputSample.SampleTime = sampleTimeHns;
        _inputSample.SampleDuration = durationHns;
        return _inputSample;
    }

    private EncodedVideoPacket? DrainSyncOutput(long timestampUs, long startTicks)
    {
        if (_transform is null) return null;

        var outputData = new OutputDataBuffer { StreamID = 0 };

        if (!_pendingOutputProvidedBuffers)
        {
            int needed = Math.Max(1024 * 1024, _width * _height);
            if (_outputCallerBuffer is null || _outputCallerSample is null || _outputCallerCapacity < needed)
            {
                _outputCallerSample?.Dispose();
                _outputCallerBuffer?.Dispose();
                _outputCallerBuffer = MediaFactory.MFCreateMemoryBuffer(needed);
                _outputCallerSample = MediaFactory.MFCreateSample();
                _outputCallerSample.AddBuffer(_outputCallerBuffer);
                _outputCallerCapacity = needed;
            }
            _outputCallerBuffer.CurrentLength = 0;
            outputData.Sample = _outputCallerSample;
        }

        var result = _transform.ProcessOutput(ProcessOutputFlags.None, 1, ref outputData, out _);
        if (result == ResultCode.TransformNeedMoreInput)
            return null;

        if (result == ResultCode.TransformStreamChange)
        {
            using var renegotiated = _transform.GetOutputAvailableType(0, 0);
            _transform.SetOutputType(0, renegotiated, 0);
            // Re-apply low-latency CBR & tight VBV after renegotiation so the initial IDR stays small.
            ApplyLowLatencyCodecSettings();
            _logger.Info("Encoder", "Renegotiated H.264 output stream type with MFT.");
            return null;
        }

        result.CheckError();

        var producedSample = outputData.Sample;
        if (producedSample is null)
            return null;

        try
        {
            using var contiguous = producedSample.ConvertToContiguousBuffer();
            contiguous.Lock(out IntPtr ptr, out _, out int currentLen);
            if (currentLen <= 0)
            {
                contiguous.Unlock();
                return null;
            }

            byte[] annexB = new byte[currentLen];
            try
            {
                Marshal.Copy(ptr, annexB, 0, currentLen);
            }
            finally
            {
                contiguous.Unlock();
            }

            double encodeMs = (double)(Stopwatch.GetTimestamp() - startTicks) * 1000.0 / Stopwatch.Frequency;
            var (isKey, hasConfig) = AnnexBParser.InspectNalUnits(annexB);

            return new EncodedVideoPacket(
                Width: _width,
                Height: _height,
                TimestampUs: timestampUs,
                IsKeyframe: isKey,
                HasCodecConfig: hasConfig,
                AnnexBData: annexB,
                EncodeLatencyMs: encodeMs);
        }
        finally
        {
            if (_pendingOutputProvidedBuffers)
                producedSample.Dispose();
        }
    }

    private static ulong PackUInt32Pair(uint high, uint low) => ((ulong)high << 32) | low;

    private static void ConfigureTransform(IMFTransform mft, int width, int height, int fps, int bitrateBps)
    {
        using var outputType = MediaFactory.MFCreateMediaType();
        outputType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        outputType.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.H264);
        outputType.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)bitrateBps);
        outputType.Set(MediaTypeAttributeKeys.InterlaceMode, (uint)VideoInterlaceMode.Progressive);
        outputType.Set(MediaTypeAttributeKeys.FrameSize, PackUInt32Pair((uint)width, (uint)height));
        outputType.Set(MediaTypeAttributeKeys.FrameRate, PackUInt32Pair((uint)fps, 1u));
        outputType.Set(MediaTypeAttributeKeys.Mpeg2Profile, CodecApiNative.H264ProfileBase);
        mft.SetOutputType(0, outputType, 0);

        using var inputType = MediaFactory.MFCreateMediaType();
        inputType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        inputType.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.NV12);
        inputType.Set(MediaTypeAttributeKeys.InterlaceMode, (uint)VideoInterlaceMode.Progressive);
        inputType.Set(MediaTypeAttributeKeys.FrameSize, PackUInt32Pair((uint)width, (uint)height));
        inputType.Set(MediaTypeAttributeKeys.FrameRate, PackUInt32Pair((uint)fps, 1u));
        mft.SetInputType(0, inputType, 0);
    }

    private static CodecApiNative.ICodecAPI? QueryCodecApi(IMFTransform mft)
    {
        try
        {
            var iid = CodecApiNative.IidICodecApi;
            int hr = Marshal.QueryInterface(mft.NativePointer, ref iid, out IntPtr pApi);
            if (hr == 0 && pApi != IntPtr.Zero)
            {
                try
                {
                    return (CodecApiNative.ICodecAPI)Marshal.GetObjectForIUnknown(pApi);
                }
                finally
                {
                    Marshal.Release(pApi);
                }
            }
        }
        catch { }
        return null;
    }

    private void ApplyLowLatencyCodecSettings()
    {
        TrySetCodecProp(CodecApiNative.AVLowLatencyMode, true);
        TrySetCodecProp(CodecApiNative.AVEncCommonRateControlMode, 0u); // CBR
        TrySetCodecProp(CodecApiNative.AVEncCommonQualityVsSpeed, 33u); // Low-latency HW encode with crisp desktop text
        TrySetCodecProp(CodecApiNative.AVEncCommonBufferSize, (uint)(_bitrateBps / 4)); // Tight 250ms VBV tames IDR spikes
        TrySetCodecProp(CodecApiNative.AVEncCommonMaxBitRate, (uint)(_bitrateBps * 13 / 10));
        // 2-second IDR cadence cuts periodic bandwidth spikes; instant IDR is sent on drop or phone recovery.
        TrySetCodecProp(CodecApiNative.AVEncMPVGOPSize, (uint)(_fps * 2));
        TrySetCodecProp(CodecApiNative.AVEncMPVDefaultBPictureCount, 0u); // Zero B-frames for minimal latency
    }

    private void TrySetCodecProp(Guid guid, object value)
    {
        try
        {
            Guid key = guid;
            _codecApi?.SetValue(ref key, ref value);
        }
        catch { }
    }

    private void DisposeTransform()
    {
        if (_transform is not null)
        {
            try { _transform.ProcessMessage(TMessageType.MessageNotifyEndOfStream, UIntPtr.Zero); } catch { }
            try { _transform.ProcessMessage(TMessageType.MessageCommandFlush, UIntPtr.Zero); } catch { }
            try { _transform.ProcessMessage(TMessageType.MessageNotifyEndStreaming, UIntPtr.Zero); } catch { }
            try
            {
                // Release Intel Quick Sync GPU surface pools promptly on close/resolution switch.
                using var shutdown = _transform.QueryInterfaceOrNull<IMFShutdown>();
                shutdown?.Shutdown();
            }
            catch { }
        }
        if (_codecApi is not null)
        {
            try { Marshal.ReleaseComObject(_codecApi); } catch { }
            _codecApi = null;
        }
        _outputCallerSample?.Dispose();
        _outputCallerSample = null;
        _outputCallerBuffer?.Dispose();
        _outputCallerBuffer = null;
        _outputCallerCapacity = 0;
        _inputSample?.Dispose();
        _inputSample = null;
        _inputBuffer?.Dispose();
        _inputBuffer = null;
        _inputBufferCapacity = 0;
        _eventGen?.Dispose();
        _eventGen = null;
        _transform?.Dispose();
        _transform = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposeTransform();
    }
}
