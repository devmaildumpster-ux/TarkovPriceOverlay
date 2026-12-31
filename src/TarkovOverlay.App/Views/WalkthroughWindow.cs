using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TarkovOverlay.App.Native;
using TarkovOverlay.App.Overlay;
using TarkovOverlay.App.Services;
using TarkovOverlay.Core.Help;
using TarkovOverlay.Core.Settings;

namespace TarkovOverlay.App.Views;

/// <summary>
/// First-run walkthrough: a modeless paged tour (Next, Back, Skip, Finish, step counter) with a
/// "Don't show this on launch" checkbox. "Take me there" opens the real screen and outlines the control
/// the step talks about with an adorner, which stays correct on any monitor and DPI because it lives in that control's own visual tree.
/// </summary>
public sealed class WalkthroughWindow : Window
{
    private static WalkthroughWindow? _current;

    private readonly AppServices _s;
    private readonly MainWindow _main;
    private readonly IReadOnlyList<WalkthroughStep> _steps = WalkthroughSteps.All;
    private int _index;
    private readonly TextBlock _counter = Ui.Text("", 11, Theme.Muted);
    private readonly TextBlock _title = Ui.Text("", 17, Theme.Silver, FontWeights.SemiBold, wrap: true);
    private readonly TextBlock _body = Ui.Text("", 12.5, Theme.Text, wrap: true);
    private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _back = Ui.Button("Back", (_, _) => { });
    private readonly Button _next = Ui.Button("Next", (_, _) => { });
    private readonly Button _skip = Ui.Button("Skip", (_, _) => { });
    private readonly Button _go;
    private readonly CheckBox _dontShow;
    private readonly TextBlock _note = Ui.Text("", 11, Theme.Dim, wrap: true);
    private SpotlightAdorner? _spot;
    private UIElement? _spotTarget;

    public static bool IsOpen => _current is { IsLoaded: true };

    /// <summary>Opens the tour (or brings the open one to the front).</summary>
    public static WalkthroughWindow Open(AppServices s, MainWindow main, bool activate = true)
    {
        if (_current is { IsLoaded: true } w)
        {
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
            return w;
        }
        w = new WalkthroughWindow(s, main) { ShowActivated = activate };
        _current = w;
        w.Closed += (_, _) => { if (ReferenceEquals(_current, w)) _current = null; };
        w.Show();
        Log.Write("walkthrough: opened" + (activate ? "" : " (first launch)"));
        return w;
    }

    /// <summary>First launch only: a fresh install with no settings.json from an earlier version.</summary>
    public static bool ShowOnFirstLaunch(AppServices s, MainWindow main)
    {
        if (!WalkthroughPolicy.ShouldAutoShow(s.SettingsFileExistedAtStartup, s.Settings)) return false;
        Open(s, main, activate: false);
        return true;
    }

    private WalkthroughWindow(AppServices s, MainWindow main)
    {
        _s = s; _main = main;
        Title = "Walkthrough";
        Width = 520; Height = 470; MinWidth = 420; MinHeight = 360;
        Background = Theme.WindowGradient;
        Foreground = Theme.Text;
        FontFamily = Theme.Font;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        UseLayoutRounding = true;

        _go = Ui.Button("Take me there", (_, _) => GoThere());
        _dontShow = new CheckBox
        {
            Content = "Don't show this on launch", Foreground = Theme.Text, VerticalAlignment = VerticalAlignment.Center,
            IsChecked = s.Settings.HideWalkthroughOnLaunch,
            ToolTip = "The walkthrough won't open by itself. You can still open it from Settings › Troubleshooting › Help.",
        };

        _back.Click += (_, _) => Move(-1);
        _next.Click += (_, _) => { if (_index >= _steps.Count - 1) Close(); else Move(1); };
        _skip.Click += (_, _) => Close();
        _skip.IsCancel = true;

        var header = EftChrome.Header("Walkthrough", _counter);
        _counter.VerticalAlignment = VerticalAlignment.Center;
        _counter.Margin = new Thickness(0, 0, 4, 0);

        var page = new StackPanel { Margin = new Thickness(18, 14, 18, 8) };
        page.Children.Add(_title);
        _body.Margin = new Thickness(0, 10, 0, 10);
        _body.LineHeight = 18;
        page.Children.Add(_body);
        var goRow = new StackPanel { Orientation = Orientation.Horizontal };
        goRow.Children.Add(_go);
        _note.Margin = new Thickness(10, 0, 0, 0);
        _note.VerticalAlignment = VerticalAlignment.Center;
        goRow.Children.Add(_note);
        page.Children.Add(goRow);

        var nav = new DockPanel { Margin = new Thickness(14, 6, 14, 4), LastChildFill = false };
        DockPanel.SetDock(_dots, Dock.Left); nav.Children.Add(_dots);
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(_skip); right.Children.Add(_back); right.Children.Add(_next);
        foreach (var b in new[] { _skip, _back, _go }) b.Margin = new Thickness(0, 0, 6, 0);
        DockPanel.SetDock(right, Dock.Right); nav.Children.Add(right);

        var opt = new Border { Padding = new Thickness(16, 4, 14, 10), Child = _dontShow };

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        DockPanel.SetDock(opt, Dock.Bottom); root.Children.Add(opt);
        DockPanel.SetDock(nav, Dock.Bottom); root.Children.Add(nav);
        root.Children.Add(new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = new Border { BorderBrush = Theme.Border, BorderThickness = new Thickness(1), Child = root };

        for (int i = 0; i < _steps.Count; i++)
            _dots.Children.Add(new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, Margin = new Thickness(0, 0, 5, 0) });

        SourceInitialized += (_, _) => PlaceOnMainMonitor();
        Loaded += (_, _) => PlaceOnMainMonitor();
        LocationChanged += (_, _) => { };
        Closed += (_, _) =>
        {
            ClearSpotlight();
            WalkthroughPolicy.RecordClosed(_s.Settings, _dontShow.IsChecked == true);
            _s.SaveSoon();
            Log.Write("walkthrough: closed (don't show on launch = " + (_dontShow.IsChecked == true) + ")");
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Right && _index < _steps.Count - 1) { Move(1); e.Handled = true; }
            else if (e.Key == System.Windows.Input.Key.Left && _index > 0) { Move(-1); e.Handled = true; }
        };
        ShowStep(0);
    }

    private void Move(int d)
    {
        int n = Math.Clamp(_index + d, 0, _steps.Count - 1);
        if (n != _index) ShowStep(n);
    }

    private void ShowStep(int i)
    {
        _index = i;
        var st = _steps[i];
        _counter.Text = "Step " + (i + 1) + " of " + _steps.Count;
        _title.Text = st.Title;
        _body.Text = st.Body;
        _back.IsEnabled = i > 0;
        _next.Content = i == _steps.Count - 1 ? "Finish" : "Next";
        _skip.Visibility = i == _steps.Count - 1 ? Visibility.Hidden : Visibility.Visible;
        _go.Visibility = st.Target == WalkthroughTarget.None ? Visibility.Collapsed : Visibility.Visible;
        _go.Content = st.TargetLabel ?? "Take me there";
        _note.Text = "";
        for (int k = 0; k < _dots.Children.Count; k++)
            ((System.Windows.Shapes.Ellipse)_dots.Children[k]).Fill = k == i ? Theme.Gold : k < i ? Theme.Accent : Theme.Border;
        ClearSpotlight();
    }

    private void GoThere()
    {
        var st = _steps[_index];
        try
        {
            switch (st.Target)
            {
                case WalkthroughTarget.Controls:
                    ControlsWindow.Open(_s, _main);
                    break;
                case WalkthroughTarget.SettingsOverlay:
                    _main.OpenSettings(SettingsTab.Overlay);
                    break;
                case WalkthroughTarget.SettingsMap:
                    _main.OpenSettings(SettingsTab.Map);
                    break;
                case WalkthroughTarget.SettingsTroubleshooting:
                    _main.OpenSettings(SettingsTab.Troubleshooting);
                    break;
                case WalkthroughTarget.MapTab:
                    _main.ShowMainTab("map");
                    break;
                case WalkthroughTarget.Quests:
                    _main.ShowMainTab("quests");
                    break;
                case WalkthroughTarget.Squad:
                    _main.ShowMainTab("map");
                    if (Map.MapFeature.Instance is { } mf) Map.SquadWindow.Open(mf.Squad, _main);
                    break;
            }
        }
        catch (Exception ex) { Log.Write("walkthrough: navigation failed: " + ex.Message); }

        ClearSpotlight();
        if (st.HighlightText is not { } text) { Activate(); return; }
        // Let the target window lay out (settings pages build lazily), then outline the control.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            try
            {
                var target = FindByText(text);
                if (target == null) { _note.Text = ""; return; }
                target.BringIntoView();
                var layer = AdornerLayer.GetAdornerLayer(target);
                if (layer == null) return;
                _spot = new SpotlightAdorner(target);
                _spotTarget = target;
                layer.Add(_spot);
            }
            catch (Exception ex) { Log.Write("walkthrough: highlight skipped: " + ex.Message); }
            finally { Activate(); }
        });
    }

    private void ClearSpotlight()
    {
        if (_spot != null && _spotTarget != null)
        {
            try { AdornerLayer.GetAdornerLayer(_spotTarget)?.Remove(_spot); } catch { }
        }
        _spot = null; _spotTarget = null;
    }

    /// <summary>Finds a visible control in any open window whose own text (or a direct child TextBlock) equals the label.</summary>
    private FrameworkElement? FindByText(string text)
    {
        foreach (Window w in Application.Current.Windows)
        {
            if (ReferenceEquals(w, this) || !w.IsVisible) continue;
            if (Search(w, text, 0) is { } hit) return hit;
        }
        return null;
    }

    private static FrameworkElement? Search(DependencyObject d, string text, int depth)
    {
        if (depth > 60) return null;
        int n = VisualTreeHelper.GetChildrenCount(d);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is FrameworkElement fe && fe.IsVisible && fe.ActualWidth > 0 && Matches(fe, text))
                return fe is TextBlock && VisualTreeHelper.GetParent(fe) is FrameworkElement p && p is not Panel ? p : fe;
            if (Search(c, text, depth + 1) is { } hit) return hit;
        }
        return null;
    }

    private static bool Matches(FrameworkElement fe, string text)
    {
        string? own = fe switch
        {
            TextBlock tb => tb.Text,
            ContentControl { Content: string s } => s,
            HeaderedContentControl { Header: string h } => h,
            _ => null,
        };
        if (own != null && Same(own, text)) return true;
        if (fe is ContentControl { Content: Panel panel })
            foreach (var child in panel.Children)
                if (child is TextBlock t && Same(t.Text, text)) return true;
        if (fe is HeaderedContentControl { Header: TextBlock ht } && Same(ht.Text, text)) return true;
        return false;
    }

    private static bool Same(string a, string b) =>
        string.Equals(a.Trim().TrimEnd(':', ' '), b.Trim(), StringComparison.OrdinalIgnoreCase)
        || a.Trim().StartsWith(b, StringComparison.OrdinalIgnoreCase) && b is "Squad" or "Troubleshooting";

    /// <summary>
    /// Puts the tour on the monitor the main window is on, at that monitor's bottom-right of the work area,
    /// using physical pixels so mixed-DPI multi-monitor setups land correctly.
    /// </summary>
    private void PlaceOnMainMonitor()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            var mainHwnd = new WindowInteropHelper(_main).Handle;
            NativeMethods.RECT anchor;
            if (mainHwnd != IntPtr.Zero && _main.IsVisible && NativeMethods.GetWindowRect(mainHwnd, out anchor)) { }
            else
            {
                NativeMethods.GetCursorPos(out var pt);
                anchor = new NativeMethods.RECT { Left = pt.X, Top = pt.Y, Right = pt.X + 1, Bottom = pt.Y + 1 };
            }
            var mon = NativeMethods.MonitorFromPoint(new NativeMethods.POINT { X = (anchor.Left + anchor.Right) / 2, Y = (anchor.Top + anchor.Bottom) / 2 }, 2);
            var mi = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            if (mon == IntPtr.Zero || !NativeMethods.GetMonitorInfo(mon, ref mi)) return;
            var work = mi.rcWork;
            if (!NativeMethods.GetWindowRect(hwnd, out var me)) return;
            int w = me.Right - me.Left, h = me.Bottom - me.Top;
            // Shrink to the work area if the monitor is small (high DPI on a small screen).
            int margin = 24;
            if (w > work.Right - work.Left - margin * 2 || h > work.Bottom - work.Top - margin * 2)
            {
                w = Math.Min(w, work.Right - work.Left - margin * 2);
                h = Math.Min(h, work.Bottom - work.Top - margin * 2);
            }
            int x = work.Right - w - margin;
            int y = work.Bottom - h - margin;
            NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h, 0x0004 | 0x0010); // SWP_NOZORDER | SWP_NOACTIVATE
        }
        catch (Exception ex) { Log.Write("walkthrough: placement fallback: " + ex.Message); }
    }

    private sealed class SpotlightAdorner : Adorner
    {
        private static readonly Pen Pen = MakePen();
        private static Pen MakePen()
        {
            var p = new Pen(Theme.Gold, 2.5);
            p.Freeze();
            return p;
        }
        public SpotlightAdorner(UIElement adorned) : base(adorned) { IsHitTestVisible = false; }
        protected override void OnRender(DrawingContext dc)
        {
            var r = new Rect(-5, -5, AdornedElement.RenderSize.Width + 10, AdornedElement.RenderSize.Height + 10);
            dc.DrawRoundedRectangle(null, Pen, r, 4, 4);
        }
    }
}
