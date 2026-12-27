// Auto-reconnect adapted from traecneh/TarkovLootDesk, used with the author's permission
using System.Windows.Threading;
using System.Windows.Media;
using TarkovOverlay.App.Native;
using TarkovOverlay.App.Services;
using TarkovOverlay.Core.Detection;
using TarkovOverlay.Maps.Compass;
using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Definitions;
using TarkovOverlay.Maps.Extracts;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Position;
using TarkovOverlay.Maps.Quests;

namespace TarkovOverlay.App.Map;

/// <summary>
/// Shows the FPS compass when a new in-raid position screenshot arrives, keeps it up for the configured fade, and
/// optionally turns the tape with raw mouse movement (1.8.2: Raw Input deltas, only while Tarkov is in front and the
/// cursor is hidden). Drawing runs on the display's composition frames, so the tape moves as smoothly as the monitor.
/// </summary>
public sealed class CompassService : IDisposable
{
    public const double FadeTailSeconds = 0.8;

    private readonly MapFeature _f;
    private readonly Dispatcher _ui;
    private readonly MouseHeadingTracker _tracker = new();
    private MouseCalibration _calibration;
    private readonly RawMouseInput _mouse = new();
    private bool _rendering;
    private TimeSpan _lastFrame = TimeSpan.MinValue;
    private int _frames;
    private bool _dirty = true;
    private double _drawnHeading = double.NaN, _drawnOpacity = double.NaN;
    private CompassWindow? _window;
    private DateTimeOffset _until;
    private bool _shown;
    private CompassTarget? _extract;
    private CompassTarget? _quest;
    /// <summary>1.8.0: world yaw that is up on the raid's map (compass N follows the map).</summary>
    private double _north;
    /// <summary>1.8.0: the drawing the compass is for (map north + which squadmates are on our map).</summary>
    private MapDefinition? _def;
    private IReadOnlyList<CompassSquadPip> _squad = Array.Empty<CompassSquadPip>();

    public CompassService(MapFeature f, Dispatcher ui)
    {
        _f = f;
        _ui = ui;
        _calibration = new MouseCalibration(f.Settings.CompassMouseCalibrated);
        _mouse.Moved += OnMouseMoved;
    }

    /// <summary>Raw mouse packet (UI thread). Only integrated while the tape is up and live tracking is on.</summary>
    private void OnMouseMoved(int dx, bool gateOpen)
    {
        if (!_f.Settings.CompassLiveTracking || !_f.Settings.ShowFpsCompass) return;
        if (_tracker.OnMouseDelta(dx, gateOpen)) _dirty = true;
    }

    public void Start()
    {
        _f.ExtractListChanged += OnTargetsMaybe;
        _f.ProgressChanged += OnProgress;
        _f.RaidChanged += OnRaidChanged;
        _f.Squad.Changed += OnSquad;
        UpdateMouse();
    }

    private string? _raidKey;

    private void OnRaidChanged()
    {
        // RaidChanged also fires for status refreshes; only a real raid/map/phase change drops the anchor,
        // so calibration never spans two raids.
        var key = $"{_f.Raid.Phase}|{_f.Raid.Map}";
        if (_raidKey != null && key != _raidKey) _tracker.Reset();
        _raidKey = key;
        OnTargetsMaybe();
    }

    /// <summary>1.8.0: a squad snapshot arrived while the tape is up → move the pips.</summary>
    private void OnSquad() { if (_shown) { RefreshSquad(_f.LastFix?.Data.Position); Push(); } }

    private void RefreshSquad(Vec3? me)
    {
        var def = _def;
        if (me == null || def == null) { _squad = Array.Empty<CompassSquadPip>(); return; }
        var marks = _f.Squad.MarkersFor(k => string.Equals(k, def.Key, StringComparison.OrdinalIgnoreCase) || def.AltMaps.Contains(k, StringComparer.OrdinalIgnoreCase));
        if (_f.Squad.Reconnecting) { _squad = Array.Empty<CompassSquadPip>(); return; }
        _squad = CompassSquad.Pips(me.Value, marks, DateTimeOffset.Now);
    }

    private void OnProgress(string _) => OnTargetsMaybe();
    private void OnTargetsMaybe() { if (_shown) RefreshTargets(); }


    /// <summary>A new PrtScn position: snap the heading, pick markers, show / reset the 8-second tape.</summary>
    public void OnFix(PositionFix fix)
    {
        if (!_f.Settings.ShowFpsCompass) { Hide("disabled"); return; }
        var interval = _tracker.Snap(fix.Data.YawDegrees, _f.LastFixMap ?? _f.Raid.Map, DateTimeOffset.Now);
        Calibrate(interval);
        RefreshTargets(fix.Data.Position);
        _until = DateTimeOffset.Now + TimeSpan.FromSeconds(Math.Clamp(_f.Settings.CompassFadeSeconds, 3, 20));
        EnsureWindow();
        var game = TarkovWindow.PlacementRect();
        if (game == null) { Log.Write("compass: no game window / monitor to place the tape on"); return; }
        _window!.SetState(_tracker.Heading, _extract, _quest, 1, _north, _squad);
        _window.PlaceOn(game.Value);
        _shown = true;
        StartRendering();
        UpdateMouse();
        Log.Write($"compass: show heading={CompassMath.MapHeading(_tracker.Heading, _north):0}° (world yaw {_tracker.Heading:0}°, map north {_north:0}°) extract={_extract?.Label ?? "-"} ({_extract?.DistanceMeters:0}m) quest={_quest?.Label ?? "-"} ({_quest?.DistanceMeters:0}m) squad={_squad.Count} fade={_f.Settings.CompassFadeSeconds:0.#}s live={_f.Settings.CompassLiveTracking} deg/count={_f.Settings.CompassDegreesPerCount:0.####}");
        if (_f.MapFeed == null) _ = WarmFeedsAsync();
    }

    public void SettingsChanged()
    {
        if (!_f.Settings.ShowFpsCompass && _shown) Hide("turned off");
        _tracker.DegreesPerCount = _f.Settings.CompassDegreesPerCount;
        _tracker.Invert = _f.Settings.CompassInvertMouse;
        if (_f.Settings.CompassMouseCalibrated != _calibration.Established) _calibration = new MouseCalibration(_f.Settings.CompassMouseCalibrated);
        UpdateMouse();
        if (_shown) RefreshTargets(_f.LastFix?.Data.Position);
    }

    public void RefreshTargets(Vec3? player = null)
    {
        _def = CompassDef();
        _north = _def == null ? 0 : CompassMath.MapNorthYaw(_def.Projection);
        var pos = player ?? _f.LastFix?.Data.Position;
        RefreshSquad(pos);
        if (pos == null) { _extract = null; _quest = null; Push(); return; }
        _extract = PickExtract(pos.Value);
        _quest = PickQuest(pos.Value);
        Push();
    }

    public void Dispose()
    {
        _f.ExtractListChanged -= OnTargetsMaybe;
        _f.ProgressChanged -= OnProgress;
        _f.RaidChanged -= OnRaidChanged;
        _f.Squad.Changed -= OnSquad;
        StopRendering();
        _mouse.Dispose();
        try { _window?.Close(); } catch (InvalidOperationException) { }
        _window = null;
        _shown = false;
    }

    private async Task WarmFeedsAsync()
    {
        try
        {
            await _f.EnsureFeedsAsync(quests: true);
            _ = _ui.BeginInvoke(() => { if (_shown) RefreshTargets(); });
        }
        catch (Exception ex) { Log.Write("compass: could not load map data: " + ex.Message); }
    }

    /// <summary>Once per composition frame (display refresh) while the tape is up: fade timing and redraw if anything changed.</summary>
    private void OnRendering(object? sender, EventArgs e)
    {
        if (!_shown) { StopRendering(); return; }
        if (e is RenderingEventArgs r)
        {
            if (r.RenderingTime == _lastFrame) return; // same frame delivered twice
            _lastFrame = r.RenderingTime;
        }
        var left = _until - DateTimeOffset.Now;
        if (left <= TimeSpan.Zero) { Hide("faded"); return; }
        double opacity = 1;
        if (left.TotalSeconds < FadeTailSeconds) opacity = Math.Clamp(left.TotalSeconds / FadeTailSeconds, 0, 1);
        if (_dirty || _tracker.Heading != _drawnHeading || opacity != _drawnOpacity)
        {
            _dirty = false;
            _drawnHeading = _tracker.Heading;
            _drawnOpacity = opacity;
            Push(opacity);
        }
        if (++_frames % 30 == 0) _window?.ReapplyBounds(); // keep above the game
    }

    private void StartRendering()
    {
        if (_rendering) return;
        _rendering = true;
        _lastFrame = TimeSpan.MinValue;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopRendering()
    {
        if (!_rendering) return;
        _rendering = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    /// <summary>Auto-calibration from two consecutive screenshots (exact yaw change ÷ raw mouse counts between them).</summary>
    private void Calibrate(CalibrationInterval interval)
    {
        var s = _f.Settings;
        if (!s.CompassLiveTracking || !s.CompassAutoCalibrate) return;
        double before = s.CompassDegreesPerCount;
        var next = _calibration.Offer(interval, before);
        if (next == null)
        {
            if (interval.HadAnchor && Math.Abs(interval.Counts) >= MouseCalibration.MinCounts)
                Log.Write($"compass: calibration skipped ({_calibration.LastReason}); counts={interval.Counts} turn={MouseCalibration.SignedTurn(interval.AnchorYaw, interval.NewYaw):0.#}°");
            return;
        }
        next = Math.Clamp(next.Value, MouseHeadingTracker.MinDegreesPerCount, MouseHeadingTracker.MaxDegreesPerCount);
        s.CompassDegreesPerCount = next.Value;
        s.CompassMouseCalibrated = _calibration.Established;
        _tracker.DegreesPerCount = next.Value;
        _f.SaveNow();
        Log.Write($"compass: mouse sensitivity {(_calibration.LastReason)} {before:0.####} → {next:0.####} deg/count (counts={interval.Counts}, turn={MouseCalibration.SignedTurn(interval.AnchorYaw, interval.NewYaw):0.#}°)");
    }

    private void Push(double? opacity = null)
    {
        if (_window == null || !_shown) return;
        _window.SetState(_tracker.Heading, _extract, _quest, opacity ?? _window.Opacity, _north, _squad);
    }

    private void Hide(string reason)
    {
        if (_shown) Log.Write("compass: hide (" + reason + ")");
        _shown = false;
        StopRendering();
        _window?.HideCompass();
        UpdateMouse();
    }

    /// <summary>
    /// Raw mouse input is registered while the compass and live tracking are on, so the counts between two
    /// screenshots are known even after the tape has faded (auto-calibration). It is passive and does no work
    /// unless the mouse moves; nothing is captured from the screen. Otherwise it is unregistered.
    /// </summary>
    private void UpdateMouse()
    {
        _tracker.DegreesPerCount = _f.Settings.CompassDegreesPerCount;
        _tracker.Invert = _f.Settings.CompassInvertMouse;
        bool want = _f.Settings.ShowFpsCompass && _f.Settings.CompassLiveTracking;
        if (want) { if (!_mouse.IsRunning && !_mouse.Start()) Log.Write("compass: raw mouse input could not be registered"); }
        else _mouse.Stop();
    }

    private void EnsureWindow() => _window ??= new CompassWindow();

    private CompassTarget? PickExtract(Vec3 player)
    {
        var info = MapInfo();
        if (info == null) return null;
        var extracts = ExtractFilter.For(info, _f.CurrentSide, _f.ItemName, includeTransits: true);
        return CompassSelection.NearestExtract(extracts, player, _f.ListedExtracts);
    }

    private CompassTarget? PickQuest(Vec3 player)
    {
        if (_f.TaskFeed is not { } tf) return null;
        var ids = CompassMapIds();
        if (ids == null || ids.Count == 0) return null;
        var progress = _f.Progress.For(_f.ModeId);
        var spots = new List<CompassQuestSpot>();
        foreach (var t in tf.Tasks)
        {
            var a = QuestLogic.Availability(t, tf, progress);
            bool pinned = progress.Pinned.Contains(t.Id);
            foreach (var o in t.Objectives)
            {
                foreach (var spot in o.Spots)
                {
                    if (!ids.Contains(spot.MapId)) continue;
                    spots.Add(new CompassQuestSpot(t.Id, o.Id, t.Name, o.Description, spot.Position, a, pinned));
                }
            }
        }
        return CompassSelection.QuestObjective(spots, player, _f.Settings.PrimaryCompassTaskId, _f.Settings.PrimaryCompassObjectiveId);
    }

    /// <summary>The drawing of the raid's map (null when no map is known → world north, no squad pips).</summary>
    private MapDefinition? CompassDef()
    {
        if (_f.Raid.Phase != TarkovOverlay.Maps.Logs.RaidPhase.Menu && _f.Raid.UnknownLocation != null) return null;
        var defs = _f.Definitions ?? MapDataService.LoadFallbackDefinitions();
        if (_f.Raid.Phase != TarkovOverlay.Maps.Logs.RaidPhase.Menu && _f.Raid.Map == "end-of-the-line")
            return MapDefinitionParser.Resolve(defs, _f.Raid.Map);
        foreach (var name in new[] { _f.LastFixMap, _f.Raid.Map, _f.CurrentMapIds != null ? _f.CurrentMapName : null })
            if (name != null && MapDefinitionParser.Resolve(defs, name) is { } def) return def;
        return null;
    }

    private MapInfo? MapInfo()
    {
        if (_f.Raid.Phase != TarkovOverlay.Maps.Logs.RaidPhase.Menu && _f.Raid.UnknownLocation != null) return null;
        if (_f.MapFeed is not { } mf) return null;
        // LastFixMap / Raid.Map are normalized names; do not use the pretty CurrentMapName.
        foreach (var name in new[] { _f.LastFixMap, _f.Raid.Map, _f.CurrentMapIds != null ? _f.CurrentMapName : null })
        {
            if (name == null) continue;
            var hit = mf.ByNormalizedName(name);
            if (hit != null) return hit;
            // Pretty names like "Night Factory" won't match; try the definition key.
            var defs = _f.Definitions ?? MapDataService.LoadFallbackDefinitions();
            var def = MapDefinitionParser.Resolve(defs, name);
            if (def != null && mf.ByNormalizedName(def.Key) is { } byKey) return byKey;
        }
        return null;
    }

    private IReadOnlyCollection<string>? CompassMapIds()
    {
        if (_f.MapFeed is not { } mf) return _f.CurrentMapIds;
        var defs = _f.Definitions ?? MapDataService.LoadFallbackDefinitions();
        var name = _f.LastFixMap ?? _f.Raid.Map;
        var def = name != null ? MapDefinitionParser.Resolve(defs, name) : null;
        if (def == null) return _f.CurrentMapIds;
        return MapFamily.IdsOnDrawing(mf, defs, def);
    }
}
