using System.Windows.Threading;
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
/// optionally tracks heading by measuring horizontal screen shift — only while the compass is visible and Tarkov is
/// in the foreground.
/// </summary>
public sealed class CompassService : IDisposable
{
    public const int TrackHz = 18;
    public const double FadeTailSeconds = 0.8;
    public const int StripWidth = 256;
    public const int StripHeight = 32;

    private readonly MapFeature _f;
    private readonly Dispatcher _ui;
    private readonly HeadingTracker _tracker = new();
    private readonly DispatcherTimer _life;
    private readonly DispatcherTimer _track;
    private CompassWindow? _window;
    private DateTimeOffset _until;
    private bool _shown;
    private int _topmostTicks;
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
        _life = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
        _life.Tick += (_, _) => TickLife();
        _track = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1000.0 / TrackHz) };
        _track.Tick += (_, _) => TickTrack();
    }

    public void Start()
    {
        _f.ExtractListChanged += OnTargetsMaybe;
        _f.ProgressChanged += OnProgress;
        _f.RaidChanged += OnTargetsMaybe;
        _f.Squad.Changed += OnSquad;
    }

    /// <summary>1.8.0: a squad snapshot arrived while the tape is up → move the pips.</summary>
    private void OnSquad() { if (_shown) { RefreshSquad(_f.LastFix?.Data.Position); Push(); } }

    private void RefreshSquad(Vec3? me)
    {
        var def = _def;
        if (me == null || def == null) { _squad = Array.Empty<CompassSquadPip>(); return; }
        var marks = _f.Squad.MarkersFor(k => string.Equals(k, def.Key, StringComparison.OrdinalIgnoreCase) || def.AltMaps.Contains(k, StringComparer.OrdinalIgnoreCase));
        _squad = CompassSquad.Pips(me.Value, marks, DateTimeOffset.Now);
    }

    private void OnProgress(string _) => OnTargetsMaybe();
    private void OnTargetsMaybe() { if (_shown) RefreshTargets(); }


    /// <summary>A new PrtScn position: snap the heading, pick markers, show / reset the 8-second tape.</summary>
    public void OnFix(PositionFix fix)
    {
        if (!_f.Settings.ShowFpsCompass) { Hide("disabled"); return; }
        _tracker.Snap(fix.Data.YawDegrees);
        RefreshTargets(fix.Data.Position);
        _until = DateTimeOffset.Now + TimeSpan.FromSeconds(Math.Clamp(_f.Settings.CompassFadeSeconds, 3, 20));
        EnsureWindow();
        var game = TarkovWindow.PlacementRect();
        if (game == null) { Log.Write("compass: no game window / monitor to place the tape on"); return; }
        _window!.SetState(_tracker.Heading, _extract, _quest, 1, _north, _squad);
        _window.PlaceOn(game.Value);
        _shown = true;
        _topmostTicks = 0;
        _life.Stop(); _life.Start();
        UpdateTrackingTimer();
        Log.Write($"compass: show heading={CompassMath.MapHeading(_tracker.Heading, _north):0}° (world yaw {_tracker.Heading:0}°, map north {_north:0}°) extract={_extract?.Label ?? "-"} ({_extract?.DistanceMeters:0}m) quest={_quest?.Label ?? "-"} ({_quest?.DistanceMeters:0}m) squad={_squad.Count} fade={_f.Settings.CompassFadeSeconds:0.#}s live={_f.Settings.CompassLiveTracking}");
        if (_f.MapFeed == null) _ = WarmFeedsAsync();
    }

    public void SettingsChanged()
    {
        if (!_f.Settings.ShowFpsCompass && _shown) Hide("turned off");
        UpdateTrackingTimer();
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
        _f.RaidChanged -= OnTargetsMaybe;
        _f.Squad.Changed -= OnSquad;
        _life.Stop();
        _track.Stop();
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

    private void TickLife()
    {
        var left = _until - DateTimeOffset.Now;
        if (left <= TimeSpan.Zero) { Hide("faded"); return; }
        double opacity = 1;
        if (left.TotalSeconds < FadeTailSeconds) opacity = Math.Clamp(left.TotalSeconds / FadeTailSeconds, 0, 1);
        Push(opacity);
        if (++_topmostTicks % 6 == 0) _window?.ReapplyBounds();
    }

    private void TickTrack()
    {
        if (!_shown || !_f.Settings.CompassLiveTracking) { _track.Stop(); return; }
        var game = TarkovWindow.TryForegroundRect();
        if (game == null) return; // pause capture when Tarkov is not in front; keep the last heading
        try
        {
            var band = CaptureBand(game.Value);
            if (band == null) return;
            var profile = HorizontalShift.ColumnProfile(band);
            var hFov = CompassMath.HorizontalFov(
                Math.Clamp(_f.Settings.CompassFov, 50, 75),
                (double)game.Value.Width / Math.Max(1, game.Value.Height));
            if (_tracker.TryAdvance(profile, hFov, out _)) Push();
        }
        catch (Exception ex) { Log.Write("compass: track frame failed: " + ex.Message); }
    }

    private static RgbImage? CaptureBand(PixelRect game)
    {
        int top = game.Y + (int)Math.Round(game.Height * 0.20);
        int height = Math.Max(16, (int)Math.Round(game.Height * 0.18));
        // Keep the strip below the compass tape itself (~70 px at the top).
        int minTop = game.Y + Math.Min(80, game.Height / 8);
        if (top < minTop) top = minTop;
        int width = game.Width;
        if (width < 64 || top + height > game.Y + game.Height) return null;
        var raw = Desktop.Capture(new PixelRect(game.X, top, width, height));
        return raw.Width == StripWidth && raw.Height == StripHeight ? raw : raw.Resize(StripWidth, StripHeight);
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
        _life.Stop();
        _track.Stop();
        _window?.HideCompass();
    }

    private void UpdateTrackingTimer()
    {
        if (_shown && _f.Settings.CompassLiveTracking && _f.Settings.ShowFpsCompass) { if (!_track.IsEnabled) _track.Start(); }
        else _track.Stop();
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
        var defs = _f.Definitions ?? MapDataService.LoadFallbackDefinitions();
        foreach (var name in new[] { _f.LastFixMap, _f.Raid.Map, _f.CurrentMapIds != null ? _f.CurrentMapName : null })
            if (name != null && MapDefinitionParser.Resolve(defs, name) is { } def) return def;
        return null;
    }

    private MapInfo? MapInfo()
    {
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
