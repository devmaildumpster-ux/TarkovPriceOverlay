using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;
using TarkovOverlay.App.Overlay;

namespace TarkovOverlay.App.Views;

/// <summary>
/// 1.8.3: EFT menu chrome built in code. The signature control is the angled trapezoid tab (straight left edge,
/// 45° diagonal right edge) used across the top of Tarkov's menus: smoky gunmetal when idle, bright silver-white when active.
/// Also metallic panel frames with a header bar, and small monochrome vector icons.
/// </summary>
internal sealed class EftTab : Grid
{
    internal const double Bevel = 16;
    /// <summary>Clean parallel diagonal gap between neighbouring tabs.</summary>
    internal const double Gap = 2;
    private readonly Path _fill = new() { Stretch = Stretch.None, SnapsToDevicePixels = true };
    private readonly Path _edge = new() { Stretch = Stretch.None, StrokeThickness = 1, SnapsToDevicePixels = true };
    private readonly Path _top = new() { Stretch = Stretch.None, StrokeThickness = 1, SnapsToDevicePixels = true };
    private readonly Path? _icon;
    private readonly TextBlock _label;
    private readonly Border? _badge;
    private bool _active;
    private bool _hover;
    private bool _first = true;
    private readonly StackPanel _row;

    public string Label => _label.Text;
    public event Action? Clicked;

    public EftTab(string label, string? iconData = null, string? tip = null, string? badge = null)
    {
        Height = 34;
        Margin = new Thickness(0, 0, -Bevel + Gap, 0);
        Cursor = Cursors.Hand;
        Background = Brushes.Transparent;
        ToolTip = tip;
        _fill.StrokeThickness = 0;
        // 1.8.4: the shapes live in a Canvas, which never sizes itself to its children. Assigning Path.Data makes the
        // Path measure again; as direct Grid children that changed the tab's size, fired SizeChanged, redrew, and so on
        // forever (the v1.8.3 layout loop that starved auto-read).
        var shapes = new Canvas { IsHitTestVisible = false };
        shapes.Children.Add(_fill);
        shapes.Children.Add(_edge);
        shapes.Children.Add(_top);
        Children.Add(shapes);

        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _row = row;
        ApplyPadding();
        if (iconData != null)
        {
            _icon = new Path { Data = Geometry.Parse(iconData), Width = 13, Height = 13, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(_icon);
        }
        _label = new TextBlock
        {
            Text = label.ToUpperInvariant(), FontFamily = Theme.Font, FontSize = 13, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        row.Children.Add(_label);
        if (badge != null)
        {
            _badge = new Border
            {
                Background = Theme.Green, MinWidth = 16, Height = 16, Margin = new Thickness(7, 0, 0, 0), Padding = new Thickness(4, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = badge, FontFamily = Theme.Font, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Theme.OnSilver, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            row.Children.Add(_badge);
        }
        Children.Add(row);
        SizeChanged += (_, _) => Redraw();
        MouseEnter += (_, _) => { _hover = true; Paint(); };
        MouseLeave += (_, _) => { _hover = false; Paint(); };
        MouseLeftButtonUp += (_, _) => Clicked?.Invoke();
        Paint();
    }

    public bool IsActive
    {
        get => _active;
        set { if (_active == value) return; _active = value; Paint(); }
    }

    public void SetBadge(string? text)
    {
        if (_badge == null) return;
        ((TextBlock)_badge.Child).Text = text ?? "";
        _badge.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// Position in the strip. The first tab has a straight vertical left edge; later tabs are parallelograms whose
    /// left edge is the same 45° diagonal as every right edge, so neighbours run parallel with a 2px gap and never overlap.
    /// </summary>
    internal void SetPosition(bool first, bool last)
    {
        _first = first;
        Margin = new Thickness(0, 0, last ? Gap + 4 : -Bevel + Gap, 0);
        ApplyPadding();
        Redraw();
    }

    private void ApplyPadding() =>
        _row.Margin = _first ? new Thickness(11, 0, Bevel + 9, 0) : new Thickness(Bevel + 10, 0, Bevel + 10, 0);

    private double _drawnW = -1, _drawnH = -1;
    private bool _drawnFirst;

    private void Redraw()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 2 * Bevel + 2 || h <= 2) return;
        // Same size and same shape as last time: nothing to redraw.
        if (Math.Abs(w - _drawnW) < 0.25 && Math.Abs(h - _drawnH) < 0.25 && _drawnFirst == _first) return;
        _drawnW = w; _drawnH = h; _drawnFirst = _first;
        // left edge: straight (0,0)->(0,H) for the first tab, diagonal (0,0)->(Bevel,H) afterwards
        double leftBottom = _first ? 0.5 : Bevel;
        var g = Geometry.Parse(FormattableString.Invariant($"M 0.5,0.5 L {w - Bevel},0.5 L {w - 0.5},{h - 0.5} L {leftBottom},{h - 0.5} Z"));
        g.Freeze();
        _fill.Data = g;
        _edge.Data = g;
        var t = Geometry.Parse(FormattableString.Invariant($"M {(_first ? 1 : 1.2)},{1.5} L {w - Bevel - 0.5},{1.5}"));
        t.Freeze();
        _top.Data = t;
    }

    private void Paint()
    {
        if (_active)
        {
            _fill.Fill = Theme.TabActiveGradient;
            _edge.Stroke = Theme.Brush("#8E99A3");
            _top.Stroke = Brushes.White;
            _label.Foreground = Theme.OnSilver;
            _label.FontWeight = FontWeights.Bold;
            if (_icon != null) { _icon.Fill = Theme.OnSilver; _icon.Stroke = Theme.OnSilver; }
            Panel.SetZIndex(this, 2);
        }
        else
        {
            _fill.Fill = _hover ? Theme.TabHoverGradient : Theme.TabGradient;
            _edge.Stroke = Theme.Brush("#0D1115");
            _top.Stroke = Theme.Brush(_hover ? "#5C6A78" : "#4A5560");
            _label.Foreground = _hover ? Brushes.White : Theme.Brush("#CBD3DB");
            _label.FontWeight = FontWeights.SemiBold;
            var ic = _hover ? Brushes.White : Theme.Brush("#CBD3DB");
            if (_icon != null) { _icon.Fill = ic; _icon.Stroke = ic; }
            Panel.SetZIndex(this, _hover ? 1 : 0);
        }
    }
}

/// <summary>A horizontal strip of interlocking angled tabs on the dark menu backdrop.</summary>
internal sealed class EftTabStrip : StackPanel
{
    public EftTabStrip()
    {
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Bottom;
        // Settings adds tabs straight to Children, so position every tab whenever the strip changes.
        Loaded += (_, _) => Arrange();
    }

    protected override void OnVisualChildrenChanged(DependencyObject visualAdded, DependencyObject visualRemoved)
    {
        base.OnVisualChildrenChanged(visualAdded, visualRemoved);
        Arrange();
    }

    private void Arrange()
    {
        var tabs = Children.OfType<EftTab>().ToList();
        for (int i = 0; i < tabs.Count; i++) tabs[i].SetPosition(i == 0, i == tabs.Count - 1);
    }

    public EftTab Add(string label, string? icon, string? tip, Action onClick, string? badge = null)
    {
        var t = new EftTab(label, icon, tip, badge);
        t.Clicked += onClick;
        Children.Add(t);
        return t;
    }
}

internal static class EftChrome
{
    // 14×14 monochrome vector icons (filled unless noted).
    public const string IconItems = "M 2,2 H 12 V 12 H 2 Z M 4,4 V 10 H 10 V 4 Z M 5.5,5.5 H 8.5 V 8.5 H 5.5 Z";
    public const string IconMap = "M 1,3 L 5,1.5 L 9,3 L 13,1.5 V 11 L 9,12.5 L 5,11 L 1,12.5 Z M 5.4,3 V 9.8 M 8.6,4.2 V 11";
    public const string IconQuests = "M 3,1 H 11 V 13 H 3 Z M 5,4 H 9 V 5 H 5 Z M 5,6.5 H 9 V 7.5 H 5 Z M 5,9 H 8 V 10 H 5 Z";
    public const string IconAmmo = "M 5,1 C 5,0 9,0 9,1 V 4 H 5 Z M 5,5 H 9 V 13 H 5 Z";
    public const string IconSettings = "M 7,1 L 8.2,3.1 L 10.6,2.6 L 10.9,5 L 13,6 L 11.6,8 L 13,10 L 10.9,11 L 10.6,13.4 L 8.2,12.9 L 7,15 L 5.8,12.9 L 3.4,13.4 L 3.1,11 L 1,10 L 2.4,8 L 1,6 L 3.1,5 L 3.4,2.6 L 5.8,3.1 Z M 7,5.8 A 2.2,2.2 0 1 0 7,10.2 A 2.2,2.2 0 1 0 7,5.8 Z";
    public const string IconRefresh = "M 7,1.5 A 5.5,5.5 0 1 1 2.2,9.8 L 3.8,8.9 A 3.7,3.7 0 1 0 7,3.3 V 5.5 L 3.5,2.5 L 7,0 Z";
    public const string IconControls = "M 1,3 H 13 V 11 H 1 Z M 3,5 H 4.5 V 6.5 H 3 Z M 5.5,5 H 7 V 6.5 H 5.5 Z M 8,5 H 9.5 V 6.5 H 8 Z M 10.5,5 H 12 V 6.5 H 10.5 Z M 4,8 H 10 V 9.5 H 4 Z";
    public const string IconSearch = "M 6,1 A 5,5 0 1 0 6,11 A 5,5 0 1 0 6,1 Z M 6,2.6 A 3.4,3.4 0 1 1 6,9.4 A 3.4,3.4 0 1 1 6,2.6 Z M 9.6,9 L 13.4,12.8 L 12.8,13.4 L 9,9.6 Z";
    public const string IconSquad = "M 5,2 A 2,2 0 1 0 5,6 A 2,2 0 1 0 5,2 Z M 1,12 C 1,8.5 3,7 5,7 C 7,7 9,8.5 9,12 Z M 10,3 A 1.7,1.7 0 1 0 10,6.4 A 1.7,1.7 0 1 0 10,3 Z M 9.8,7.2 C 11.6,7.4 13,8.8 13,12 H 10 C 10,10 9.8,8.6 9.2,7.6 Z";
    public const string IconPopout = "M 2,2 H 8 V 3.5 H 3.5 V 10.5 H 10.5 V 6 H 12 V 12 H 2 Z M 8.5,2 H 12 V 5.5 H 10.7 V 4.2 L 7.2,7.7 L 6.3,6.8 L 9.8,3.3 H 8.5 Z";
    public const string IconLayers = "M 7,1 L 13,4 L 7,7 L 1,4 Z M 1,6.5 L 7,9.5 L 13,6.5 V 8 L 7,11 L 1,8 Z M 1,9.5 L 7,12.5 L 13,9.5 V 11 L 7,14 L 1,11 Z";

    public static Path Icon(string data, Brush fill, double size = 13) => new()
    {
        Data = Geometry.Parse(data), Fill = fill, Width = size, Height = size, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>Button content: a small vector icon plus an uppercase label.</summary>
    public static StackPanel IconLabel(string icon, string label, Brush? fg = null)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var brush = fg ?? Theme.Brush("#DCE3EA");
        p.Children.Add(new Path { Data = Geometry.Parse(icon), Fill = brush, Stroke = brush, Width = 13, Height = 13, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        p.Children.Add(new TextBlock { Text = label.ToUpperInvariant(), FontFamily = Theme.Font, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = brush, VerticalAlignment = VerticalAlignment.Center });
        return p;
    }

    public static Button IconButton(string icon, string label, RoutedEventHandler onClick, string? tip = null, bool primary = false)
    {
        var b = Ui.Button("", onClick, tip);
        b.Content = IconLabel(icon, label, primary ? Theme.OnSilver : null);
        if (primary && Application.Current?.TryFindResource("T.PrimaryButton") is Style st) b.Style = st;
        b.Padding = new Thickness(10, 4, 11, 4);
        return b;
    }

    /// <summary>Metallic panel header bar: gradient, top highlight, uppercase tracked label with a silver left accent.</summary>
    public static Border Header(string title, UIElement? right = null)
    {
        var dock = new DockPanel { LastChildFill = true };
        if (right != null) { DockPanel.SetDock(right, Dock.Right); dock.Children.Add(right); }
        var label = new TextBlock
        {
            Text = title.ToUpperInvariant(), FontFamily = Theme.Font, FontSize = 11.5, FontWeight = FontWeights.SemiBold,
            Foreground = Theme.AccentLight, VerticalAlignment = VerticalAlignment.Center,
        };
        dock.Children.Add(label);
        var inner = new DockPanel();
        var accent = new Border { Width = 3, Background = Theme.Silver, Margin = new Thickness(0, 0, 8, 0) };
        DockPanel.SetDock(accent, Dock.Left);
        inner.Children.Add(accent);
        inner.Children.Add(dock);
        var grid = new Grid();
        grid.Children.Add(new Border { Background = Theme.HeaderGradient, BorderBrush = Theme.Inset, BorderThickness = new Thickness(0, 0, 0, 1) });
        grid.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, Background = Theme.Highlight, Margin = new Thickness(1, 0, 1, 0) });
        grid.Children.Add(new Border { Child = inner, Padding = new Thickness(8, 5, 8, 5) });
        return new Border { Child = grid };
    }

    /// <summary>Panel frame: gunmetal gradient body, metallic hairline, optional header bar.</summary>
    public static Border Frame(UIElement body, string? title = null, Thickness? margin = null, UIElement? headerRight = null)
    {
        UIElement content = body;
        if (title != null)
        {
            var d = new DockPanel { LastChildFill = true };
            var h = Header(title, headerRight);
            DockPanel.SetDock(h, Dock.Top);
            d.Children.Add(h);
            d.Children.Add(new Border { Child = body, Padding = new Thickness(8) });
            content = d;
        }
        else content = new Border { Child = body, Padding = new Thickness(8) };
        return new Border
        {
            Background = Theme.PanelGradient, BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
            Margin = margin ?? new Thickness(4), Child = content, SnapsToDevicePixels = true,
        };
    }

    /// <summary>Recessed search field with a magnifier icon (the box keeps its own behaviour).</summary>
    public static Border SearchField(TextBox box, string placeholder)
    {
        box.BorderThickness = new Thickness(0);
        box.Background = Brushes.Transparent;
        box.Margin = new Thickness(0);
        box.VerticalContentAlignment = VerticalAlignment.Center;
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var ic = Icon(IconSearch, Theme.Dim, 13);
        ic.Margin = new Thickness(8, 0, 4, 0);
        Grid.SetColumn(ic, 0); g.Children.Add(ic);
        var host = new Grid();
        var ph = new TextBlock { Text = placeholder, FontFamily = Theme.Font, FontSize = 12.5, Foreground = Theme.Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), IsHitTestVisible = false };
        host.Children.Add(box);
        host.Children.Add(ph);
        void Sync() => ph.Visibility = box.Text.Length == 0 && !box.IsKeyboardFocusWithin ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) => Sync();
        box.GotKeyboardFocus += (_, _) => Sync();
        box.LostKeyboardFocus += (_, _) => Sync();
        Sync();
        Grid.SetColumn(host, 1); g.Children.Add(host);
        var outer = new Grid { MinHeight = 30 };
        outer.Children.Add(new Border { Background = Theme.Field, BorderBrush = Theme.Border, BorderThickness = new Thickness(1) });
        outer.Children.Add(new Border { Height = 2, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(1), Background = new SolidColorBrush(Color.FromArgb(0x70, 0, 0, 0)) });
        outer.Children.Add(g);
        return new Border { Child = outer, Margin = new Thickness(0, 0, 0, 6) };
    }

}
