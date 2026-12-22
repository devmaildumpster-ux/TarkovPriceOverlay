using System.Globalization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using TarkovOverlay.App.Native;
using TarkovOverlay.App.Overlay;
using TarkovOverlay.Core.Detection;
using TarkovOverlay.Maps.Compass;
using TarkovOverlay.Maps.Geometry;
using static TarkovOverlay.App.Native.NativeMethods;

namespace TarkovOverlay.App.Map;

/// <summary>
/// Click-through, non-activating, topmost FPS compass tape drawn over the Tarkov game monitor. Never steals focus
/// and never blocks clicks (same native styles as the price cards). No crosshair.
/// </summary>
public sealed class CompassWindow : Window
{
    private readonly CompassTape _tape = new();
    private IntPtr _hwnd;
    private PixelRect _physical;
    private bool _hasState;

    public CompassWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowActivated = false;
        ShowInTaskbar = false;
        Focusable = false;
        IsHitTestVisible = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Manual;
        Title = "Tarkov compass";
        Content = _tape;
        SourceInitialized += (_, _) => ApplyNativeStyles();
        DpiChanged += (_, _) => ReapplyBounds();
    }

    public bool IsCompassVisible => IsVisible;

    /// <param name="heading">World yaw we face.</param>
    /// <param name="mapNorth">World yaw that is "up" on the current map (<see cref="CompassMath.MapNorthYaw"/>); 0 when unknown.</param>
    public void SetState(double heading, CompassTarget? extract, CompassTarget? quest, double opacity, double mapNorth = 0,
        IReadOnlyList<CompassSquadPip>? squad = null)
    {
        squad ??= Array.Empty<CompassSquadPip>();
        opacity = Math.Clamp(opacity, 0, 1);
        // 1.8.2: skip redraws when nothing changed (frames are driven by the display refresh).
        if (_hasState && heading == _tape.Heading && mapNorth == _tape.MapNorth && ReferenceEquals(extract, _tape.Extract)
            && ReferenceEquals(quest, _tape.Quest) && ReferenceEquals(squad, _tape.Squad) && opacity == Opacity) return;
        _hasState = true;
        _tape.Squad = squad;
        _tape.Heading = heading;
        _tape.MapNorth = mapNorth;
        _tape.Extract = extract;
        _tape.Quest = quest;
        Opacity = opacity;
        _tape.InvalidateVisual();
    }

    /// <summary>Places the tape near the top-center of <paramref name="game"/> (physical pixels) and shows it without activating.</summary>
    public void PlaceOn(PixelRect game)
    {
        if (game.Width < 200 || game.Height < 200) return;
        var mon = Desktop.MonitorAt(game.X + game.Width / 2, game.Y + game.Height / 2);
        double dpi = mon.DpiScale <= 0 ? 1 : mon.DpiScale;
        int w = Math.Max(280, (int)Math.Round(game.Width * 0.62));
        int h = Math.Max(48, (int)Math.Round(58 * dpi));
        int x = game.X + (game.Width - w) / 2;
        int y = game.Y + (int)Math.Round(12 * dpi);
        _physical = new PixelRect(x, y, w, h);
        Left = x / dpi;
        Top = y / dpi;
        Width = Math.Max(1, w / dpi);
        Height = Math.Max(1, h / dpi);
        if (!IsVisible) Show();
        ReapplyBounds();
    }

    public void HideCompass()
    {
        if (IsVisible) Hide();
        Opacity = 1;
        _hasState = false;
    }

    private void ApplyNativeStyles()
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        var ex = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
        ex |= WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(ex));
        ReapplyBounds();
    }

    public void ReapplyBounds()
    {
        if (_hwnd == IntPtr.Zero || _physical.IsEmpty) return;
        SetWindowPos(_hwnd, HWND_TOPMOST, _physical.X, _physical.Y, _physical.Width, _physical.Height,
            SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_NOOWNERZORDER);
    }
}

/// <summary>Horizontal compass rose: cardinals, degree ticks, a center caret, and extract / quest markers.</summary>
internal sealed class CompassTape : FrameworkElement
{
    /// <summary>World yaw we face.</summary>
    public double Heading { get; set; }
    /// <summary>1.8.0: world yaw that is up on the map; the tape's N/E/S/W and readout are relative to it.</summary>
    public double MapNorth { get; set; }
    public CompassTarget? Extract { get; set; }
    public CompassTarget? Quest { get; set; }
    /// <summary>1.8.0: squadmates (same map), nearest first.</summary>
    public IReadOnlyList<CompassSquadPip> Squad { get; set; } = Array.Empty<CompassSquadPip>();
    private static readonly Color SquadColor = Color.FromRgb(0x5C, 0xA4, 0xD6);

    private static readonly Color Bg = Color.FromArgb(0xD0, 0x0D, 0x11, 0x15);
    private static readonly Color Tick = Color.FromArgb(0xF2, 0xE8, 0xED, 0xF1);
    private static readonly Color Dim = Color.FromArgb(0xC0, 0x9A, 0xA5, 0xB0);
    private static readonly Color ExtractColor = Color.FromRgb(0x7E, 0xC8, 0x50);
    private static readonly Color QuestColor = Color.FromRgb(0xD6, 0xB8, 0x6C);
    private static readonly Color Caret = Color.FromRgb(0xF2, 0xF5, 0xF8);
    private static readonly Typeface Face = new(Theme.Font, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    // 1.8.2: frozen, reused brushes/pens/geometry so each frame allocates (almost) nothing.
    private static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    private static Pen FrozenPen(Brush b, double t) { var p = new Pen(b, t); p.Freeze(); return p; }
    private static readonly Brush BgBrush = Frozen(Bg);
    private static readonly Brush TickBrush = Frozen(Tick);
    private static readonly Brush DimBrush = Frozen(Dim);
    private static readonly Pen TickPen = FrozenPen(TickBrush, 1.6);
    private static readonly Pen DimPen = FrozenPen(DimBrush, 1.0);
    private static readonly Brush CaretBrush = Frozen(Caret);
    private static readonly Brush ExtractBrush = Frozen(ExtractColor);
    private static readonly Brush QuestBrush = Frozen(QuestColor);
    private static readonly Pen MarkerEdgePen = FrozenPen(Frozen(Color.FromArgb(0xE0, 0, 0, 0)), 1.1);
    private static readonly Brush PillBrush = Frozen(Color.FromArgb(0xA0, 0x0D, 0x11, 0x15));
    private static readonly Pen TapeEdgePen = FrozenPen(Frozen(Color.FromArgb(0xD0, 0x4A, 0x56, 0x63)), 1);
    private static readonly Dictionary<(string, double, bool, double, Brush), FormattedText> TextCache = new();
    private static StreamGeometry? _caret;

    // 1.8.3: FPS-HUD edge fade. The tape (and everything on it) dissolves toward the left and right ends.
    private static readonly Brush EdgeFade = MakeEdgeFade();
    private static Brush MakeEdgeFade()
    {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 255, 255, 255), 0.0));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, 255, 255, 255), 0.14));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, 255, 255, 255), 0.86));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 255, 255, 255), 1.0));
        g.Freeze();
        return g;
    }
    // Soft glow behind the extract / quest markers.
    private static readonly Brush ExtractGlow = Frozen(Color.FromArgb(0x38, 0x7E, 0xC8, 0x50));
    private static readonly Brush QuestGlow = Frozen(Color.FromArgb(0x30, 0xD6, 0xB8, 0x6C));

    private static readonly Typeface FaceBold = new(Theme.Font, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 20) return;
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var pad = 6.0;
        var tape = new Rect(pad, 8, w - 2 * pad, h - 16);
        dc.PushOpacityMask(EdgeFade);
        dc.DrawRectangle(BgBrush, null, tape);
        dc.DrawLine(TapeEdgePen, new Point(tape.X, tape.Y + 0.5), new Point(tape.Right, tape.Y + 0.5));
        dc.DrawLine(TapeEdgePen, new Point(tape.X, tape.Bottom - 0.5), new Point(tape.Right, tape.Bottom - 0.5));

        double cx = tape.X + tape.Width / 2;
        double midY = tape.Y + 18;
        // 1.8.0: everything on the tape is in map-north terms (was world +Z → upside down on 180° maps).
        var heading = CompassMath.MapHeading(Heading, MapNorth);

        // Degree ticks and cardinals.
        for (int deg = 0; deg < 360; deg += 5)
        {
            var rel = CompassMath.RelativeBearing(heading, deg);
            var (placed, off, _) = CompassMath.PlaceOnTape(rel);
            if (off) continue;
            double x = tape.X + CompassMath.TapeFraction(placed) * tape.Width;
            bool cardinal = deg % 45 == 0;
            bool major = deg % 15 == 0;
            double tickH = cardinal ? 11 : major ? 7 : 4;
            dc.DrawLine(cardinal ? TickPen : DimPen, new Point(x, midY - 2), new Point(x, midY - 2 + tickH));
            if (cardinal)
            {
                var label = CompassMath.Cardinals.First(c => (int)c.Yaw == deg).Label;
                var ft = T(label, 11, TickBrush, dip, bold: true);
                dc.DrawText(ft, new Point(x - ft.Width / 2, midY + 10));
            }
        }

        // Center caret + heading readout.
        var caretBrush = CaretBrush;
        if (_caret == null)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(0, 0), true, true);
                ctx.LineTo(new Point(-6, -8), true, false);
                ctx.LineTo(new Point(6, -8), true, false);
            }
            g.Freeze();
            _caret = g;
        }
        dc.PushTransform(new TranslateTransform(cx, midY - 8));
        dc.DrawGeometry(caretBrush, null, _caret);
        dc.Pop();
        var hd = T(CompassMath.FormatHeading(heading), 10.5, caretBrush, dip, bold: true);
        dc.DrawText(hd, new Point(cx - hd.Width / 2, tape.Y + tape.Height - hd.Height - 3));

        // squad pips under the target markers, farthest first so the nearest is drawn on top
        for (int i = Squad.Count - 1; i >= 0; i--) DrawSquadPip(dc, tape, midY, heading, Squad[i], dip, MapNorth);
        DrawMarker(dc, tape, midY, heading, Extract, ExtractColor, dip, above: true, MapNorth);
        DrawMarker(dc, tape, midY, heading, Quest, QuestColor, dip, above: false, MapNorth);
        dc.Pop(); // edge fade
    }

    private static void DrawMarker(DrawingContext dc, Rect tape, double midY, double heading, CompassTarget? t, Color color, double dip, bool above, double mapNorth)
    {
        if (t == null) return;
        var rel = CompassMath.RelativeBearing(heading, CompassMath.MapHeading(t.WorldYaw, mapNorth));
        var (placed, off, edge) = CompassMath.PlaceOnTape(rel);
        double x = tape.X + CompassMath.TapeFraction(placed) * tape.Width;
        Brush brush = color == ExtractColor ? ExtractBrush : color == QuestColor ? QuestBrush : Frozen(color);
        var pen = MarkerEdgePen;

        // Tick / diamond on the tape.
        var diamond = new StreamGeometry();
        double y = midY + (above ? -1 : 14);
        using (var ctx = diamond.Open())
        {
            ctx.BeginFigure(new Point(x, y - 6), true, true);
            ctx.LineTo(new Point(x + 5, y), true, false);
            ctx.LineTo(new Point(x, y + 6), true, false);
            ctx.LineTo(new Point(x - 5, y), true, false);
        }
        diamond.Freeze();
        dc.DrawEllipse(color == ExtractColor ? ExtractGlow : QuestGlow, null, new Point(x, y), 9, 9);
        dc.DrawGeometry(brush, pen, diamond);

        var label = $"{t.Label} {CompassMath.FormatDistance(t.DistanceMeters)}";
        if (off) label = (edge > 0 ? "► " : "◄ ") + label;
        var ft = T(label, 10, brush, dip, bold: true);
        double lx = Math.Clamp(x - ft.Width / 2, tape.X + 4, tape.Right - ft.Width - 4);
        double ly = above ? tape.Y + 1 : tape.Y + tape.Height - ft.Height - 1;
        // Soft pill so the label stays readable on the dark tape.
        var pill = new Rect(lx - 3, ly, ft.Width + 6, ft.Height);
        dc.DrawRoundedRectangle(PillBrush, null, pill, 3, 3);
        dc.DrawText(ft, new Point(lx, ly));
    }

    /// <summary>1.8.0: a squadmate dot on the tick line, ▲ above it when they're higher (another floor up), ▼ below when lower.</summary>
    private static void DrawSquadPip(DrawingContext dc, Rect tape, double midY, double heading, CompassSquadPip p, double dip, double mapNorth)
    {
        var rel = CompassMath.RelativeBearing(heading, CompassMath.MapHeading(p.WorldYaw, mapNorth));
        var (placed, off, _) = CompassMath.PlaceOnTape(rel);
        double x = tape.X + CompassMath.TapeFraction(placed) * tape.Width;
        byte a = p.Stale ? (byte)0x70 : off ? (byte)0xA0 : (byte)0xFF;
        var brush = new SolidColorBrush(Color.FromArgb(a, SquadColor.R, SquadColor.G, SquadColor.B)); brush.Freeze();
        var edge = new Pen(new SolidColorBrush(Color.FromArgb(a, 0, 0, 0)), 1.2); edge.Freeze();
        double y = midY + 5;
        dc.DrawEllipse(brush, edge, new Point(x, y), off ? 3.5 : 4.5, off ? 3.5 : 4.5);
        if (p.Level is SquadLevel.Above or SquadLevel.Below)
        {
            bool up = p.Level == SquadLevel.Above;
            double ay = up ? y - 7 : y + 7; // tip of the arrow, just above / below the pip
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(x, ay + (up ? -4 : 4)), true, true);
                ctx.LineTo(new Point(x + 4, ay), true, false);
                ctx.LineTo(new Point(x - 4, ay), true, false);
            }
            g.Freeze();
            dc.DrawGeometry(brush, edge, g);
        }
        if (off) return;
        var name = p.Name.Length > 10 ? p.Name[..10] : p.Name;
        var ft = T(name, 9, brush, dip, bold: true);
        dc.DrawText(ft, new Point(Math.Clamp(x + 7, tape.X + 2, tape.Right - ft.Width - 2), y - ft.Height / 2));
    }

    private static FormattedText T(string s, double size, Brush b, double dip, bool bold = false)
    {
        var key = (s, size, bold, dip, b);
        if (TextCache.TryGetValue(key, out var ft)) return ft;
        if (TextCache.Count > 400) TextCache.Clear();
        ft = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? FaceBold : Face, size, b, dip);
        TextCache[key] = ft;
        return ft;
    }
}
