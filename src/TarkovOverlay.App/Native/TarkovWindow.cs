using System.Diagnostics;
using TarkovOverlay.Core.Detection;
using static TarkovOverlay.App.Native.NativeMethods;

namespace TarkovOverlay.App.Native;

/// <summary>Locates the Escape from Tarkov game window (foreground first, then the last one we saw).</summary>
public static class TarkovWindow
{
    private static PixelRect? _last;

    public static bool IsTarkovProcessName(string? name) =>
        name != null && name.StartsWith("EscapeFromTarkov", StringComparison.OrdinalIgnoreCase);

    /// <summary>Game window rect in physical pixels when Tarkov is the foreground window; otherwise null.</summary>
    public static PixelRect? TryForegroundRect()
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero) return null;
        GetWindowThreadProcessId(h, out var pid);
        try
        {
            using var p = Process.GetProcessById((int)pid);
            if (!IsTarkovProcessName(p.ProcessName)) return null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
        if (!GetWindowRect(h, out var r)) return null;
        int w = r.Right - r.Left, ht = r.Bottom - r.Top;
        if (w < 200 || ht < 200) return null;
        var rect = new PixelRect(r.Left, r.Top, w, ht);
        _last = rect;
        return rect;
    }

    public static bool IsForeground() => TryForegroundRect() != null;

    /// <summary>Live game window, else the last one we saw, else Tarkov's Graphics.ini monitor, else the primary monitor.</summary>
    public static PixelRect? PlacementRect()
    {
        if (TryForegroundRect() is { } live) return live;
        if (_last is { } cached && cached.Width >= 200 && cached.Height >= 200) return cached;
        var (disp, _) = Desktop.TarkovDisplay();
        if (disp != null) return disp.Monitor.Bounds;
        var mons = Desktop.Monitors();
        var prim = mons.FirstOrDefault(m => m.Primary) ?? mons.FirstOrDefault();
        return prim?.Bounds;
    }
}
