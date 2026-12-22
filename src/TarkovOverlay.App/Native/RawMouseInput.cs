using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace TarkovOverlay.App.Native;

/// <summary>
/// 1.8.2: passive raw mouse deltas via the standard Win32 Raw Input API (mouse usage page 0x01, usage 0x02,
/// RIDEV_INPUTSINK on a message-only window). Nothing is hooked, injected or read from the game: the OS just
/// reports relative mouse counts. Registered only while the compass needs it.
/// </summary>
public sealed class RawMouseInput : IDisposable
{
    private const int WM_INPUT = 0x00FF;
    private const uint RID_INPUT = 0x10000003;
    private const uint RIM_TYPEMOUSE = 0;
    private const uint RIDEV_INPUTSINK = 0x00000100;
    private const uint RIDEV_REMOVE = 0x00000001;
    private const ushort MOUSE_MOVE_ABSOLUTE = 0x01;
    private const int CURSOR_SHOWING = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE { public ushort usUsagePage; public ushort usUsage; public uint dwFlags; public IntPtr hwndTarget; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER { public uint dwType; public uint dwSize; public IntPtr hDevice; public IntPtr wParam; }

    [StructLayout(LayoutKind.Explicit)]
    private struct RAWMOUSE
    {
        [FieldOffset(0)] public ushort usFlags;
        [FieldOffset(4)] public uint ulButtons;
        [FieldOffset(8)] public uint ulRawButtons;
        [FieldOffset(12)] public int lLastX;
        [FieldOffset(16)] public int lLastY;
        [FieldOffset(20)] public uint ulExtraInformation;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO { public int cbSize; public int flags; public IntPtr hCursor; public POINT ptScreenPos; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint num, uint size);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(IntPtr hRawInput, uint command, IntPtr data, ref uint size, uint headerSize);

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CURSORINFO info);

    private HwndSource? _source;
    private bool _registered;

    /// <summary>Relative horizontal counts and whether the gate was open for this packet.</summary>
    public event Action<int, bool>? Moved;

    public bool IsRunning => _registered;

    /// <summary>True when Tarkov is the foreground window and the Windows cursor is hidden (looking around in raid).</summary>
    private static IntPtr _fgCached;
    private static bool _fgIsTarkov;
    private static long _fgAt;

    /// <summary>
    /// True when Tarkov is the foreground window and the Windows cursor is hidden (looking around in raid).
    /// The process lookup for the foreground window is cached for 250 ms because mouse packets arrive at up to 1000 Hz.
    /// </summary>
    public static bool GateOpen()
    {
        var h = NativeMethods.GetForegroundWindow();
        long now = Environment.TickCount64;
        if (h != _fgCached || now - _fgAt > 250)
        {
            _fgCached = h;
            _fgAt = now;
            _fgIsTarkov = TarkovWindow.IsForeground();
        }
        return _fgIsTarkov && !CursorVisible();
    }

    public static bool CursorVisible()
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci)) return true; // unknown → don't integrate
        return (ci.flags & CURSOR_SHOWING) != 0;
    }

    public bool Start()
    {
        if (_registered) return true;
        try
        {
            if (_source == null)
            {
                var p = new HwndSourceParameters("TarkovPriceOverlayRawMouse") { ParentWindow = new IntPtr(-3) /* HWND_MESSAGE */, WindowStyle = 0 };
                _source = new HwndSource(p);
                _source.AddHook(WndProc);
            }
            var dev = new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x02, dwFlags = RIDEV_INPUTSINK, hwndTarget = _source.Handle };
            _registered = RegisterRawInputDevices(new[] { dev }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException) { _registered = false; }
        return _registered;
    }

    public void Stop()
    {
        if (!_registered) return;
        _registered = false;
        try
        {
            var dev = new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x02, dwFlags = RIDEV_REMOVE, hwndTarget = IntPtr.Zero };
            RegisterRawInputDevices(new[] { dev }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_INPUT || !_registered) return IntPtr.Zero;
        uint headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
        uint size = 0;
        GetRawInputData(lParam, RID_INPUT, IntPtr.Zero, ref size, headerSize);
        if (size == 0 || size > 1024) return IntPtr.Zero;
        IntPtr buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetRawInputData(lParam, RID_INPUT, buf, ref size, headerSize) != size) return IntPtr.Zero;
            var header = Marshal.PtrToStructure<RAWINPUTHEADER>(buf);
            if (header.dwType != RIM_TYPEMOUSE) return IntPtr.Zero;
            var mouse = Marshal.PtrToStructure<RAWMOUSE>(buf + (int)headerSize);
            if ((mouse.usFlags & MOUSE_MOVE_ABSOLUTE) != 0) return IntPtr.Zero; // tablets / remote desktop absolute moves
            if (mouse.lLastX != 0) Moved?.Invoke(mouse.lLastX, GateOpen());
        }
        finally { Marshal.FreeHGlobal(buf); }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        Stop();
        _source?.Dispose();
        _source = null;
    }
}
