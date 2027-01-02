using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using DooScreen.Core.Models;
using DooScreen.Core.Services;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace DooScreen.Encoder;

/// <summary>
/// Captures strictly the specified non-primary virtual monitor output using DXGI Desktop Duplication.
/// Refuses primary monitors to uphold DooScreen's anti-mirror invariant.
/// Includes cached real Win32 mouse cursor compositing (color + monochrome XOR/I-beam)
/// and parallel unsafe BGRA->NV12 conversion tuned for Intel Core i5-1335U.
/// </summary>
public sealed class DxgiVirtualMonitorCapture : IDisposable
{
    private readonly OfflineLogger _logger;
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDXGIOutputDuplication? _duplication;
    private ID3D11Texture2D? _stagingTexture;
    private int _width;
    private int _height;
    private int _monitorLeft;
    private int _monitorTop;
    private string? _boundDeviceName;
    private bool _disposed;

    private readonly record struct CursorSprite(int Width, int Height, int HotspotX, int HotspotY, bool IsMono, byte[] BgraOrAnd, byte[]? XorMask);
    private readonly ConcurrentDictionary<IntPtr, CursorSprite?> _cursorCache = new();

    public int Width => _width;
    public int Height => _height;
    public string? BoundDeviceName => _boundDeviceName;

    public DxgiVirtualMonitorCapture(OfflineLogger logger) => _logger = logger;

    public void Initialize(MonitorDescriptor targetMonitor)
    {
        if (targetMonitor.IsPrimary || !targetMonitor.IsVirtualAdapter)
            throw new InvalidOperationException("Anti-mirror violation: refused DXGI capture of a primary or non-virtual display.");

        DisposeResources();

        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        IDXGIAdapter1? matchedAdapter = null;
        IDXGIOutput? matchedOutput = null;

        for (uint ai = 0; factory.EnumAdapters1(ai, out var adapter).Success; ai++)
        {
            bool keepAdapter = false;
            for (uint oi = 0; adapter.EnumOutputs(oi, out var output).Success; oi++)
            {
                var desc = output.Description;
                if (string.Equals(desc.DeviceName, targetMonitor.DeviceName, StringComparison.OrdinalIgnoreCase))
                {
                    matchedAdapter = adapter;
                    matchedOutput = output;
                    keepAdapter = true;
                    break;
                }
                output.Dispose();
            }

            if (keepAdapter) break;
            adapter.Dispose();
        }

        if (matchedAdapter is null || matchedOutput is null)
            throw new InvalidOperationException($"Virtual display output '{targetMonitor.DeviceName}' was not exposed by DXGI.");

        try
        {
            D3D11.D3D11CreateDevice(
                matchedAdapter,
                DriverType.Unknown,
                DeviceCreationFlags.BgraSupport,
                new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 },
                out _device,
                out _,
                out _context).CheckError();

            using var output1 = matchedOutput.QueryInterface<IDXGIOutput1>();
            _duplication = output1.DuplicateOutput(_device);

            var bounds = matchedOutput.Description.DesktopCoordinates;
            _monitorLeft = bounds.Left;
            _monitorTop = bounds.Top;
            _width = Math.Max(2, bounds.Right - bounds.Left);
            _height = Math.Max(2, bounds.Bottom - bounds.Top);
            _boundDeviceName = targetMonitor.DeviceName;

            var stagingDesc = new Texture2DDescription
            {
                Width = (uint)_width,
                Height = (uint)_height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read
            };
            _stagingTexture = _device.CreateTexture2D(stagingDesc);

            _logger.Info("Capture", $"DXGI Output Duplication initialized on virtual display {_boundDeviceName} ({_width}x{_height} at {_monitorLeft},{_monitorTop}).");
        }
        finally
        {
            matchedOutput.Dispose();
            matchedAdapter.Dispose();
        }
    }

    public bool TryAcquireBgraFrame(int timeoutMs, byte[] destinationBgra, out int width, out int height)
    {
        width = _width;
        height = _height;
        if (_duplication is null || _context is null || _stagingTexture is null)
            return false;

        IDXGIResource? desktopResource = null;
        bool frameAcquired = false;
        try
        {
            var result = _duplication.AcquireNextFrame((uint)timeoutMs, out var frameInfo, out desktopResource);
            if (result == Vortice.DXGI.ResultCode.WaitTimeout)
                return false;

            if (result == Vortice.DXGI.ResultCode.AccessLost ||
                result == Vortice.DXGI.ResultCode.DeviceRemoved)
            {
                throw new InvalidOperationException($"DXGI capture access lost ({result}).");
            }

            result.CheckError();
            frameAcquired = true;

            // If only cursor moved (no desktop dirty rect), skip expensive GPU->CPU copy!
            if (frameInfo.LastPresentTime == 0)
                return false;

            using var frameTexture = desktopResource.QueryInterface<ID3D11Texture2D>();
            _context.CopyResource(_stagingTexture, frameTexture);

            var mapped = _context.Map(_stagingTexture, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                int dstStride = _width * 4;
                int srcStride = (int)mapped.RowPitch;
                unsafe
                {
                    byte* srcBase = (byte*)mapped.DataPointer;
                    fixed (byte* dstBase = destinationBgra)
                    {
                        if (srcStride == dstStride)
                        {
                            Buffer.MemoryCopy(srcBase, dstBase, dstStride * _height, dstStride * _height);
                        }
                        else
                        {
                            int copyBytes = Math.Min(srcStride, dstStride);
                            for (int y = 0; y < _height; y++)
                            {
                                Buffer.MemoryCopy(srcBase + y * srcStride, dstBase + y * dstStride, dstStride, copyBytes);
                            }
                        }
                    }
                }
            }
            finally
            {
                _context.Unmap(_stagingTexture, 0);
            }

            return true;
        }
        finally
        {
            desktopResource?.Dispose();
            if (frameAcquired)
            {
                try { _duplication?.ReleaseFrame(); } catch { }
            }
        }
    }

    public void UpdateMonitorOrigin(int left, int top)
    {
        Volatile.Write(ref _monitorLeft, left);
        Volatile.Write(ref _monitorTop, top);
    }

    public bool TryGetCursorState(out int relX, out int relY, out IntPtr cursorHandle, out bool isInsideMonitor)
    {
        relX = -1;
        relY = -1;
        cursorHandle = IntPtr.Zero;
        isInsideMonitor = false;

        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci) || (ci.flags & CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero)
            return false;

        cursorHandle = ci.hCursor;
        relX = ci.ptScreenPos.X - Volatile.Read(ref _monitorLeft);
        relY = ci.ptScreenPos.Y - Volatile.Read(ref _monitorTop);
        isInsideMonitor = relX >= -16 && relX < _width + 16 && relY >= -16 && relY < _height + 16;
        return true;
    }

    public void CompositeCursorOntoBgra(byte[] bgra, int width, int height, IntPtr hCursor, int relX, int relY, CursorMode cursorMode = CursorMode.Normal)
    {
        if (hCursor == IntPtr.Zero) return;
        var sprite = _cursorCache.GetOrAdd(hCursor, CaptureCursorSprite);
        if (sprite is null) return;

        var s = sprite.Value;
        int scale = cursorMode == CursorMode.Large ? 2 : 1;
        int drawX = relX - s.HotspotX * scale;
        int drawY = relY - s.HotspotY * scale;
        int stride = width * 4;

        unsafe
        {
            fixed (byte* dstBase = bgra)
            {
                if (cursorMode == CursorMode.Highlight)
                {
                    DrawCursorHighlightRing(dstBase, width, height, stride, relX, relY);
                }

                fixed (byte* srcBase = s.BgraOrAnd)
                {
                    if (!s.IsMono)
                    {
                        for (int sy = 0; sy < s.Height; sy++)
                        {
                            byte* srcRow = srcBase + sy * s.Width * 4;
                            for (int sx = 0; sx < s.Width; sx++)
                            {
                                byte* sp = srcRow + (sx << 2);
                                byte a = sp[3];
                                if (a == 0) continue;

                                for (int ry = 0; ry < scale; ry++)
                                {
                                    int dy = drawY + sy * scale + ry;
                                    if ((uint)dy >= (uint)height) continue;
                                    byte* dstRow = dstBase + dy * stride;
                                    for (int rx = 0; rx < scale; rx++)
                                    {
                                        int dx = drawX + sx * scale + rx;
                                        if ((uint)dx >= (uint)width) continue;
                                        byte* dp = dstRow + (dx << 2);
                                        if (a == 255)
                                        {
                                            dp[0] = sp[0];
                                            dp[1] = sp[1];
                                            dp[2] = sp[2];
                                        }
                                        else
                                        {
                                            int invA = 255 - a;
                                            dp[0] = (byte)((sp[0] * a + dp[0] * invA + 127) / 255);
                                            dp[1] = (byte)((sp[1] * a + dp[1] * invA + 127) / 255);
                                            dp[2] = (byte)((sp[2] * a + dp[2] * invA + 127) / 255);
                                        }
                                    }
                                }
                            }
                        }
                    }
                    else if (s.XorMask is not null)
                    {
                        int rowBytes = ((s.Width + 31) / 32) * 4;
                        fixed (byte* xorBase = s.XorMask)
                        {
                            for (int sy = 0; sy < s.Height; sy++)
                            {
                                for (int sx = 0; sx < s.Width; sx++)
                                {
                                    int byteIdx = sy * rowBytes + (sx >> 3);
                                    int bit = 0x80 >> (sx & 7);
                                    bool andBit = (srcBase[byteIdx] & bit) != 0;
                                    bool xorBit = (xorBase[byteIdx] & bit) != 0;
                                    if (andBit && !xorBit) continue;

                                    for (int ry = 0; ry < scale; ry++)
                                    {
                                        int dy = drawY + sy * scale + ry;
                                        if ((uint)dy >= (uint)height) continue;
                                        byte* dstRow = dstBase + dy * stride;
                                        for (int rx = 0; rx < scale; rx++)
                                        {
                                            int dx = drawX + sx * scale + rx;
                                            if ((uint)dx >= (uint)width) continue;
                                            byte* dp = dstRow + (dx << 2);
                                            if (!andBit && !xorBit)
                                            {
                                                dp[0] = 0; dp[1] = 0; dp[2] = 0;
                                            }
                                            else if (!andBit && xorBit)
                                            {
                                                dp[0] = 255; dp[1] = 255; dp[2] = 255;
                                            }
                                            else
                                            {
                                                // Invert pixel (classic Windows I-beam text cursor!).
                                                dp[0] = (byte)(255 - dp[0]);
                                                dp[1] = (byte)(255 - dp[1]);
                                                dp[2] = (byte)(255 - dp[2]);
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    private static unsafe void DrawCursorHighlightRing(byte* dstBase, int width, int height, int stride, int cx, int cy)
    {
        const int outerR = 16;
        const int outerSq = outerR * outerR;
        const int midSq = 13 * 13;
        const int innerSq = 11 * 11;

        int minY = Math.Max(0, cy - outerR);
        int maxY = Math.Min(height - 1, cy + outerR);
        int minX = Math.Max(0, cx - outerR);
        int maxX = Math.Min(width - 1, cx + outerR);

        for (int y = minY; y <= maxY; y++)
        {
            int dy = y - cy;
            int dySq = dy * dy;
            byte* row = dstBase + y * stride;
            for (int x = minX; x <= maxX; x++)
            {
                int dx = x - cx;
                int distSq = dx * dx + dySq;
                if (distSq > outerSq || distSq < innerSq) continue;

                byte* dp = row + (x << 2);
                if (distSq >= midSq)
                {
                    // Outer dark halo for high contrast on white backgrounds.
                    dp[0] = (byte)((dp[0] * 110) / 255);
                    dp[1] = (byte)((dp[1] * 110) / 255);
                    dp[2] = (byte)((dp[2] * 110) / 255);
                }
                else
                {
                    // Crisp translucent white ring for high contrast on dark backgrounds.
                    dp[0] = (byte)((255 * 210 + dp[0] * 45) / 255);
                    dp[1] = (byte)((255 * 210 + dp[1] * 45) / 255);
                    dp[2] = (byte)((255 * 210 + dp[2] * 45) / 255);
                }
            }
        }
    }

    private static CursorSprite? CaptureCursorSprite(IntPtr hCursor)
    {
        if (!GetIconInfo(hCursor, out var ii))
            return null;

        IntPtr hdc = GetDC(IntPtr.Zero);
        try
        {
            if (ii.hbmColor != IntPtr.Zero)
            {
                var bm = new BITMAP();
                if (GetObject(ii.hbmColor, Marshal.SizeOf<BITMAP>(), ref bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight <= 0)
                    return null;

                int w = bm.bmWidth;
                int h = bm.bmHeight;
                var pixels = new byte[w * h * 4];
                var bi = new BITMAPINFO_SAFE
                {
                    bmiHeader = new BITMAPINFOHEADER
                    {
                        biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                        biWidth = w,
                        biHeight = -h, // top-down
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = 0
                    }
                };

                if (GetDIBits(hdc, ii.hbmColor, 0, (uint)h, pixels, ref bi, 0) == 0)
                    return null;

                // Ensure alpha exists (some legacy color cursors store 0 alpha with mask bitmap).
                bool hasAlpha = false;
                for (int i = 3; i < pixels.Length; i += 4)
                {
                    if (pixels[i] != 0) { hasAlpha = true; break; }
                }

                if (!hasAlpha && ii.hbmMask != IntPtr.Zero)
                {
                    var maskBytes = ExtractMonoPlane(hdc, ii.hbmMask, w, h, 0);
                    if (maskBytes is not null)
                    {
                        int rowBytes = ((w + 31) / 32) * 4;
                        for (int y = 0; y < h; y++)
                        {
                            for (int x = 0; x < w; x++)
                            {
                                bool transparent = (maskBytes[y * rowBytes + (x >> 3)] & (0x80 >> (x & 7))) != 0;
                                pixels[(y * w + x) * 4 + 3] = transparent ? (byte)0 : (byte)255;
                            }
                        }
                    }
                }

                return new CursorSprite(w, h, ii.xHotspot, ii.yHotspot, IsMono: false, pixels, null);
            }
            else if (ii.hbmMask != IntPtr.Zero)
            {
                var bm = new BITMAP();
                if (GetObject(ii.hbmMask, Marshal.SizeOf<BITMAP>(), ref bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight <= 1)
                    return null;

                int w = bm.bmWidth;
                int h = bm.bmHeight / 2;
                var full = ExtractMonoPlane(hdc, ii.hbmMask, w, h * 2, 0);
                if (full is null) return null;

                int planeSize = full.Length / 2;
                var andMask = new byte[planeSize];
                var xorMask = new byte[planeSize];
                Buffer.BlockCopy(full, 0, andMask, 0, planeSize);
                Buffer.BlockCopy(full, planeSize, xorMask, 0, planeSize);
                return new CursorSprite(w, h, ii.xHotspot, ii.yHotspot, IsMono: true, andMask, xorMask);
            }
            return null;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, hdc);
            if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
            if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
        }
    }

    private static byte[]? ExtractMonoPlane(IntPtr hdc, IntPtr hBitmap, int width, int height, int startScan)
    {
        int rowBytes = ((width + 31) / 32) * 4;
        var buf = new byte[rowBytes * height];
        // Windows writes RGBQUAD[2] right after BITMAPINFOHEADER for 1-bpp DIBs — MUST allocate palette space!
        var bi = new BITMAPINFO_SAFE
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height,
                biPlanes = 1,
                biBitCount = 1,
                biCompression = 0
            },
            c0 = 0x00000000u,
            c1 = 0x00FFFFFFu
        };
        int r = GetDIBits(hdc, hBitmap, (uint)startScan, (uint)height, buf, ref bi, 0);
        return r == 0 ? null : buf;
    }

    /// <summary>
    /// High-speed parallel unsafe BT.601 BGRA -> NV12 conversion (~1 ms for 1280x720 on i5-1335U).
    /// Uses a division-free fast path when source and destination dimensions match.
    /// </summary>
    public static void ConvertBgraToNv12(
        byte[] bgra,
        int srcWidth,
        int srcHeight,
        byte[] nv12,
        int dstWidth,
        int dstHeight)
    {
        int yPlaneSize = dstWidth * dstHeight;
        int srcStride = srcWidth * 4;
        bool exactSize = srcWidth == dstWidth && srcHeight == dstHeight;

        int[]? xMap = null;
        if (!exactSize)
        {
            xMap = new int[dstWidth];
            for (int x = 0; x < dstWidth; x++)
                xMap[x] = ((int)((long)x * srcWidth / dstWidth)) << 2;
        }

        int totalPairs = dstHeight / 2;
        if (yPlaneSize <= 600_000)
        {
            // Keep phone resolutions on a single core to avoid waking extra CPU cores every frame.
            for (int pairY = 0; pairY < totalPairs; pairY++)
                ConvertRowPair(pairY);
            return;
        }

        Parallel.For(0, totalPairs, ConvertRowPair);

        void ConvertRowPair(int pairY)
        {
            int y0 = pairY << 1;
            int y1 = y0 + 1;
            int sy0 = exactSize ? y0 : (int)((long)y0 * srcHeight / dstHeight);
            int sy1 = exactSize ? y1 : (int)((long)y1 * srcHeight / dstHeight);
            int uvRowOffset = yPlaneSize + pairY * dstWidth;

            unsafe
            {
                fixed (byte* bgraPtr = bgra)
                fixed (byte* nv12Ptr = nv12)
                {
                    byte* srcRow0 = bgraPtr + sy0 * srcStride;
                    byte* srcRow1 = bgraPtr + sy1 * srcStride;
                    byte* yDst0 = nv12Ptr + y0 * dstWidth;
                    byte* yDst1 = nv12Ptr + y1 * dstWidth;
                    byte* uvDst = nv12Ptr + uvRowOffset;

                    if (exactSize)
                    {
                        for (int x = 0; x < dstWidth; x += 2)
                        {
                            byte* p00 = srcRow0 + (x << 2);
                            int b0 = p00[0], g0 = p00[1], r0 = p00[2];
                            yDst0[x] = (byte)(((66 * r0 + 129 * g0 + 25 * b0 + 128) >> 8) + 16);
                            uvDst[x] = (byte)(((-38 * r0 - 74 * g0 + 112 * b0 + 128) >> 8) + 128);
                            uvDst[x + 1] = (byte)(((112 * r0 - 94 * g0 - 18 * b0 + 128) >> 8) + 128);

                            byte* p01 = p00 + 4;
                            yDst0[x + 1] = (byte)(((66 * p01[2] + 129 * p01[1] + 25 * p01[0] + 128) >> 8) + 16);

                            byte* p10 = srcRow1 + (x << 2);
                            yDst1[x] = (byte)(((66 * p10[2] + 129 * p10[1] + 25 * p10[0] + 128) >> 8) + 16);

                            byte* p11 = p10 + 4;
                            yDst1[x + 1] = (byte)(((66 * p11[2] + 129 * p11[1] + 25 * p11[0] + 128) >> 8) + 16);
                        }
                    }
                    else
                    {
                        var xm = xMap!;
                        for (int x = 0; x < dstWidth; x += 2)
                        {
                            byte* p00 = srcRow0 + xm[x];
                            int b0 = p00[0], g0 = p00[1], r0 = p00[2];
                            yDst0[x] = (byte)(((66 * r0 + 129 * g0 + 25 * b0 + 128) >> 8) + 16);
                            uvDst[x] = (byte)(((-38 * r0 - 74 * g0 + 112 * b0 + 128) >> 8) + 128);
                            uvDst[x + 1] = (byte)(((112 * r0 - 94 * g0 - 18 * b0 + 128) >> 8) + 128);

                            byte* p01 = srcRow0 + xm[x + 1];
                            yDst0[x + 1] = (byte)(((66 * p01[2] + 129 * p01[1] + 25 * p01[0] + 128) >> 8) + 16);

                            byte* p10 = srcRow1 + xm[x];
                            yDst1[x] = (byte)(((66 * p10[2] + 129 * p10[1] + 25 * p10[0] + 128) >> 8) + 16);

                            byte* p11 = srcRow1 + xm[x + 1];
                            yDst1[x + 1] = (byte)(((66 * p11[2] + 129 * p11[1] + 25 * p11[0] + 128) >> 8) + 16);
                        }
                    }
                }
            }
        }
    }

    private void DisposeResources()
    {
        _stagingTexture?.Dispose();
        _stagingTexture = null;
        _duplication?.Dispose();
        _duplication = null;
        _context?.Dispose();
        _context = null;
        _device?.Dispose();
        _device = null;
        _boundDeviceName = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposeResources();
    }

    #region Win32 Cursor Interop
    private const uint CURSOR_SHOWING = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public uint flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO_SAFE
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint c0;
        public uint c1;
        public uint c2;
        public uint c3;
    }

    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CURSORINFO pci);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr hgdiobj, int cbBuffer, ref BITMAP lpvObject);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint cLines, [Out] byte[] lpvBits, ref BITMAPINFO_SAFE lpbmi, uint usage);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr ho);
    #endregion
}
