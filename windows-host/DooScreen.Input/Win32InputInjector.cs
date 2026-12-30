using System.Runtime.InteropServices;
using DooScreen.Core.Models;
using DooScreen.Core.Protocol;
using DooScreen.Core.Services;

namespace DooScreen.Input;

/// <summary>
/// Optional Win32 SendInput injector strictly gated by explicit user consent and virtual monitor bounds.
/// Disabled by default. Never injects keystrokes/mouse actions when disabled or targeting primary monitor.
/// </summary>
public sealed class Win32InputInjector : IInputInjector
{
    private readonly OfflineLogger _logger;

    public Win32InputInjector(OfflineLogger logger) => _logger = logger;

    public void ApplyInputEvent(
        InputEventMessage inputEvent,
        MonitorDescriptor targetMonitor,
        ScaleMode scaleMode,
        bool isEnabled,
        bool keyboardEnabled)
    {
        if (!isEnabled)
            return;

        if (targetMonitor.IsPrimary || !targetMonitor.IsVirtualAdapter)
            return;

        int vLeft = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int vTop = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int vWidth = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        int vHeight = GetSystemMetrics(SM_CYVIRTUALSCREEN);

        try
        {
            switch (inputEvent.InputType)
            {
                case "move":
                case "down":
                case "up":
                case "click":
                case "right_click":
                case "scroll":
                {
                    var mapped = CoordinateMapper.MapTouchToMonitor(
                        inputEvent.NormalizedX,
                        inputEvent.NormalizedY,
                        targetMonitor,
                        clientViewWidth: 0,
                        clientViewHeight: 0,
                        scaleMode,
                        vLeft, vTop, vWidth, vHeight);

                    if (mapped is null) return;
                    DispatchMouseEvent(inputEvent, mapped.Value);
                    break;
                }

                case "key_down":
                case "key_up":
                {
                    if (!keyboardEnabled) return;
                    if (inputEvent.KeyCode <= 0 || inputEvent.KeyCode > 0xFE) return;
                    DispatchKeyEvent((ushort)inputEvent.KeyCode, isKeyUp: inputEvent.InputType == "key_up");
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Debug("Input", $"Failed to apply input event: {ex.Message}");
        }
    }

    private static void DispatchMouseEvent(InputEventMessage e, VirtualDesktopPoint pt)
    {
        const uint baseFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK;
        var inputs = new List<INPUT>(3)
        {
            MakeMouseInput(pt.NormalizedAbsoluteX, pt.NormalizedAbsoluteY, 0, baseFlags)
        };

        switch (e.InputType)
        {
            case "down":
                inputs.Add(MakeMouseInput(pt.NormalizedAbsoluteX, pt.NormalizedAbsoluteY, 0,
                    (e.Button == 2 ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_LEFTDOWN) | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK));
                break;
            case "up":
                inputs.Add(MakeMouseInput(pt.NormalizedAbsoluteX, pt.NormalizedAbsoluteY, 0,
                    (e.Button == 2 ? MOUSEEVENTF_RIGHTUP : MOUSEEVENTF_LEFTUP) | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK));
                break;
            case "click":
                inputs.Add(MakeMouseInput(pt.NormalizedAbsoluteX, pt.NormalizedAbsoluteY, 0, MOUSEEVENTF_LEFTDOWN));
                inputs.Add(MakeMouseInput(pt.NormalizedAbsoluteX, pt.NormalizedAbsoluteY, 0, MOUSEEVENTF_LEFTUP));
                break;
            case "right_click":
                inputs.Add(MakeMouseInput(pt.NormalizedAbsoluteX, pt.NormalizedAbsoluteY, 0, MOUSEEVENTF_RIGHTDOWN));
                inputs.Add(MakeMouseInput(pt.NormalizedAbsoluteX, pt.NormalizedAbsoluteY, 0, MOUSEEVENTF_RIGHTUP));
                break;
            case "scroll":
                inputs.Add(MakeMouseInput(pt.NormalizedAbsoluteX, pt.NormalizedAbsoluteY, Math.Clamp(e.WheelDelta, -1200, 1200), MOUSEEVENTF_WHEEL));
                break;
        }

        SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
    }

    private static void DispatchKeyEvent(ushort virtualKey, bool isKeyUp)
    {
        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = virtualKey,
                    dwFlags = isKeyUp ? KEYEVENTF_KEYUP : 0
                }
            }
        };
        SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
    }

    private static INPUT MakeMouseInput(int x, int y, int mouseData, uint flags) => new()
    {
        type = INPUT_MOUSE,
        U = new InputUnion
        {
            mi = new MOUSEINPUT { dx = x, dy = y, mouseData = unchecked((uint)mouseData), dwFlags = flags }
        }
    };

    #region Win32 Interop
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;
    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;
    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion U; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    #endregion
}
