namespace TarkovOverlay.Core.Settings;

/// <summary>A rectangle in WPF device-independent units (the units of Window.Left/Top and SystemParameters.VirtualScreen*).</summary>
public readonly record struct PlacementRect(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
    public bool IsEmpty => !(Width > 0 && Height > 0);
}

/// <summary>
/// 1.8.1: keeps saved window positions usable.
/// Windows moves a minimized window to about (-32000, -32000). If the app was closed while minimized, those
/// coordinates were saved and restored on the next launch, so the window opened completely off-screen and the app
/// looked like it didn't start. Saving skips minimized coordinates, and restoring accepts a saved position only
/// when enough of the title bar is on a real monitor to grab it.
/// </summary>
public static class WindowPlacement
{
    /// <summary>Anything at or beyond this is treated as Windows' minimized placeholder, not a real position.</summary>
    public const double MinimizedLimit = -10000;
    /// <summary>Minimum width of the title bar that must be on screen (enough to grab and drag).</summary>
    public const double MinGrabWidth = 100;
    /// <summary>Minimum height of the title bar that must be on screen.</summary>
    public const double MinGrabHeight = 20;

    public static bool IsRealCoordinate(double v) => double.IsFinite(v) && v > MinimizedLimit;

    /// <summary>
    /// The position to save for a window, or null to keep the previously saved one.
    /// Normal: its Left/Top. Maximized or minimized: its <paramref name="restoreBounds"/> (where it was before).
    /// </summary>
    public static (double Left, double Top)? PositionToSave(bool normal, double left, double top, PlacementRect restoreBounds)
    {
        if (!normal)
        {
            if (restoreBounds.IsEmpty) return null;
            (left, top) = (restoreBounds.Left, restoreBounds.Top);
        }
        return IsRealCoordinate(left) && IsRealCoordinate(top) ? (left, top) : null;
    }

    /// <summary>
    /// True when a window of <paramref name="width"/> × <paramref name="height"/> placed at (left, top) has at least
    /// <see cref="MinGrabWidth"/> × <see cref="MinGrabHeight"/> of its top strip on one of <paramref name="monitors"/>.
    /// Negative coordinates on a monitor left of or above the primary one are valid.
    /// </summary>
    public static bool CanRestore(double? left, double? top, double width, double height, IReadOnlyList<PlacementRect> monitors)
    {
        if (left is not { } l || top is not { } t || !IsRealCoordinate(l) || !IsRealCoordinate(t)) return false;
        if (!double.IsFinite(width) || width <= 0) width = MinGrabWidth;
        if (!double.IsFinite(height) || height <= 0) height = MinGrabHeight;
        double strip = Math.Min(MinGrabHeight * 1.5, height); // title bar area
        double needW = Math.Min(MinGrabWidth, width), needH = Math.Min(MinGrabHeight, strip);
        foreach (var m in monitors)
        {
            if (m.IsEmpty) continue;
            double w = Math.Min(l + width, m.Right) - Math.Max(l, m.Left);
            double h = Math.Min(t + strip, m.Bottom) - Math.Max(t, m.Top);
            if (w >= needW && h >= needH) return true;
        }
        return false;
    }
}
