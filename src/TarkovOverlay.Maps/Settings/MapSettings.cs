using System.Text.Json;
using TarkovOverlay.Core;

namespace TarkovOverlay.Maps.Settings;

/// <summary>Map feature settings (map-settings.json, kept apart from the price overlay's settings.json).</summary>
public sealed class MapSettings
{
    /// <summary>2 = 1.1.2+: quests on the map are an explicit selection (see ModeProgress.OnMap).</summary>
    public int Schema { get; set; } = 2;

    // game files
    public string? EftInstallDir { get; set; }
    public bool WatchGameLogs { get; set; } = true;
    public bool UpdateQuestsFromLogs { get; set; } = true;
    public string? ScreenshotsDir { get; set; }
    public bool WatchScreenshots { get; set; } = true;
    /// <summary>1.1.0–1.1.2 checkbox; only used to pick the 1.1.3 cleanup mode on upgrade.</summary>
    public bool DeleteProcessedScreenshots { get; set; }
    /// <summary>"KeepNewest" (default), "DeleteImmediately", "MoveToRecycleBin" or "Off". Null in older files.</summary>
    public string? ScreenshotCleanup { get; set; }
    public int ScreenshotKeepCount { get; set; } = 5;

    [System.Text.Json.Serialization.JsonIgnore]
    public Position.ScreenshotCleanupMode CleanupMode
    {
        get => Enum.TryParse<Position.ScreenshotCleanupMode>(ScreenshotCleanup, true, out var m) ? m
             : DeleteProcessedScreenshots ? Position.ScreenshotCleanupMode.DeleteImmediately : Position.ScreenshotCleanupMode.KeepNewest;
        set { ScreenshotCleanup = value.ToString(); DeleteProcessedScreenshots = value == Position.ScreenshotCleanupMode.DeleteImmediately; }
    }

    // map panel (in the main window; optional normal pop-out window)
    public double? PopLeft { get; set; }
    public double? PopTop { get; set; }
    public double? PopWidth { get; set; }
    public double? PopHeight { get; set; }
    public bool PopMaximized { get; set; }
    /// <summary>Main window: width of the settings + map column relative to the detail column (splitter position).</summary>
    public double? MapColumnStar { get; set; }
    public bool PopFullscreen { get; set; }
    public bool AutoSwitchMap { get; set; } = true;
    public string? LastMap { get; set; }

    // what to draw
    /// <summary>"auto", "pmc" or "scav".</summary>
    public string Side { get; set; } = "auto";
    public bool ShowExtracts { get; set; } = true;
    public bool ShowTransits { get; set; } = true;
    public bool ShowQuests { get; set; } = true;
    /// <summary>Opt-in browse mode: also draw every available (unlocked, not started) quest on the map. Off by default.</summary>
    public bool ShowAllAvailableQuests { get; set; }
    public bool ShowLabels { get; set; } = true;
    /// <summary>1.2.1: draw tarkov.dev's satellite tiles where a map has them (else the vector drawing). Default on, also for upgrades.</summary>
    public bool PreferSatelliteMap { get; set; } = true;
    /// <summary>Folder containing locally rendered maps. Empty = detect the default folders automatically.</summary>
    public string? LocalMapsPath { get; set; }
    /// <summary>Use locally rendered maps when the selected map is available there.</summary>
    public bool PreferLocalMaps { get; set; } = true;
    /// <summary>Draw the playable map border outline on locally rendered maps. On by default.</summary>
    public bool ShowMapBorders { get; set; } = true;
    /// <summary>1.2.2: switch the floor from each new screenshot's height: "all" (default), "underground" or "off".</summary>
    public string MapAutoLayerMode { get; set; } = "all";
    [System.Text.Json.Serialization.JsonIgnore]
    public Definitions.AutoLayerMode AutoLayer
    {
        get => Definitions.AutoLayer.ParseMode(MapAutoLayerMode);
        set => MapAutoLayerMode = Definitions.AutoLayer.ModeId(value);
    }
    [System.Text.Json.Serialization.JsonIgnore]
    public Definitions.MapStyle PreferredStyle => Definitions.MapStyles.FromPreference(PreferSatelliteMap);
    public bool ShowPlayer { get; set; } = true;
    /// <summary>1.6.2: Battle Pass document spawns (toolbar "Docs" toggle, no shortcut). Off until turned on.</summary>
    public bool ShowDocumentSpawns { get; set; }
    /// <summary>Show Season 1 document spawns for the archived pass instead of Season 2. Off by default.</summary>
    public bool ShowSeason1Documents { get; set; }
    /// <summary>1.6.3: boss / raider / rogue spawn areas (toolbar "Bosses" toggle, no shortcut). Off until turned on.</summary>
    public bool ShowBosses { get; set; }
    /// <summary>1.6.3: AI sniper scav spots (toolbar "Snipers" toggle, no shortcut). Off until turned on.</summary>
    public bool ShowSnipers { get; set; }
    /// <summary>1.6.3: every locked door / lock on the map with its key and nearby spawns (toolbar "Locks" toggle, no shortcut). Off until turned on.</summary>
    public bool ShowLocks { get; set; }
    /// <summary>1.9.1: permanent markers for guaranteed single-item key and keycard spawns on every map. On by default.</summary>
    public bool ShowStaticKeys { get; set; } = true;
    /// <summary>1.9.1: Labyrinth start-room escape helper panel and highlighted puzzle markers. On by default.</summary>
    public bool ShowLabyrinthHelper { get; set; } = true;
    public bool ShowAreaNames { get; set; } = true;
    /// <summary>1.1.0/1.1.1 per-quest "hide" list; folded into the 1.1.2 selection once and then emptied.</summary>
    public List<string> HiddenQuests { get; set; } = new();

    // O-key exit list reader (experimental)
    public bool ReadExitListWithOcr { get; set; }

    // 1.6.0 FPS compass (PrtScn heading tape + optional live screen-rotation tracking)
    public bool ShowFpsCompass { get; set; } = true;
    public bool CompassLiveTracking { get; set; } = true;
    /// <summary>Tarkov's vertical FOV setting, 50–75 (default 63). Converted to horizontal FOV from the game window's aspect.</summary>
    public double CompassFov { get; set; } = 63;
    /// <summary>1.8.2: degrees the view turns per raw mouse count (learned by auto-calibration or set by hand).</summary>
    public double CompassDegreesPerCount { get; set; } = 0.05;
    /// <summary>1.8.2: flip left/right if the tape turns the wrong way.</summary>
    public bool CompassInvertMouse { get; set; }
    /// <summary>1.8.2: learn degrees-per-count from consecutive position screenshots.</summary>
    public bool CompassAutoCalibrate { get; set; } = true;
    /// <summary>1.8.2: auto-calibration has settled on a value at least once.</summary>
    public bool CompassMouseCalibrated { get; set; }
    /// <summary>Seconds the compass stays up after each PrtScn (3–20, default 8).</summary>
    public double CompassFadeSeconds { get; set; } = 8;
    /// <summary>Manually starred quest objective for the compass (task id). Kept until cleared.</summary>
    public string? PrimaryCompassTaskId { get; set; }
    /// <summary>Objective id within <see cref="PrimaryCompassTaskId"/>; null = nearest spot of that quest.</summary>
    public string? PrimaryCompassObjectiveId { get; set; }

    // TarkovTracker (optional, read-only)
    public string TrackerDomain { get; set; } = "tarkovtracker.org";
    private string? _trackerToken;
    public string? TrackerToken
    {
        get => _trackerToken;
        set
        {
            _trackerToken = value;
            TarkovOverlay.Core.LogRedactor.Remember(value);
        }
    }
    public bool TrackerAutoSync { get; set; } = true;
}

public sealed class MapSettingsStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _file;
    private readonly object _gate = new();
    public MapSettings Settings { get; }

    public MapSettingsStore(string file)
    {
        _file = file;
        Settings = Load(file);
    }

    private static MapSettings Load(string file)
    {
        try
        {
            if (File.Exists(file))
            {
                var s = JsonSerializer.Deserialize<MapSettings>(File.ReadAllText(file), Json) ?? new MapSettings();
                s.HiddenQuests ??= new();
                if (s.Schema < 2) s.ShowAllAvailableQuests = false; // never carry the old "show everything" default over
                if (s.Side is not ("auto" or "pmc" or "scav")) s.Side = "auto";
                s.CleanupMode = s.CleanupMode; // upgrade: null → Keep newest 5 (or "delete right after" if that box was ticked)
                if (s.ScreenshotKeepCount is < 1 or > 1000) s.ScreenshotKeepCount = 5;
                s.MapAutoLayerMode = Definitions.AutoLayer.ModeId(Definitions.AutoLayer.ParseMode(s.MapAutoLayerMode));
                if (!Quests.TarkovTracker.Domains.Contains(s.TrackerDomain)) s.TrackerDomain = "tarkovtracker.org";
                s.CompassFov = Math.Clamp(s.CompassFov <= 0 ? 63 : s.CompassFov, 50, 75);
                s.CompassFadeSeconds = Math.Clamp(s.CompassFadeSeconds <= 0 ? 8 : s.CompassFadeSeconds, 3, 20);
                s.CompassDegreesPerCount = !double.IsFinite(s.CompassDegreesPerCount) || s.CompassDegreesPerCount <= 0 ? 0.05 : Math.Clamp(s.CompassDegreesPerCount, 0.002, 1.0);
                return s;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        return new MapSettings();
    }

    public void Save()
    {
        lock (_gate)
        {
            try { AppPaths.AtomicWrite(_file, s => JsonSerializer.Serialize(s, Settings, Json)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
