using System.Runtime.InteropServices;
using DooScreen.Core.Services;
using Microsoft.Win32.SafeHandles;

namespace DooScreen.Usb;

/// <summary>
/// Pure Win32 SetupAPI + WinUSB implementation of Android Open Accessory (AOA 2.0).
/// Switches any WinUSB-accessible Android device into Accessory Mode (VID 0x18D1, PID 0x2D00–0x2D05)
/// so the Android app launches automatically with ZERO Developer Mode, ZERO USB Debugging,
/// and ZERO USB Tethering toggles.
/// Does NOT install UsbDk or bypass Windows driver signature enforcement.
/// </summary>
public static class AoaWinUsbTransport
{
    public const ushort AoaVendorId = 0x18D1;
    public const string Manufacturer = "DooScreen";
    public const string Model = "ExtendedDisplay";
    public const string Description = "DooScreen USB Extended Display";
    public const string Version = "1.0";
    public const string Uri = "https://dooscreen.local";
    public const string Serial = "DooScreen-0001";

    private static readonly Guid GuidDevInterfaceUsbDevice = new("A5DCBF10-6530-11D2-901F-00C04FB951ED");
    private static readonly Guid GuidDevInterfaceAdbWinUsb = new("F72FE0D4-CBCB-407D-8814-9ED673D0DD6B");

    private const byte UsbDirOut = 0x00;
    private const byte UsbDirIn = 0x80;
    private const byte UsbTypeVendor = 0x40;
    private const byte AoaGetProtocol = 51;
    private const byte AoaSendString = 52;
    private const byte AoaStart = 53;

    private const uint PipeTransferTimeoutPolicy = 3;
    private const uint RawIoPolicy = 7;

    public static bool IsAoaVidPid(ushort vid, ushort pid) =>
        vid == AoaVendorId && pid is >= 0x2D00 and <= 0x2D05;

    /// <summary>
    /// Scans WinUSB-accessible devices. If an already-switched AOA 2.0 accessory is found, opens
    /// its Bulk IN/OUT pipes and returns a ready bidirectional Stream. Otherwise attempts to send
    /// the AOA handshake (GET_PROTOCOL/SEND_STRING/START) to switch an Android phone into AOA mode.
    /// </summary>
    public static AoaWinUsbStream? TryOpenOrSwitchToAoa(OfflineLogger logger, out bool switchedPhoneToAoa)
    {
        switchedPhoneToAoa = false;
        foreach (var path in EnumerateCandidatePaths())
        {
            SafeFileHandle? fileHandle = null;
            IntPtr winUsb = IntPtr.Zero;
            try
            {
                fileHandle = CreateFileW(
                    path,
                    0xC0000000u, // GENERIC_READ | GENERIC_WRITE
                    3u,          // FILE_SHARE_READ | FILE_SHARE_WRITE
                    IntPtr.Zero,
                    3u,          // OPEN_EXISTING
                    0x40000000u, // FILE_FLAG_OVERLAPPED
                    IntPtr.Zero);

                if (fileHandle.IsInvalid)
                {
                    fileHandle.Dispose();
                    continue;
                }

                if (!WinUsb_Initialize(fileHandle, out winUsb) || winUsb == IntPtr.Zero)
                {
                    fileHandle.Dispose();
                    continue;
                }

                if (!TryReadDeviceDescriptor(winUsb, out ushort vid, out ushort pid))
                {
                    WinUsb_Free(winUsb);
                    fileHandle.Dispose();
                    continue;
                }

                if (IsAoaVidPid(vid, pid))
                {
                    if (TryOpenBulkPipes(winUsb, out byte pipeIn, out byte pipeOut))
                    {
                        uint timeoutMs = 2500;
                        WinUsb_SetPipePolicy(winUsb, pipeIn, PipeTransferTimeoutPolicy, 4, ref timeoutMs);
                        WinUsb_SetPipePolicy(winUsb, pipeOut, PipeTransferTimeoutPolicy, 4, ref timeoutMs);
                        byte rawIo = 1;
                        WinUsb_SetPipePolicy(winUsb, pipeIn, RawIoPolicy, 1, ref rawIo);
                        logger.Info("AOA", $"Opened Android Open Accessory 2.0 bulk pipes (VID=0x{vid:X4}, PID=0x{pid:X4}).");
                        return new AoaWinUsbStream(fileHandle, winUsb, pipeIn, pipeOut);
                    }
                }
                else if (TryStartAccessoryMode(winUsb, vid, pid, logger))
                {
                    switchedPhoneToAoa = true;
                }

                WinUsb_Free(winUsb);
                fileHandle.Dispose();
            }
            catch (Exception ex)
            {
                logger.Debug("AOA", $"Skipped USB path: {ex.Message}");
                if (winUsb != IntPtr.Zero) try { WinUsb_Free(winUsb); } catch { }
                fileHandle?.Dispose();
            }
        }
        return null;
    }

    private static bool TryReadDeviceDescriptor(IntPtr winUsb, out ushort vid, out ushort pid)
    {
        vid = 0;
        pid = 0;
        byte[] buf = new byte[18];
        if (!WinUsb_GetDescriptor(winUsb, 1, 0, 0, buf, (uint)buf.Length, out uint transferred) || transferred < 12)
            return false;

        vid = BitConverter.ToUInt16(buf, 8);
        pid = BitConverter.ToUInt16(buf, 10);
        return true;
    }

    private static bool TryStartAccessoryMode(IntPtr winUsb, ushort vid, ushort pid, OfflineLogger logger)
    {
        byte[] protoBuf = new byte[2];
        var getProto = new WINUSB_SETUP_PACKET
        {
            RequestType = UsbDirIn | UsbTypeVendor,
            Request = AoaGetProtocol,
            Value = 0,
            Index = 0,
            Length = 2
        };
        if (!WinUsb_ControlTransfer(winUsb, getProto, protoBuf, 2, out uint rx, IntPtr.Zero) || rx < 2)
            return false;

        ushort protoVersion = BitConverter.ToUInt16(protoBuf, 0);
        if (protoVersion < 1)
            return false;

        string[] strings = { Manufacturer, Model, Description, Version, Uri, Serial };
        for (ushort i = 0; i < strings.Length; i++)
        {
            byte[] data = System.Text.Encoding.UTF8.GetBytes(strings[i] + "\0");
            var sendStr = new WINUSB_SETUP_PACKET
            {
                RequestType = UsbDirOut | UsbTypeVendor,
                Request = AoaSendString,
                Value = 0,
                Index = i,
                Length = (ushort)data.Length
            };
            if (!WinUsb_ControlTransfer(winUsb, sendStr, data, (uint)data.Length, out _, IntPtr.Zero))
                return false;
        }

        var startPkt = new WINUSB_SETUP_PACKET
        {
            RequestType = UsbDirOut | UsbTypeVendor,
            Request = AoaStart,
            Value = 0,
            Index = 0,
            Length = 0
        };
        if (!WinUsb_ControlTransfer(winUsb, startPkt, Array.Empty<byte>(), 0, out _, IntPtr.Zero))
            return false;

        logger.Info("AOA", $"Sent AOA_START (v{protoVersion}) to Android device VID=0x{vid:X4}, PID=0x{pid:X4} — waiting for re-enumeration.");
        return true;
    }

    private static bool TryOpenBulkPipes(IntPtr winUsb, out byte pipeIn, out byte pipeOut)
    {
        pipeIn = 0;
        pipeOut = 0;
        if (!WinUsb_QueryInterfaceSettings(winUsb, 0, out var iface))
            return false;

        for (byte i = 0; i < iface.bNumEndpoints; i++)
        {
            if (!WinUsb_QueryPipe(winUsb, 0, i, out var pipe))
                continue;
            if (pipe.PipeType != 2) // UsbdPipeTypeBulk
                continue;

            if ((pipe.PipeId & 0x80) != 0)
                pipeIn = pipe.PipeId;
            else
                pipeOut = pipe.PipeId;
        }
        return pipeIn != 0 && pipeOut != 0;
    }

    private static IEnumerable<string> EnumerateCandidatePaths()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var guid in new[] { GuidDevInterfaceUsbDevice, GuidDevInterfaceAdbWinUsb })
        {
            Guid g = guid;
            IntPtr hInfo = SetupDiGetClassDevsW(ref g, null, IntPtr.Zero, 0x12); // DIGCF_PRESENT | DIGCF_DEVICEINTERFACE
            if (hInfo == new IntPtr(-1) || hInfo == IntPtr.Zero) continue;

            try
            {
                uint idx = 0;
                while (true)
                {
                    var ifaceData = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                    if (!SetupDiEnumDeviceInterfaces(hInfo, IntPtr.Zero, ref g, idx++, ref ifaceData))
                        break;

                    SetupDiGetDeviceInterfaceDetailW(hInfo, ref ifaceData, IntPtr.Zero, 0, out uint needed, IntPtr.Zero);
                    if (needed < 6 || needed > 4096) continue;

                    IntPtr detailBuf = Marshal.AllocHGlobal((int)needed);
                    try
                    {
                        Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetailW(hInfo, ref ifaceData, detailBuf, needed, out _, IntPtr.Zero))
                        {
                            int maxChars = (int)((needed - 4) / 2);
                            string? devPath = Marshal.PtrToStringUni(IntPtr.Add(detailBuf, 4), maxChars);
                            if (devPath is not null)
                            {
                                int nullIdx = devPath.IndexOf('\0');
                                if (nullIdx >= 0) devPath = devPath[..nullIdx];
                            }
                            if (!string.IsNullOrWhiteSpace(devPath) && seen.Add(devPath))
                                yield return devPath;
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(detailBuf);
                    }
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(hInfo);
            }
        }
    }

    #region Win32 P/Invoke
    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WINUSB_SETUP_PACKET
    {
        public byte RequestType;
        public byte Request;
        public ushort Value;
        public ushort Index;
        public ushort Length;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct USB_INTERFACE_DESCRIPTOR
    {
        public byte bLength, bDescriptorType, bInterfaceNumber, bAlternateSetting, bNumEndpoints;
        public byte bInterfaceClass, bInterfaceSubClass, bInterfaceProtocol, iInterface;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINUSB_PIPE_INFORMATION
    {
        public int PipeType;
        public byte PipeId;
        public ushort MaximumPacketSize;
        public byte Interval;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize, out uint requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("winusb.dll", SetLastError = true)]
    internal static extern bool WinUsb_Initialize(SafeFileHandle deviceHandle, out IntPtr interfaceHandle);

    [DllImport("winusb.dll", SetLastError = true)]
    internal static extern bool WinUsb_Free(IntPtr interfaceHandle);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_GetDescriptor(IntPtr interfaceHandle, byte descriptorType, byte index, ushort languageId, byte[] buffer, uint bufferLength, out uint lengthTransferred);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_ControlTransfer(IntPtr interfaceHandle, WINUSB_SETUP_PACKET setupPacket, byte[] buffer, uint bufferLength, out uint lengthTransferred, IntPtr overlapped);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_QueryInterfaceSettings(IntPtr interfaceHandle, byte alternateInterfaceNumber, out USB_INTERFACE_DESCRIPTOR usbAltInterfaceDescriptor);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_QueryPipe(IntPtr interfaceHandle, byte alternateInterfaceNumber, byte pipeIndex, out WINUSB_PIPE_INFORMATION pipeInformation);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_SetPipePolicy(IntPtr interfaceHandle, byte pipeId, uint policyType, uint valueLength, ref uint value);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_SetPipePolicy(IntPtr interfaceHandle, byte pipeId, uint policyType, uint valueLength, ref byte value);

    [DllImport("winusb.dll", SetLastError = true)]
    internal static extern bool WinUsb_ReadPipe(IntPtr interfaceHandle, byte pipeId, byte[] buffer, uint bufferLength, out uint lengthTransferred, IntPtr overlapped);

    [DllImport("winusb.dll", SetLastError = true)]
    internal static extern bool WinUsb_WritePipe(IntPtr interfaceHandle, byte pipeId, byte[] buffer, uint bufferLength, out uint lengthTransferred, IntPtr overlapped);

    [DllImport("winusb.dll", SetLastError = true)]
    internal static extern bool WinUsb_AbortPipe(IntPtr interfaceHandle, byte pipeId);
    #endregion
}

/// <summary>
/// Bidirectional System.IO.Stream backed directly by WinUSB AOA 2.0 Bulk IN/OUT pipes.
/// </summary>
public sealed class AoaWinUsbStream : Stream
{
    private const int ErrorSemTimeout = 121;
    private readonly SafeFileHandle _fileHandle;
    private IntPtr _winUsb;
    private readonly byte _pipeIn;
    private readonly byte _pipeOut;
    private readonly byte[] _rxScratch = new byte[64 * 1024];
    private int _rxPos;
    private int _rxLen;
    private int _activeCalls;
    private volatile bool _disposed;

    internal AoaWinUsbStream(SafeFileHandle fileHandle, IntPtr winUsb, byte pipeIn, byte pipeOut)
    {
        _fileHandle = fileHandle;
        _winUsb = winUsb;
        _pipeIn = pipeIn;
        _pipeOut = pipeOut;
    }

    public override bool CanRead => !_disposed;
    public override bool CanSeek => false;
    public override bool CanWrite => !_disposed;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count)
    {
        Interlocked.Increment(ref _activeCalls);
        try
        {
            if (_disposed || _winUsb == IntPtr.Zero) return 0;
            while (_rxPos >= _rxLen)
            {
                if (_disposed || _winUsb == IntPtr.Zero) return 0;
                if (!AoaWinUsbTransport.WinUsb_ReadPipe(_winUsb, _pipeIn, _rxScratch, (uint)_rxScratch.Length, out uint rx, IntPtr.Zero))
                {
                    if (_disposed) return 0;
                    int err = Marshal.GetLastWin32Error();
                    if (err == ErrorSemTimeout) continue;
                    throw new IOException($"WinUSB AOA read failed (Win32 {err}).");
                }
                if (rx == 0) continue;
                _rxPos = 0;
                _rxLen = (int)rx;
            }
            int copy = Math.Min(count, _rxLen - _rxPos);
            Buffer.BlockCopy(_rxScratch, _rxPos, buffer, offset, copy);
            _rxPos += copy;
            return copy;
        }
        finally
        {
            Interlocked.Decrement(ref _activeCalls);
        }
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        new(Task.Run(() =>
        {
            byte[] tmp = new byte[buffer.Length];
            int n = Read(tmp, 0, tmp.Length);
            tmp.AsSpan(0, n).CopyTo(buffer.Span);
            return n;
        }, cancellationToken));

    public override void Write(byte[] buffer, int offset, int count)
    {
        Interlocked.Increment(ref _activeCalls);
        try
        {
            if (_disposed || _winUsb == IntPtr.Zero) throw new ObjectDisposedException(nameof(AoaWinUsbStream));
            int sent = 0;
            while (sent < count)
            {
                if (_disposed || _winUsb == IntPtr.Zero) throw new ObjectDisposedException(nameof(AoaWinUsbStream));
                int chunk = Math.Min(64 * 1024, count - sent);
                byte[] slice = offset == 0 && sent == 0 && chunk == buffer.Length
                    ? buffer
                    : buffer.AsSpan(offset + sent, chunk).ToArray();
                if (!AoaWinUsbTransport.WinUsb_WritePipe(_winUsb, _pipeOut, slice, (uint)chunk, out uint tx, IntPtr.Zero))
                {
                    int err = Marshal.GetLastWin32Error();
                    throw new IOException($"WinUSB AOA write failed (Win32 {err}).");
                }
                if (tx == 0)
                    throw new IOException("WinUSB AOA write stalled (0 bytes transferred).");
                sent += (int)tx;
            }
        }
        finally
        {
            Interlocked.Decrement(ref _activeCalls);
        }
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        byte[] arr = buffer.ToArray();
        return new ValueTask(Task.Run(() => Write(arr, 0, arr.Length), cancellationToken));
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (_disposed) return;
        _disposed = true;
        IntPtr handle = Interlocked.Exchange(ref _winUsb, IntPtr.Zero);
        if (handle != IntPtr.Zero)
        {
            try { AoaWinUsbTransport.WinUsb_AbortPipe(handle, _pipeIn); } catch { }
            try { AoaWinUsbTransport.WinUsb_AbortPipe(handle, _pipeOut); } catch { }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (Volatile.Read(ref _activeCalls) > 0 && sw.ElapsedMilliseconds < 3000)
                Thread.Sleep(5);
            try { AoaWinUsbTransport.WinUsb_Free(handle); } catch { }
        }
        _fileHandle.Dispose();
        base.Dispose(disposing);
    }
}
