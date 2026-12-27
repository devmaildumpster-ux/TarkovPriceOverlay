using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using TarkovOverlay.App.Native;
using TarkovOverlay.App.Overlay;
using TarkovOverlay.App.Services;
using TarkovOverlay.Core.Catalog;
using TarkovOverlay.Core.Economics;
using TarkovOverlay.Core.Indexes;
using TarkovOverlay.Core.Matching;
using TarkovOverlay.Core.Presentation;
using TarkovOverlay.Core.Settings;

namespace TarkovOverlay.App.Views;

/// <summary>
/// Main window: a slim header (mode badge, shortcut, auto-hover, price status, Refresh prices, Settings…), the map,
/// typed search, results, tracked requirements, the scrollable detail card and the last-lookup diagnostics.
/// 1.1.4: the rarely changed options moved to Settings… (Views/SettingsWindow.cs); the map got their space.
/// </summary>
public sealed class MainWindow : Window
{
    private readonly AppServices _s;
    private readonly HotkeyManager _hotkey;
    private readonly LookupController _lookup;
    private readonly TextBlock _modeBadge = Ui.Text("", 12, Theme.Window, FontWeights.Bold);
    private readonly Border _modeBadgeBox = new() { Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(0, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Background = Theme.SilverGradient };
    private readonly TextBlock _hotkeyText = Ui.Text("", 12, Theme.Text, FontWeights.SemiBold);
    private readonly TextBlock _autoText = Ui.Text("", 12, Theme.Text);
    private readonly TextBlock _dataState = Ui.Text("", 12, Theme.Muted);
    private readonly TextBlock _warn = Ui.Text("", 11.5, Theme.Warn, wrap: true);
    // 1.2.6: "Update available" strip under the header (hidden unless a newer release exists)
    private readonly Border _updateBar = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 0), Padding = new Thickness(8, 3, 6, 3), BorderThickness = new Thickness(1) };
    private readonly TextBlock _updateText = Ui.Text("", 12, Theme.Text, FontWeights.SemiBold);
    private bool _updateDismissed;
    private readonly TextBox _search = new() { FontSize = 13, ToolTip = "Search by name or shorthand" };
    private readonly TextBlock _resultsHeader = Ui.SectionLabel("Results");
    private readonly ListBox _results = new() { MinHeight = 160 };
    private readonly ListBox _tracked = new() { MinHeight = 120 };
    private readonly StackPanel _detail = new();
    private readonly TextBlock _diagText = Ui.Text("No lookup yet. Press the shortcut while hovering an item in Tarkov.", 11, Theme.Muted, wrap: true);
    private readonly DispatcherTimer _searchDebounce = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private readonly DispatcherTimer _refreshTimer = new() { Interval = CatalogService.RefreshInterval };
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(30) };
    private CatalogItem? _selected;
    private CancellationTokenSource? _historyCts;
    private LookupReport? _lastReport;
    private FloatingCardWindow? _floating;

    private readonly CursorCardWindow _card;
    private readonly AutoReader _auto;

    private readonly ShellFeatures? _shell;
    private readonly DispatcherTimer _autoModeDebounce = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private string? _pendingLoggedMode;

    public MainWindow(AppServices services, HotkeyManager hotkey, LookupController lookup, CursorCardWindow card, AutoReader auto, ShellFeatures? shell = null)
    {
        _s = services; _hotkey = hotkey; _lookup = lookup; _card = card; _auto = auto; _shell = shell;
        Title = "Tarkov Price Overlay";
        Width = 1040; Height = 760; MinWidth = 820; MinHeight = 560;
        Background = Theme.WindowGradient; Foreground = Theme.Text; FontFamily = Theme.Font;
        // 1.8.1: ignore a saved position that is off every monitor (e.g. -32000,-32000 saved when closed while minimized).
        if (WindowPlacementUi.CanRestore(_s.Settings.MainLeft, _s.Settings.MainTop, Width, Height))
        { Left = _s.Settings.MainLeft!.Value; Top = _s.Settings.MainTop!.Value; WindowStartupLocation = WindowStartupLocation.Manual; }
        else
        {
            if (_s.Settings.MainLeft != null || _s.Settings.MainTop != null)
                Log.Write($"window: saved main window position {_s.Settings.MainLeft},{_s.Settings.MainTop} is off-screen; opening centered instead");
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        
        
        Content = BuildLayout();

        ControlsWindow.MainHotkey = _hotkey;
        SettingsWindow.Host = new SettingsHost(_s, _hotkey, _auto, _card, () => _selected, SwitchModeAsync, OpenSavedImage, UpdateHeader,
            _shell, () => { if (_selected != null) Select(_selected, keepScroll: true); });
        _card.CardOpacity = _s.Settings.EffectiveCardOpacityPercent / 100.0;

        // 1.2.0: minimize to tray, tray menu
        if (_shell != null)
        {
            _shell.ShowMain = () => { Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate(); };
            _shell.OpenSettings = () => OpenSettings();
            _shell.OpenControls = () => ControlsWindow.Open(_s, this);
            _shell.Quit = Close;
            StateChanged += (_, _) =>
            {
                if (WindowState == WindowState.Minimized && _s.Settings.MinimizeToTray)
                {
                    _shell.ApplyTray();
                    if (_shell.TrayVisible) { Hide(); Services.Log.Write("tray: main window minimized to the tray"); }
                }
            };
        }
        // 1.2.0: progress changes (Quests… / Hideout…) refresh the open detail card
        _s.Hideout.Changed += _ => Dispatcher.BeginInvoke(() => { if (_selected != null) Select(_selected, keepScroll: true); });
        if (Map.MapFeature.Instance is { } mf)
        {
            mf.Progress.Changed += _ => Dispatcher.BeginInvoke(() => { if (_selected != null) Select(_selected, keepScroll: true); });
            // 1.2.0: follow PvP/PvE from Tarkov's log (debounced: catching up on an old log replays several lines)
            mf.SessionModeLogged += (mode, initial) => { _pendingLoggedMode = mode; _autoModeDebounce.Stop(); _autoModeDebounce.Start(); };
        }
        _autoModeDebounce.Tick += async (_, _) =>
        {
            _autoModeDebounce.Stop();
            var d = TarkovOverlay.Core.Settings.ModeAutoSwitch.Decide(_s.Settings.AutoDetectMode, _s.Settings.ModeId, _pendingLoggedMode);
            if (d.SwitchTo is not { } to) { if (_pendingLoggedMode != null) Services.Log.Write($"mode auto-detect: log says {_pendingLoggedMode}; {d.Reason}"); return; }
            Services.Log.Write($"mode auto-detect: switching {_s.Settings.ModeId} → {to} ({d.Reason})");
            await SwitchModeAsync(GameMode.FromId(to));
        };
        _search.TextChanged += (_, _) => { _searchDebounce.Stop(); _searchDebounce.Start(); };
        _searchDebounce.Tick += (_, _) => { _searchDebounce.Stop(); RunSearch(); };
        _results.SelectionChanged += (_, _) => { if (_results.SelectedItem is ListBoxItem { Tag: CatalogItem it }) Select(it); };
        _refreshTimer.Tick += async (_, _) => await _s.Catalog.RefreshNowAsync(manual: false); // 1.2.5: sends nothing while tarkov.dev is down
        _refreshTimer.Start();
        _clock.Tick += (_, _) =>
        {
            UpdateDataState(_s.Catalog.State);
            // Tesseract is the fallback engine; free its native model after 3 idle minutes (reloads on demand).
            if (_s.Tesseract.ReleaseIfIdle(TimeSpan.FromMinutes(3))) Log.Write("memory: released idle Tesseract engine");
        };
        _clock.Start();

        _s.Catalog.StateChanged += st => Dispatcher.BeginInvoke(() => { UpdateDataState(st); UpdateModeBadge(); });
        // 1.2.5: outage banner follows the availability gate (down / next check / recovered), countdown every 15 s while down
        _s.Availability.Changed += a => Dispatcher.BeginInvoke(() =>
        {
            UpdateDataState(_s.Catalog.State);
            _clock.Interval = a.IsUp ? TimeSpan.FromSeconds(30) : TimeSpan.FromSeconds(15);
            if (_selected != null) Select(_selected, keepScroll: true); // card notice
        });
        _s.Catalog.ManualCheckDone += (ok, wait) => Dispatcher.BeginInvoke(() =>
        {
            UpdateDataState(_s.Catalog.State);
            if (ok == null) _dataState.Text += $" · checked under 30 s ago (try again {PriceStatus.In(wait)})";
            else if (ok == false) _dataState.Text += " · checked just now: still unavailable";
        });
        _s.Catalog.ContextChanged += _ => Dispatcher.BeginInvoke(() => { RunSearch(); RefreshTracked(); if (_selected != null) Select(_s.Catalog.Context?.Snapshot.Item(_selected.Id), keepScroll: true); });
        _lookup.Completed += r => Dispatcher.BeginInvoke(() => ShowReport(r));
        _lookup.CandidatesFound += m => Dispatcher.BeginInvoke(() => ShowCandidates(m));
        // 1.8.1: never save minimized coordinates (-32000); maximized windows save where they were before.
        void RememberPosition()
        {
            if (WindowPlacementUi.PositionToSave(this) is not { } p) return;
            if (_s.Settings.MainLeft == p.Left && _s.Settings.MainTop == p.Top) return;
            _s.Settings.MainLeft = p.Left; _s.Settings.MainTop = p.Top; _s.SaveSoon();
        }
        LocationChanged += (_, _) => RememberPosition();
        StateChanged += (_, _) => RememberPosition();
        Closing += (_, _) => RememberPosition();
        Closed += (_, _) => { _floating?.Close(); };

        // 1.2.6: release check after the window is up (background, 5 s timeout, silent on failure, never activates a window)
        _s.UpdateResultChanged += r => Dispatcher.BeginInvoke(() => ShowUpdate(r));
        Loaded += (_, _) => { if (_s.Settings.CheckForUpdates) _ = _s.CheckForUpdatesAsync(); };
        // 1.2.8: Update now
        _s.SelfUpdateChanged += st => Dispatcher.BeginInvoke(() => ShowSelfUpdate(st));
        _s.ExitForUpdate = () => Dispatcher.BeginInvoke(() => { Log.Write("update: closing for the updater"); Close(); });
        if (_s.LastUpdateOutcome is { } outcome) ShowUpdatedNote(outcome);

        UpdateHeader();
        RefreshTracked();
    }

    private void ShowUpdate(Core.Updates.UpdateCheckResult r)
    {
        if (_s.SelfUpdateState.Busy) return;
        if (!r.ShowBanner || _updateDismissed || r.Latest is not { } latest) { if (_updateNote == null) _updateBar.Visibility = Visibility.Collapsed; return; }
        _updateNote = null;
        bool back = latest < r.Current;
        SetUpdateBar(back ? $"Switch back to stable {latest} (you have {r.Current})" : $"Update available: {latest} (you have {r.Current})",
            (back ? $"The latest stable release is {latest}.\n" : "A newer version is on GitHub.\n") + $"Update now downloads it from GitHub, checks it, installs it and restarts the overlay (your settings are kept).\nRelease page opens it in your browser instead.\n{r.Url}",
            false,
            Ui.Button(back ? "Switch to stable" : "Update now", (_, _) => _ = _s.UpdateNowAsync(), $"Download {latest} from GitHub, install it and restart the overlay"),
            Ui.Button("Release page", (_, _) => LinkLauncher.OpenRelease(r.Url), "Open the release page in your browser (manual download)"),
            Ui.Button("Skip this version", (_, _) => _s.SkipUpdate(latest), "Don't show this version again (a later one will show)"),
            CloseButton());
        _updateBar.Tag = r;
    }

    /// <summary>1.2.8: progress / errors of Update now in the same strip.</summary>
    private void ShowSelfUpdate(SelfUpdateStatus st)
    {
        switch (st.Phase)
        {
            case SelfUpdatePhase.Working:
                SetUpdateBar(st.Text, "Downloading from GitHub. Nothing changes until the download is checked; Cancel stops it.", false,
                    Ui.Button("Cancel", (_, _) => _s.CancelUpdate(), "Stop the download; nothing is installed"));
                _updateProgress.Visibility = Visibility.Visible;
                _updateProgress.IsIndeterminate = st.Fraction == null;
                if (st.Fraction is { } f) _updateProgress.Value = f * 100;
                break;
            case SelfUpdatePhase.Restarting:
                SetUpdateBar(st.Text, null, false);
                break;
            case SelfUpdatePhase.Failed:
                SetUpdateBar("Update failed: " + st.Text, "Nothing was changed. Details are in overlay.log.", true,
                    Ui.Button("Try again", (_, _) => _ = _s.UpdateNowAsync(), "Run Update now again"),
                    Ui.Button("Release page", (_, _) => LinkLauncher.OpenRelease((_updateBar.Tag as Core.Updates.UpdateCheckResult)?.Url ?? Core.Updates.UpdateChecker.ReleasesPage), "Download it by hand instead"),
                    CloseButton());
                break;
            case SelfUpdatePhase.Cancelled:
                if (_updateBar.Tag is Core.Updates.UpdateCheckResult r) ShowUpdate(r); else _updateBar.Visibility = Visibility.Collapsed;
                _updateText.Text += " · update cancelled";
                break;
        }
    }

    /// <summary>1.2.8: after the updater relaunched the app: "Updated to X.Y.Z" (or why it didn't install).</summary>
    private void ShowUpdatedNote(Core.Updates.UpdateOutcome o)
    {
        _updateNote = o;
        var cur = Core.Updates.UpdateChecker.CurrentVersion;
        if (o.Ok)
            SetUpdateBar($"Updated to {cur} ✓ (from {o.FromVersion})", "Update now installed it; your settings were kept.", false,
                Ui.Button("What's new", (_, _) => LinkLauncher.OpenRelease($"{Core.Updates.UpdateChecker.ReleasesPage}/tag/v{cur}"), "Open this version's release notes"),
                CloseButton());
        else
            SetUpdateBar($"The update to {o.ToVersion} didn't install{(o.RolledBack ? " (rolled back)" : "")}: {o.Error} You still have {cur}.", "Details are in overlay.log (lines starting updater:).", true,
                Ui.Button("Release page", (_, _) => LinkLauncher.OpenRelease(Core.Updates.UpdateChecker.ReleasesPage), "Download it by hand instead"),
                CloseButton());
    }

    private Core.Updates.UpdateOutcome? _updateNote;
    private readonly ProgressBar _updateProgress = new() { Height = 4, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 3, 0, 0), Visibility = Visibility.Collapsed, Foreground = Theme.Green, Background = Theme.Window, BorderThickness = new Thickness(0) };
    private readonly StackPanel _updateButtons = new() { Orientation = Orientation.Horizontal };

    private Button CloseButton() => Ui.Button("×", (_, _) => { _updateDismissed = true; _updateNote = null; _updateBar.Visibility = Visibility.Collapsed; }, "Hide until next launch");

    private void SetUpdateBar(string text, string? tip, bool warn, params Button[] buttons)
    {
        _updateText.Text = text;
        _updateBar.ToolTip = tip;
        _updateBar.Background = warn ? new SolidColorBrush(Color.FromArgb(0x33, 0xD4, 0x94, 0x3A)) : new SolidColorBrush(Color.FromArgb(0x33, 0x76, 0xA3, 0x5E));
        _updateBar.BorderBrush = warn ? Theme.Warn : Theme.Green;
        _updateButtons.Children.Clear();
        foreach (var b in buttons) _updateButtons.Children.Add(b);
        _updateProgress.Visibility = Visibility.Collapsed;
        _updateBar.Visibility = Visibility.Visible;
    }

    private Border BuildUpdateBar()
    {
        _updateBar.Background = new SolidColorBrush(Color.FromArgb(0x33, 0x76, 0xA3, 0x5E));
        _updateBar.BorderBrush = Theme.Green;
        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_updateButtons, Dock.Right);
        row.Children.Add(_updateButtons);
        _updateText.VerticalAlignment = VerticalAlignment.Center;
        _updateText.TextWrapping = TextWrapping.Wrap;
        row.Children.Add(_updateText);
        var col = new StackPanel();
        col.Children.Add(row);
        col.Children.Add(_updateProgress);
        _updateBar.Child = col;
        return _updateBar;
    }

    /// <summary>Settings… › Game mode: prices/cards switch, and outside a raid the map reloads for the new mode.</summary>
    private async Task SwitchModeAsync(GameMode gm)
    {
        if (gm.Id == _s.Catalog.Mode.Id && gm.Id == _s.Settings.ModeId) return;
        _s.Settings.ModeId = gm.Id; _s.SaveSoon();
        _historyCts?.Cancel();
        UpdateModeBadge();
        Map.MapFeature.Instance?.AppModeChanged();
        await _s.Catalog.SwitchModeAsync(gm);
        UpdateHeader();
    }

    public void OpenSettings(SettingsTab tab = SettingsTab.Overlay) => SettingsWindow.Open(tab, this);

    // ---------------- layout ----------------
    private readonly Grid _body = new();
    private readonly Dictionary<string, EftTab> _mainTabs = new();
    private UIElement? _itemsPage;
    private UIElement? _mapPage;
    private string _mainTab = "items";

    /// <summary>Currently shown main tab: items, map, quests, ammo or settings.</summary>
    public string CurrentMainTab => _mainTab;

    private UIElement BuildLayout()
    {
        // Left: search, results, tracked
        var left = new DockPanel();
        var searchBox = new StackPanel();
        searchBox.Children.Add(EftChrome.SearchField(_search, "Search by name or shorthand"));
        searchBox.Children.Add(_resultsHeader);
        _resultsHeader.Margin = new Thickness(2, 0, 0, 4);
        DockPanel.SetDock(searchBox, Dock.Top);
        left.Children.Add(searchBox);
        var trackedBox = new StackPanel();
        var trackedLabel = Ui.SectionLabel("Tracked requirements");
        trackedLabel.Margin = new Thickness(2, 8, 0, 4);
        trackedBox.Children.Add(trackedLabel);
        trackedBox.Children.Add(_tracked);
        _tracked.MaxHeight = 220;
        DockPanel.SetDock(trackedBox, Dock.Bottom);
        left.Children.Add(trackedBox);
        left.Children.Add(_results);
        var leftPanel = EftChrome.Frame(left, "Item search", new Thickness(0, 0, 8, 0));

        // Right: detail + diagnostics
        var right = new DockPanel();
        var diag = new Expander { Header = Ui.SectionLabel("Last lookup"), Foreground = Theme.Text, IsExpanded = false };
        var diagStack = new StackPanel();
        diagStack.Children.Add(_diagText);
        diagStack.Children.Add(Ui.Row(Ui.Button("Export last capture…", (_, _) => ExportLastCapture(), "Explicitly save the last title crop and report for troubleshooting")));
        diag.Content = new ScrollViewer { Content = diagStack, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        DockPanel.SetDock(diag, Dock.Bottom);
        right.Children.Add(diag);
        _detail.Children.Add(Ui.Text("Search for an item, or press the shortcut over a Tarkov tooltip.", 12, Theme.Muted, wrap: true));
        _detail.HorizontalAlignment = HorizontalAlignment.Left;
        right.Children.Add(new ScrollViewer { Content = _detail, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(6, 4, 4, 4) });
        var rightPanel = EftChrome.Frame(right, "Item details", new Thickness(0));

        var items = new Grid();
        items.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(400), MinWidth = 300 });
        items.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 320 });
        Grid.SetColumn(leftPanel, 0); items.Children.Add(leftPanel);
        Grid.SetColumn(rightPanel, 1); items.Children.Add(rightPanel);
        _itemsPage = items;
        _body.Children.Add(items);

        if (Map.MapFeature.Instance is { } map)
        {
            _mapPage = Map.MainMapLayout.Build(map);
            _mapPage.Visibility = Visibility.Collapsed;
            _body.Children.Add(_mapPage);
        }

        var outer = new DockPanel();
        var top = BuildTopBar();
        DockPanel.SetDock(top, Dock.Top);
        outer.Children.Add(top);
        _body.Margin = new Thickness(8, 8, 8, 8);
        outer.Children.Add(_body);
        outer.Background = Theme.WindowGradient;
        ShowMainTab("items");
        return outer;
    }

    /// <summary>
    /// Switch the main window tab. ITEMS and MAP swap the body; QUESTS, AMMO and SETTINGS open their windows
    /// (the same windows the old buttons, the map's More menu and the hotkeys open) and keep the current page.
    /// </summary>
    public void ShowMainTab(string tab)
    {
        if (tab == "quests") { Map.MapFeature.Instance?.OpenQuests(); SyncTabHighlight(); return; }
        if (tab == "ammo") { OpenAmmoChart(); SyncTabHighlight(); return; }
        if (tab == "settings") { OpenSettings(); SyncTabHighlight(); return; }
        if (tab == "map" && _mapPage == null) tab = "items";
        _mainTab = tab;
        if (_itemsPage != null) _itemsPage.Visibility = tab == "items" ? Visibility.Visible : Visibility.Collapsed;
        if (_mapPage != null) _mapPage.Visibility = tab == "map" ? Visibility.Visible : Visibility.Collapsed;
        SyncTabHighlight();
    }

    private void SyncTabHighlight()
    {
        foreach (var (k, t) in _mainTabs) t.IsActive = k == _mainTab;
    }

    private void OpenAmmoChart()
    {
        var snap = _s.Catalog.Context?.Snapshot;
        var round = _s.LastItem != null && snap != null ? TarkovOverlay.Core.Ammo.AmmoChart.RoundOf(_s.LastItem, snap) : null;
        AmmoChartWindow.Open(_s, this, round?.Ammo?.Caliber, round?.Id, fromHotkey: false);
    }

    /// <summary>
    /// EFT-style top chrome: angled trapezoid tabs (Items · Map · Quests · Ammo · Settings) on the left,
    /// metallic utility buttons and the status strip (mode, shortcut, auto-hover, prices) on the right.
    /// </summary>
    private FrameworkElement BuildTopBar()
    {
        var bar = new DockPanel { LastChildFill = true };

        var buttons = Ui.Row(
            EftChrome.IconButton(EftChrome.IconControls, "Controls", (_, _) => ControlsWindow.Open(_s, this), "Every hotkey, mouse control and button, with your current keys"),
            EftChrome.IconButton(EftChrome.IconRefresh, "", async (_, _) => await _s.Catalog.RefreshNowAsync(), "Refresh prices: download fresh prices now"));
        buttons.VerticalAlignment = VerticalAlignment.Center;
        buttons.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);

        _modeBadgeBox.Child = _modeBadge;
        _modeBadgeBox.Cursor = System.Windows.Input.Cursors.Hand;
        _modeBadgeBox.ToolTip = "Game mode for prices, cards and the map — change it in Settings…";
        _modeBadgeBox.MouseLeftButtonUp += (_, _) => OpenSettings();
        _modeBadge.FontSize = 11.5;
        var info = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        info.Children.Add(_autoText);
        info.Children.Add(Ui.Text("   ·   ", 12, Theme.Dim));
        info.Children.Add(_dataState);
        info.Children.Add(Ui.Text("   ·   ", 12, Theme.Dim));
        info.Children.Add(Ui.Text("SHORTCUT ", 10.5, Theme.Dim));
        info.Children.Add(_hotkeyText);
        info.Children.Add(new Border { Width = 8 });
        info.Children.Add(_modeBadgeBox);
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(info);
        col.Children.Add(_warn);
        bar.Children.Add(col);

        var tabs = new EftTabStrip { Margin = new Thickness(10, 6, 0, 0) };
        _mainTabs["items"] = tabs.Add("Items", EftChrome.IconItems, "Flea and trader prices: search, results, tracked requirements and item details", () => ShowMainTab("items"));
        if (Map.MapFeature.Instance != null)
            _mainTabs["map"] = tabs.Add("Map", EftChrome.IconMap, "The 2D map: extracts, quests, loot, your position and squad", () => ShowMainTab("map"));
        if (Map.MapFeature.Instance != null)
            _mainTabs["quests"] = tabs.Add("Quests", EftChrome.IconQuests, "Quest tracker: pick the quests shown on the map", () => ShowMainTab("quests"));
        _mainTabs["ammo"] = tabs.Add("Ammo", EftChrome.IconAmmo, "Compare every ammo type of a caliber (penetration, damage, armor classes, this mode's prices). Shortcut: " + _s.Settings.EffectiveAmmoChartHotkey, () => ShowMainTab("ammo"));
        _mainTabs["settings"] = tabs.Add("Settings", EftChrome.IconSettings, "Shortcut, game mode, card size and dismiss rules, auto-read timing, map & screenshots, troubleshooting", () => ShowMainTab("settings"));
        DockPanel.SetDock(tabs, Dock.Left);
        bar.Children.Insert(0, tabs);

        var stack = new DockPanel { LastChildFill = true };
        var update = BuildUpdateBar();
        update.Margin = new Thickness(8, 6, 8, 0);
        DockPanel.SetDock(update, Dock.Bottom);
        stack.Children.Add(update);
        stack.Children.Add(bar);
        return new Border
        {
            Background = Theme.HeaderGradient, BorderBrush = Theme.Inset, BorderThickness = new Thickness(0, 0, 0, 1),
            Child = stack, Padding = new Thickness(0, 0, 8, 0),
        };
    }


    // ---------------- status ----------------
    /// <summary>Header + warning refresh (also called by Settings… after every change).</summary>
    public void UpdateHeader()
    {
        UpdateModeBadge();
        var (hk, hkWarn) = HotkeyStatus(_hotkey, _s.Settings.HotkeyEnabled);
        _hotkeyText.Text = hk;
        _hotkeyText.Foreground = hkWarn ? Theme.Warn : _s.Settings.HotkeyEnabled ? Theme.Text : Theme.Muted;
        _hotkeyText.ToolTip = string.Join("\n", _hotkey.Attempts);
        var st = _s.Settings;
        _autoText.Text = st.AutoReadEnabled ? $"Auto-hover on ({st.EffectiveAutoDwellMs} ms)" : "Auto-hover off";
        _autoText.Foreground = st.AutoReadEnabled ? Theme.Green : Theme.Muted;
        _autoText.ToolTip = st.AutoReadEnabled
            ? $"Cards show when an item's name tooltip appears. Rest {st.EffectiveAutoDwellMs} ms, wait for tooltip up to {st.EffectiveAutoMaxTooltipWaitMs} ms; card {(st.DismissOnMove ? $"hides after {st.EffectiveMoveTolerancePx} px of mouse movement" : "stays when the mouse moves")}. Change in Settings…"
            : "Press the shortcut over an item tooltip for a card. Turn auto-hover on in Settings…";
        UpdateDataState(_s.Catalog.State);
        UpdateOcrState();
    }

    private void UpdateModeBadge()
    {
        var gm = GameMode.FromId(_s.Settings.ModeId);
        _modeBadge.Text = gm.ShortCue;
        // 1.8.3: silver pill for PvP, steel-blue for PvE, dark bold text.
        _modeBadgeBox.Background = gm.Id == GameMode.Regular.Id ? Theme.SilverGradient : Theme.Squad;
        _modeBadge.Foreground = gm.Id == GameMode.Regular.Id ? Theme.OnSilver : Theme.Window;
        _modeBadgeBox.ToolTip = $"{gm.DisplayName} — prices, cards and the map use this mode. Change it in Settings…";
    }

    /// <summary>Text for the shortcut state, shared by the header and Settings….</summary>
    internal static (string Text, bool Warn) HotkeyStatus(HotkeyManager hotkey, bool enabled)
    {
        if (!enabled) return ("off", false);
        if (hotkey.Active is { } a) return (a.Label, false);
        return ("none available", true);
    }

    private void UpdateDataState(DataState st)
    {
        var now = DateTimeOffset.UtcNow;
        var ctx = _s.Catalog.Context;
        var a = _s.Availability.State;
        var (text, level) = PriceStatus.Bar(st, a, ctx?.Snapshot.FetchedAt, _s.NewestScan(ctx), now);
        _dataState.Text = text;
        _dataState.ToolTip = !a.IsUp
            ? $"{GameMode.FromId(st.ModeId).DisplayName} prices. {FeedAvailability.Describe(a.Kind)} since {(a.DownSince is { } ds ? PriceStatus.Clock(ds) : "—")} ({a.Reason}).\nThe app isn't sending requests; it checks by itself (1, 2, 5, 10, then every 15 min) and refreshes as soon as tarkov.dev is back.\nRefresh prices = one check now (at most every 30 s). Cards keep showing the last prices."
            : level == StatusLevel.Warn && PriceStatus.ScansPaused(_s.NewestScan(ctx), now)
                ? $"{GameMode.FromId(st.ModeId).DisplayName} prices — {st.Describe(now)}.\ntarkov.dev answers, but its newest flea-market scan of ANY item is from {PriceStatus.Clock(_s.NewestScan(ctx)!.Value)}, so its price scanner looks paused.\nCards show those last prices (marked stale). The app keeps its normal 20-min refresh and picks up new scans by itself."
                : $"{GameMode.FromId(st.ModeId).DisplayName} prices — {st.Describe(now)}. Refreshed automatically every 20 min; Refresh prices downloads now.";
        _dataState.Foreground = level switch { StatusLevel.Error => Theme.Warn, StatusLevel.Warn => Theme.Gold, _ => st.Kind is DataStateKind.Fresh ? Theme.Green : Theme.Muted };
    }

    /// <summary>Only problems reach the main window; the full OCR status lives in Settings… › Troubleshooting.</summary>
    public void UpdateOcrState()
    {
        var w = new List<string>();
        if (!_s.WindowsOcr.IsAvailable && !_s.Tesseract.IsAvailable) w.Add("Text reading unavailable (Windows OCR and Tesseract) — hover lookups can't read names; typed search still works. Details: Settings… › Troubleshooting.");
        if (_s.Settings.HotkeyEnabled && _hotkey.Active == null) w.Add("No global shortcut could be registered (" + string.Join("; ", _hotkey.Attempts) + ").");
        _warn.Text = string.Join("  ", w);
        _warn.Visibility = w.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------------- search & results ----------------
    private void RunSearch()
    {
        var ctx = _s.Catalog.Context;
        var q = _search.Text;
        if (ctx == null || string.IsNullOrWhiteSpace(q)) return;
        var items = ctx.Items.Search(q, 80);
        _resultsHeader.Text = items.Count == 0 ? "No matches" : $"{items.Count} result(s)";
        FillResults(items, ctx);
    }

    private void FillResults(IEnumerable<CatalogItem> items, CatalogContext ctx)
    {
        _results.Items.Clear();
        var list = items.ToList();
        var dupNames = list.GroupBy(i => i.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        foreach (var it in list)
        {
            var s = ctx.Prices.Summarize(it);
            var sub = new List<string>();
            if (dupNames.Contains(it.Name)) sub.Add($"variant #{CardBuilder.VariantIndex(it) + 1}");
            if (it.ShortName != null) sub.Add(it.ShortName);
            if (s.Flea.Average is { } f && s.Flea.State != FleaState.Unavailable) sub.Add("flea " + it.FormatFlea(f) + (s.Flea.State == FleaState.Stale ? " (stale)" : ""));
            if (s.BestTrader is { } t) sub.Add("trader " + Money.Rub(t.PriceRub));
            var panel = new StackPanel { Margin = new Thickness(2) };
            panel.Children.Add(Ui.Text(it.Name, 12.5, Theme.Text, FontWeights.SemiBold, wrap: true));
            panel.Children.Add(Ui.Text(string.Join(" · ", sub), 11, Theme.Muted));
            _results.Items.Add(new ListBoxItem { Content = panel, Tag = it });
        }
    }

    /// <summary>Several/conflicting/possible hover results land here so the user can verify the intended item.</summary>
    private void ShowCandidates(MatchResult m)
    {
        var ctx = _s.Catalog.Context;
        if (ctx == null) return;
        _resultsHeader.Text = m.Kind switch
        {
            MatchKind.Verified => "Last lookup: verified",
            MatchKind.Conflict when m.Repair == "identical catalog names" => $"Last lookup: {m.Items.Count} catalog entries named “{m.Items[0].Name}”",
            MatchKind.Conflict => "Last lookup: choose the correct item (reads disagree)",
            MatchKind.Several => "Last lookup: several possible matches — pick one",
            _ => "Last lookup: possible match — verify",
        };
        FillResults(m.Items, ctx);
        if (m.Kind == MatchKind.Verified && m.Single != null) Select(m.Single);
    }

    // ---------------- detail ----------------
    private void Select(CatalogItem? item, bool keepScroll = false)
    {
        var ctx = _s.Catalog.Context;
        if (item == null || ctx == null) return;
        _selected = item;
        _detail.Children.Clear();
        var builder = _s.Cards(ctx);
        var model = builder.Full(item, compact: false);
        _detail.Children.Add(CardRenderer.Build(model, 1.25, interactive: true, width: 400));
        _detail.Children.Add(Ui.Row(
            Ui.Button("Pop out card", (_, _) => PopOut(), "A movable floating detail card"),
            Ui.Button("Load price history", (_, _) => LoadHistory(item), "7-day flea history for this mode"),
            Ui.Button("Wiki", (_, _) => LinkLauncher.OpenWiki(item), "Open this item's Tarkov Wiki page (" + TarkovOverlay.Core.Links.ItemLinks.Wiki(item).Host + ")"),
            Ui.Button("tarkov.dev", (_, _) => LinkLauncher.OpenTarkovDev(item), "Open this item on tarkov.dev")));
        _s.SetLastItem(item);

        // Tracking controls for every quest hand-in and hideout requirement (1.2.0: same progress / FIR filter as the card).
        var (quests, questsDone, questsNonFir) = builder.Options.ShowNeeds ? builder.VisibleQuestNeeds(item.Id) : (Array.Empty<TarkovOverlay.Core.Indexes.QuestNeed>(), 0, 0);
        if (questsDone + questsNonFir > 0)
            _detail.Children.Add(Ui.Text($"Quests hidden: {(questsDone > 0 ? $"{questsDone} already completed" : "")}{(questsDone > 0 && questsNonFir > 0 ? " · " : "")}{(questsNonFir > 0 ? $"{questsNonFir} non-FIR" : "")} (Settings… › Overlay & Card)", 10.5, Theme.Muted, wrap: true));
        if (quests.Count > 0)
        {
            _detail.Children.Add(Ui.Text($"Quests ({quests.Count})", 13, Theme.Text, FontWeights.SemiBold));
            foreach (var q in quests.OrderByDescending(q => builder.IsQuestActive(q.QuestId)).ThenBy(q => q.Optional).ThenBy(q => q.MinPlayerLevel ?? 0))
                _detail.Children.Add(TrackRow(builder.QuestRow(q, compact: false), q.GoalKey, () => new TrackedGoal
                {
                    GoalKey = q.GoalKey, Mode = ctx.Mode.Id, Kind = "quest", Title = q.QuestName, ItemIds = q.AcceptedItemIds.ToList(),
                    ItemName = item.Name, Required = q.Count, Remaining = q.Count, FoundInRaid = q.FoundInRaid,
                }));
        }
        else if (!ctx.Quests.Available) _detail.Children.Add(Ui.Text("Quest data unavailable right now.", 11, Theme.Warn));

        var (hideout, hideoutBuilt, hideoutNonFir) = builder.Options.ShowNeeds ? builder.VisibleHideoutNeeds(item.Id) : (Array.Empty<TarkovOverlay.Core.Indexes.HideoutNeed>(), 0, 0);
        if (hideoutBuilt + hideoutNonFir > 0)
            _detail.Children.Add(Ui.Text($"Hideout hidden: {(hideoutBuilt > 0 ? $"{hideoutBuilt} for levels you've built" : "")}{(hideoutBuilt > 0 && hideoutNonFir > 0 ? " · " : "")}{(hideoutNonFir > 0 ? $"{hideoutNonFir} non-FIR" : "")} (Map › Hideout…)", 10.5, Theme.Muted, wrap: true));
        if (hideout.Count > 0)
        {
            _detail.Children.Add(Ui.Text($"Hideout ({hideout.Count})", 13, Theme.Text, FontWeights.SemiBold));
            foreach (var h in hideout)
                _detail.Children.Add(TrackRow(builder.HideoutRow(h, compact: false), h.GoalKey, () => new TrackedGoal
                {
                    GoalKey = h.GoalKey, Mode = ctx.Mode.Id, Kind = "hideout", Title = $"{h.StationName} L{h.Level}", ItemIds = new() { item.Id },
                    ItemName = item.Name, Required = h.Count, Remaining = h.Count, FoundInRaid = h.FoundInRaid,
                }));
        }
        else if (!ctx.Hideout.Available) _detail.Children.Add(Ui.Text("Hideout data unavailable right now.", 11, Theme.Warn));
        if (!ctx.Recipes.CraftsAvailable || !ctx.Recipes.BartersAvailable)
            _detail.Children.Add(Ui.Text("Some recipe data is unavailable right now.", 11, Theme.Warn));
        var costNote = Ui.Text("How craft/barter cost is estimated", 10.5, Theme.Dim);
        costNote.ToolTip = "Consumed ingredients at the cheaper of fresh flea average or unconditional LL1 cash price, per output unit. Excludes fuel, time, flea fees and tool wear.";
        _detail.Children.Add(costNote);

        _detail.Children.Add(new Border { Height = 8 });
        _detail.Children.Add(_historyHost);
        _historyHost.Children.Clear();
        _historyCts?.Cancel();
        _floating?.Show(model);
    }

    private readonly StackPanel _historyHost = new();


    private UIElement TrackRow(string text, string goalKey, Func<TrackedGoal> make)
    {
        var g = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        var tracked = _s.Tracker.Get(goalKey);
        var btn = Ui.Button(tracked == null ? "Track" : "Tracked ✓", (_, _) =>
        {
            if (_s.Tracker.Get(goalKey) == null) _s.Tracker.Track(make()); else _s.Tracker.Remove(goalKey);
            _s.SaveSoon();
            RefreshTracked();
            Select(_selected, keepScroll: true);
        });
        DockPanel.SetDock(btn, Dock.Right);
        g.Children.Add(btn);
        g.Children.Add(Ui.Text(text, 11.5, Theme.Text, wrap: true));
        return g;
    }

    private void RefreshTracked()
    {
        _tracked.Items.Clear();
        var mode = _s.Catalog.Mode.Id;
        foreach (var t in _s.Tracker.ForMode(mode).OrderByDescending(t => t.Remaining > 0).ThenBy(t => t.Title))
        {
            var row = new DockPanel();
            var buttons = Ui.Row(
                Ui.Button("−", (_, _) => { _s.Tracker.Adjust(t.GoalKey, -1); _s.SaveSoon(); RefreshTracked(); }, "One handed in"),
                Ui.Button("+", (_, _) => { _s.Tracker.Adjust(t.GoalKey, +1); _s.SaveSoon(); RefreshTracked(); }),
                Ui.Button("×", (_, _) => { _s.Tracker.Remove(t.GoalKey); _s.SaveSoon(); RefreshTracked(); }, "Stop tracking"));
            DockPanel.SetDock(buttons, Dock.Right);
            row.Children.Add(buttons);
            var label = new StackPanel();
            label.Children.Add(Ui.Text($"{t.ItemName}{(t.ItemIds.Count > 1 ? $" (+{t.ItemIds.Count - 1} alt.)" : "")}", 12, Theme.Text, FontWeights.SemiBold, wrap: true));
            label.Children.Add(Ui.Text($"{t.Title} · {t.Remaining} left of {t.Required}{(t.FoundInRaid ? " · FIR" : "")}", 11, t.Remaining > 0 ? Theme.Gold : Theme.Muted, wrap: true));
            row.Children.Add(label);
            _tracked.Items.Add(new ListBoxItem { Content = row, Tag = t });
        }
        if (_tracked.Items.Count == 0) _tracked.Items.Add(new ListBoxItem { Content = Ui.Text("Nothing tracked yet. Use “Track” on a quest or hideout row.", 11, Theme.Muted, wrap: true), IsEnabled = false });
    }

    // ---------------- market history ----------------
    private async void LoadHistory(CatalogItem item)
    {
        _historyCts?.Cancel();
        var cts = _historyCts = new CancellationTokenSource();
        var mode = _s.Catalog.Mode.Id;
        var ctx = _s.Catalog.Context;
        _historyHost.Children.Clear();
        _historyHost.Children.Add(Ui.Text("Loading price history…", 11, Theme.Muted));
        List<FeedParser.PricePoint>? points;
        try { points = await _s.Catalog.GetPriceHistoryAsync(mode, item.Id, cts.Token); }
        catch (OperationCanceledException) { return; }
        // Ignore obsolete responses (selection or mode changed).
        if (cts.IsCancellationRequested || _selected?.Id != item.Id || _s.Catalog.Mode.Id != mode) return;
        _historyHost.Children.Clear();
        _historyHost.Children.Add(Ui.Text($"Market detail · {GameMode.FromId(mode).DisplayName}", 13, Theme.Text, FontWeights.SemiBold));
        var now = DateTimeOffset.UtcNow;
        var scanAge = item.LastScan is { } ls ? $"scanned {Money.Age(now - ls)}" : "scan time unknown";
        _historyHost.Children.Add(Ui.Text($"Observed low: {(item.LastLowPrice is { } low ? item.FormatFlea(low) : "—")} · listings: {(item.LastOfferCount?.ToString(CultureInfo.InvariantCulture) ?? "—")} · {scanAge}", 11.5, Theme.Text, wrap: true));
        _historyHost.Children.Add(Ui.Text($"24h range: {(item.Low24hPrice is { } a ? item.FormatFlea(a) : "—")} – {(item.High24hPrice is { } b ? item.FormatFlea(b) : "—")} · catalog fetched {(ctx != null ? Money.Age(now - ctx.Snapshot.FetchedAt) : "—")}", 11.5, Theme.Text, wrap: true));
        if (points == null) { _historyHost.Children.Add(Ui.Text(_s.Availability.IsUp ? "History unavailable (network or feed error)." : $"History unavailable: {FeedAvailability.Describe(_s.Availability.State.Kind)} (not requested; checks automatically).", 11, Theme.Warn)); return; }
        var consistent = Core.Catalog.FleaCurrency.Consistent(points, item.FleaCurrency);
        var week = consistent.Where(p => p.Time >= now.AddDays(-7)).ToList();
        if (points.Any(p => p.Time >= now.AddDays(-7) && (p.Currency ?? "RUB") != item.FleaCurrency))
            _historyHost.Children.Add(Ui.Text($"Showing {item.FleaCurrency} prices only; earlier prices in another currency are left out of this chart and trend.", 11, Theme.Muted, wrap: true));
        if (week.Count < 2) { _historyHost.Children.Add(Ui.Text(points.Count == 0 ? "No history for this item." : $"Not enough data in the last 7 days (latest point {Money.Age(now - points[^1].Time)}).", 11, Theme.Muted)); return; }
        if (_s.Settings.CardShowTrend && !item.IsNoFlea && Core.Economics.PriceTrend.Versus7d(item.Avg24hPrice, week.Select(p => (double?)p.Average)) is { } vs7
            && Core.Economics.PriceTrend.Format7d(vs7) is { } t7)
        {
            int lvl = (int)Core.Economics.PriceTrend.Strength(vs7);
            var brush = lvl < 2 ? Theme.Muted : Core.Economics.PriceTrend.Move(vs7) == Core.Economics.TrendMove.Down ? Theme.Blue : Theme.Warn;
            var line = Ui.Text("Flea trend: " + t7, 11.5, brush, lvl >= 2 ? FontWeights.Bold : FontWeights.SemiBold);
            line.ToolTip = "Flea 24h average now compared with the average of the last 7 days of price history."
                + (Core.Economics.PriceTrend.Format48h(Core.Catalog.FleaCurrency.Change48h(item, now)) is { } t48 ? $" Against about 48h ago: {t48}." : "");
            _historyHost.Children.Add(line);
        }
        _historyHost.Children.Add(Chart(week));
    }

    private static UIElement Chart(List<FeedParser.PricePoint> pts)
    {
        pts = Core.Catalog.FleaCurrency.Consistent(pts);
        if (pts.Count == 0) return Ui.Text("No priced points.", 11, Theme.Muted);
        string currency = pts[^1].Currency ?? "RUB";
        double W = 400, H = 150, pad = 4;
        var canvas = new Canvas { Width = W, Height = H, Background = Theme.Card, Margin = new Thickness(0, 4, 0, 0) };
        var vals = pts.SelectMany(p => new[] { p.Average, p.Min }).Where(v => v is > 0).Select(v => (double)v!.Value).ToList();
        if (vals.Count == 0) return Ui.Text("No priced points.", 11, Theme.Muted);
        double min = vals.Min(), max = vals.Max(); if (max - min < 1) max = min + 1;
        double t0 = pts[0].Time.ToUnixTimeSeconds(), t1 = pts[^1].Time.ToUnixTimeSeconds(); if (t1 - t0 < 1) t1 = t0 + 1;
        Point P(DateTimeOffset t, double v) => new(pad + (t.ToUnixTimeSeconds() - t0) / (t1 - t0) * (W - 2 * pad), H - pad - (v - min) / (max - min) * (H - 2 * pad - 14));
        var avg = new Polyline { Stroke = Theme.Blue, StrokeThickness = 1.6 };
        foreach (var p in pts.Where(p => p.Average is > 0)) avg.Points.Add(P(p.Time, p.Average!.Value));
        var lo = new Polyline { Stroke = Theme.Muted, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 2 } };
        foreach (var p in pts.Where(p => p.Min is > 0)) lo.Points.Add(P(p.Time, p.Min!.Value));
        canvas.Children.Add(lo); canvas.Children.Add(avg);
        var lbl = Ui.Text($"max {Money.Format((long)max, currency)} · min {Money.Format((long)min, currency)} · {pts[0].Time.ToLocalTime():MMM d} – {pts[^1].Time.ToLocalTime():MMM d HH:mm} (local) · blue avg, dashed low", 9.5, Theme.Muted);
        Canvas.SetLeft(lbl, 4); Canvas.SetTop(lbl, 1);
        canvas.Children.Add(lbl);
        return canvas;
    }

    // ---------------- floating card / saved image / diagnostics ----------------
    private void PopOut()
    {
        if (_floating == null || !_floating.IsLoaded)
        {
            _floating = new FloatingCardWindow { Owner = null };
            _floating.Closed += (_, _) => _floating = null;
        }
        var ctx = _s.Catalog.Context;
        if (_selected != null && ctx != null) _floating.Show(_s.Cards(ctx).Full(_selected, compact: true));
    }

    private void OpenSavedImage()
    {
        var w = new SavedImageWindow(_s, m => ShowCandidates(m)) { Owner = this };
        w.Show();
    }

    private void ShowReport(LookupReport r)
    {
        _lastReport = r;
        _diagText.Text = DiagnosticsFormatter.Format(r);
        _diagText.Foreground = Theme.Muted;
    }

    private void ExportLastCapture()
    {
        if (_lastReport?.Panel == null) { MessageBox.Show(this, "No captured title panel in memory yet.", Title); return; }
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = $"tarkov-title-{DateTime.Now:yyyyMMdd-HHmmss}.png", Filter = "PNG image|*.png" };
        if (dlg.ShowDialog(this) != true) return;
        ImageIo.SavePng(_lastReport.Panel, dlg.FileName);
        File.WriteAllText(System.IO.Path.ChangeExtension(dlg.FileName, ".txt"), DiagnosticsFormatter.Format(_lastReport), Encoding.UTF8);
    }
}
