// Auto-reconnect adapted from traecneh/TarkovLootDesk, used with the author's permission
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TarkovOverlay.App.Overlay;
using TarkovOverlay.App.Services;
using TarkovOverlay.App.Views;
using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Definitions;
using TarkovOverlay.Maps.Extracts;
using TarkovOverlay.Maps.Logs;
using TarkovOverlay.Maps.Quests;
using TarkovOverlay.Maps.Position;
using TarkovOverlay.Maps.Geometry;
using System.Windows.Media.Imaging;
using TarkovOverlay.Core;
using TarkovOverlay.Maps.Wiki;
using TarkovOverlay.Maps.Labyrinth;
using TarkovOverlay.Maps.Loot;
using TarkovOverlay.Maps.Docs;

namespace TarkovOverlay.App.Map;

public sealed record MapChoice(string NormalizedName, string Display)
{
    public override string ToString() => Display;
}

/// <summary>
/// The 2D map: toolbar, legend and the pan/zoom view. Lives in the main window's left column; can be expanded over
/// the whole window or popped out into its own normal window (good maximized on a second monitor).
/// </summary>
public sealed class MapPanel : DockPanel
{
    private readonly MapFeature _f;
    private readonly MapImageRenderer _renderer;
    private readonly LocalMapImageLoader _localImages = new();
    /// <summary>Standard (tarkov.dev) definition of the shown map, kept so local maps can fall back to it.</summary>
    private MapDefinition? _standardDef;
    /// <summary>Local floor currently drawn ("surface" or a layer id), for logs and to skip redraws.</summary>
    private string? _localShown;
    private readonly MapView _view = new();
    private readonly ComboBox _map = new() { MinWidth = 130, Margin = new Thickness(2) };
    private readonly ComboBox _floor = new() { MinWidth = 90, Margin = new Thickness(2), ToolTip = "Floor / level" };
    private readonly TextBlock _status = Ui.Text("", 11, Theme.Muted, wrap: true);
    private readonly TextBlock _posStatus = Ui.Text("", 11, Theme.Gold, wrap: true);
    private string? _loggedPosKey;
    /// <summary>What happened to the last position fix (drawn where / why not), for the status line and the test report.</summary>
    public string? LastPositionNote { get; private set; }
    private readonly TextBlock _overlay = Ui.Text("", 13, Theme.Muted, wrap: true);
    private readonly WrapPanel _questList = new();
    private readonly Expander _questsBox;
    private readonly Button _popBtn, _fullBtn, _styleBtn;
    private readonly Border _hintBox;
    private readonly TextBlock _hint = new() { Foreground = Brushes.White, FontSize = 12.5, FontWeight = FontWeights.SemiBold };
    private readonly DispatcherTimer _hintTimer = new() { Interval = TimeSpan.FromSeconds(2.2) };
    private readonly DispatcherTimer _wikiHide = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly WikiImageService _wiki;
    private readonly DocsMapService _docsSvc;
    private readonly CheckBox _docsCb;
    private readonly CheckBox _bossesCb, _snipersCb, _locksCb;
    private readonly CheckBox _staticKeysCb, _labyrinthCb;
    private readonly LabyrinthSession _labyrinth = new();
    private readonly Border _labyrinthPanel;
    private readonly TextBlock _labyrinthHeader = Ui.Text("Labyrinth Escape", 12, Theme.AccentLight, FontWeights.SemiBold, wrap: true);
    private readonly ComboBox _labyrinthPicker = new() { MinWidth = 148, Margin = new Thickness(0, 4, 4, 4) };
    private readonly StackPanel _labyrinthSteps = new() { Margin = new Thickness(0, 4, 0, 6) };
    private readonly TextBlock _labyrinthNote = Ui.Text("", 10.5, Theme.Muted, wrap: true);
    private bool _labyrinthSuppress;
    private readonly Dictionary<string, (DocSpawnSet Set, DateTime At, bool Complete)> _docSets = new();
    private static readonly TimeSpan DocsRetryAfter = TimeSpan.FromMinutes(5);
    private string? _docKeyInFlight;
    private string? _docKeyWanted;
    private CancellationTokenSource? _docsCts;
    private string? _docsHintShown;
    /// <summary>What the hover picture box shows: a quest's wiki pictures or a document spawn's screenshots.</summary>
    private bool _popupDocs;
    private IReadOnlyList<DocsMapMarker> _docPics = Array.Empty<DocsMapMarker>();
    private DocSpawnSpot? _docSpot;
    private string? _docSiteMapId;
    private readonly DockPanel _lootBar;
    private readonly TextBox _lootQuery = new() { MinWidth = 180, Width = 220, Margin = new Thickness(2, 0, 4, 0), ToolTip = "Type an item or container type (Jacket, Safe, a key…). Marks possible loose spawns, locks that key opens, or container-type locations on this map." };
    private readonly ListBox _lootSuggest = new() { MaxHeight = 140, Visibility = Visibility.Collapsed, Margin = new Thickness(2, 0, 0, 4) };
    private readonly TextBlock _lootStatus = Ui.Text("", 11, Theme.Muted, wrap: true);
    private readonly CheckBox _lootCb;
    private readonly Border _wikiBox;
    private readonly System.Windows.Controls.Image _wikiImg = new() { Stretch = Stretch.Uniform, MaxWidth = 260, MaxHeight = 180 };
    private readonly TextBlock _wikiCaption = Ui.Text("", 11, Theme.Text, wrap: true);
    private readonly TextBlock _wikiNote = Ui.Text("", 11, Theme.Muted, wrap: true);
    private readonly TextBlock _wikiTitle = Ui.Text("", 12.5, Theme.Text, wrap: true, w: FontWeights.SemiBold);
    private readonly TextBlock _wikiBody = Ui.Text("", 11.5, Theme.Text, wrap: true);
    private System.Windows.Point _wikiAnchor;
    private readonly Button _wikiOpen, _wikiPrev, _wikiNext;
    private WikiPageImages? _wikiPage;
    private int _wikiIndex;
    private string? _wikiTaskId;
    private CancellationTokenSource? _wikiCts;
    private IReadOnlyList<LootMarker> _lootMarkers = Array.Empty<LootMarker>();
    private Grid _surface = null!;
    /// <summary>Style of the picture on screen (null before the first map loads).</summary>
    public MapStyle? ShownStyle { get; private set; }
    private readonly CheckBox _questsCb;
    private readonly WrapPanel _questTools = new() { Margin = new Thickness(0, 0, 0, 2) };
    /// <summary>tarkov.dev map ids of the map shown (all variants, e.g. day/night Factory); null without a map.</summary>
    public IReadOnlyCollection<string>? CurrentMapIds { get; private set; }
    private readonly DispatcherTimer _tick;
    private CancellationTokenSource? _loadCts;
    private string? _mapName;
    private MapDefinition? _def;
    private bool _suppress;
    private readonly Button _squadBtn;

    public bool HasMap { get; private set; }
    public IReadOnlyList<ExtractMarker> CurrentExtracts { get; private set; } = Array.Empty<ExtractMarker>();
    public string? CurrentMap => _mapName;

    /// <summary>Raised by the Fullscreen button (only shown in the pop-out window).</summary>
    public event Action? FullscreenToggleRequested;

    private static readonly Color[] Palette =
    {
        Color.FromRgb(0xFF, 0x7A, 0x7A), Color.FromRgb(0xFF, 0xB8, 0x4D), Color.FromRgb(0xE8, 0xE0, 0x5A), Color.FromRgb(0x9B, 0xE8, 0x6A),
        Color.FromRgb(0x5A, 0xE0, 0xC8), Color.FromRgb(0x6A, 0xB8, 0xFF), Color.FromRgb(0xA9, 0x8B, 0xFF), Color.FromRgb(0xF0, 0x7A, 0xD8),
        Color.FromRgb(0xFF, 0x9E, 0x9E), Color.FromRgb(0xC8, 0xFF, 0x9E), Color.FromRgb(0x9E, 0xE6, 0xFF), Color.FromRgb(0xFF, 0xD6, 0x9E),
    };

    public MapPanel(MapFeature f)
    {
        _f = f;
        _renderer = new MapImageRenderer(f.Paths, f.Http);
        f.LocalMapsChanged += OnLocalMapsChanged;
        _wiki = new WikiImageService(new AppPaths().WikiCacheDir, new WikiHttpClient(f.Http));
        _docsSvc = new DocsMapService(new AppPaths().DocsCacheDir, new WikiHttpClient(f.Http));
        LastChildFill = true;

        // ---- toolbar ----
        foreach (var c in Choices()) _map.Items.Add(c);
        _map.DropDownOpened += (_, _) => RefreshChoices();
        _map.SelectionChanged += (_, _) =>
        {
            if (_suppress || _map.SelectedItem is not MapChoice c) return;
            // 1.7.1: a manual pick pins the map against the old screenshot / raid state (see MapFollowPolicy).
            _follow.UserPicked(CurrentFixKey(), CurrentRaidKey());
            _ = LoadMapAsync(c.NormalizedName);
        };
        _floor.SelectionChanged += (_, _) => { if (!_suppress && _floor.SelectedItem is MapLayerChoice) _ = LoadImageAsync(keepView: true); };

        _popBtn = EftChrome.IconButton(EftChrome.IconPopout, "Pop out", (_, _) => { if (f.MapPoppedOut) f.DockMap(); else f.PopOutMap(); }, "Open the map in its own window (F11 there for fullscreen on that monitor)");
        _fullBtn = Ui.Button("Fullscreen", (_, _) => FullscreenToggleRequested?.Invoke(), "Borderless fullscreen on this monitor (F11; Esc to leave)");
        _fullBtn.Visibility = Visibility.Collapsed;
        _styleBtn = Ui.Button("Satellite", (_, _) => ToggleStyle("button"), "Switch the map between Satellite and Vector");
        _styleBtn.MinWidth = 78;
        _styleBtn.ToolTipOpening += (_, _) => UpdateStyleButton(); // picks up a shortcut changed in Settings
        var follow = Toggle("Auto-follow", () => f.Settings.AutoSwitchMap, v => f.Settings.AutoSwitchMap = v, "Switch to the raid's map automatically when Tarkov loads one");
        var row1 = new WrapPanel();
        row1.Children.Add(_map);
        row1.Children.Add(_floor);
        row1.Children.Add(_styleBtn);
        _questsCb = Toggle("Quests", () => f.Settings.ShowQuests, v => f.Settings.ShowQuests = v, "Show the quests you picked (Quests on this map, below, or Quests…)");
        _lootCb = Toggle("Loot finder", () => false, v => { _lootBar!.Visibility = v ? Visibility.Visible : Visibility.Collapsed; if (!v) { _lootQuery.Text = ""; ApplyLootSearch(); } }, "Search for an item and mark possible loose spawns, key-locks, or container types on this map");
        // the Toggle helper writes settings; loot finder is a session tool, not a saved setting — unhook and drive visibility only
        // 1.6.2: Battle Pass document spawns. A plain toolbar toggle (saved like Exits/Quests); deliberately no shortcut.
        _docsCb = Toggle("Docs", () => f.Settings.ShowDocumentSpawns, v => f.Settings.ShowDocumentSpawns = v,
            "Show Season 2 Battle Pass document spawns (Financial, Project, Blueprints, Medical, User, PMC, Test, Technical) on this map.\n" +
            "Positions: tarkov.dev. Hover a marker for its screenshot from tarkovdocsmap.com (community map).");
        // 1.6.3: danger layers. Plain saved toggles, off by default, no shortcut.
        _bossesCb = Toggle("Bosses", () => f.Settings.ShowBosses, v => f.Settings.ShowBosses = v,
            "Show boss, raider and rogue spawn areas on this map.\nHover a marker for the spawn chance, the chance for that area, timing and escorts. Data: tarkov.dev.");
        _snipersCb = Toggle("Snipers", () => f.Settings.ShowSnipers, v => f.Settings.ShowSnipers = v,
            "Show AI sniper scav spots on this map. Data: tarkov.dev.");
        _locksCb = Toggle("Locks", () => f.Settings.ShowLocks, v => f.Settings.ShowLocks = v,
            "Show every locked door / lock on this map. Hover one for its key (price, uses, quest key), floor, and the containers and loose spawns tarkov.dev places nearby. Data: tarkov.dev.");
        _staticKeysCb = Toggle("Static key spawns", () => f.Settings.ShowStaticKeys, v => f.Settings.ShowStaticKeys = v,
            "Permanent markers for guaranteed single-item key and keycard spawns on every map (independent of Loot finder). Data: tarkov.dev.");
        _labyrinthCb = Toggle("Labyrinth helper", () => f.Settings.ShowLabyrinthHelper, v => { f.Settings.ShowLabyrinthHelper = v; RefreshLabyrinthPanel(); },
            "Automatically detect your Labyrinth start room from your screenshot, show its escape steps beside the map, and highlight its keys, tools, doors, switches and hazards.");
        // 1.8.0: squad location sharing (pair / join / leave live in a small window; no hotkey)
        _squadBtn = EftChrome.IconButton(EftChrome.IconSquad, "Squad", (_, _) => SquadWindow.Open(f.Squad, Window.GetWindow(this)), "Squad location sharing: host a squad or join a friend's invite to see squadmates on the map");
        // 1.8.3: the layer toggles live in one "Layers" drop-down so the toolbar stays a single clean line.
        var layers = new StackPanel { Margin = new Thickness(6, 4, 6, 4) };
        layers.Children.Add(follow);
        layers.Children.Add(Toggle("Exits", () => f.Settings.ShowExtracts, v => f.Settings.ShowExtracts = v));
        layers.Children.Add(_questsCb);
        layers.Children.Add(_lootCb);
        layers.Children.Add(_docsCb);
        layers.Children.Add(Toggle("Season 1 (archived pass)", () => f.Settings.ShowSeason1Documents, v => f.Settings.ShowSeason1Documents = v,
            "Show the archived Season 1 document spawns instead of Season 2 when Docs is on."));
        layers.Children.Add(_bossesCb);
        layers.Children.Add(_snipersCb);
        layers.Children.Add(_locksCb);
        layers.Children.Add(_staticKeysCb);
        layers.Children.Add(_labyrinthCb);
        layers.Children.Add(Toggle("Me", () => f.Settings.ShowPlayer, v => f.Settings.ShowPlayer = v, "Your position from the last in-raid screenshot (PrtScn)"));
        foreach (var c in layers.Children.OfType<CheckBox>()) c.Margin = new Thickness(2, 4, 8, 4);
        var layersBtn = EftChrome.IconButton(EftChrome.IconLayers, "Layers ▾", (_, _) => { }, "Show or hide map layers: auto-follow, exits, quests, loot finder, docs, bosses, snipers, locks, your position");
        var layersPopup = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = layersBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true,
            Child = new Border { Child = layers, Background = Theme.PanelGradient, BorderBrush = Theme.Highlight, BorderThickness = new Thickness(1), MinWidth = 170 },
        };
        layersBtn.Click += (_, _) => layersPopup.IsOpen = !layersPopup.IsOpen;
        row1.Children.Add(layersBtn);
        row1.Children.Add(layersPopup);
        row1.Children.Add(_squadBtn);
        row1.Children.Add(_popBtn);
        row1.Children.Add(_fullBtn);

        // everything else lives in a small "More" menu to keep the toolbar to one line
        var more = Ui.Button("More ▾", (_, _) => { }, "Exit side, transits, quest options, quest tracker, settings");
        var menu = new ContextMenu();
        MenuItem Check(string header, Func<bool> get, Action<bool> set)
        {
            var mi = new MenuItem { Header = header, IsCheckable = true, IsChecked = get() };
            mi.Click += (_, _) => { set(mi.IsChecked); f.SaveSoon(); RebuildMarkers(); };
            return mi;
        }
        var sideItems = new[] { ("Exits for: auto (from the raid)", "auto"), ("Exits for: PMC", "pmc"), ("Exits for: Scav", "scav") }
            .Select(t => new MenuItem { Header = t.Item1, IsCheckable = true, IsChecked = f.Settings.Side == t.Item2, Tag = t.Item2 }).ToList();
        foreach (var si in sideItems)
        {
            si.Click += (_, _) =>
            {
                f.Settings.Side = (string)si.Tag; f.SaveSoon();
                foreach (var o in sideItems) o.IsChecked = o == si;
                RebuildMarkers();
            };
            menu.Items.Add(si);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Check("Show transits", () => f.Settings.ShowTransits, v => f.Settings.ShowTransits = v));
        menu.Items.Add(Check("Browse: also show every available quest (not just the ones I picked)", () => f.Settings.ShowAllAvailableQuests, v => f.Settings.ShowAllAvailableQuests = v));
        menu.Items.Add(Check("Area names", () => f.Settings.ShowLabels, v => { f.Settings.ShowLabels = v; _view.ShowLabels = v; }));
        menu.Items.Add(Check("Map borders (local rendered maps)", () => f.Settings.ShowMapBorders, v => { f.Settings.ShowMapBorders = v; _view.ShowBorders = v; _view.InvalidateVisual(); }));
        menu.Items.Add(new Separator());
        var fit = new MenuItem { Header = "Fit whole map (or double-click the map)" };
        fit.Click += (_, _) => _view.Fit();
        menu.Items.Add(fit);
        var quests = new MenuItem { Header = "Quest tracker…" };
        quests.Click += (_, _) => f.OpenQuests();
        menu.Items.Add(quests);
        var hideout = new MenuItem { Header = "Hideout tracker…" };
        var ammoChart = new MenuItem { Header = "Ammo chart…" };
        ammoChart.Click += (_, _) =>
        {
            var snap = f.App.Catalog.Context?.Snapshot;
            var last = f.App.LastItem;
            var round = last != null && snap != null ? TarkovOverlay.Core.Ammo.AmmoChart.RoundOf(last, snap) : null;
            Views.AmmoChartWindow.Open(f.App, Window.GetWindow(this), round?.Ammo?.Caliber, round?.Id, fromHotkey: false);
        };
        hideout.Click += (_, _) => Views.HideoutWindow.Open(f.App, Window.GetWindow(this));
        menu.Items.Add(hideout);
        menu.Items.Add(ammoChart);
        var testPos = new MenuItem { Header = "Test position from latest screenshot" };
        testPos.Click += (_, _) => { _posStatus.Text = f.TestLatestScreenshot(); _posStatus.Visibility = Visibility.Visible; };
        menu.Items.Add(testPos);
        var clearPrimary = new MenuItem { Header = "Clear primary compass objective" };
        clearPrimary.Click += (_, _) => f.ClearPrimaryCompass();
        menu.Items.Add(clearPrimary);
        var settingsItem = new MenuItem { Header = "Map settings…" };
        settingsItem.Click += (_, _) => Views.SettingsWindow.Open(Views.SettingsTab.Map, Window.GetWindow(this)); // 1.1.4: Settings… › Map & Screenshots
        menu.Items.Add(settingsItem);
        var controlsItem = new MenuItem { Header = "Controls & hotkeys…" };
        controlsItem.Click += (_, _) => Views.ControlsWindow.Open(f.App, Window.GetWindow(this)); // 1.2.3
        menu.Items.Add(controlsItem);
        more.ContextMenu = menu;
        more.Click += (_, _) => { menu.PlacementTarget = more; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; menu.IsOpen = true; };
        row1.Children.Add(more);
        _view.ShowLabels = f.Settings.ShowLabels;
        _view.ShowBorders = f.Settings.ShowMapBorders;
        _questTools.Children.Add(Ui.Button("Deselect all", (_, _) => PinBulk(p => QuestPins.DeselectAll(p), "Removed {0} quest(s) from the map (all traders, all maps)."), "Take every quest off the map (all traders, all maps). Quest progress isn't changed."));
        _questTools.Children.Add(Ui.Button("Only my active quests", (_, _) => PinBulk(p =>
        {
            QuestPins.DeselectAll(p);
            return QuestPins.SelectActive(p);
        }, "{0} active quest(s) on the map."), "Show just the quests you've started (all maps)"));
        _questTools.Children.Add(Ui.Button("Active on this map", (_, _) => PinBulk(p =>
        {
            var ids = CurrentMapIds ?? Array.Empty<string>();
            return _f.TaskFeed is { } tf ? QuestPins.SelectActiveOnMap(tf, p, ids) : 0;
        }, "{0} active quest(s) on this map added."), "Add every started quest that has an objective on this map, without taking other maps' pins off"));
        _questTools.Children.Add(Ui.Button("Quests…", (_, _) => f.OpenQuests(), "Pick quests by trader, search or \"this map only\""));

        var legend = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        void Key(string label, Color c, bool diamond = false)
        {
            var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(diamond ? 0 : 5), Background = new SolidColorBrush(c), Margin = new Thickness(6, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center };
            if (diamond) dot.RenderTransform = new RotateTransform(45, 5, 5);
            legend.Children.Add(dot);
            legend.Children.Add(Ui.Text(label, 10.5, Theme.Muted));
        }
        Key("PMC", MapView.PmcColor); Key("Scav", MapView.ScavColor); Key("Both", MapView.SharedColor); Key("Co-op", MapView.CoOpColor);
        Key("Transit", MapView.TransitColor, true); Key("You", MapView.PlayerColor);
        Key("Loose spawn", MapView.LooseLootColor); Key("Lock / key", MapView.LockLootColor);
        Key("Container type", MapView.ContainerLootColor);
        Key("Primary compass", Color.FromRgb(0xD6, 0xB8, 0x6C), true);
        // 1.8.3: the marker explanations moved into the legend's tooltip to keep the row to one short line.
        legend.ToolTip = "White dot = requirement (hover) · ◇ quest spot, hollow = possible spot · right-click a quest pin to set the compass objective";
        legend.Margin = new Thickness(0, 3, 0, 1);

        var top = new StackPanel();
        _lootQuery.Background = Theme.Field; _lootQuery.Foreground = Theme.Text;
        _lootQuery.TextChanged += (_, _) => UpdateLootSuggestions();
        _lootQuery.KeyDown += LootQueryKey;
        _lootSuggest.Background = Theme.Panel; _lootSuggest.Foreground = Theme.Text;
        _lootSuggest.MouseDoubleClick += (_, _) => PickLootSuggestion();
        _lootBar = new DockPanel { Margin = new Thickness(0, 4, 0, 2), Visibility = Visibility.Collapsed };
        var lootRow = new WrapPanel();
        lootRow.Children.Add(Ui.Text("Find loot:", 11, Theme.Text));
        lootRow.Children.Add(_lootQuery);
        lootRow.Children.Add(Ui.Button("Find", (_, _) => ApplyLootSearch(useBox: true), "Mark possible locations of this item on the current map"));
        lootRow.Children.Add(Ui.Button("Clear", (_, _) => { _lootQuery.Text = ""; ApplyLootSearch(); }, "Clear loot marks"));
        var lootStack = new StackPanel();
        lootStack.Children.Add(lootRow);
        lootStack.Children.Add(_lootSuggest);
        lootStack.Children.Add(_lootStatus);
        _lootBar.Children.Add(lootStack);
        top.Children.Add(row1);
        top.Children.Add(legend);
        top.Children.Add(_lootBar);
        top.Children.Add(_status);
        _posStatus.Visibility = Visibility.Collapsed;
        _posStatus.ToolTip = "Click to hide";
        _posStatus.MouseLeftButtonUp += (_, _) => _posStatus.Visibility = Visibility.Collapsed;
        top.Children.Add(_posStatus);
        SetDock(top, Dock.Top);
        Children.Add(top);

        _questsBox = new Expander
        {
            Header = Ui.Text("Quests on this map", 11, Theme.Muted), Foreground = Theme.Text, IsExpanded = false,
            Content = new StackPanel { Children = { _questTools, new ScrollViewer { Content = _questList, MaxHeight = 150, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } } },
        };
        SetDock(_questsBox, Dock.Bottom);
        Children.Add(_questsBox);

        // 1.9.1: compact Labyrinth start-room escape side panel (docked right, shown only on Labyrinth when enabled)
        _labyrinthPicker.Items.Add("Auto (detect from shot)");
        foreach (var room in LabyrinthPuzzleCatalog.Default.Rooms) _labyrinthPicker.Items.Add(room.ShortTitle);
        _labyrinthPicker.SelectedIndex = 0;
        _labyrinthPicker.SelectionChanged += (_, _) =>
        {
            if (_labyrinthSuppress) return;
            int idx = _labyrinthPicker.SelectedIndex;
            int? chosen = idx > 0 && idx <= LabyrinthPuzzleCatalog.Default.Rooms.Count ? LabyrinthPuzzleCatalog.Default.Rooms[idx - 1].Chamber : null;
            _labyrinth.SelectManual(chosen);
            RefreshLabyrinthPanel();
            RebuildMarkers();
            if (chosen is { } ch) FocusLabyrinthRoom(ch);
        };
        var labPickerRow = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
        labPickerRow.Children.Add(_labyrinthPicker);
        labPickerRow.Children.Add(Ui.Button("Focus", (_, _) => { if (_labyrinth.ActiveChamber is { } ch) FocusLabyrinthRoom(ch); }, "Center and zoom the map on your start room"));
        var labLegend = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
        void AddLabDot(string lbl, LabyrinthMarkerKind k)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 8, 1) };
            sp.Children.Add(new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, Fill = new SolidColorBrush(MapView.LabyrinthColor(k)), Margin = new Thickness(0, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(Ui.Text(lbl, 9.5, Theme.Muted));
            labLegend.Children.Add(sp);
        }
        AddLabDot("Key", LabyrinthMarkerKind.KeySpawn);
        AddLabDot("Tool", LabyrinthMarkerKind.ToolSpawn);
        AddLabDot("Lock", LabyrinthMarkerKind.LockedDoor);
        AddLabDot("Burn", LabyrinthMarkerKind.BurnDoor);
        AddLabDot("Switch", LabyrinthMarkerKind.Switch);
        AddLabDot("Hazard", LabyrinthMarkerKind.Hazard);
        var labInner = new DockPanel();
        var labTop = new StackPanel();
        labTop.Children.Add(_labyrinthHeader);
        labTop.Children.Add(labPickerRow);
        labTop.Children.Add(_labyrinthNote);
        SetDock(labTop, Dock.Top);
        labInner.Children.Add(labTop);
        var labFoot = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        labFoot.Children.Add(labLegend);
        labFoot.Children.Add(Ui.Text(LabyrinthPuzzleCatalog.Default.Credit, 9.5, Theme.Dim, wrap: true));
        SetDock(labFoot, Dock.Bottom);
        labInner.Children.Add(labFoot);
        labInner.Children.Add(new ScrollViewer { Content = _labyrinthSteps, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _labyrinthPanel = new Border
        {
            Child = labInner, Width = 248, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8),
            Background = Theme.Card, BorderBrush = Theme.CardEdge, BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
        };
        SetDock(_labyrinthPanel, Dock.Right);
        Children.Add(_labyrinthPanel);

        _surface = new Grid { MinHeight = 120 };
        _surface.Children.Add(new Border { BorderBrush = Theme.CardEdge, BorderThickness = new Thickness(1), Child = _view });
        _overlay.HorizontalAlignment = HorizontalAlignment.Center;
        _overlay.VerticalAlignment = VerticalAlignment.Center;
        _overlay.TextAlignment = TextAlignment.Center;
        _overlay.Margin = new Thickness(16);
        _overlay.IsHitTestVisible = false;
        _surface.Children.Add(_overlay);
        _wikiPrev = Ui.Button("◀", (_, _) => ShowWiki(_wikiIndex - 1), "Previous picture");
        _wikiNext = Ui.Button("▶", (_, _) => ShowWiki(_wikiIndex + 1), "Next picture");
        _wikiOpen = Ui.Button("Open wiki", (_, _) =>
        {
            if (_popupDocs) Services.LinkLauncher.OpenDocsMap(_docSiteMapId is { } id ? DocsMapData.SiteMapPage(id).AbsoluteUri : null);
            else Services.LinkLauncher.OpenWikiPage(_wikiPage?.PageUrl);
        }, "Open the source page in your browser");
        var wikiButtons = new WrapPanel();
        wikiButtons.Children.Add(_wikiPrev); wikiButtons.Children.Add(_wikiNext); wikiButtons.Children.Add(_wikiOpen);
        _wikiTitle.Margin = new Thickness(0, 0, 0, 2);
        _wikiBody.Margin = new Thickness(0, 0, 0, 6);
        var wikiBody = new StackPanel { Children = { _wikiTitle, _wikiBody, _wikiImg, _wikiCaption, _wikiNote, wikiButtons } };
        _wikiBox = new Border
        {
            Child = wikiBody, Background = Theme.Card, BorderBrush = Theme.CardEdge, BorderThickness = new Thickness(1),
            Padding = new Thickness(8), MaxWidth = 284,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed, IsHitTestVisible = true,
        };
        _wikiBox.MouseEnter += (_, _) => _wikiHide.Stop();
        _wikiBox.MouseLeave += (_, _) => _wikiHide.Start();
        _wikiHide.Tick += (_, _) => { _wikiHide.Stop(); HideWiki(); };
        _surface.Children.Add(_wikiBox);
        _view.MarkerHovered += OnMarkerHovered;
        _view.SetPrimaryRequested += q => f.SetPrimaryCompass(q.TaskId, q.ObjectiveId);
        _view.ClearPrimaryRequested += () => f.ClearPrimaryCompass();
        _hintBox = new Border
        {
            Child = _hint, Background = new SolidColorBrush(Color.FromArgb(215, 0x15, 0x15, 0x13)),
            Padding = new Thickness(11, 4, 11, 5), Margin = new Thickness(10), HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed,
            BorderBrush = Theme.Accent, BorderThickness = new Thickness(1),
        };
        _surface.Children.Add(_hintBox);
        _hintTimer.Tick += (_, _) => { _hintTimer.Stop(); _hintBox.Visibility = Visibility.Collapsed; };
        Children.Add(_surface);

        f.RaidChanged += OnRaidChanged;
        f.PositionChanged += OnPosition;
        f.Squad.Changed += RefreshSquad;
        f.ProgressChanged += _ => RebuildMarkers();
        f.FeedsChanged += () => { RefreshChoices(); RebuildMarkers(); };
        f.SettingsUpdated += () => { _staticKeysCb.IsChecked = f.Settings.ShowStaticKeys; _labyrinthCb.IsChecked = f.Settings.ShowLabyrinthHelper; RefreshLabyrinthPanel(); RebuildMarkers(); };
        f.ExtractListChanged += RebuildMarkers;
        f.MapStyleChanged += () => { UpdateStyleButton(); if (_def != null) _ = LoadImageAsync(keepView: true); };
        UpdateStyleButton();
        _tick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(15) };
        _tick.Tick += (_, _) => { UpdateStatus(); RefreshSquad(); _ = _f.RefreshExpiredFeedsAsync(); };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { _tick.Start(); RestoreImagesAfterHidden(); }
            else { _tick.Stop(); ReleaseImagesWhileHidden(); }
        };

        _overlay.Text = "Pick a map above, or start a raid: the map switches automatically when Tarkov loads one.\n\nPress PrtScn in raid to put your position on the map.";
        if (f.Settings.LastMap is { } last && _map.Items.OfType<MapChoice>().FirstOrDefault(c => c.NormalizedName == last) is { } lc)
        { _suppress = true; _map.SelectedItem = lc; _suppress = false; }
        UpdateStatus();
        // If the game is already in a raid when the overlay starts, the log replay sets the map.
        if (f.Raid.Map != null && f.Raid.Phase != RaidPhase.Menu) _ = LoadMapAsync(f.Raid.Map);
        else if (f.Raid.UnknownLocation != null && f.Raid.Phase != RaidPhase.Menu && f.Settings.AutoSwitchMap) ClearForUnknownLocation(f.Raid.UnknownLocation);
        else if (f.Settings.LastMap is { } lastMap)
        {
            // show the last map shortly after start-up (after prices have loaded), from the on-disk cache when possible
            var t = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(4) };
            t.Tick += (_, _) => { t.Stop(); if (_mapName == null) _ = LoadMapAsync(lastMap); };
            t.Start();
        }
    }

    /// <summary>
    /// Satellite ↔ Vector for the map shown (button, global shortcut). Never activates or focuses a window, so the
    /// game keeps the keyboard. On a single-style map it only says so.
    /// </summary>
    public void ToggleStyle(string via)
    {
        if (_def?.Local != null) { ShowHint("Local rendered map: Satellite / Vector doesn't apply"); return; }
        if (_def != null && MapStyles.SingleModeReason(_def, DisplayName(_mapName ?? _def.Key)) is { } why)
        {
            ShowHint(why);
            Log.Write($"map: style toggle ({via}) ignored: {why}");
            return;
        }
        bool sat = !(_f.Settings.PreferSatelliteMap);
        _f.SetPreferSatellite(sat, via); // raises MapStyleChanged → reload with the view kept
        ShowHint("Map: " + (sat ? "Satellite" : "Vector"));
    }

    public void ShowHint(string text)
    {
        _hint.Text = text;
        _hintBox.Visibility = Visibility.Visible;
        _hintTimer.Stop(); _hintTimer.Start();
    }

    /// <summary>Last hint text (self-test).</summary>
    public string HintText => _hint.Text;
    public string StyleButtonText => _styleBtn.Content?.ToString() ?? "";
    public bool StyleButtonEnabled => _styleBtn.IsEnabled;

    private void UpdateStyleButton()
    {
        var key = _f.App.Settings.MapStyleHotkeyEnabled && _f.App.Settings.EffectiveMapStyleHotkey.Length > 0 ? _f.App.Settings.EffectiveMapStyleHotkey : null;
        var keyTip = key != null ? $" Shortcut: {key} (works in game, no alt-tab)." : " Set a shortcut in Settings › Map & Screenshots.";
        var shown = ShownStyle ?? _f.Settings.PreferredStyle;
        if (_def?.Local != null)
        {
            _styleBtn.Content = "Local";
            _styleBtn.IsEnabled = false;
            _styleBtn.ToolTip = "Showing the map rendered locally on this PC" + (_def.Local.Warning is { } w ? ". " + w : "") + ". Turn local maps off in Settings › Map & Screenshots to use the standard map.";
            ToolTipService.SetShowOnDisabled(_styleBtn, true);
            return;
        }
        if (_def != null && MapStyles.SingleModeReason(_def, DisplayName(_mapName ?? _def.Key)) is { } why)
        {
            _styleBtn.Content = MapStyles.Label(_def.HasTiles ? MapStyle.Satellite : MapStyle.Vector);
            _styleBtn.IsEnabled = false;
            _styleBtn.ToolTip = why + ": tarkov.dev has only one map picture for it.";
            ToolTipService.SetShowOnDisabled(_styleBtn, true);
            return;
        }
        _styleBtn.IsEnabled = true;
        _styleBtn.Content = MapStyles.Label(shown);
        _styleBtn.ToolTip = $"Showing the {MapStyles.Label(shown).ToLowerInvariant()} map. Click for {MapStyles.Label(shown == MapStyle.Satellite ? MapStyle.Vector : MapStyle.Satellite)}.{keyTip}";
    }

    public void SetHostMode(bool poppedOut, bool fullscreen = false)
    {
        _popBtn.Content = poppedOut ? "Back to main window" : "Pop out";
        _fullBtn.Visibility = poppedOut ? Visibility.Visible : Visibility.Collapsed;
        _fullBtn.Content = fullscreen ? "Exit fullscreen" : "Fullscreen";
    }

    private CheckBox Toggle(string label, Func<bool> get, Action<bool> set, string? tip = null)
    {
        var cb = new CheckBox { Content = label, IsChecked = get(), Foreground = Theme.Text, Margin = new Thickness(0, 2, 10, 2), VerticalAlignment = VerticalAlignment.Center, ToolTip = tip };
        cb.Checked += (_, _) => { set(true); _f.SaveSoon(); RebuildMarkers(); };
        cb.Unchecked += (_, _) => { set(false); _f.SaveSoon(); RebuildMarkers(); };
        return cb;
    }

    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["customs"] = "Customs", ["factory"] = "Factory", ["night-factory"] = "Night Factory", ["infected-factory"] = "Factory (infected)",
        ["woods"] = "Woods", ["shoreline"] = "Shoreline", ["interchange"] = "Interchange", ["reserve"] = "Reserve", ["lighthouse"] = "Lighthouse",
        ["streets-of-tarkov"] = "Streets of Tarkov", ["the-lab"] = "The Lab", ["the-lab-dark"] = "The Lab (dark)", ["infected-lab"] = "The Lab (infected)",
        ["ground-zero"] = "Ground Zero", ["ground-zero-21"] = "Ground Zero 21+", ["terminal"] = "Terminal", ["the-labyrinth"] = "The Labyrinth",
        ["icebreaker"] = "Icebreaker", ["end-of-the-line"] = "End of the Line",
    };
    public static string DisplayName(string n) => Names.TryGetValue(n, out var d) ? d : MapFeed.Pretty(n);

    private static readonly Lazy<List<MapDefinition>> BundledDefinitions = new(MapDataService.LoadFallbackDefinitions);

    private IEnumerable<MapChoice> Choices()
    {
        var defs = (_f.Definitions ?? Array.Empty<MapDefinition>()).Concat(BundledDefinitions.Value).ToList();
        var names = MapChoices.Build(_f.Definitions, BundledDefinitions.Value, _f.MapFeed);
        // Keep alternate maps (Night Factory, …) directly after the map they share a drawing with.
        string SortKey(string n) => DisplayName(defs.FirstOrDefault(d => d.Matches(n))?.Key ?? n);
        return names.OrderBy(SortKey, StringComparer.CurrentCulture)
            .ThenBy(n => defs.Any(d => string.Equals(d.Key, n, StringComparison.OrdinalIgnoreCase)) ? 0 : 1)
            .Select(n => new MapChoice(n, DisplayName(n)));
    }

    private void RefreshChoices()
    {
        var choices = Choices().ToList();
        if (!string.IsNullOrEmpty(_mapName) && !choices.Any(c => string.Equals(c.NormalizedName, _mapName, StringComparison.OrdinalIgnoreCase)))
            choices.Add(new MapChoice(_mapName, DisplayName(_mapName)));
        if (_map.Items.OfType<MapChoice>().SequenceEqual(choices)) return;
        var selected = (_map.SelectedItem as MapChoice)?.NormalizedName ?? _mapName;
        bool was = _suppress;
        _suppress = true;
        try
        {
            _map.Items.Clear();
            foreach (var c in choices) _map.Items.Add(c);
            _map.SelectedItem = choices.FirstOrDefault(c => string.Equals(c.NormalizedName, selected, StringComparison.OrdinalIgnoreCase));
        }
        finally { _suppress = was; }
    }

    // ---------------- loading ----------------
    public async Task LoadMapAsync(string normalizedName)
    {
        _mapName = normalizedName;
        _labyrinth.OnMapChanged(normalizedName);
        RefreshLabyrinthPanel();
        _f.Settings.LastMap = normalizedName;
        _f.SaveSoon();
        RefreshChoices();
        if (_map.Items.OfType<MapChoice>().FirstOrDefault(c => c.NormalizedName == normalizedName) is { } mc && !Equals(_map.SelectedItem, mc))
        { _suppress = true; _map.SelectedItem = mc; _suppress = false; }
        _overlay.Text = $"Loading {DisplayName(normalizedName)}…";
        await _f.EnsureFeedsAsync(quests: true);
        if (_mapName != normalizedName) return;
        var defs = _f.Definitions ?? BundledDefinitions.Value;
        var standard = MapDefinitionParser.Resolve(defs, normalizedName)
            ?? MapDefinitionParser.Resolve(BundledDefinitions.Value, normalizedName);
        _standardDef = standard;
        _def = ResolveLocal(standard, normalizedName);
        _autoLayerApplied = null;
        RefreshChoices();
        if (_def == null)
        {
            ClearView();
            _overlay.Text = $"tarkov.dev has no drawing for {DisplayName(normalizedName)} yet.";
            UpdateStatus();
            return;
        }
        ShownStyle = null;
        UpdateStyleButton();
        _suppress = true;
        _floor.Items.Clear();
        foreach (var l in MapLayerChoice.For(_def)) _floor.Items.Add(l);
        _floor.SelectedIndex = 0;
        _floor.Visibility = _floor.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _suppress = false;
        await LoadImageAsync(keepView: false);
    }

    /// <summary>The local rendered map for this name when preferred and present, else the standard drawing.</summary>
    private MapDefinition? ResolveLocal(MapDefinition? standard, string normalizedName)
    {
        try { return TarkovOverlay.Maps.Local.LocalMapDiscovery.Resolve(_f.Settings, standard, normalizedName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Write($"map: local map lookup failed for {normalizedName}: {ex.Message}");
            return standard;
        }
    }

    private void OnLocalMapsChanged()
    {
        _localImages.Clear();
        if (!string.IsNullOrEmpty(_mapName)) _ = LoadMapAsync(_mapName);
    }

    /// <summary>Position of the last screenshot if it belongs to the map shown (or to no particular map).</summary>
    private Vec3? FixOnShownMap()
    {
        if (_def == null || _f.LastFix is not { } fix) return null;
        if (_f.LastFixMap is { } fm)
        {
            var defs = _f.Definitions ?? BundledDefinitions.Value;
            var fixDef = MapDefinitionParser.Resolve(defs, fm) ?? MapDefinitionParser.Resolve(BundledDefinitions.Value, fm);
            if (fixDef != null ? fixDef.Key != _def.Key : !string.Equals(fm, _mapName, StringComparison.OrdinalIgnoreCase)) return null;
        }
        return fix.Data.Position;
    }

    private async Task LoadImageAsync(bool keepView)
    {
        if (_def == null) return;
        if (_def.Local != null) { await LoadLocalImageAsync(keepView); return; }
        _localImages.Clear(); // back on a standard drawing: free the local pictures
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        var def = _def;
        var layer = _floor.SelectedItem as MapLayerChoice ?? MapLayerChoice.Main;
        var preferred = _f.Settings.PreferredStyle;
        var progress = new Progress<string>(s => { if (!cts.IsCancellationRequested) _overlay.Text = s; });
        try
        {
            if (!HasMap) _overlay.Text = "Preparing map…";
            var img = await _renderer.GetAsync(def, layer, preferred, progress, cts.Token);
            if (cts.IsCancellationRequested || _def != def) return;
            _view.Satellite = img.Style == MapStyle.Satellite;
            _view.SetMap(def, img, keepView);
            ReleaseIfHiddenAfterLoad();
            RefreshSquad();
            ShownStyle = img.Style;
            UpdateStyleButton();
            if (_layerHint != null) { ShowHint(_layerHint); _layerHint = null; }
            else if (img.Style != preferred && MapStyles.HasBoth(def))
                ShowHint($"{layer.Name} has no {MapStyles.Label(preferred).ToLowerInvariant()} image: showing {MapStyles.Label(img.Style)}");
            _overlay.Text = "";
            bool was = HasMap;
            HasMap = true;
            if (!was) _f.MapUseChanged();
            RebuildMarkers();
            OnPosition();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is HttpRequestException or IOException or FormatException or System.Xml.XmlException or InvalidOperationException or UnauthorizedAccessException)
        {
            Log.Write($"map: could not draw {def.Key}/{layer.Name}: {ex}");
            _view.SetMap(def, null);
            _overlay.Text = $"Couldn't load the {DisplayName(def.Key)} drawing ({ex.Message}). Exits and quests are still shown; try again with Fit or pick the map again.";
            RebuildMarkers();
        }
    }

    private async Task LoadLocalImageAsync(bool keepView)
    {
        if (_def?.Local is not { } local) return;
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        var def = _def;
        var choice = _floor.SelectedItem as MapLayerChoice;
        var floor = local.Shown(choice?.LocalId ?? "auto", FixOnShownMap(), _f.Settings.AutoLayer);
        try
        {
            if (!HasMap) _overlay.Text = "Loading local map…";
            MapImage img;
            try { img = await _localImages.GetAsync(def, floor, cts.Token); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.IO.FileFormatException or ArgumentException or InvalidOperationException)
            {
                // The local picture disappeared or can't be decoded: fall back to the standard drawing.
                if (cts.IsCancellationRequested || _def != def) return;
                Log.Write($"map: local map {def.Key}/{floor.Id} could not be loaded ({ex.Message}); using the standard map");
                _localImages.Clear();
                if (_standardDef == null) throw;
                _def = _standardDef;
                _suppress = true;
                _floor.Items.Clear();
                foreach (var l in MapLayerChoice.For(_def)) _floor.Items.Add(l);
                _floor.SelectedIndex = 0;
                _floor.Visibility = _floor.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
                _suppress = false;
                ShowHint("Local map unavailable: showing the standard map");
                await LoadImageAsync(keepView);
                return;
            }
            if (cts.IsCancellationRequested || _def != def) return;
            _localShown = floor.Id;
            _view.ShownFloor = floor.Id;
            _view.Satellite = true;
            _view.SetMap(def, img, keepView);
            ReleaseIfHiddenAfterLoad();
            RefreshSquad();
            ShownStyle = null;
            UpdateStyleButton();
            if (_layerHint != null) { ShowHint(_layerHint); _layerHint = null; }
            _overlay.Text = "";
            bool was = HasMap;
            HasMap = true;
            if (!was) _f.MapUseChanged();
            RebuildMarkers();
            OnPosition();
            if (local.Warning != null && _layerHint == null) Log.Write($"map: local {def.Key}: {local.Warning}");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            Log.Write($"map: could not draw local {def.Key}: {ex.Message}");
            _view.SetMap(def, null);
            _overlay.Text = $"Couldn't load the local {DisplayName(def.Key)} map ({ex.Message}).";
            RebuildMarkers();
        }
    }

    // ---------------- markers ----------------
    private string? _lastSideNote;
    private string? _unknownShown;
    internal void RefreshMarkers() => RebuildMarkers();

    private void RebuildMarkers()
    {
        if (_def == null) return;
        var mode = _f.ModeId;
        var side = _f.CurrentSide;
        var sideNote = $"{_f.Settings.Side}→{side?.ToString() ?? "all"} (raid {_f.Raid.Phase}, detected {_f.Raid.Side?.ToString() ?? "-"}, mode {_f.Raid.SessionMode ?? "?"})";
        if (sideNote != _lastSideNote) { _lastSideNote = sideNote; Log.Write("map: exit side " + sideNote); }

        var info = _f.MapFeed?.ByNormalizedName(_mapName) ?? _f.MapFeed?.ByNormalizedName(_def.Key);
        var extracts = new List<ExtractMarker>();
        if (info != null && (_f.Settings.ShowExtracts || _f.Settings.ShowTransits))
            extracts = ExtractFilter.For(info, side, _f.ItemName, _f.Settings.ShowTransits)
                .Where(x => _f.Settings.ShowExtracts || x.Kind == ExtractKind.Transit).ToList();
        CurrentExtracts = extracts;

        var markers = new List<QuestMarker>();
        _questList.Children.Clear();
        int pinnedHere = 0;
        if (_f.TaskFeed is { } tf && _f.MapFeed is { } mf)
        {
            var defs = _f.Definitions ?? MapDataService.LoadFallbackDefinitions();
            var mapIds = MapFamily.IdsOnDrawing(mf, defs, _def);
            bool mapChanged = CurrentMapIds == null || !CurrentMapIds.SequenceEqual(mapIds);
            CurrentMapIds = mapIds;
            if (mapChanged) _f.RaiseMapShown();
            var progress = _f.Progress.For(mode);
            // Drawn: only the quests the user picked (+ every available one in opt-in browse mode). Nothing picked = no pins.
            var drawn = QuestLogic.ObjectivesOnMap(tf, progress, mapIds, _f.Settings.ShowAllAvailableQuests);
            // Checklist: picked + active + available quests on this map, picked first, unticked by default.
            var offer = QuestLogic.Candidates(tf, progress, mapIds, QuestLogic.CandidateKind.Selectable);
            var tasks = offer.GroupBy(o => o.Task.Id).Select(g => g.First()).OrderBy(o => o.Pinned ? 0 : 1)
                .ThenBy(o => o.Availability == QuestAvailability.Active ? 0 : 1).ThenBy(o => o.Task.Name).ToList();
            var colors = new Dictionary<string, Color>();
            for (int i = 0; i < tasks.Count; i++) colors[tasks[i].Task.Id] = Palette[i % Palette.Length];
            if (_f.Settings.ShowQuests)
                foreach (var o in drawn)
                    foreach (var spot in o.Spots)
                        markers.Add(new QuestMarker(o.Task.Id, o.Task.Name, o.Task.TraderName, o.Objective.Description, spot,
                            colors.TryGetValue(o.Task.Id, out var c) ? c : Palette[0], o.Objective.Optional, o.Availability == QuestAvailability.Active, o.Task.WikiLink,
                            o.Objective.Id, o.Task.Id == _f.Settings.PrimaryCompassTaskId &&
                                (_f.Settings.PrimaryCompassObjectiveId == null || _f.Settings.PrimaryCompassObjectiveId == o.Objective.Id)));
            pinnedHere = tasks.Count(t => t.Pinned);
            foreach (var row in tasks)
            {
                var t = row.Task;
                bool active = row.Availability == QuestAvailability.Active;
                var cb = new CheckBox
                {
                    IsChecked = row.Pinned, Margin = new Thickness(0, 1, 12, 1), Foreground = Theme.Text,
                    Content = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Children =
                        {
                            new Border { Width = 9, Height = 9, Background = new SolidColorBrush(colors[t.Id]), Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center },
                            Ui.Text($"{t.Name}{(active ? "" : " (not started)")}", 11, row.Pinned ? Theme.Text : Theme.Muted),
                        },
                    },
                    ToolTip = $"{t.TraderName} · {string.Join(" / ", offer.Where(o => o.Task.Id == t.Id).Select(o => o.Objective.Description).Distinct())}",
                };
                var id = t.Id;
                cb.Checked += (_, _) => { if (progress.Pinned.Add(id)) _f.Progress.NotifyChanged(mode); };
                cb.Unchecked += (_, _) => { if (progress.Pinned.Remove(id)) _f.Progress.NotifyChanged(mode); };
                _questList.Children.Add(cb);
            }
            int shownQuests = drawn.Select(o => o.Task.Id).Distinct().Count();
            _questsBox.Header = Ui.Text($"Quests on this map: {pinnedHere} picked of {tasks.Count} ({tasks.Count(t => t.Availability == QuestAvailability.Active)} active) · {_f.ModeLabel}" +
                (_f.Settings.ShowAllAvailableQuests ? $" · browse mode: showing {shownQuests}" : " · tick to show"), 11, Theme.Muted);
            if (tasks.Count == 0) _questList.Children.Add(Ui.Text("No unlocked, unfinished quests with spots on this map. Set your progress in Quests…", 11, Theme.Muted, wrap: true));
            _questsCb.Content = _f.Settings.ShowAllAvailableQuests ? $"Quests ({shownQuests}, browse)" : $"Quests ({pinnedHere})";
        }
        else { _questsBox.Header = Ui.Text("Quests on this map (quest data not loaded yet)", 11, Theme.Muted); _questsCb.Content = "Quests"; }

        _view.HasPrimaryObjective = _f.Settings.PrimaryCompassTaskId != null;
        _view.SetMarkers(extracts, markers, _f.ListedExtracts);
        ApplyLootSearch(keepQuery: true);
        ApplyDocs();
        ApplyDanger();
        ApplyLocks();
        var activeLab = ApplyLabyrinth();
        ApplyStaticKeys(activeLab);
        UpdateStatus();
    }

    // ---------------- 1.6.3: locked doors ----------------
    private void ApplyLocks()
    {
        var feed = _f.MapFeed;
        var info = _def == null ? null : feed?.ByNormalizedName(_mapName) ?? feed?.ByNormalizedName(_def.Key);
        if (!_f.Settings.ShowLocks || info == null || feed == null || _def == null)
        {
            _view.SetLocks(Array.Empty<LockMarker>());
        _view.SetStaticKeys(Array.Empty<StaticKeyMarker>());
        _view.SetLabyrinth(Array.Empty<LabyrinthPinMarker>());
        _labyrinth.Reset();
        RefreshLabyrinthPanel();
            _locksCb.Content = "Locks";
            return;
        }
        var ctx = _f.App.Catalog.Context;
        var snap = ctx?.Snapshot;
        long? Value(string id)
        {
            if (snap?.Item(id) is not { } it) return null;
            var s = ctx!.Prices.Summarize(it);
            long flea = s.Flea.State != TarkovOverlay.Core.Economics.FleaState.Unavailable && s.Flea.Average is > 0 ? it.FleaToRub(s.Flea.Average) ?? 0 : 0;
            long trader = s.BestTrader?.PriceRub ?? 0;
            long v = Math.Max(flea, trader);
            return v > 0 ? v : null;
        }
        string? Name(string id) => snap?.Item(id) is { } it ? it.ShortName ?? it.Name : null;
        var markers = new List<LockMarker>();
        foreach (var lk in info.Locks)
        {
            var key = snap?.Item(lk.KeyId);
            string? price = null;
            if (key != null && ctx != null)
            {
                var s = ctx.Prices.Summarize(key);
                var parts = new List<string>();
                if (s.Flea.State != TarkovOverlay.Core.Economics.FleaState.Unavailable && s.Flea.Average is > 0) parts.Add("flea " + key.FormatFlea(s.Flea.Average.Value));
                if (s.BestTrader is { PriceRub: > 0 } t) parts.Add("trader " + TarkovOverlay.Core.Economics.Money.Rub(t.PriceRub));
                price = parts.Count > 0 ? string.Join(", ", parts) : null;
            }
            var quests = (snap?.Quests ?? new()).Where(q => q.KeyIds.Contains(lk.KeyId)).Select(q => q.Name).Distinct().ToList();
            var keyInfo = new LockKeyInfo(key?.Name, price, key?.Stats?.Uses, quests);
            var layer = AutoLayer.Match(_def, lk.Position);
            var floor = layer != null && !string.Equals(layer.Name, AutoLayer.Main, StringComparison.OrdinalIgnoreCase) ? layer.Name : null;
            var near = LockedRooms.Near(feed, info, lk.Position);
            var body = LockedRooms.Describe(lk, keyInfo, near, Name, Value, floor, LockedRooms.Landmark(info, lk.Position), TarkovOverlay.Core.Economics.Money.Rub);
            markers.Add(new LockMarker(lk, LockedRooms.Title(lk, keyInfo), body, floor));
        }
        _view.SetLocks(markers);
        _locksCb.Content = $"Locks ({markers.Count})";
    }

    // ---------------- 1.6.3: boss areas and sniper spots ----------------
    private void ApplyDanger()
    {
        bool bosses = _f.Settings.ShowBosses, snipers = _f.Settings.ShowSnipers;
        var info = _def == null ? null : _f.MapFeed?.ByNormalizedName(_mapName) ?? _f.MapFeed?.ByNormalizedName(_def.Key);
        if ((!bosses && !snipers) || info == null || _def == null)
        {
            _view.SetDanger(Array.Empty<DangerMarker>());
            _bossesCb.Content = "Bosses"; _snipersCb.Content = "Snipers";
            return;
        }
        var roaming = TarkovOverlay.Maps.Danger.BossAreas.Roaming(info);
        var spots = TarkovOverlay.Maps.Danger.BossAreas.Build(info, bosses, snipers);
        var markers = spots.Select(sp =>
        {
            var layer = AutoLayer.Match(_def, sp.Position);
            var floor = layer != null && !string.Equals(layer.Name, AutoLayer.Main, StringComparison.OrdinalIgnoreCase) ? layer.Name : null;
            return new DangerMarker(sp, TarkovOverlay.Maps.Danger.BossAreas.Describe(sp, roaming), floor);
        }).ToList();
        _view.SetDanger(markers);
        int b = spots.Count(x => x.Kind != TarkovOverlay.Maps.Danger.DangerKind.Sniper), sn = spots.Count - b;
        _bossesCb.Content = bosses ? $"Bosses ({b})" : "Bosses";
        _snipersCb.Content = snipers ? $"Snipers ({sn})" : "Snipers";
        _bossesCb.ToolTip = "Boss, raider and rogue spawn areas (tarkov.dev). No shortcut; toggle here." +
            (roaming.Count > 0 ? "\nNo fixed area on this map: " + string.Join(", ", roaming.Select(r => $"{r.Name} {TarkovOverlay.Maps.Danger.BossAreas.Percent(r.SpawnChance)}")) : "");
    }


    // ---------------- 1.9.1: Labyrinth start-room escape helper ----------------
    private IReadOnlyList<LabyrinthMarker>? ApplyLabyrinth()
    {
        bool onLab = LabyrinthPuzzleCatalog.IsLabyrinth(_mapName);
        if (!onLab || !_f.Settings.ShowLabyrinthHelper || _def == null)
        {
            _view.SetLabyrinth(Array.Empty<LabyrinthPinMarker>());
            RefreshLabyrinthPanel();
            return null;
        }
        var feed = _f.MapFeed;
        var info = feed?.ByNormalizedName(_mapName) ?? feed?.ByNormalizedName(_def.Key);
        var catalog = LabyrinthPuzzleCatalog.Default;
        var all = catalog.ResolveMarkers(info);
        int? active = _labyrinth.ActiveChamber;
        var shown = active is { } ch ? catalog.MarkersForRoom(all, ch) : all;
        var pins = shown.Select(m =>
        {
            var layer = AutoLayer.Match(_def, m.Position);
            var floor = m.FloorTag ?? (layer != null && !string.Equals(layer.Name, AutoLayer.Main, StringComparison.OrdinalIgnoreCase) ? layer.Name : null);
            var label = LabyrinthPuzzleCatalog.DisplayLabel(m);
            var markerStep = m.StepNumber is { } stepNumber
                ? catalog.ByChamber(m.Chamber)?.Steps.FirstOrDefault(st => st.Number == stepNumber)
                : null;
            var title = m.StepNumber is { } sn ? $"Step {sn}: {label}" : label;
            var body = m.Detail + (markerStep != null ? $"\n{markerStep.Text}" : "") +
                (floor != null ? $"\nFloor: {floor}" : "") +
                FormattableString.Invariant($"\nChamber {m.Chamber} · height {m.Position.Y:0.#} m\nPosition {m.Position}\n{catalog.Credit}");
            return new LabyrinthPinMarker(m, active == null ? false : m.Chamber == active.Value, title, body, floor);
        }).ToList();
        _view.SetLabyrinth(pins);
        RefreshLabyrinthPanel();
        return active is { } ? shown : null;
    }

    private void FocusLabyrinthRoom(int chamber)
    {
        if (_def == null) return;
        var feed = _f.MapFeed;
        var info = feed?.ByNormalizedName(_mapName) ?? feed?.ByNormalizedName(_def.Key);
        var catalog = LabyrinthPuzzleCatalog.Default;
        var all = catalog.ResolveMarkers(info);
        var pts = catalog.FocusPointsForRoom(chamber, all);
        _view.FocusWorldPoints(pts);
    }

    private void RefreshLabyrinthPanel()
    {
        bool show = LabyrinthPuzzleCatalog.IsLabyrinth(_mapName) && _f.Settings.ShowLabyrinthHelper;
        _labyrinthPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;

        var room = _labyrinth.ActiveRoom;
        _labyrinthSuppress = true;
        try
        {
            _labyrinthPicker.SelectedIndex = room == null ? 0 : room.Chamber;
        }
        finally { _labyrinthSuppress = false; }

        _labyrinthSteps.Children.Clear();
        if (room == null)
        {
            _labyrinthHeader.Text = "Labyrinth Escape";
            _labyrinthNote.Text = "Take a screenshot (PrtScn) in your start room to auto-detect your chamber, or pick it above.";
            return;
        }

        _labyrinthHeader.Text = room.DisplayTitle;
        _labyrinthNote.Text = _labyrinth.IsManual ? "Picked manually · tick off steps as you go." : "Auto-detected from your spawn · locked for this raid.";
        foreach (var step in room.Steps)
        {
            var tb = new TextBlock
            {
                Text = $"{step.Number}. {step.Text}",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 11,
                Foreground = _labyrinth.IsStepCompleted(step.Id) ? Theme.Dim : Theme.Text,
            };
            var cb = new CheckBox
            {
                Content = tb,
                IsChecked = _labyrinth.IsStepCompleted(step.Id),
                Margin = new Thickness(0, 3, 0, 3),
                VerticalContentAlignment = VerticalAlignment.Top,
            };
            var sid = step.Id;
            cb.Checked += (_, _) => { _labyrinth.SetStepCompleted(sid, true); tb.Foreground = Theme.Dim; };
            cb.Unchecked += (_, _) => { _labyrinth.SetStepCompleted(sid, false); tb.Foreground = Theme.Text; };
            _labyrinthSteps.Children.Add(cb);
        }
    }

    // ---------------- 1.9.1: Permanent static key spawns ----------------
    private void ApplyStaticKeys(IReadOnlyList<LabyrinthMarker>? activeLabyrinthMarkers)
    {
        var feed = _f.MapFeed;
        var info = _def == null ? null : feed?.ByNormalizedName(_mapName) ?? feed?.ByNormalizedName(_def.Key);
        if (!_f.Settings.ShowStaticKeys || info == null || feed == null || _def == null)
        {
            _view.SetStaticKeys(Array.Empty<StaticKeyMarker>());
            _staticKeysCb.Content = "Static key spawns";
            return;
        }
        var items = _f.App.Catalog.Context?.Snapshot.Items ?? (IReadOnlyDictionary<string, TarkovOverlay.Core.Catalog.CatalogItem>)new Dictionary<string, TarkovOverlay.Core.Catalog.CatalogItem>();
        var spots = StaticKeySpawns.Find(info, items, suppressActiveLabyrinthMarkers: activeLabyrinthMarkers);
        var markers = spots.Select(sk =>
        {
            var layer = AutoLayer.Match(_def, sk.Position);
            var floor = layer != null && !string.Equals(layer.Name, AutoLayer.Main, StringComparison.OrdinalIgnoreCase) ? layer.Name : null;
            var lines = new List<string> { "Static key spawn (guaranteed spawn location)" };
            if (!string.IsNullOrWhiteSpace(sk.Note)) lines.Add(sk.Note!);
            var doors = KeyAccess.Doors(feed, sk.ItemId);
            if (doors.Count > 0) lines.Add("Opens: " + string.Join(", ", doors));
            lines.Add(FormattableString.Invariant($"{(floor != null ? "Floor: " + floor + " · " : "")}height {sk.Position.Y:0.#} m"));
            lines.Add("Data: tarkov.dev");
            return new StaticKeyMarker(sk, sk.Name, string.Join("\n", lines), floor);
        }).ToList();
        _view.SetStaticKeys(markers);
        _staticKeysCb.Content = markers.Count > 0 ? $"Static key spawns ({markers.Count})" : "Static key spawns";
    }

    private void PinBulk(Func<ModeProgress, int> op, string message)
    {
        var mode = _f.ModeId;
        var p = _f.Progress.For(mode);
        int n = op(p);
        _f.Progress.NotifyChanged(mode); // map + Quests window refresh at once, and saved
        Log.Write("map: " + string.Format(message, n));
    }

    // 1.2.2: auto layer switching. Key of the last screenshot applied per map, so a hand-picked floor stays until a newer one.
    private string? _autoLayerApplied;
    private string? _layerHint;

    /// <summary>Self-test: choose a floor the way a click on the Floor dropdown does.</summary>
    internal void PickFloorByHand(string name)
    {
        var c = _floor.Items.OfType<MapLayerChoice>().FirstOrDefault(x => x.Name == name);
        if (c != null) _floor.SelectedItem = c;
    }

    /// <summary>Self-test: centre the player's dot at a zoom (screen px per zoom-0 px).</summary>
    internal void CenterOnPlayer(double scale)
    {
        if (_def != null && _f.LastFix is { } fx) _view.CenterOn(_def.Projection.ToMap(fx.Data.Position), scale);
    }

    /// <summary>"Test position" re-applies the floor for the newest screenshot even if it was applied before.</summary>
    public void ResetAutoLayer() => _autoLayerApplied = null;

    /// <summary>Last auto layer decision, for logs/self-tests (e.g. "Bunkers", "Main").</summary>
    public string? LastAutoLayer { get; private set; }
    public string? FloorName => (_floor.SelectedItem as MapLayerChoice)?.Name;
    public IReadOnlyList<string> FloorNames => _floor.Items.OfType<MapLayerChoice>().Select(c => c.Name).ToList();

    /// <summary>Picks the floor for a new screenshot; true when the floor changed (the image reloads). Never activates a window.</summary>
    private bool ApplyAutoLayer(PositionFix fix)
    {
        if (_def == null) return false;
        if (_def.Local != null) return ApplyLocalAutoLayer(fix);
        var key = $"{_def.Key}|{fix.SeenAt.UtcTicks}|{fix.Data.Position.X:0.###},{fix.Data.Position.Y:0.###},{fix.Data.Position.Z:0.###}";
        var choices = _floor.Items.OfType<MapLayerChoice>().ToList();
        var mode = _f.Settings.AutoLayer;
        var pick = choices.Count > 1 ? AutoLayer.Decide(_def, choices, fix.Data.Position, mode, key, _autoLayerApplied) : null;
        if (mode != AutoLayerMode.Off) _autoLayerApplied = key;
        if (pick == null) return false;
        LastAutoLayer = pick.Name;
        var current = _floor.SelectedItem as MapLayerChoice ?? MapLayerChoice.Main;
        if (current.Name == pick.Name) return false;
        _suppress = true;
        try { _floor.SelectedItem = pick; }
        finally { _suppress = false; }
        var shown = MapStyles.Effective(_def, _f.Settings.PreferredStyle, pick);
        var hint = $"Layer: {(pick.IsMain ? "Main" : pick.Name)}";
        if (shown != _f.Settings.PreferredStyle) hint += $" ({MapStyles.Label(shown).ToLowerInvariant()} only)";
        Log.Write($"map: auto layer {current.Name} → {pick.Name} at y {fix.Data.Position.Y:0.##} ({AutoLayer.ModeId(mode)})");
        _layerHint = hint;
        LastPositionNote = $"You: drawn on {DisplayName(_def.Key)}; switched the floor to {(pick.IsMain ? "Main" : pick.Name)} (height {fix.Data.Position.Y:0.#}).";
        ShowHint(hint);
        _ = LoadImageAsync(keepView: true);
        return true;
    }

    /// <summary>
    /// Local maps: a new screenshot picks the floor from its (x, y, z). With "Auto" selected the drop-down stays on
    /// Auto and the picture follows; a floor picked by hand stays until the next screenshot, which returns to Auto.
    /// </summary>
    private bool ApplyLocalAutoLayer(PositionFix fix)
    {
        if (_def?.Local is not { } local) return false;
        var mode = _f.Settings.AutoLayer;
        if (mode == AutoLayerMode.Off) return false;
        var key = $"{_def.Key}|{fix.SeenAt.UtcTicks}|{fix.Data.Position.X:0.###},{fix.Data.Position.Y:0.###},{fix.Data.Position.Z:0.###}";
        if (key == _autoLayerApplied) return false;
        _autoLayerApplied = key;
        var current = _floor.SelectedItem as MapLayerChoice;
        var auto = _floor.Items.OfType<MapLayerChoice>().FirstOrDefault(c => c.LocalId == "auto");
        bool wasManual = current?.LocalId != null && current.LocalId != "auto";
        if (wasManual && auto != null)
        {
            _suppress = true;
            try { _floor.SelectedItem = auto; }
            finally { _suppress = false; }
        }
        var pick = local.Select(fix.Data.Position, mode);
        LastAutoLayer = pick.Label;
        if (!wasManual && pick.Id == _localShown) return false;
        var hint = $"Layer: {pick.Label}" + (auto != null ? " (Auto)" : "");
        Log.Write($"map: local auto layer {_localShown ?? "-"} → {pick.Id} at y {fix.Data.Position.Y:0.##} ({AutoLayer.ModeId(mode)})");
        _layerHint = hint;
        LastPositionNote = $"You: drawn on {DisplayName(_def.Key)}; showing {pick.Label} (height {fix.Data.Position.Y:0.#}).";
        ShowHint(hint);
        _ = LoadImageAsync(keepView: true);
        return true;
    }

    private readonly MapFollowPolicy _follow = new();
    private string? CurrentFixKey() => _f.LastFix is { } x ? MapFollowPolicy.FixKey(x.File, x.SeenAt.UtcTicks, x.Data.Position.X, x.Data.Position.Y, x.Data.Position.Z) : null;
    private string CurrentRaidKey() => MapFollowPolicy.RaidKey(_f.Raid.Phase.ToString(), _f.Raid.Map)
        + (_f.Raid.UnknownLocation is { } unknown ? "|unknown:" + unknown : "");

    private void OnPosition()
    {
        var fix = _f.LastFix;
        PlayerMarker? p = null;
        string? note = null;
        if (_f.Raid.Phase != RaidPhase.Menu && _f.Raid.UnknownLocation != null && _mapName == "")
        {
            _view.SetPlayer(null);
            LastPositionNote = "Position received in an unrecognized location; pick a map to view one manually.";
            UpdateStatus();
            return;
        }
        if (_f.Raid.Phase != RaidPhase.Menu && _f.Raid.Map is { } raidMap && _mapName == raidMap && _def == null
            && MapDefinitionParser.Resolve(_f.Definitions ?? BundledDefinitions.Value, raidMap) == null)
        {
            _view.SetPlayer(null);
            LastPositionNote = $"Position received on {DisplayName(raidMap)}; tarkov.dev has no drawing for this map yet.";
            UpdateStatus();
            return;
        }
        var defs = _f.Definitions ?? MapDataService.LoadFallbackDefinitions();
        if (fix == null) note = null;
        else if (!_f.Settings.ShowPlayer) note = "Position received, but \"Me\" is unticked.";
        else
        {
            var fixDef = _f.LastFixMap != null ? MapDefinitionParser.Resolve(defs, _f.LastFixMap) : null;
            if (_def == null || (fixDef != null && fixDef.Key != _def.Key))
            {
                // No map shown, or the raid is on another map: switch to the raid's map, or guess it from the coordinates.
                var target = fixDef?.Key ?? MapGuess.FromPosition(defs, fix.Data.Position);
                // 1.7.1: not for the screenshot that was already there when the user picked a map by hand (it would snap back).
                bool follow = _f.Settings.AutoSwitchMap && CurrentFixKey() is { } fk && _follow.ShouldFollowFix(fk);
                if (target != null && ((_def == null && _mapName == null) || follow))
                {
                    note = $"Position is on {DisplayName(target)}: switching to it.";
                    LogPos(fix, note);
                    LastPositionNote = note;
                    _ = LoadMapAsync(target); // OnPosition runs again when the drawing is ready
                    UpdateStatus();
                    return;
                }
                note = target != null
                    ? (_follow.IsPinned && _f.Settings.AutoSwitchMap
                        ? $"Your last position is on {DisplayName(target)}; {DisplayName(_def!.Key)} is shown because you picked it. A new screenshot or raid switches back."
                        : $"Your position is on {DisplayName(target)} but {DisplayName(_def!.Key)} is shown (Auto-follow is off): pick {DisplayName(target)}.")
                    : "Position received; pick the map you're on to see it.";
            }
            else
            {
                p = new PlayerMarker(fix.Data.Position, fix.Data.YawDegrees, fix.SeenAt);
                var px = _def.Projection.ToMap(fix.Data.Position);
                var r = _def.BoundsRect;
                bool inside = MapGuess.Inside(_def, fix.Data.Position, 0.15);
                if (inside && ApplyAutoLayer(fix)) { _view.SetPlayer(p); UpdateStatus(); return; } // OnPosition runs again when the floor is drawn
                note = inside
                    ? $"You: drawn on {DisplayName(_def.Key)} ({MapPanel.Ago(DateTimeOffset.Now - fix.SeenAt)})."
                    : $"Position x {fix.Data.Position.X:0}, z {fix.Data.Position.Z:0} is outside the {DisplayName(_def.Key)} map{(MapGuess.FromPosition(defs, fix.Data.Position) is { } g && g != _def.Key ? $" (looks like {DisplayName(g)})" : "")}; drawn at the edge of the view.";
                LogPos(fix, $"{note} pixel ({px.X:0},{px.Y:0}) bounds ({r.X:0},{r.Y:0} {r.Width:0}×{r.Height:0})");
            }
        }
        if (p == null && fix != null && note != null) LogPos(fix, note);
        LastPositionNote = note;
        _view.SetPlayer(p);
        bool justDetectedLab = false;
        if (p != null && _f.Settings.ShowLabyrinthHelper && LabyrinthPuzzleCatalog.IsLabyrinth(_mapName))
        {
            justDetectedLab = _labyrinth.OnPosition(_mapName, p.Position);
            if (justDetectedLab)
            {
                RefreshLabyrinthPanel();
                RebuildMarkers();
                if (_f.Settings.AutoSwitchMap && _labyrinth.ActiveChamber is { } ch) FocusLabyrinthRoom(ch);
            }
        }
        if (p != null && !justDetectedLab) _view.RevealPlayer();
        UpdateStatus();
    }

    private void LogPos(PositionFix fix, string what)
    {
        var key = fix.File + "|" + what;
        if (key == _loggedPosKey) return;
        _loggedPosKey = key;
        Log.Write($"map: marker {System.IO.Path.GetFileName(fix.File)}: {what}");
    }

    /// <summary>Set while the panel is hidden/closed and its decoded local pictures (overview, floor, detail tiles) were freed.</summary>
    private bool _releasedWhileHidden;

    /// <summary>Map tab hidden, window hidden to the tray, or panel closed: free the large decoded local map pictures.</summary>
    private void ReleaseImagesWhileHidden()
    {
        if (_releasedWhileHidden) return;
        _releasedWhileHidden = true;
        _loadCts?.Cancel();
        _localImages.Clear();
        _view.ReleaseImage();
    }

    /// <summary>Shown again: reload the current map's picture, keeping the pan/zoom the user had.</summary>
    private void RestoreImagesAfterHidden()
    {
        if (!_releasedWhileHidden) return;
        _releasedWhileHidden = false;
        if (_def != null) _ = LoadImageAsync(keepView: true);
    }

    /// <summary>A load finished while the panel was hidden (e.g. the raid switched maps): don't keep the pictures.</summary>
    private void ReleaseIfHiddenAfterLoad()
    {
        if (IsVisible) return;
        _releasedWhileHidden = true;
        _localImages.Clear();
        _view.ReleaseImage();
    }

    private void ClearView()
    {
        _loadCts?.Cancel();
        _def = null;
        _standardDef = null;
        _localShown = null;
        _view.ShownFloor = null;
        _localImages.Clear();
        _view.SetMap(null, null);
        _view.SetPlayer(null);
        _view.SetMarkers(Array.Empty<ExtractMarker>(), Array.Empty<QuestMarker>(), null);
        _view.SetLoot(Array.Empty<LootMarker>());
        _view.SetDocs(Array.Empty<DocMarker>());
        _view.SetDanger(Array.Empty<DangerMarker>());
        _view.SetLocks(Array.Empty<LockMarker>());
        _view.SetSquad(Array.Empty<TarkovOverlay.Maps.Squad.SquadMarker>());
        CurrentExtracts = Array.Empty<ExtractMarker>();
        CurrentMapIds = null;
        _questList.Children.Clear();
    }

    private void ClearForUnknownLocation(string location)
    {
        ClearView();
        _mapName = ""; // not null: the start-up timer must not restore the last map over this notice
        bool was = _suppress;
        _suppress = true;
        _map.SelectedIndex = -1;
        _suppress = was;
        _overlay.Text = $"Unrecognized location: {location}. The previous map was cleared.\nPick a map above to view one manually.";
        UpdateStatus();
    }

    private void OnRaidChanged()
    {
        var r = _f.Raid;
        if (_labyrinth.OnRaidKey(CurrentRaidKey())) RefreshLabyrinthPanel();
        if (_f.Settings.AutoSwitchMap && r.Map == null && r.UnknownLocation is { } unknown && r.Phase != RaidPhase.Menu
            && _follow.ShouldFollowRaid(CurrentRaidKey()))
        {
            if (_mapName != "" || _unknownShown != unknown)
            {
                _unknownShown = unknown;
                ClearForUnknownLocation(unknown);
            }
            else UpdateStatus();
            return;
        }
        if (r.UnknownLocation == null) _unknownShown = null;
        if (_f.Settings.AutoSwitchMap && r.Map != null && r.Phase != RaidPhase.Menu && !string.Equals(r.Map, _mapName, StringComparison.OrdinalIgnoreCase)
            && _follow.ShouldFollowRaid(CurrentRaidKey()))
            _ = LoadMapAsync(r.Map);
        else RebuildMarkers();
    }


    // ---------------- loot finder ----------------
    private void LootQueryKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter) { PickLootSuggestion(); e.Handled = true; }
        if (e.Key == System.Windows.Input.Key.Escape) { _lootSuggest.Visibility = Visibility.Collapsed; e.Handled = true; }
    }

    private void UpdateLootSuggestions()
    {
        var q = _lootQuery.Text?.Trim() ?? "";
        if (q.Length < 2 || _f.MapFeed == null) { _lootSuggest.Visibility = Visibility.Collapsed; return; }
        var hits = LootFinder.Suggest(q, LootCatalog(), 10);
        _lootSuggest.Items.Clear();
        foreach (var h in hits)
            _lootSuggest.Items.Add(new LootChoice(h));
        _lootSuggest.Visibility = hits.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private sealed record LootChoice(LootSuggestion Item)
    {
        public override string ToString() => string.IsNullOrWhiteSpace(Item.ShortName) || Item.ShortName == Item.Name ? Item.Name : $"{Item.Name} ({Item.ShortName})";
    }

    private void PickLootSuggestion()
    {
        if (_lootSuggest.SelectedItem is LootChoice c) _lootQuery.Text = c.Item.Name;
        else if (_lootSuggest.Items.Count == 1 && _lootSuggest.Items[0] is LootChoice only) _lootQuery.Text = only.Item.Name;
        _lootSuggest.Visibility = Visibility.Collapsed;
        ApplyLootSearch(useBox: true);
    }

    private IReadOnlyList<LootSuggestion> LootCatalog()
    {
        var extras = new List<LootSuggestion>();
        if (_f.App.Catalog.Context?.Snapshot is { } snap)
            foreach (var i in snap.Items.Values)
                extras.Add(new LootSuggestion(i.Id, i.Name, i.ShortName));
        string? Name(string id)
        {
            var i = _f.App.Catalog.Context?.Snapshot.Item(id);
            return i?.Name ?? _f.ItemName(id);
        }
        return _f.MapFeed == null ? extras : LootFinder.CatalogFrom(_f.MapFeed, Name, extras);
    }

    /// <param name="keepQuery">Rebuild markers should not wipe a typed search, just refresh pins.</param>
    private void ApplyLootSearch(bool keepQuery = false, bool useBox = false)
    {
        if (_def == null) return;
        if (!keepQuery && !useBox && string.IsNullOrWhiteSpace(_lootQuery.Text))
        {
            _lootMarkers = Array.Empty<LootMarker>();
            _view.SetLoot(_lootMarkers);
            _lootStatus.Text = _lootBar.Visibility == Visibility.Visible ? "Type an item name (or a container type like Jacket or Safe)." : "";
            return;
        }
        var q = _lootQuery.Text?.Trim() ?? "";
        if (q.Length == 0)
        {
            _lootMarkers = Array.Empty<LootMarker>();
            _view.SetLoot(_lootMarkers);
            _lootStatus.Text = _lootBar.Visibility == Visibility.Visible ? "Type an item name (or a container type like Jacket or Safe)." : "";
            return;
        }
        if (_f.MapFeed == null)
        {
            _lootStatus.Text = "Map data is not loaded yet.";
            _view.SetLoot(Array.Empty<LootMarker>());
            return;
        }
        var result = LootFinder.Search(_f.MapFeed, q, _mapName, LootCatalog());
        _lootMarkers = result.OnThisMap.Select(h => new LootMarker(h.Kind, h.Position, h.Label, h.Detail, ColorForLoot(h.Kind))).ToList();
        _view.SetLoot(_lootMarkers);
        _lootStatus.Text = result.Summary;
        _lootSuggest.Visibility = Visibility.Collapsed;
    }

    private static System.Windows.Media.Color ColorForLoot(LootKind k) => k switch
    {
        LootKind.LooseSpawn => MapView.LooseLootColor,
        LootKind.LockedByKey => MapView.LockLootColor,
        _ => MapView.ContainerLootColor,
    };

    // ---------------- wiki hover pictures ----------------
    private void OnMarkerHovered(object? marker, System.Windows.Point mouse)
    {
        switch (marker)
        {
            case QuestMarker quest:
                _wikiHide.Stop();
                _ = LoadWikiAsync(quest, mouse);
                break;
            case DocMarker doc:
                _wikiHide.Stop();
                _ = LoadDocAsync(doc, mouse);
                break;
            case null:
                _wikiHide.Start(); // let the mouse reach the picture card (◀ ▶ Open) without dismissing it
                break;
            default:
                // exits, loot, the player dot: only the canvas text tooltip, never under a leftover picture card
                _wikiHide.Stop();
                HideWiki();
                break;
        }
    }

    private void PopupSize(bool docs)
    {
        _popupDocs = docs;
        _wikiImg.MaxWidth = docs ? 360 : 260;
        _wikiImg.MaxHeight = docs ? 230 : 180;
        _wikiBox.MaxWidth = docs ? 384 : 284;
        _wikiOpen.Content = docs ? "Open tarkovdocsmap.com" : "Open wiki";
    }

    private async Task LoadWikiAsync(QuestMarker quest, System.Windows.Point mouse)
    {
        _wikiCts?.Cancel();
        _wikiCts = new CancellationTokenSource();
        var ct = _wikiCts.Token;
        _wikiTaskId = quest.TaskId;
        PopupSize(docs: false);
        _docSpot = null;
        _wikiNote.Text = "Loading pictures from the Tarkov Wiki…";
        _wikiCaption.Text = quest.TaskName;
        _wikiImg.Source = null;
        _wikiPage = null;
        FillHoverCard(quest);
        PlaceWiki(mouse);
        ShowWikiBox();
        try
        {
            var page = await _wiki.GetPageImagesAsync(quest.WikiLink, ct);
            if (ct.IsCancellationRequested || _wikiTaskId != quest.TaskId) return;
            _wikiPage = page;
            if (page.Images.Count == 0)
            {
                _wikiImg.Source = null;
                _wikiCaption.Text = quest.TaskName;
                _wikiNote.Text = page.Note ?? "No location pictures for this quest.";
                _wikiPrev.Visibility = Visibility.Collapsed;
                _wikiNext.Visibility = Visibility.Collapsed;
                _wikiOpen.Visibility = string.IsNullOrWhiteSpace(page.PageUrl) ? Visibility.Collapsed : Visibility.Visible;
                PlaceWiki(mouse);
                return;
            }
            await ShowWikiAsync(0, ct);
            PlaceWiki(mouse);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            if (_wikiTaskId == quest.TaskId)
                _wikiNote.Text = "Couldn't load wiki pictures (" + ex.Message + ").";
        }
    }

    private async Task ShowWikiAsync(int index, CancellationToken ct)
    {
        if (_wikiPage == null || _wikiPage.Images.Count == 0) return;
        _wikiIndex = (index + _wikiPage.Images.Count) % _wikiPage.Images.Count;
        var img = _wikiPage.Images[_wikiIndex];
        _wikiCaption.Text = WikiImageFilter.DisplayCaption(img) + (_wikiPage.Images.Count > 1 ? $"  ({_wikiIndex + 1}/{_wikiPage.Images.Count})" : "");
        _wikiNote.Text = _wikiPage.Note ?? "";
        _wikiPrev.Visibility = _wikiPage.Images.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _wikiNext.Visibility = _wikiPage.Images.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _wikiOpen.Visibility = Visibility.Visible;
        var path = await _wiki.GetThumbnailPathAsync(img, ct);
        if (ct.IsCancellationRequested) return;
        if (path != null)
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            _wikiImg.Source = bmp;
        }
        else _wikiImg.Source = null;
        PlaceWiki();
    }

    private void ShowWiki(int index)
    {
        if (_popupDocs)
        {
            if (_docPics.Count == 0) return;
            _wikiCts?.Cancel();
            _wikiCts = new CancellationTokenSource();
            _ = ShowDocAsync(index, _wikiCts.Token);
            return;
        }
        if (_wikiPage == null) return;
        _wikiCts?.Cancel();
        _wikiCts = new CancellationTokenSource();
        _ = ShowWikiAsync(index, _wikiCts.Token);
    }

    private void FillHoverCard(object marker)
    {
        if (_view.DescribeHover(marker, insidePictureCard: true) is not { } tip)
        {
            _wikiTitle.Visibility = Visibility.Collapsed;
            _wikiBody.Visibility = Visibility.Collapsed;
            return;
        }
        _wikiTitle.Text = tip.Title;
        _wikiTitle.Foreground = new SolidColorBrush(tip.Color);
        _wikiTitle.Visibility = Visibility.Visible;
        _wikiBody.Text = tip.Body;
        _wikiBody.Visibility = string.IsNullOrWhiteSpace(tip.Body) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Places the single hover card next to the cursor, inside the map surface, and off the marker when there is room.</summary>
    private void PlaceWiki(System.Windows.Point? mouseInView = null)
    {
        if (mouseInView is { } m) _wikiAnchor = m;
        var p = _view.TranslatePoint(_wikiAnchor, _surface);
        _wikiBox.Measure(new System.Windows.Size(Math.Max(1, _surface.ActualWidth), Math.Max(1, _surface.ActualHeight)));
        var w = Math.Max(_wikiBox.DesiredSize.Width, 80);
        var h = Math.Max(_wikiBox.DesiredSize.Height, 40);
        MapRect? avoid = null;
        if (_view.HoveredMarkerScreen() is { } ms)
        {
            var s = _view.TranslatePoint(ms, _surface);
            avoid = new MapRect(s.X - 12, s.Y - 12, 24, 24);
        }
        var (x, y) = HoverCardPlacement.Place(w, h, p.X, p.Y, _surface.ActualWidth, _surface.ActualHeight, avoid);
        _wikiBox.Margin = new Thickness(x, y, 0, 0);
    }

    private void ShowWikiBox()
    {
        _wikiBox.Visibility = Visibility.Visible;
        _view.SetPictureCardOpen(true);
    }

    private void HideWiki()
    {
        _wikiBox.Visibility = Visibility.Collapsed;
        _view.SetPictureCardOpen(false);
        _wikiCts?.Cancel();
        _wikiTaskId = null;
        _docSpot = null;
    }

    // ---------------- 1.6.2: document spawns ----------------
    private void ApplyDocs()
    {
        if (!_f.Settings.ShowDocumentSpawns || _def == null || _f.MapFeed is not { } feed)
        {
            _docsCts?.Cancel();
            _docKeyInFlight = null;
            _docKeyWanted = null;
            _view.SetDocs(Array.Empty<DocMarker>());
            _docsCb.Content = "Docs";
            return;
        }
        var info = feed.ByNormalizedName(_mapName) ?? feed.ByNormalizedName(_def.Key);
        if (info == null) { _view.SetDocs(Array.Empty<DocMarker>()); _docsCb.Content = "Docs (0)"; return; }
        bool archived = _f.Settings.ShowSeason1Documents;
        var key = $"{_f.ModeId}|{info.NormalizedName}|{feed.FetchedAt.UtcTicks}|{(archived ? 1 : 2)}";
        _docKeyWanted = key;
        if (_docSets.TryGetValue(key, out var ready) && (ready.Complete || DateTime.UtcNow - ready.At < DocsRetryAfter))
        {
            ShowDocs(ready.Set, info.NormalizedName);
            return;
        }
        if (_docKeyInFlight == key) return; // markers rebuilt while the screenshots data is still loading: keep waiting

        // Markers first from tarkov.dev alone (instant), screenshots matched in the background.
        var plain = DocumentSpawns.BuildSeason(info, null, archived);
        ShowDocs(plain, info.NormalizedName, final: false);
        _docsCts?.Cancel();
        _docKeyInFlight = key;
        var cts = _docsCts = new CancellationTokenSource();
        var ct = cts.Token;
        _ = Task.Run(async () =>
        {
            var load = await _docsSvc.GetMapsAsync(ct).ConfigureAwait(false);
            var set = DocumentSpawns.BuildSeason(info, load, archived);
            if (load.Note != null) set = set with { Note = set.Note + " · " + load.Note };
            return (set, keep: load.Maps != null);
        }, ct).ContinueWith(t =>
        {
            if (_docKeyInFlight == key) _docKeyInFlight = null;
            if (t.IsCanceled || ct.IsCancellationRequested || _docKeyWanted != key) return;
            if (t.Exception != null) { Log.Write("docs: " + t.Exception.GetBaseException().Message); _docSets[key] = (plain, DateTime.UtcNow, false); return; }
            var (set, keep) = t.Result;
            _docSets[key] = (set, DateTime.UtcNow, keep); // a failed download is retried after a few minutes, not on every redraw
            Log.Write($"docs: {info.NormalizedName} ({_f.ModeId}): {set.Note}");
            ShowDocs(set, info.NormalizedName);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void ShowDocs(DocSpawnSet set, string mapName, bool final = true)
    {
        var markers = set.Spots.Select(s =>
        {
            var layer = _def != null ? AutoLayer.Match(_def, s.Position) : null;
            var floor = layer != null && !string.Equals(layer.Name, AutoLayer.Main, StringComparison.OrdinalIgnoreCase) ? layer.Name : null;
            return new DocMarker(s, MapView.DocColor(s.Kinds[0]), floor);
        }).ToList();
        _view.SetDocs(markers);
        _docSiteMapId = set.SiteMapId;
        _docsCb.Content = set.Season == 1 ? $"Docs · Season 1 ({set.Spots.Count})" : $"Docs · Season 2 ({set.Spots.Count})";
        _docsCb.ToolTip = (set.Season == 1 ? "Season 1 (archived pass) document spawns." : "Season 2 document spawns.")
            + " Positions: tarkov.dev. Hover a marker for its screenshot from tarkovdocsmap.com (community map). No shortcut; toggle here.\n" + set.Note;
        var hintKey = $"{mapName}|{set.Season}";
        if (final && set.Spots.Count == 0 && _docsHintShown != hintKey) { _docsHintShown = hintKey; ShowHint(set.Note); }
    }

    private async Task LoadDocAsync(DocMarker doc, System.Windows.Point mouse)
    {
        _wikiCts?.Cancel();
        _wikiCts = new CancellationTokenSource();
        var ct = _wikiCts.Token;
        _wikiTaskId = null;
        _wikiPage = null;
        PopupSize(docs: true);
        _docSpot = doc.Spot;
        _docSiteMapId ??= DocsMapData.SiteMapIdFor(_mapName);
        _docPics = doc.Spot.Marker != null
            ? new[] { doc.Spot.Marker }.Concat(doc.Spot.SameTypeOnMap.Where(m => !ReferenceEquals(m, doc.Spot.Marker))).ToList()
            : doc.Spot.SameTypeOnMap;
        _wikiImg.Source = null;
        _wikiCaption.Text = doc.Spot.Marker?.Title ?? doc.Spot.Label;
        _wikiNote.Text = _docPics.Count == 0 ? "No screenshots for this spot (tarkovdocsmap.com not loaded or has none for this map)." : "Loading screenshot from tarkovdocsmap.com…";
        _wikiPrev.Visibility = Visibility.Collapsed;
        _wikiNext.Visibility = Visibility.Collapsed;
        _wikiOpen.Visibility = _docSiteMapId != null ? Visibility.Visible : Visibility.Collapsed;
        FillHoverCard(doc);
        PlaceWiki(mouse);
        ShowWikiBox();
        if (_docPics.Count == 0) return;
        try
        {
            await ShowDocAsync(0, ct);
            PlaceWiki(mouse);
        }
        catch (OperationCanceledException) { }
    }

    private async Task ShowDocAsync(int index, CancellationToken ct)
    {
        var spot = _docSpot;
        if (spot == null || _docPics.Count == 0) return;
        _wikiIndex = (index + _docPics.Count) % _docPics.Count;
        var m = _docPics[_wikiIndex];
        bool exact = ReferenceEquals(m, spot.Marker);
        var count = _docPics.Count > 1 ? $"  ({_wikiIndex + 1}/{_docPics.Count})" : "";
        _wikiCaption.Text = m.Title + (m.Requires != null ? " · requires " + m.Requires : "") + count;
        _wikiNote.Text = (exact
                ? "This spot" + (spot.ErrorMeters is { } e ? FormattableString.Invariant($" (matched within {e:0.#} m)") : "")
                : spot.Marker == null ? "Not matched exactly: one of this map's " + string.Join("/", spot.Kinds.Select(k => DocumentKinds.Info(k).ShortLabel)) + " spots" : "Another spot of the same type")
            + (m.Description != null ? " · " + m.Description : "") + "\nScreenshot: tarkovdocsmap.com (community)";
        _wikiPrev.Visibility = _docPics.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _wikiNext.Visibility = _docPics.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        string? path;
        try { path = await _docsSvc.GetScreenshotPathAsync(m, ct); }
        catch (OperationCanceledException) { return; }
        if (ct.IsCancellationRequested || _docSpot != spot) return;
        if (path != null)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path);
                bmp.EndInit();
                bmp.Freeze();
                _wikiImg.Source = bmp;
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException) { _wikiImg.Source = null; }
        }
        else
        {
            _wikiImg.Source = null;
            _wikiNote.Text += "\n(Couldn't download this screenshot.)";
        }
        PlaceWiki();
    }

    /// <summary>1.8.0: squadmates on the shown map (main tab and pop-out share this panel).</summary>
    private void RefreshSquad()
    {
        var def = _def;
        var list = def == null ? Array.Empty<TarkovOverlay.Maps.Squad.SquadMarker>()
            : _f.Squad.MarkersFor(k => string.Equals(k, def.Key, StringComparison.OrdinalIgnoreCase) || def.AltMaps.Contains(k, StringComparer.OrdinalIgnoreCase));
        _view.SetSquad(list);
        _squadBtn.Content = _f.Squad.Hosting ? $"Squad (Host · {list.Count})" : TarkovOverlay.Maps.Squad.SquadReconnect.ButtonText(_f.Squad.Joined, _f.Squad.Reconnecting, list.Count);
    }

    public static string Ago(TimeSpan t) => t.TotalSeconds < 60 ? "just now" : t.TotalMinutes < 60 ? $"{(int)t.TotalMinutes} min ago" : $"{(int)t.TotalHours} h {(int)t.Minutes} min ago";

    private void UpdateStatus()
    {
        var r = _f.Raid;
        var parts = new List<string>();
        string phase = r.Phase switch
        {
            RaidPhase.Loading => "Loading raid", RaidPhase.Matching => "Matching", RaidPhase.Countdown => "Raid countdown",
            RaidPhase.InRaid => "In raid", _ => "In menus",
        };
        parts.Add(r.Map != null && r.Phase != RaidPhase.Menu ? $"{phase}: {DisplayName(r.Map)}"
            : r.UnknownLocation != null && r.Phase != RaidPhase.Menu ? $"{phase}: unrecognized location ({r.UnknownLocation})" : phase);
        parts.Add(_f.ModeLabel);
        parts.Add(_f.CurrentSide switch
        {
            PlayerSide.Pmc => _f.Settings.Side == "pmc" ? "PMC exits (set)" : "PMC exits",
            PlayerSide.Scav => _f.Settings.Side == "scav" ? "Scav exits (set)" : "Scav exits",
            _ => "all exits",
        });
        if (_f.LastFix is { } fx) parts.Add($"position {Ago(DateTimeOffset.Now - fx.SeenAt)}");
        string shotWarn = "";
        if (_f.Settings.WatchScreenshots && _f.Screenshots is { FolderExists: false } sw) shotWarn += $" · screenshots folder not found ({sw.Folder}): see More ▾ › Test position";
        if (_f.ScreenshotKeyStatus is "unbound" or "sysreq") shotWarn += " · " + ScreenshotKeyCheck.Describe(_f.ScreenshotKeyStatus, _f.ScreenshotKeys);
        if (_f.ListedExtracts != null && _f.ListedExtractsAt is { } la) parts.Add($"exit list read {Ago(DateTimeOffset.Now - la)}");
        string hint = _f.Settings.WatchScreenshots ? "Press PrtScn in raid to update your dot." : "Position dot is off (Settings…).";
        string logs = _f.Settings.WatchGameLogs ? "" : " · game log reading is off";
        _status.Text = string.Join(" · ", parts) + logs + shotWarn + ".  " + (LastPositionNote is { } pn && _f.LastFix != null ? pn + " " : "") + hint;
        var shots = _f.Screenshots is { } w ? $"Screenshots: {w.Folder} ({w.FolderSource}, {(w.FolderExists ? "found" : "not found")}); last file: {w.LastFile ?? "none yet"}{(w.LastResult != null ? " → " + w.LastResult : "")}" : "Screenshots: off";
        _status.ToolTip = $"Game logs: {_f.LogStatus}\n{shots}\n{ScreenshotKeyCheck.Describe(_f.ScreenshotKeyStatus, _f.ScreenshotKeys)}\n{_f.Data.LastProblem}".Trim();
    }
}
