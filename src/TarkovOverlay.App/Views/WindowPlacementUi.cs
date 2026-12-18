using System.Windows;
using TarkovOverlay.Core.Settings;

namespace TarkovOverlay.App.Views;

/// <summary>1.8.1: WPF glue for <see cref="WindowPlacement"/> (which saved positions to keep and which to restore).</summary>
internal static class WindowPlacementUi
{
    /// <summary>The monitors' work areas in WPF units (pixels ÷ that monitor's scale). Falls back to the virtual screen.</summary>
    public static IReadOnlyList<PlacementRect> Monitors()
    {
        var list = new List<PlacementRect>();
        try
        {
            foreach (var m in Native.Desktop.Monitors())
            {
                double s = m.DpiScale > 0 ? m.DpiScale : 1;
                var a = m.WorkArea.Width > 0 ? m.WorkArea : m.Bounds;
                list.Add(new PlacementRect(a.X / s, a.Y / s, a.Width / s, a.Height / s));
            }
        }
        catch (Exception) { list.Clear(); }
        if (list.Count == 0)
            list.Add(new PlacementRect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight));
        return list;
    }

    public static bool CanRestore(double? left, double? top, double width, double height) =>
        WindowPlacement.CanRestore(left, top, width, height, Monitors());

    /// <summary>The position worth saving for this window, or null to keep the saved one.</summary>
    public static (double Left, double Top)? PositionToSave(Window w)
    {
        var r = w.RestoreBounds;
        return WindowPlacement.PositionToSave(w.WindowState == WindowState.Normal, w.Left, w.Top,
            r.IsEmpty ? default : new PlacementRect(r.Left, r.Top, r.Width, r.Height));
    }
}
