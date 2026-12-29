using System.Windows;
using System.Windows.Controls;
using TarkovOverlay.App.Overlay;
using TarkovOverlay.App.Views;
using TarkovOverlay.Maps.Logs;
using TarkovOverlay.Maps.Position;

namespace TarkovOverlay.App.Map;

/// <summary>
/// Game folder, screenshot folder and log-reading options for the map and quest tracker. 1.1.4: a panel on the
/// "Map &amp; Screenshots" tab of Settings… (was its own Map settings dialog). Every change applies at once: ticks and
/// the cleanup choice on click, folders when the box loses focus / after Browse….
/// </summary>
public sealed class MapSettingsPanel : StackPanel
{
    public MapSettingsPanel(MapFeature f)
    {
        var s = f.Settings;
        var p = this;
        bool loading = true;
        p.Margin = new Thickness(0);

        // game folder
        p.Children.Add(Section("Game logs", true, "The game's Logs folder: map, raid start/end, PMC/Scav, quest updates."));
        var gameBox = new TextBox { Text = s.EftInstallDir ?? "", Width = 470, Margin = new Thickness(0, 4, 4, 4), Background = Theme.Field, Foreground = Theme.Text };
        var detected = Ui.Text(f.Install is { } i ? $"Found: {i.LogsDir} (from {i.Source})" : "Not found yet. Leave empty to auto-detect (launcher settings, registry, Steam, running game), or pick the folder.", 11, Theme.Muted, wrap: true);
        p.Children.Add(Ui.Row(gameBox, Ui.Button("Browse…", (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Pick the Escape from Tarkov folder (the one with EscapeFromTarkov.exe)" };
            if (dlg.ShowDialog(Window.GetWindow(this)) == true)
            {
                gameBox.Text = dlg.FolderName;
                detected.Text = EftInstallLocator.LogsDirFor(dlg.FolderName) is { } logs ? $"Logs folder: {logs}" : "No Logs folder there yet (it appears after the game has been started once).";
            }
        })));
        p.Children.Add(detected);
        var watchLogs = Check("Read the game's logs", s.WatchGameLogs, "Map, raid, PMC/Scav and quest started/finished messages.");
        var questLogs = Check("Update quest progress from the game's quest messages", s.UpdateQuestsFromLogs, "Reads every log folder at start, not just the latest session.");
        p.Children.Add(watchLogs); p.Children.Add(questLogs);

        // screenshots
        p.Children.Add(Section("Position screenshots", tip: "Tarkov puts your position in each in-raid screenshot's file name; the map dot follows it."));
        var shotBox = new TextBox { Text = s.ScreenshotsDir ?? "", Width = 470, Margin = new Thickness(0, 4, 4, 4), Background = Theme.Field, Foreground = Theme.Text };
        p.Children.Add(Ui.Row(shotBox, Ui.Button("Browse…", (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Pick Tarkov's Screenshots folder" };
            if (dlg.ShowDialog(Window.GetWindow(this)) == true) shotBox.Text = dlg.FolderName;
        })));
        var cands = ScreenshotFolders.Candidates(s.ScreenshotsDir);
        var pick = ScreenshotFolders.Resolve(cands);
        p.Children.Add(Ui.Text($"Empty = find it automatically. Using: {pick.Path} ({pick.Source}, {(pick.Exists ? "found" : "not found yet")})", 11, pick.Exists ? Theme.Muted : Theme.Warn, wrap: true));
        p.Children.Add(Ui.Text("Checked: " + string.Join(" · ", cands.Select(c => $"{c.Path} ({(c.Exists ? "found" : "missing")})")), 10.5, Theme.Muted, wrap: true));
        p.Children.Add(Ui.Text(TarkovOverlay.Maps.Logs.ScreenshotKeyCheck.Describe(f.ScreenshotKeyStatus, f.ScreenshotKeys) +
            ". Windows 11: if PrtScn opens the Snipping Tool, Tarkov may not get the key; turn off Settings › Accessibility › Keyboard › \"Use the Print screen key to open screen capture\", or bind Tarkov's screenshot to another key.", 10.5,
            f.ScreenshotKeyStatus is "unbound" or "sysreq" ? Theme.Warn : Theme.Muted, wrap: true));
        var watchShots = Check("Watch for new screenshots", s.WatchScreenshots, "Press PrtScn in raid to update the dot.");
        p.Children.Add(watchShots);
        var keep = s.ScreenshotKeepCount;
        var modes = new (ScreenshotCleanupMode Mode, string Label)[]
        {
            (ScreenshotCleanupMode.KeepNewest, $"Keep newest {keep}"),
            (ScreenshotCleanupMode.DeleteImmediately, "Delete right after reading"),
            (ScreenshotCleanupMode.MoveToRecycleBin, $"Move to Recycle Bin (keep newest {keep})"),
            (ScreenshotCleanupMode.Off, "Off (keep all)"),
        };
        var cleanup = new ComboBox { Width = 260, Margin = new Thickness(0, 4, 0, 2) };
        foreach (var m in modes) cleanup.Items.Add(m.Label);
        cleanup.SelectedIndex = Math.Max(0, Array.FindIndex(modes, m => m.Mode == s.CleanupMode));
        p.Children.Add(Ui.Row(Ui.Text("Position screenshot cleanup: ", 12, Theme.Text), cleanup));
        var cleanupNote = Ui.Text("Only position screenshots in that folder are touched; your last position is saved separately.", 10.5, Theme.Dim, wrap: true);
        cleanupNote.ToolTip = "Only Tarkov's position screenshots (files named like 2026-11-23[14-05]_123.4, 5.6, -78.9_…png) directly in the folder above. Other screenshots, other files and sub-folders are never touched. The dot still shows after a restart.";
        p.Children.Add(cleanupNote);

        // map behaviour
        p.Children.Add(Section("Map"));
        var autoSwitch = Check("Switch to the raid's map automatically", s.AutoSwitchMap);
        var ocr = Check("Experimental: read the exit list when I press O in raid", s.ReadExitListWithOcr, "Dims exits that aren't on the list.");
        ocr.ToolTip = "Takes a screenshot of the top-right of the game's screen about 0.7 s and 1.5 s after O, only while in raid, and reads it with the same OCR as the price cards.";
        var staticKeys = Check("Show permanent markers for static key and keycard spawns", s.ShowStaticKeys, "Marks guaranteed single-item key/keycard spawns on every map regardless of Loot finder.");
        var labHelper = Check("Show Labyrinth start-room escape helper", s.ShowLabyrinthHelper, "Detects your Labyrinth start room from your screenshot, shows its escape steps beside the map, and highlights its puzzle markers.");
        p.Children.Add(autoSwitch); p.Children.Add(ocr); p.Children.Add(staticKeys); p.Children.Add(labHelper);
        // 1.2.1: map style
        var sat = Check("Default to the satellite map where available", s.PreferSatelliteMap);
        sat.ToolTip = "Satellite + vector: Customs, Woods, Shoreline, Interchange, Reserve, Factory, Ground Zero. Satellite only: The Lab, The Labyrinth, Icebreaker. Vector only: Streets of Tarkov, Lighthouse, Terminal.";
        sat.Checked += (_, _) => { if (!loading) f.SetPreferSatellite(true, "settings"); };
        sat.Unchecked += (_, _) => { if (!loading) f.SetPreferSatellite(false, "settings"); };
        Action sync = () => { loading = true; sat.IsChecked = s.PreferSatelliteMap; loading = false; };
        f.MapStyleChanged += sync;
        Unloaded += (_, _) => f.MapStyleChanged -= sync;
        Loaded += (_, _) => { f.MapStyleChanged -= sync; f.MapStyleChanged += sync; sync(); };
        p.Children.Add(sat);
        p.Children.Add(StyleBox);
        // 1.2.2: auto layer switching
        var layerModes = new (string Id, string Label)[] { ("all", "All floors & underground"), ("underground", "Underground only"), ("off", "Off (manual)") };
        var autoLayer = new ComboBox { Width = 200, Margin = new Thickness(0, 4, 0, 2) };
        foreach (var m in layerModes) autoLayer.Items.Add(m.Label);
        bool layerLoading = true;
        Action syncLayer = () => { layerLoading = true; autoLayer.SelectedIndex = Math.Max(0, Array.FindIndex(layerModes, m => m.Id == s.MapAutoLayerMode)); layerLoading = false; };
        syncLayer();
        autoLayer.SelectionChanged += (_, _) => { if (!layerLoading && autoLayer.SelectedIndex >= 0) f.SetAutoLayerMode(layerModes[autoLayer.SelectedIndex].Id, "settings"); };
        f.AutoLayerModeChanged += syncLayer;
        Unloaded += (_, _) => f.AutoLayerModeChanged -= syncLayer;
        Loaded += (_, _) => { f.AutoLayerModeChanged -= syncLayer; f.AutoLayerModeChanged += syncLayer; syncLayer(); };
        autoLayer.ToolTip = "Uses the height in each new position screenshot (tarkov.dev's floor extents) to show the floor you're on: e.g. Reserve Bunkers, Customs Underground, Factory Tunnels, Labs Technical. Picking a floor by hand sticks until the next screenshot.";
        p.Children.Add(Ui.Row(Ui.Text("Auto-switch map layer on screenshot: ", 12, Theme.Text), autoLayer));

        // Local rendered maps (8192 px top-down renders made on this PC)
        p.Children.Add(Section("Local rendered maps", tip: "Detailed top-down maps rendered on this PC, with interior and underground floors."));
        var preferLocal = Check("Use locally rendered maps when available", s.PreferLocalMaps,
            "Shows the detailed map rendered on this PC instead of the standard tarkov.dev map. Maps without a local render keep the standard map.");
        p.Children.Add(preferLocal);
        var localBox = new TextBox { Text = s.LocalMapsPath ?? "", Width = 470, Margin = new Thickness(0, 4, 4, 4), Background = Theme.Field, Foreground = Theme.Text,
            ToolTip = "Folder that holds the rendered maps (one sub-folder per map, e.g. woods, customs). Empty = look in the default folders." };
        p.Children.Add(Ui.Row(localBox, Ui.Button("Browse…", (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Pick the folder with the locally rendered maps" };
            if (dlg.ShowDialog(Window.GetWindow(this)) == true) localBox.Text = dlg.FolderName;
        })));
        var localStatus = Ui.Text("", 11, Theme.Muted, wrap: true);
        p.Children.Add(localStatus);
        p.Children.Add(Ui.Row(Ui.Button("Generate HD Maps…", (_, _) => Views.MapGeneratorWindow.Open(f, Window.GetWindow(this)),
            "Build detailed tiled local maps on this PC from your own Escape from Tarkov install")));
        p.Children.Add(Ui.Text(@"Empty = find them automatically in %USERPROFILE%\tarkov-mapgen-runner\local-runner\out or %LOCALAPPDATA%\TarkovPriceOverlay\local-maps. Terrain-relative floors use the renderer's cache folder next to the output.", 10.5, Theme.Dim, wrap: true));
        void RefreshLocalStatus()
        {
            try
            {
                var path = string.IsNullOrWhiteSpace(localBox.Text) ? null : localBox.Text;
                var (root, maps) = TarkovOverlay.Maps.Local.LocalMapDiscovery.Detect(path);
                localStatus.Text = maps.Count > 0
                    ? $"Found {maps.Count} local map{(maps.Count == 1 ? "" : "s")} in {root}: {string.Join(", ", maps)}"
                    : "No local rendered maps found" + (path == null ? " in the default folders." : " in that folder.");
                localStatus.Foreground = maps.Count > 0 ? Theme.Muted : Theme.Warn;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { localStatus.Text = "Couldn't check the local maps folder."; }
        }
        RefreshLocalStatus();
        Action syncLocal = () =>
        {
            if ((localBox.Text ?? "") != (s.LocalMapsPath ?? "")) localBox.Text = s.LocalMapsPath ?? "";
            preferLocal.IsChecked = s.PreferLocalMaps;
            RefreshLocalStatus();
        };
        f.LocalMapsChanged += syncLocal;
        Unloaded += (_, _) => f.LocalMapsChanged -= syncLocal;
        Loaded += (_, _) => { f.LocalMapsChanged -= syncLocal; f.LocalMapsChanged += syncLocal; syncLocal(); };

        // 1.6.0 FPS compass
        p.Children.Add(Section("FPS compass", tip: "Shown on each in-raid PrtScn."));
        var compassNote = Ui.Text("Heading tape on the game monitor with your nearest extract and a quest objective. It turns with your mouse and each PrtScn snaps it back.", 10.5, Theme.Dim, wrap: true);
        compassNote.ToolTip = "Click-through. Fades after a few seconds. Mouse movement is read from Windows only (nothing is read from the game), and only while Tarkov is in front and the cursor is hidden, so menus and the inventory don't move it.";
        p.Children.Add(compassNote);
        var showCompass = Check("Show the FPS compass on each position screenshot (PrtScn)", s.ShowFpsCompass);
        var liveTrack = Check("Live mouse tracking while the tape is visible", s.CompassLiveTracking);
        p.Children.Add(showCompass); p.Children.Add(liveTrack);
        var autoCal = Check("Auto-calibrate mouse sensitivity", s.CompassAutoCalibrate);
        autoCal.ToolTip = "Compares the exact heading change between two PrtScn screenshots with the mouse movement in between, and adjusts the sensitivity. Needs a clean turn of at least 15° with the cursor hidden the whole time.";
        var invert = Check("Invert left/right", s.CompassInvertMouse, "Tick only if the tape turns the opposite way to you.");
        p.Children.Add(autoCal); p.Children.Add(invert);
        var sens = new Slider { Minimum = 0, Maximum = 1000, Width = 200, Value = SensToSlider(s.CompassDegreesPerCount), Margin = new Thickness(0, 4, 8, 2), VerticalAlignment = VerticalAlignment.Center };
        var sensLabel = Ui.Text(SensText(s.CompassDegreesPerCount, s.CompassMouseCalibrated), 12, Theme.Text);
        sens.ToolTip = "How far the view turns for a given mouse movement. Auto-calibration sets this; drag it if the tape turns too little (drag right) or too much (drag left).";
        p.Children.Add(Ui.Row(sensLabel, sens));
        bool sensTouched = false;
        var fade = new Slider { Minimum = 3, Maximum = 20, Width = 200, TickFrequency = 1, IsSnapToTickEnabled = true, Value = Math.Clamp(s.CompassFadeSeconds, 3, 20), Margin = new Thickness(0, 4, 8, 2), VerticalAlignment = VerticalAlignment.Center };
        var fadeLabel = Ui.Text($"Auto-fade: {s.CompassFadeSeconds:0} s", 12, Theme.Text);
        fade.ToolTip = "How long the tape stays on screen after each PrtScn (3–20 seconds, default 8). A new screenshot resets the timer.";
        p.Children.Add(Ui.Row(fadeLabel, fade));

        var saved = Ui.Text("", 10.5, Theme.Muted);
        p.Children.Add(saved);
        void Apply()
        {
            if (loading) return;
            var newLocal = string.IsNullOrWhiteSpace(localBox.Text) ? null : localBox.Text.Trim();
            bool localChanged = newLocal != s.LocalMapsPath || s.PreferLocalMaps != (preferLocal.IsChecked == true);
            if (localChanged) { f.SetLocalMaps(preferLocal.IsChecked == true, newLocal, "settings"); RefreshLocalStatus(); }
            var newGame = string.IsNullOrWhiteSpace(gameBox.Text) ? null : gameBox.Text.Trim();
            var newShots = string.IsNullOrWhiteSpace(shotBox.Text) ? null : shotBox.Text.Trim();
            var cleanupMode = modes[Math.Max(0, cleanup.SelectedIndex)].Mode;
            bool restart = newGame != s.EftInstallDir || newShots != s.ScreenshotsDir || watchLogs.IsChecked != s.WatchGameLogs || watchShots.IsChecked != s.WatchScreenshots;
            bool any = localChanged || restart || s.UpdateQuestsFromLogs != (questLogs.IsChecked == true) || s.CleanupMode != cleanupMode ||
                       s.AutoSwitchMap != (autoSwitch.IsChecked == true) || s.ReadExitListWithOcr != (ocr.IsChecked == true) ||
                       s.ShowStaticKeys != (staticKeys.IsChecked == true) || s.ShowLabyrinthHelper != (labHelper.IsChecked == true) ||
                       s.ShowFpsCompass != (showCompass.IsChecked == true) || s.CompassLiveTracking != (liveTrack.IsChecked == true) ||
                       s.CompassAutoCalibrate != (autoCal.IsChecked == true) || s.CompassInvertMouse != (invert.IsChecked == true) || sensTouched ||
                       Math.Abs(s.CompassFadeSeconds - fade.Value) > 0.01;
            if (!any) return;
            s.EftInstallDir = newGame; s.ScreenshotsDir = newShots;
            s.WatchGameLogs = watchLogs.IsChecked == true; s.UpdateQuestsFromLogs = questLogs.IsChecked == true;
            s.WatchScreenshots = watchShots.IsChecked == true; s.CleanupMode = cleanupMode;
            s.AutoSwitchMap = autoSwitch.IsChecked == true; s.ReadExitListWithOcr = ocr.IsChecked == true;
            s.ShowStaticKeys = staticKeys.IsChecked == true; s.ShowLabyrinthHelper = labHelper.IsChecked == true;
            s.ShowFpsCompass = showCompass.IsChecked == true; s.CompassLiveTracking = liveTrack.IsChecked == true;
            s.CompassAutoCalibrate = autoCal.IsChecked == true; s.CompassInvertMouse = invert.IsChecked == true;
            if (sensTouched) { s.CompassDegreesPerCount = SliderToSens(sens.Value); s.CompassMouseCalibrated = true; sensTouched = false; }
            s.CompassFadeSeconds = Math.Clamp(fade.Value, 3, 20);
            if (restart) f.ApplyWatchers();
            f.SettingsChanged();
            f.SaveNow();
            saved.Text = $"Saved {DateTime.Now:HH:mm:ss}" + (restart ? " · log/screenshot watchers restarted" : "");
            Services.Log.Write("settings: map settings applied" + (restart ? " (watchers restarted)" : ""));
        }
        ApplyNow = Apply;
        foreach (var c in new[] { watchLogs, questLogs, watchShots, autoSwitch, ocr, staticKeys, labHelper, showCompass, liveTrack, autoCal, invert, preferLocal }) { c.Checked += (_, _) => Apply(); c.Unchecked += (_, _) => Apply(); }
        sens.ValueChanged += (_, _) => { if (loading) return; sensTouched = true; sensLabel.Text = SensText(SliderToSens(sens.Value), true); Apply(); };
        fade.ValueChanged += (_, _) => { fadeLabel.Text = $"Auto-fade: {fade.Value:0} s"; if (!loading) Apply(); };
        cleanup.SelectionChanged += (_, _) => Apply();
        gameBox.LostFocus += (_, _) => Apply();
        shotBox.LostFocus += (_, _) => Apply();
        localBox.LostFocus += (_, _) => Apply();
        localBox.TextChanged += (_, _) => { if (!localBox.IsKeyboardFocused) Apply(); };   // Browse… result
        gameBox.TextChanged += (_, _) => { if (!gameBox.IsKeyboardFocused) Apply(); };   // Browse… result
        shotBox.TextChanged += (_, _) => { if (!shotBox.IsKeyboardFocused) Apply(); };
        loading = false;
    }

    // Sensitivity slider is logarithmic: 0..1000 → 0.005..0.5 deg/count.
    private static double SliderToSens(double v) => 0.005 * Math.Pow(100, Math.Clamp(v, 0, 1000) / 1000.0);
    private static double SensToSlider(double dpc) => Math.Clamp(Math.Log(Math.Max(dpc, 0.005) / 0.005) / Math.Log(100) * 1000.0, 0, 1000);
    private static string SensText(double dpc, bool calibrated) => $"Mouse sensitivity: {dpc:0.####}°/count" + (calibrated ? "" : " (not calibrated yet)");

    /// <summary>Settings… puts the Satellite/Vector shortcut row here (it owns the key recorder).</summary>
    public StackPanel StyleBox { get; } = new() { Margin = new Thickness(0, 2, 0, 0) };

    /// <summary>Applies whatever is typed now (Settings… calls this when it closes, for a folder box still focused).</summary>
    public Action ApplyNow { get; private set; } = () => { };

    /// <summary>1.8.3: uppercase khaki section label with a hairline.</summary>
    private static FrameworkElement Section(string text, bool first = false, string? tip = null)
    {
        var t = Ui.Text(text.ToUpperInvariant(), 12.5, Theme.AccentLight, FontWeights.SemiBold);
        t.ToolTip = tip;
        var row = new DockPanel { Margin = new Thickness(0, first ? 0 : 16, 0, 6) };
        DockPanel.SetDock(t, Dock.Left); row.Children.Add(t);
        row.Children.Add(new Border { Height = 1, Background = Theme.Border, Margin = new Thickness(10, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    private static CheckBox Check(string label, bool on, string? tip = null) => new()
    {
        ToolTip = tip,
        Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, MaxWidth = 580 }, IsChecked = on, Foreground = Theme.Text, Margin = new Thickness(0, 3, 0, 3),
    };
}
