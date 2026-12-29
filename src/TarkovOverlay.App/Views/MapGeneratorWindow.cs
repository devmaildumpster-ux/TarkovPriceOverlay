using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TarkovOverlay.App.Map;
using TarkovOverlay.App.Overlay;
using TarkovOverlay.Maps.Local;
using TarkovOverlay.Maps.Local.Generator;

namespace TarkovOverlay.App.Views;

/// <summary>
/// "Generate HD Maps…": builds the detailed tiled local maps on this PC from the installed game files.
/// Pick all maps or just some, choose the quality, and watch overall and per-step progress.
/// </summary>
public sealed class MapGeneratorWindow : Window
{
    private static MapGeneratorWindow? _current;

    private readonly MapFeature _f;
    private readonly TextBox _eftBox = Field();
    private readonly TextBlock _eftNote = Ui.Text("", 11, Theme.Muted, wrap: true);
    private readonly TextBox _outBox = Field();
    private readonly TextBlock _diskNote = Ui.Text("", 11, Theme.Muted, wrap: true);
    private readonly TextBlock _regenHint = Ui.Text("", 10.5, Theme.Dim, wrap: true);
    private readonly ComboBox _quality = new() { Width = 230, Margin = new Thickness(0, 2, 8, 2), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly CheckBox _clean = new()
    {
        Content = new TextBlock { Text = "Delete each map's temporary 3D cache after rendering (saves ~10 GB)", TextWrapping = TextWrapping.Wrap },
        IsChecked = true, Foreground = Theme.Text, Margin = new Thickness(0, 4, 0, 4),
    };
    private readonly Dictionary<string, CheckBox> _checks = new();
    private readonly Dictionary<string, TextBlock> _statusCells = new();
    private readonly Dictionary<string, TextBlock> _runCells = new();
    private readonly Dictionary<string, MapRunState> _runStates = new();

    private readonly ProgressBar _overall = Bar();
    private readonly ProgressBar _step = Bar();
    private readonly TextBlock _overallLabel = Ui.Text("Idle", 12, Theme.Text, FontWeights.SemiBold);
    private readonly TextBlock _elapsed = Ui.Text("", 12, Theme.Muted);
    private readonly TextBlock _stepLabel = Ui.Text("", 11.5, Theme.Muted);
    private readonly TextBox _log = new()
    {
        IsReadOnly = true, Height = 120, Background = Theme.Field, Foreground = Theme.Muted, FontFamily = new FontFamily("Consolas"),
        FontSize = 11, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        TextWrapping = TextWrapping.NoWrap, BorderBrush = Theme.Border,
    };
    private readonly Expander _logExpander;
    private readonly Button _generate;
    private readonly Button _cancel;
    private readonly Button _close;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Stopwatch _clock = new();
    private readonly List<UIElement> _inputs = new();

    private CancellationTokenSource? _cts;
    private MapGeneratorRunner? _runner;
    private bool _running;
    private bool _closeWhenDone;
    private int _mapIndex, _mapCount;
    private double _mapFraction;
    private string? _lastEta;

    public static void Open(MapFeature f, Window? owner)
    {
        if (_current is { IsLoaded: true } w) { w.Activate(); return; }
        w = new MapGeneratorWindow(f);
        if (owner is { IsLoaded: true }) w.Owner = owner;
        _current = w;
        w.Closed += (_, _) => { if (_current == w) _current = null; };
        w.Show();
    }

    private MapGeneratorWindow(MapFeature f)
    {
        _f = f;
        Title = "Generate HD Maps — Tarkov Price Overlay";
        Background = Theme.WindowGradient; Foreground = Theme.Text; FontFamily = Theme.Font;
        Width = 780; Height = 820; MinWidth = 640; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new StackPanel { Margin = new Thickness(14, 10, 14, 10) };
        root.Children.Add(Ui.Text("Generate HD Maps", 18, Theme.Text, FontWeights.SemiBold));
        root.Children.Add(Note("Builds detailed tiled top-down maps (with interior and underground floors) on this PC from your own Escape from Tarkov install. Nothing is downloaded except the map generator runtime (~64 MB) on the first run. Keep Tarkov closed while generating."));

        // Paths & options
        root.Children.Add(Heading("Game and output", true));
        root.Children.Add(Ui.Text("Escape from Tarkov folder (EscapeFromTarkov_Data)", 12, Theme.Text));
        var eftBrowse = Ui.Button("Browse…", (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Pick the Escape from Tarkov folder (or its EscapeFromTarkov_Data folder)" };
            if (dlg.ShowDialog(this) == true)
            {
                _eftBox.Text = TarkovInstallDetector.ResolveDataFolder(dlg.FolderName) ?? dlg.FolderName;
                UpdateEftNote();
            }
        });
        root.Children.Add(PathRow(_eftBox, eftBrowse));
        root.Children.Add(_eftNote);
        _eftBox.LostFocus += (_, _) => UpdateEftNote();

        root.Children.Add(Ui.Text("Output folder (one sub-folder per map)", 12, Theme.Text));
        var outBrowse = Ui.Button("Browse…", (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Pick the folder where the generated maps are saved" };
            if (dlg.ShowDialog(this) == true) { _outBox.Text = dlg.FolderName; SaveOutputFolderChoice(); RefreshStatuses(); UpdateDisk(); }
        });
        root.Children.Add(PathRow(_outBox, outBrowse));
        root.Children.Add(_diskNote);
        root.Children.Add(Note("The temporary 3D cache, Python environment and temporary files are also stored in this output folder."));
        _outBox.LostFocus += (_, _) => { SaveOutputFolderChoice(); RefreshStatuses(); UpdateDisk(); };

        var qRow = Ui.Row(Ui.Text("Quality: ", 12, Theme.Text), _quality);
        foreach (var q in new[] { MapGeneratorQuality.High, MapGeneratorQuality.Balanced, MapGeneratorQuality.Fast })
            _quality.Items.Add(new ComboBoxItem { Content = MapGeneratorCatalog.QualityLabel(q), Tag = q });
        _quality.SelectedIndex = 0;
        _quality.SelectionChanged += (_, _) => RefreshStatuses();
        root.Children.Add(qRow);
        root.Children.Add(_clean);
        root.Children.Add(Note("High is the sharpest: 50 px/m interiors and underground floors on every map, with big outdoor surfaces at 25 px/m (small maps 50 px/m everywhere). The Labyrinth renders at 80 px/m on High so trap locations stay readable. Lower presets render faster and use less disk space."));

        // Map picker
        root.Children.Add(Heading("Maps"));
        root.Children.Add(Ui.Row(
            Ui.Button("Select all", (_, _) => SetChecks(_ => true)),
            Ui.Button("Select none", (_, _) => SetChecks(_ => false)),
            Ui.Button("Missing only", (_, _) => SetChecks(id => MapGeneratorCatalog.Status(OutputFolder(), id) != MapGenerationStatus.ReadyTiled),
                "Tick maps that don't have tiled HD maps yet")));
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        foreach (var w in new[] { 30.0, 200, 110, 130 }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AddHeader(grid, "", "Map", "Detail", "Status", "Progress");
        foreach (var m in MapGeneratorCatalog.Maps) AddMapRow(grid, m);
        root.Children.Add(new Border { BorderBrush = Theme.Border, BorderThickness = new Thickness(1), Background = Theme.PanelGradient, Padding = new Thickness(6), Child = grid });
        _regenHint.Margin = new Thickness(0, 4, 0, 0);
        _regenHint.Visibility = Visibility.Collapsed;
        root.Children.Add(_regenHint);

        // Progress
        root.Children.Add(Heading("Progress"));
        var ov = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_elapsed, Dock.Right); ov.Children.Add(_elapsed); ov.Children.Add(_overallLabel);
        root.Children.Add(ov);
        root.Children.Add(_overall);
        root.Children.Add(_stepLabel);
        root.Children.Add(_step);
        _logExpander = new Expander { Header = Ui.Text("Log", 11.5, Theme.Muted), Content = _log, IsExpanded = false, Foreground = Theme.Text, Margin = new Thickness(0, 6, 0, 0) };
        root.Children.Add(_logExpander);

        _generate = Ui.Button("Generate selected", (_, _) => _ = StartAsync(), "Generate the ticked maps");
        _cancel = Ui.Button("Cancel", (_, _) => Cancel(), "Stop generating");
        _cancel.IsEnabled = false;
        _close = Ui.Button("Close", (_, _) => Close());
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        foreach (var b in new[] { _generate, _cancel, _close }) { b.Margin = new Thickness(6, 0, 0, 0); b.MinWidth = 110; buttons.Children.Add(b); }
        root.Children.Add(buttons);

        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _inputs.AddRange(new UIElement[] { _eftBox, eftBrowse, _outBox, outBrowse, _quality, _clean, grid });

        // Defaults
        var detected = TarkovInstallDetector.Detect(_f.Settings.EftInstallDir);
        _eftBox.Text = detected ?? "";
        UpdateEftNote();
        _outBox.Text = DefaultOutput();
        _autoOutput = string.IsNullOrWhiteSpace(_f.Settings.LocalMapsPath) ? _outBox.Text : null;
        RefreshStatuses();
        UpdateDisk();
        SetChecks(id => MapGeneratorCatalog.Status(OutputFolder(), id) != MapGenerationStatus.ReadyTiled);
        if (_checks.Values.All(c => c.IsChecked != true)) SetChecks(_ => true);

        _timer.Tick += (_, _) => UpdateElapsed();
        Closing += OnClosing;
    }

    private string? _autoOutput;

    private string DefaultOutput() =>
        MapGeneratorCatalog.DefaultOutputFolder(_f.Settings.LocalMapsPath, TarkovInstallDetector.ResolveDataFolder(_eftBox.Text));

    private string OutputFolder() => _outBox.Text.Trim().Trim('"');

    private MapGeneratorQuality SelectedQuality => (_quality.SelectedItem as ComboBoxItem)?.Tag is MapGeneratorQuality q ? q : MapGeneratorQuality.High;

    private static TextBox Field() => new()
    {
        MinWidth = 480, Margin = new Thickness(0, 4, 4, 4), Background = Theme.Field, Foreground = Theme.Text,
        VerticalContentAlignment = VerticalAlignment.Center,
    };

    private static ProgressBar Bar() => new()
    {
        Height = 8, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 3, 0, 6), Foreground = Theme.Green,
        Background = Theme.Window, BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
    };

    private static FrameworkElement PathRow(TextBox box, Button browse)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(box, 0); Grid.SetColumn(browse, 1);
        g.Children.Add(box); g.Children.Add(browse);
        return g;
    }

    private static FrameworkElement Heading(string text, bool first = false)
    {
        var t = Ui.Text(text.ToUpperInvariant(), 12.5, Theme.AccentLight, FontWeights.SemiBold);
        var row = new DockPanel { Margin = new Thickness(0, first ? 8 : 14, 0, 6) };
        DockPanel.SetDock(t, Dock.Left); row.Children.Add(t);
        row.Children.Add(new Border { Height = 1, Background = Theme.Border, Margin = new Thickness(10, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    private static TextBlock Note(string text)
    {
        var t = Ui.Text(text, 10.5, Theme.Dim, wrap: true);
        t.Margin = new Thickness(0, 1, 0, 2);
        return t;
    }

    private static void AddHeader(Grid g, params string[] cells)
    {
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < cells.Length; i++)
        {
            var t = Ui.Text(cells[i].ToUpperInvariant(), 10.5, Theme.Dim, FontWeights.SemiBold);
            t.Margin = new Thickness(2, 0, 6, 3);
            Grid.SetRow(t, 0); Grid.SetColumn(t, i);
            g.Children.Add(t);
        }
    }

    private void AddMapRow(Grid g, MapGeneratorMap m)
    {
        var row = g.RowDefinitions.Count;
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var cb = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 3, 0, 3) };
        _checks[m.Id] = cb;
        var name = Ui.Text(m.DisplayName, 12, Theme.Text);
        var detail = Ui.Text("", 11.5, Theme.Muted);
        detail.Tag = m;
        var status = Ui.Text("", 11.5, Theme.Muted);
        var run = Ui.Text("", 11.5, Theme.Muted, wrap: true);
        _statusCells[m.Id] = status;
        _runCells[m.Id] = run;
        var cells = new UIElement[] { cb, name, detail, status, run };
        for (var i = 0; i < cells.Length; i++)
        {
            if (cells[i] is FrameworkElement fe) fe.Margin = new Thickness(2, 2, 6, 2);
            Grid.SetRow(cells[i], row); Grid.SetColumn(cells[i], i);
            g.Children.Add(cells[i]);
        }
    }

    private void SetChecks(Func<string, bool> pick)
    {
        if (_running) return;
        foreach (var (id, cb) in _checks) cb.IsChecked = pick(id);
    }

    private void RefreshStatuses()
    {
        var outDir = OutputFolder();
        var q = SelectedQuality;
        var outdated = new List<string>();
        foreach (var m in MapGeneratorCatalog.Maps)
        {
            var st = MapGeneratorCatalog.Status(outDir, m.Id);
            var cell = _statusCells[m.Id];
            cell.Text = MapGeneratorCatalog.StatusLabel(st);
            cell.Foreground = st switch { MapGenerationStatus.ReadyTiled => Theme.Green, MapGenerationStatus.Legacy8K => Theme.Warn, _ => Theme.Muted };
            if (MapGeneratorCatalog.NeedsRegenerateHint(outDir, m.Id)) outdated.Add(m.DisplayName);
        }
        if (outdated.Count > 0)
        {
            _regenHint.Text = $"Re-generate {string.Join(", ", outdated)} for the improved render (cleaner indoor cutaway, out-of-bounds geometry removed). Existing renders still work without re-generating.";
            _regenHint.Visibility = Visibility.Visible;
        }
        else
        {
            _regenHint.Text = "";
            _regenHint.Visibility = Visibility.Collapsed;
        }
        foreach (var t in DetailCells())
            if (t.Tag is MapGeneratorMap m)
            {
                var detail = m.DetailPixelsPerMetre(q);
                t.Text = m.SurfacePixelsPerMetre(q) is double surf && surf < detail
                    ? $"{surf:0} px/m outside, {detail:0} px/m inside"
                    : $"{detail:0} px/m";
            }
    }

    private IEnumerable<TextBlock> DetailCells()
    {
        if (Content is ScrollViewer { Content: StackPanel root })
            foreach (var b in root.Children.OfType<Border>())
                if (b.Child is Grid g)
                    foreach (var t in g.Children.OfType<TextBlock>())
                        if (t.Tag is MapGeneratorMap) yield return t;
    }

    private void UpdateEftNote()
    {
        var data = TarkovInstallDetector.ResolveDataFolder(_eftBox.Text);
        if (data != null) { _eftNote.Text = "Game data: " + data; _eftNote.Foreground = Theme.Muted; }
        else if (string.IsNullOrWhiteSpace(_eftBox.Text)) { _eftNote.Text = "Not found automatically. Use Browse… to pick your Escape from Tarkov folder."; _eftNote.Foreground = Theme.Warn; }
        else { _eftNote.Text = "EscapeFromTarkov_Data was not found there."; _eftNote.Foreground = Theme.Warn; }
        if (!_running && data != null && _autoOutput != null && _outBox.Text == _autoOutput)
        {
            var next = DefaultOutput();
            if (next != _autoOutput)
            {
                _autoOutput = next;
                _outBox.Text = next;
                RefreshStatuses();
                UpdateDisk();
            }
        }
    }

    private void UpdateDisk()
    {
        try
        {
            var path = OutputFolder();
            if (path.Length == 0) { _diskNote.Text = ""; return; }
            var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path));
            var drive = new DriveInfo(Path.GetPathRoot(full) ?? full);
            if (!drive.IsReady) { _diskNote.Text = "That drive is not ready."; _diskNote.Foreground = Theme.Warn; return; }
            var freeGb = drive.AvailableFreeSpace / 1024.0 / 1024 / 1024;
            _diskNote.Text = $"Free space on {drive.Name}: {freeGb:0.0} GB" + (Directory.Exists(full) ? "" : " (the folder will be created)");
            _diskNote.Foreground = freeGb < 5 ? Theme.Warn : Theme.Muted;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _diskNote.Text = "Couldn't check free disk space for that folder.";
            _diskNote.Foreground = Theme.Warn;
        }
    }

    private void UpdateElapsed()
    {
        var t = _clock.Elapsed;
        var el = t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
        _elapsed.Text = _running && !string.IsNullOrEmpty(_lastEta) ? $"{el}  •  {_lastEta}" : el;
    }

    private void AppendLog(string line)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_log.LineCount > 3000) _log.Clear();
            _log.AppendText(line + Environment.NewLine);
            _log.ScrollToEnd();
        });
    }

    private async Task StartAsync()
    {
        if (_running) return;
        var selected = _checks.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
        if (selected.Count == 0) { MessageBox.Show(this, "Tick at least one map to generate.", "Generate HD Maps", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        var data = TarkovInstallDetector.ResolveDataFolder(_eftBox.Text);
        if (data == null) { MessageBox.Show(this, "Pick your Escape from Tarkov install folder first.", "Generate HD Maps", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        var output = OutputFolder();
        if (output.Length == 0) { MessageBox.Show(this, "Choose an output folder.", "Generate HD Maps", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        try { output = Path.GetFullPath(Environment.ExpandEnvironmentVariables(output)); }
        catch (Exception ex) { MessageBox.Show(this, "That output folder isn't valid: " + ex.Message, "Generate HD Maps", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        var tools = MapGeneratorRunner.FindToolsFolder();
        if (tools == null) { MessageBox.Show(this, "The bundled map generator files (mapgen folder) are missing. Reinstall or update the overlay.", "Generate HD Maps", MessageBoxButton.OK, MessageBoxImage.Error); return; }
        if (MapGeneratorRunner.RunningGameProcesses().Count > 0)
        {
            MessageBox.Show(this, MapGeneratorRunner.GameRunningMessage, "Generate HD Maps", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var options = new MapGeneratorOptions
        {
            EftDataFolder = data, OutputFolder = output, ToolsFolder = tools, Maps = selected,
            Quality = SelectedQuality, CleanCacheAfterEachMap = _clean.IsChecked == true,
        };
        _runner = new MapGeneratorRunner(options);
        _cts = new CancellationTokenSource();
        _running = true;
        _mapCount = selected.Count; _mapIndex = 0; _mapFraction = 0; _lastEta = null;
        SetBusy(true);
        _log.Clear();
        _logExpander.IsExpanded = true;
        _overall.Value = 0; _step.Value = 0;
        _overallLabel.Text = $"Preparing — {selected.Count} map{(selected.Count == 1 ? "" : "s")}";
        _stepLabel.Text = "Setting up Python…";
        _runStates.Clear();
        foreach (var id in _runCells.Keys) _runCells[id].Text = "";
        foreach (var id in MapGeneratorCommandBuilder.NormalizeSelection(selected)) SetRunState(id, MapRunState.Queued);

        _runner.Log += AppendLog;
        _runner.Progress += u => Dispatcher.BeginInvoke(() => OnProgress(u));
        _runner.MapStateChanged += (id, st) => Dispatcher.BeginInvoke(() => SetRunState(id, st));
        _runner.MapCompleted += id => Dispatcher.BeginInvoke(() => OnMapCompleted(output, id));
        _clock.Restart();
        _timer.Start();
        UpdateElapsed();

        MapGeneratorResult result;
        try { result = await Task.Run(() => _runner.RunAsync(_cts.Token)); }
        catch (Exception ex) { result = new MapGeneratorResult(false, false, new Dictionary<string, MapRunState>(), ex.Message); }

        _clock.Stop();
        _timer.Stop();
        UpdateElapsed();
        _running = false;
        _lastEta = null;
        UpdateElapsed();
        SetBusy(false);
        RefreshStatuses();
        UpdateDisk();
        var done = result.Maps.Count(kv => kv.Value == MapRunState.Done);
        if (result.Canceled) { _overallLabel.Text = $"Canceled — {done} of {_mapCount} maps done"; _stepLabel.Text = ""; }
        else if (result.Completed) { _overall.Value = 100; _step.Value = 100; _overallLabel.Text = $"Finished — {done} of {_mapCount} maps generated"; _stepLabel.Text = ""; }
        else
        {
            _overallLabel.Text = $"Stopped — {done} of {_mapCount} maps generated";
            _stepLabel.Text = result.Error ?? "";
            _stepLabel.ToolTip = result.Error;
            _stepLabel.TextWrapping = TextWrapping.Wrap;
            _stepLabel.Foreground = Theme.Warn;
            if (result.Error != null) AppendLog(result.Error);
        }
        if (done > 0) ApplyLocalMapsFolder(output);
        _cts.Dispose();
        _cts = null;
        if (_closeWhenDone) Close();
    }

    private void OnProgress(MapGeneratorUpdate u)
    {
        if (!_running) return;
        if (u.MapId.Length > 0)
        {
            _mapIndex = u.MapIndex;
            _mapFraction = u.StepFraction;
            _overallLabel.Text = u.OverallText;
        }
        else _stepLabel.Text = u.StepText;
        if (u.MapId.Length > 0) _stepLabel.Text = u.StepText;
        _lastEta = u.EtaText;
        UpdateElapsed();
        _step.Value = u.StepFraction * 100;
        _overall.Value = _mapCount == 0 ? 0 : (_mapIndex + _mapFraction) * 100.0 / _mapCount;
        if (u.MapId.Length > 0 && _runStates.TryGetValue(u.MapId, out var st))
        {
            if (st == MapRunState.Extracting) _runCells[u.MapId].Text = $"Extracting… {u.StepFraction * 100:0}%";
            else if (st == MapRunState.Rendering) _runCells[u.MapId].Text = $"Rendering… {u.StepFraction * 100:0}%";
        }
    }

    private string FailedText(string id, TextBlock cell)
    {
        if (_runner == null || !_runner.MapErrors.TryGetValue(id, out var why) || why.Length == 0) return "Failed";
        cell.ToolTip = why;
        return "Failed: " + why;
    }

    private void SetRunState(string id, MapRunState st)
    {
        _runStates[id] = st;
        if (!_runCells.TryGetValue(id, out var cell)) return;
        cell.ToolTip = null;
        (cell.Text, cell.Foreground) = st switch
        {
            MapRunState.Queued => ("Queued", Theme.Muted),
            MapRunState.Extracting => ("Extracting…", Theme.Blue),
            MapRunState.Rendering => ("Rendering…", Theme.Blue),
            MapRunState.Done => ("Done", Theme.Green),
            MapRunState.Failed => (FailedText(id, cell), Theme.Danger),
            MapRunState.Canceled => ("Canceled", Theme.Warn),
            _ => ("", Theme.Muted),
        };
    }

    private void OnMapCompleted(string output, string id)
    {
        ApplyLocalMapsFolder(output);
        RefreshStatuses();
        UpdateDisk();
    }

    private void SaveOutputFolderChoice()
    {
        var path = OutputFolder();
        if (path.Length == 0 || path == _autoOutput) return;
        _autoOutput = null;
        if (string.Equals(path, _f.Settings.LocalMapsPath, StringComparison.OrdinalIgnoreCase)) return;
        try { _f.SetLocalMaps(_f.Settings.PreferLocalMaps, path, "map generator folder"); }
        catch (Exception ex) { AppendLog("Could not save the output folder: " + ex.Message); }
    }

    /// <summary>Points the overlay at the output folder and turns local maps on, so finished maps show right away.</summary>
    private void ApplyLocalMapsFolder(string output)
    {
        try { _f.SetLocalMaps(true, output, "map generator"); }
        catch (Exception ex) { AppendLog("Could not update the local maps setting: " + ex.Message); }
    }

    private void SetBusy(bool busy)
    {
        foreach (var e in _inputs) e.IsEnabled = !busy;
        foreach (var cb in _checks.Values) cb.IsEnabled = !busy;
        _generate.IsEnabled = !busy;
        _cancel.IsEnabled = busy;
    }

    private void Cancel()
    {
        if (!_running || _cts == null) return;
        _cancel.IsEnabled = false;
        _stepLabel.Text = "Canceling…";
        _cts.Cancel();
        _runner?.CancelActiveProcess();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_running) return;
        var answer = MessageBox.Show(this, "Maps are still being generated. Stop generating and close?", "Generate HD Maps",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) { e.Cancel = true; return; }
        _closeWhenDone = true;
        e.Cancel = true;
        Cancel();
    }
}
