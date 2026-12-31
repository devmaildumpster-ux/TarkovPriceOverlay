using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TarkovOverlay.App.Overlay;
using TarkovOverlay.Maps.Data;
using TarkovOverlay.Maps.Definitions;
using TarkovOverlay.Maps.Extracts;
using TarkovOverlay.Maps.Geometry;
using TarkovOverlay.Maps.Labyrinth;
using TarkovOverlay.Maps.Local;
using TarkovOverlay.Maps.Loot;
using TarkovOverlay.Maps.Squad;

namespace TarkovOverlay.App.Map;

public sealed record QuestMarker(string TaskId, string TaskName, string Trader, string Objective, ObjectiveSpot Spot, Color Color, bool Optional, bool Active, string? WikiLink = null, string ObjectiveId = "", bool Primary = false);
public sealed record LootMarker(LootKind Kind, Vec3 Position, string Label, string Detail, Color Color);
/// <summary>1.6.2: a Battle Pass document spawn (position from tarkov.dev, screenshot from tarkovdocsmap.com when matched).</summary>
public sealed record DocMarker(TarkovOverlay.Maps.Docs.DocSpawnSpot Spot, Color Color, string? Floor);
/// <summary>1.6.3: a boss / raider area or a sniper scav spot (tarkov.dev maps feed). Body is the prepared hover text.</summary>
public sealed record DangerMarker(TarkovOverlay.Maps.Danger.DangerSpot Spot, string Body, string? Floor);
/// <summary>1.6.3: a locked door / lock from tarkov.dev with its prepared hover title and text.</summary>
public sealed record LockMarker(TarkovOverlay.Maps.Data.LockSpot Lock, string Title, string Body, string? Floor);
/// <summary>1.9.1: a permanent static key / keycard spawn marker.</summary>
public sealed record StaticKeyMarker(StaticKeySpot Spot, string Title, string Body, string? Floor);
/// <summary>1.9.1: a Labyrinth start-room puzzle marker (key, tool, locked door, burn door, switch, hazard).</summary>
public sealed record LabyrinthPinMarker(LabyrinthMarker Marker, bool ActiveRoom, string Title, string Body, string? Floor);
public sealed record PlayerMarker(Vec3 Position, double Yaw, DateTimeOffset At);

/// <summary>
/// Pan/zoom map surface. The base bitmap is drawn in tarkov.dev zoom-0 space; markers are drawn in screen space at a
/// constant size so they stay readable at every zoom. Drag to pan, wheel to zoom, double-click to fit.
/// </summary>
public sealed class MapView : FrameworkElement
{
    private MapImage? _image;
    private MapDefinition? _def;
    private IReadOnlyList<ExtractMarker> _extracts = Array.Empty<ExtractMarker>();
    private IReadOnlyList<QuestMarker> _quests = Array.Empty<QuestMarker>();
    private IReadOnlyList<LootMarker> _loot = Array.Empty<LootMarker>();
    private IReadOnlyList<DocMarker> _docs = Array.Empty<DocMarker>();
    private IReadOnlyList<DangerMarker> _danger = Array.Empty<DangerMarker>();
    private IReadOnlyList<LockMarker> _locks = Array.Empty<LockMarker>();
    private IReadOnlyList<StaticKeyMarker> _staticKeys = Array.Empty<StaticKeyMarker>();
    private IReadOnlyList<LabyrinthPinMarker> _labyrinth = Array.Empty<LabyrinthPinMarker>();
    private PlayerMarker? _player;
    /// <summary>1.8.0: squadmates on this map (squad sharing).</summary>
    private IReadOnlyList<SquadMarker> _squad = Array.Empty<SquadMarker>();
    private IReadOnlySet<string>? _listed;
    private double _scale = 1, _ox, _oy;
    private bool _userMoved;
    private Point? _dragFrom;
    private Point _dragOffset;
    private object? _hover;
    private Point _mouse;
    /// <summary>1.6.3: the picture card (wiki / document screenshots) is open, so this view does not also draw a text tooltip on top of it.</summary>
    private bool _pictureCardOpen;

    public bool ShowLabels { get; set; } = true;
    /// <summary>Playable-border outline on locally rendered maps (on by default).</summary>
    public bool ShowBorders { get; set; } = true;
    private MapDefinition? _borderDef;
    private StreamGeometry? _borderGeometry;
    /// <summary>1.2.1: the base picture is satellite tiles → labels get dark pill backdrops so they read on busy terrain.</summary>
    public bool Satellite { get; set; }
    /// <summary>Self-test switch: Wine's font fallback crashes WPF text shaping, so the Linux check draws shapes only.</summary>
    internal static bool NoText;

    public static readonly Color PmcColor = Color.FromRgb(0x6F, 0xD0, 0x8C), ScavColor = Color.FromRgb(0xF2, 0xC1, 0x4E),
        SharedColor = Color.FromRgb(0x7F, 0xB8, 0xF5), CoOpColor = Color.FromRgb(0xC4, 0x8D, 0xF0), TransitColor = Color.FromRgb(0x4F, 0xD8, 0xD8),
        PlayerColor = Color.FromRgb(0xFF, 0x5A, 0x4F),
        SquadColor = Color.FromRgb(0x5C, 0x93, 0xB8),
        LockColor = Color.FromRgb(0xD8, 0xB2, 0x4C),
        BossColor = Color.FromRgb(0xE0, 0x30, 0x3A), GroupColor = Color.FromRgb(0xF0, 0x8A, 0x24), SniperColor = Color.FromRgb(0xC0, 0x6C, 0xF0),
        LooseLootColor = Color.FromRgb(0xE8, 0xC0, 0x4A), LockLootColor = Color.FromRgb(0xE0, 0x7A, 0x3C), ContainerLootColor = Color.FromRgb(0x8A, 0xC0, 0xD8);

    /// <summary>Raised when the hovered quest or loot marker changes (including leaving it). Used for wiki pictures.</summary>
    /// <summary>The marker under the mouse (QuestMarker, LootMarker, DocMarker, …) or null when the mouse left it.</summary>
    public event Action<object?, Point>? MarkerHovered;
    /// <summary>Right-click a quest marker: set it as the FPS compass's primary objective.</summary>
    public event Action<QuestMarker>? SetPrimaryRequested;
    public event Action? ClearPrimaryRequested;
    public bool HasPrimaryObjective { get; set; }

    public static Color ColorFor(ExtractKind k) => k switch
    {
        ExtractKind.Pmc => PmcColor, ExtractKind.Scav => ScavColor, ExtractKind.Shared => SharedColor, ExtractKind.CoOp => CoOpColor, _ => TransitColor,
    };

    public MapView()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = Cursors.Hand;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear); // bilinear: HighQuality (Fant) rescaled large map bitmaps on the CPU on every pan/zoom
    }

    private LocalTileSource? _tiles;

    /// <summary>Detail tiles arrived on a background thread: redraw so they are drawn over the overview.</summary>
    private void OnTilesReady() => InvalidateVisual();

    private void BindTiles(LocalTileSource? tiles)
    {
        if (ReferenceEquals(_tiles, tiles)) return;
        if (_tiles != null) _tiles.TilesReady -= OnTilesReady;
        _tiles = tiles;
        if (_tiles != null) _tiles.TilesReady += OnTilesReady;
    }

    /// <summary>Drops the displayed picture (and its tile subscription) so decoded bitmaps can be freed while hidden.</summary>
    public void ReleaseImage()
    {
        BindTiles(null);
        _image = null;
        InvalidateVisual();
    }

    public void SetMap(MapDefinition? def, MapImage? image, bool keepView = false)
    {
        bool sameMap = keepView && _def?.Key == def?.Key;
        _def = def; _image = image;
        BindTiles(image?.Tiles);
        if (!sameMap) { _userMoved = false; Fit(); }
        InvalidateVisual();
    }

    public void SetMarkers(IReadOnlyList<ExtractMarker> extracts, IReadOnlyList<QuestMarker> quests, IReadOnlySet<string>? listed)
    {
        _extracts = extracts; _listed = listed;
        _quests = _def == null ? quests : quests.Where(q => !CoversMap(q.Spot)).ToList();
        _hover = null;
        MarkerHovered?.Invoke(null, _mouse);
        InvalidateVisual();
    }

    public void SetLoot(IReadOnlyList<LootMarker> loot)
    {
        _loot = loot ?? Array.Empty<LootMarker>();
        _hover = null;
        MarkerHovered?.Invoke(null, _mouse);
        InvalidateVisual();
    }

    public void SetDocs(IReadOnlyList<DocMarker> docs)
    {
        _docs = docs ?? Array.Empty<DocMarker>();
        if (_hover is DocMarker) { _hover = null; MarkerHovered?.Invoke(null, _mouse); }
        InvalidateVisual();
    }

    public void SetDanger(IReadOnlyList<DangerMarker> danger)
    {
        _danger = danger ?? Array.Empty<DangerMarker>();
        if (_hover is DangerMarker) { _hover = null; MarkerHovered?.Invoke(null, _mouse); }
        InvalidateVisual();
    }

    public void SetLocks(IReadOnlyList<LockMarker> locks)
    {
        _locks = locks ?? Array.Empty<LockMarker>();
        if (_hover is LockMarker) { _hover = null; MarkerHovered?.Invoke(null, _mouse); }
        InvalidateVisual();
    }

    public void SetStaticKeys(IReadOnlyList<StaticKeyMarker> keys)
    {
        _staticKeys = keys ?? Array.Empty<StaticKeyMarker>();
        if (_hover is StaticKeyMarker) { _hover = null; MarkerHovered?.Invoke(null, _mouse); }
        InvalidateVisual();
    }

    public void SetLabyrinth(IReadOnlyList<LabyrinthPinMarker> pins)
    {
        _labyrinth = pins ?? Array.Empty<LabyrinthPinMarker>();
        if (_hover is LabyrinthPinMarker) { _hover = null; MarkerHovered?.Invoke(null, _mouse); }
        InvalidateVisual();
    }

    public static readonly Color StaticKeyColor = Color.FromRgb(0xF6, 0xC9, 0x45);
    public static Color LabyrinthColor(LabyrinthMarkerKind k) => k switch
    {
        LabyrinthMarkerKind.KeySpawn => Color.FromRgb(0xF6, 0xC9, 0x45),
        LabyrinthMarkerKind.ToolSpawn => Color.FromRgb(0x4E, 0xD8, 0xE6),
        LabyrinthMarkerKind.LockedDoor => Color.FromRgb(0xF2, 0x99, 0x4A),
        LabyrinthMarkerKind.BurnDoor => Color.FromRgb(0xFF, 0x6B, 0x3D),
        LabyrinthMarkerKind.Switch => Color.FromRgb(0x74, 0xE3, 0x7A),
        LabyrinthMarkerKind.Hazard => Color.FromRgb(0xE8, 0x4A, 0x4A),
        _ => Colors.White,
    };

    public static Color DangerColor(TarkovOverlay.Maps.Danger.DangerKind k) => k switch
    {
        TarkovOverlay.Maps.Danger.DangerKind.Boss => BossColor,
        TarkovOverlay.Maps.Danger.DangerKind.Group => GroupColor,
        _ => SniperColor,
    };

    private bool IsLabyrinthView => _def != null &&
        (LabyrinthPuzzleCatalog.IsLabyrinth(_def.Key) || LabyrinthPuzzleCatalog.IsLabyrinth(_def.Local?.Registration.Map));

    /// <summary>Zones like "kill anywhere on Factory" cover most of the map; drawing them hides everything else.</summary>
    private bool CoversMap(ObjectiveSpot s)
    {
        if (s.Outline.Count < 3 || _def == null) return false;
        var pts = s.Outline.Select(v => _def.Projection.ToMap(v)).ToList();
        double w = pts.Max(p => p.X) - pts.Min(p => p.X), h = pts.Max(p => p.Y) - pts.Min(p => p.Y);
        var b = _def.BoundsRect;
        return w * h > 0.2 * b.Width * b.Height;
    }

    public void SetPlayer(PlayerMarker? p) { _player = p; InvalidateVisual(); }

    /// <summary>1.8.0: squadmates to draw (already filtered to this map).</summary>
    public void SetSquad(IReadOnlyList<SquadMarker> squad)
    {
        _squad = squad;
        if (_hover is SquadMarker h && !squad.Any(q => q.Id == h.Id)) { _hover = null; MarkerHovered?.Invoke(null, _mouse); }
        else if (_hover is SquadMarker h2 && squad.FirstOrDefault(q => q.Id == h2.Id) is { } now) _hover = now;
        InvalidateVisual();
    }

    /// <summary>Call when the hover picture card is shown or hidden. While it is open the canvas text tooltip is not drawn, so the two can never overlap.</summary>
    public void SetPictureCardOpen(bool open)
    {
        if (_pictureCardOpen == open) return;
        _pictureCardOpen = open;
        InvalidateVisual();
    }

    /// <summary>Screen position of the hovered marker, or null when nothing is hovered.</summary>
    public Point? HoveredMarkerScreen() => _hover switch
    {
        ExtractMarker x => ToScreen(x.Position),
        QuestMarker q => ToScreen(q.Spot.Position),
        LootMarker l => ToScreen(l.Position),
        DocMarker d => ToScreen(d.Spot.Position),
        DangerMarker z => ToScreen(z.Spot.Position),
        LockMarker k => ToScreen(k.Lock.Position),
        StaticKeyMarker sk => ToScreen(sk.Spot.Position),
        LabyrinthPinMarker lp => ToScreen(lp.Marker.Position),
        PlayerMarker p => ToScreen(p.Position),
        SquadMarker q => ToScreen(q.Position),
        _ => null,
    };

    /// <summary>Title, body and accent colour for a marker's hover card. When <paramref name="insidePictureCard"/> is true, hints like "hover for pictures" are left off (the pictures are already in the card).</summary>
    public readonly record struct HoverTip(string Title, string Body, Color Color);

    public HoverTip? DescribeHover(object? h, bool insidePictureCard = false)
    {
        switch (h)
        {
            case ExtractMarker x:
            {
                var lines = new List<string> { x.KindLabel + (x.Secret ? " · secret exit" : "") };
                if (_listed != null && x.Kind != ExtractKind.Transit) lines.Add(_listed.Contains(x.Id) ? "On your exit list this raid" : "Not on your exit list this raid");
                lines.AddRange(x.Notes);
                return new HoverTip(x.Name, string.Join("\n", lines), ColorFor(x.Kind));
            }
            case QuestMarker q:
            {
                var body = $"{q.Trader}{(q.Active ? " · active" : " · available")}{(q.Optional ? " · optional" : "")}\n{q.Objective}" +
                       (q.Spot.PossibleSpawn ? "\n(one of several possible spots)" : "") +
                       (insidePictureCard || string.IsNullOrWhiteSpace(q.WikiLink) ? "" : "\nHover for Tarkov Wiki pictures of this objective.");
                return new HoverTip(q.TaskName, body, q.Color);
            }
            case LootMarker l:
                return new HoverTip(l.Label, l.Detail, l.Color);
            case DocMarker dm:
            {
                var dl = new List<string> { dm.Spot.Label + " · Battle Pass document spawn (possible, not guaranteed)" };
                if (dm.Spot.Marker?.Description is { } desc) dl.Add(desc);
                if (dm.Spot.Marker?.Requires is { } req) dl.Add("Requires: " + req);
                dl.Add(FormattableString.Invariant($"{(dm.Floor != null ? "Floor: " + dm.Floor + " · " : "")}height {dm.Spot.Position.Y:0.#} m"));
                if (!insidePictureCard)
                    dl.Add(dm.Spot.Marker != null ? "Screenshot from tarkovdocsmap.com below." : "No exact screenshot match for this spot; browse this map's pictures of the same type below.");
                return new HoverTip(dm.Spot.Marker?.Title ?? dm.Spot.Label, string.Join("\n", dl), dm.Color);
            }
            case DangerMarker z:
            {
                var body = z.Body + (z.Floor != null ? "\nFloor: " + z.Floor : "") + "\nSpawn data: tarkov.dev";
                return new HoverTip(z.Spot.AreaName, body, DangerColor(z.Spot.Kind));
            }
            case LockMarker k:
                return new HoverTip(k.Title, k.Body, LockColor);
            case StaticKeyMarker sk:
                return new HoverTip(sk.Title, sk.Body, StaticKeyColor);
            case LabyrinthPinMarker lp:
                return new HoverTip(lp.Title, lp.Body, LabyrinthColor(lp.Marker.Kind));
            case PlayerMarker p:
                return new HoverTip("You", FormattableString.Invariant($"From your last in-raid screenshot, {MapPanel.Ago(DateTimeOffset.Now - p.At)}\nPosition {p.Position.X:0.#}, {p.Position.Y:0.#}, {p.Position.Z:0.#} · facing {Facing(p.Yaw):0}° (map north = 0)\nPress PrtScn in raid to update."), PlayerColor);
            case SquadMarker q:
            {
                var age = q.Age(DateTimeOffset.Now);
                var body = FormattableString.Invariant($"Squadmate · position from their last screenshot, {MapPanel.Ago(age)}{(q.IsStale(DateTimeOffset.Now) ? " (old)" : "")}\nPosition {q.Position.X:0.#}, {(q.HasHeight ? q.Position.Y.ToString("0.#", CultureInfo.InvariantCulture) : "?")}, {q.Position.Z:0.#} · facing {Facing(q.Yaw):0}°");
                if (_player != null)
                {
                    body += "\n" + SquadElevation.TooltipLine(SquadElevation.Compute(_player.Position, q.Position, q.HasHeight));
                    if (q.HasHeight && _def is { Layers.Count: > 0 } dd && dd.Layers.Any(l => l.Extents is { Count: > 0 }))
                        body += " · floor: " + (AutoLayer.Match(dd, q.Position)?.Name ?? AutoLayer.Main);
                }
                return new HoverTip(q.Name, body, SquadColor);
            }
            default:
                return null;
        }
    }

    /// <summary>1.8.0: a world yaw as a heading on this map (0 = up), matching the FPS compass.</summary>
    private double Facing(double worldYaw) => _def == null ? worldYaw : TarkovOverlay.Maps.Compass.CompassMath.MapHeading(worldYaw, TarkovOverlay.Maps.Compass.CompassMath.MapNorthYaw(_def.Projection));

    /// <summary>Centres the player's dot if it is outside the view.</summary>
    public void RevealPlayer()
    {
        if (_player == null || _def == null) return;
        var s = ToScreen(_def.Projection.ToMap(_player.Position));
        if (s.X < 20 || s.Y < 20 || s.X > ActualWidth - 20 || s.Y > ActualHeight - 20)
        {
            _ox += ActualWidth / 2 - s.X; _oy += ActualHeight / 2 - s.Y;
            InvalidateVisual();
        }
    }

    public void Fit()
    {
        _userMoved = false;
        var r = ContentRect();
        if (r is not { } rect || ActualWidth < 10 || ActualHeight < 10) return;
        _scale = Math.Min(ActualWidth / rect.Width, ActualHeight / rect.Height) * 0.96;
        _ox = (ActualWidth - rect.Width * _scale) / 2 - rect.X * _scale;
        _oy = (ActualHeight - rect.Height * _scale) / 2 - rect.Y * _scale;
        InvalidateVisual();
    }

    /// <summary>Fits a given zoom-0 rectangle (self-test: same view for both styles).</summary>
    public void ShowWhole(MapRect rect)
    {
        _scale = Math.Min(ActualWidth / rect.Width, ActualHeight / rect.Height) * 0.96;
        _ox = (ActualWidth - rect.Width * _scale) / 2 - rect.X * _scale;
        _oy = (ActualHeight - rect.Height * _scale) / 2 - rect.Y * _scale;
        _userMoved = true;
        InvalidateVisual();
    }

    /// <summary>1.9.1: Centers and zooms the view to frame a set of world positions (e.g. a detected Labyrinth start room).</summary>
    public void FocusWorldPoints(IReadOnlyList<Vec3> points, double paddingPx = 48)
    {
        if (_def == null || points.Count == 0 || ActualWidth < 20 || ActualHeight < 20) return;
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        foreach (var v in points)
        {
            var mp = _def.Projection.ToMap(v);
            if (mp.X < minX) minX = mp.X; if (mp.X > maxX) maxX = mp.X;
            if (mp.Y < minY) minY = mp.Y; if (mp.Y > maxY) maxY = mp.Y;
        }
        if (!double.IsFinite(minX)) return;
        double spanX = Math.Max(maxX - minX, 1e-3), spanY = Math.Max(maxY - minY, 1e-3);
        double availW = Math.Max(40, ActualWidth - paddingPx * 2), availH = Math.Max(40, ActualHeight - paddingPx * 2);
        double targetScale = Math.Min(availW / spanX, availH / spanY);
        double fitScale = ContentRect() is { } cr ? Math.Min(ActualWidth / cr.Width, ActualHeight / cr.Height) * 0.96 : targetScale;
        targetScale = Math.Clamp(targetScale, Math.Max(MinScale(), fitScale * 1.15), Math.Min(MaxScale(), fitScale * 6.5));
        CenterOn(new MapPoint((minX + maxX) / 2, (minY + maxY) / 2), targetScale);
    }

    /// <summary>Centres a zoom-0 point at the given scale (screen px per zoom-0 px).</summary>
    public void CenterOn(MapPoint p, double scale)
    {
        _scale = scale;
        _ox = ActualWidth / 2 - p.X * scale;
        _oy = ActualHeight / 2 - p.Y * scale;
        _userMoved = true;
        InvalidateVisual();
    }

    private MapRect? ContentRect()
    {
        if (_image != null) return _image.Placement;
        if (_def != null) return _def.BoundsRect;
        return null;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        if (!_userMoved) Fit();
        else if (info.PreviousSize.Width > 0)
        {
            // keep the centre where it was
            _ox += (info.NewSize.Width - info.PreviousSize.Width) / 2;
            _oy += (info.NewSize.Height - info.PreviousSize.Height) / 2;
        }
    }

    private Point ToScreen(MapPoint p) => new(p.X * _scale + _ox, p.Y * _scale + _oy);
    private Point ToScreen(Vec3 v) => ToScreen(_def!.Projection.ToMap(v));

    // ---------------- input ----------------
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var p = e.GetPosition(this);
        double f = Math.Pow(1.0015, e.Delta);
        double ns = Math.Clamp(_scale * f, MinScale(), MaxScale());
        f = ns / _scale;
        _ox = p.X - (p.X - _ox) * f;
        _oy = p.Y - (p.Y - _oy) * f;
        _scale = ns;
        _userMoved = true;
        InvalidateVisual();
        e.Handled = true;
    }

    private double MinScale() => ContentRect() is { } r ? Math.Min(ActualWidth / r.Width, ActualHeight / r.Height) * 0.3 : 0.05;
    private double MaxScale() => ContentRect() is { } r ? Math.Max(ActualWidth / r.Width, ActualHeight / r.Height) * 24 : 100;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (e.ClickCount == 2) { Fit(); e.Handled = true; return; }
        _dragFrom = e.GetPosition(this);
        _dragOffset = new Point(_ox, _oy);
        CaptureMouse();
        Cursor = Cursors.SizeAll;
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        _dragFrom = null;
        ReleaseMouseCapture();
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        _mouse = e.GetPosition(this);
        if (_dragFrom is { } from)
        {
            _ox = _dragOffset.X + _mouse.X - from.X;
            _oy = _dragOffset.Y + _mouse.Y - from.Y;
            _userMoved = true;
            InvalidateVisual();
            return;
        }
        var h = HitTestMarker(_mouse);
        if (!Equals(h, _hover))
        {
            _hover = h;
            MarkerHovered?.Invoke(h, _mouse);
            InvalidateVisual();
        }
        else if (h != null) InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (_hover != null)
        {
            _hover = null;
            MarkerHovered?.Invoke(null, _mouse);
            InvalidateVisual();
        }
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        var quest = HitTestMarker(e.GetPosition(this)) as QuestMarker;
        var menu = new ContextMenu();
        if (quest != null)
        {
            var set = new MenuItem { Header = "Set as primary compass objective" };
            set.Click += (_, _) => SetPrimaryRequested?.Invoke(quest);
            menu.Items.Add(set);
        }
        var clear = new MenuItem { Header = "Clear primary compass objective", IsEnabled = HasPrimaryObjective };
        clear.Click += (_, _) => ClearPrimaryRequested?.Invoke();
        menu.Items.Add(clear);
        if (quest == null && !HasPrimaryObjective)
        {
            // Nothing to do — don't pop an empty-ish menu when the user just right-clicked the map.
            if (!HasPrimaryObjective) return;
        }
        menu.PlacementTarget = this;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private object? HitTestMarker(Point m)
    {
        if (_def == null) return null;
        object? best = null; double bestD = 11 * 11;
        void Try(object o, Point s)
        {
            double d = (s.X - m.X) * (s.X - m.X) + (s.Y - m.Y) * (s.Y - m.Y);
            if (d < bestD) { bestD = d; best = o; }
        }
        if (_player != null) Try(_player, ToScreen(_player.Position));
        foreach (var q in _squad) Try(q, ToScreen(q.Position));
        foreach (var q in _quests) Try(q, ToScreen(q.Spot.Position));
        foreach (var l in _loot) Try(l, ToScreen(l.Position));
        foreach (var d in _docs) Try(d, ToScreen(d.Spot.Position));
        foreach (var z in _danger) Try(z, ToScreen(z.Spot.Position));
        foreach (var lp in _labyrinth) Try(lp, ToScreen(lp.Marker.Position));
        foreach (var sk in _staticKeys) Try(sk, ToScreen(sk.Spot.Position));
        foreach (var k in _locks) Try(k, ToScreen(k.Lock.Position));
        foreach (var x in _extracts) Try(x, ToScreen(x.Position));
        return best;
    }

    // ---------------- drawing ----------------
    /// <summary>Draws detail tiles; tile rectangles are in registration pixels, map space is registration pixels × unit.</summary>
    private void DrawTiles(DrawingContext dc, IReadOnlyList<DetailTile> tiles, double unit, bool nativeSpace = false)
    {
        if (!(unit > 0)) return;
        foreach (var t in tiles)
        {
            var r = t.RegistrationRect;
            var rect = nativeSpace
                ? new Rect(r.X * unit, r.Y * unit, r.Width * unit, r.Height * unit)
                : new Rect(r.X * unit * _scale + _ox, r.Y * unit * _scale + _oy, r.Width * unit * _scale, r.Height * unit * _scale);
            dc.DrawImage(t.Bitmap, rect);
        }
    }

    /// <summary>Affine matrix mapping native local-map space to screen space for a clockwise quarter-turn rotation.</summary>
    private Matrix NativeToScreenMatrix(int rotCw, double nativeW, double nativeH) => rotCw switch
    {
        90 => new Matrix(0, _scale, -_scale, 0, nativeH * _scale + _ox, _oy),
        180 => new Matrix(-_scale, 0, 0, -_scale, nativeW * _scale + _ox, nativeH * _scale + _oy),
        270 => new Matrix(0, -_scale, _scale, 0, _ox, nativeW * _scale + _oy),
        _ => new Matrix(_scale, 0, 0, _scale, _ox, _oy),
    };

    private double Dip => VisualTreeHelper.GetDpi(this).PixelsPerDip;
    private static readonly Typeface Face = new(Theme.Font, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface FaceRegular = new(Theme.Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private FormattedText Text(string s, double size, Brush b, bool bold = true, double maxWidth = 0)
    {
        var ft = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? Face : FaceRegular, size, b, Dip);
        if (maxWidth > 0) ft.MaxTextWidth = maxWidth;
        return ft;
    }

    private static SolidColorBrush B(Color c, byte a = 255) { var b = new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B)); b.Freeze(); return b; }
    private static readonly Brush Halo = B(Colors.Black, 200);
    private static readonly Brush ExteriorVeil = B(Colors.Black, 115);
    private static readonly Pen HaloPen = new Pen(Halo, 3).Frozen();

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Theme.Window, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (_def == null) return;
        if (_image != null)
        {
            IReadOnlyList<DetailTile> surfaceTiles = Array.Empty<DetailTile>(), floorTiles = Array.Empty<DetailTile>();
            var tiles = _image.Tiles;
            if (tiles != null && ActualWidth > 0 && ActualHeight > 0)
                tiles.GetTiles(ActualWidth, ActualHeight, _scale, _ox, _oy, out _, out surfaceTiles, out _, out floorTiles);
            bool floorActive = _image.Overlay != null || tiles?.FloorLayer != null;
            int rotCw = _image.DisplayRotationCw;
            if (rotCw != 0 && _image.NativePlacement is { } np)
            {
                dc.PushTransform(new MatrixTransform(NativeToScreenMatrix(rotCw, np.Width, np.Height)));
                var nativeSurfaceRect = new Rect(np.X, np.Y, np.Width, np.Height);
                dc.DrawImage(_image.Bitmap, nativeSurfaceRect);
                DrawTiles(dc, surfaceTiles, _image.Unit, nativeSpace: true);
                if (floorActive)
                {
                    dc.DrawRectangle(ExteriorVeil, null, nativeSurfaceRect);
                    if (_image.Overlay is { } overlay && _image.OverlayPlacement is { } op)
                        dc.DrawImage(overlay, new Rect(op.X, op.Y, op.Width, op.Height));
                    DrawTiles(dc, floorTiles, _image.Unit, nativeSpace: true);
                }
                dc.Pop();
            }
            else
            {
                var p = _image.Placement;
                var surfaceRect = new Rect(p.X * _scale + _ox, p.Y * _scale + _oy, p.Width * _scale, p.Height * _scale);
                dc.DrawImage(_image.Bitmap, surfaceRect);
                DrawTiles(dc, surfaceTiles, _image.Unit);
                if (floorActive)
                {
                    // Interior/underground floor: dim the outside first, then the floor picture and its detail tiles.
                    dc.DrawRectangle(ExteriorVeil, null, surfaceRect);
                    if (_image.Overlay is { } overlay && _image.OverlayPlacement is { } op)
                        dc.DrawImage(overlay, new Rect(op.X * _scale + _ox, op.Y * _scale + _oy, op.Width * _scale, op.Height * _scale));
                    DrawTiles(dc, floorTiles, _image.Unit);
                }
            }
        }
        if (ShowBorders && _def.Local != null) DrawBorders(dc);
        if (ShowLabels && !NoText) DrawLabels(dc);
        foreach (var x in _extracts) DrawFloorPoint(dc, x.Position, () => DrawExtract(dc, x));
        foreach (var z in _danger) DrawFloorPoint(dc, z.Spot.Position, () => DrawDanger(dc, z));
        foreach (var k in _locks) DrawFloorPoint(dc, k.Lock.Position, () => DrawLock(dc, k));
        foreach (var sk in _staticKeys) DrawFloorPoint(dc, sk.Spot.Position, () => DrawStaticKey(dc, sk));
        foreach (var lp in _labyrinth) DrawFloorPoint(dc, lp.Marker.Position, () => DrawLabyrinthPin(dc, lp));
        DrawLabyrinthLabels(dc);
        foreach (var l in _loot) DrawFloorPoint(dc, l.Position, () => DrawLoot(dc, l));
        foreach (var d in _docs) DrawFloorPoint(dc, d.Spot.Position, () => DrawDoc(dc, d));
        foreach (var q in _quests) DrawFloorPoint(dc, q.Spot.Position, () => DrawQuest(dc, q));
        foreach (var q in _squad) DrawSquad(dc, q);
        if (_player != null) DrawPlayer(dc, _player);
        if (!NoText) DrawAttribution(dc);
        if (_hover != null) DrawHover(dc, _hover);
    }

    private static readonly Pen BorderHaloPen = BorderPen(Color.FromRgb(8, 8, 10), 215, 4.2);
    private static readonly Pen BorderLinePen = BorderPen(Color.FromRgb(255, 176, 32), 240, 1.8);

    private static Pen BorderPen(Color c, byte a, double thickness)
    {
        var pen = new Pen(B(c, a), thickness) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        return pen;
    }

    /// <summary>
    /// Outlines the playable area of a locally rendered map. Each surveyed border shape is a closed polygon in world X/Z;
    /// it is projected with the local map's own registration. Stroke widths are in screen pixels, so the dark halo and
    /// amber line stay the same thickness at every zoom. Maps without border data (End of the Line) draw nothing.
    /// </summary>
    private void DrawBorders(DrawingContext dc)
    {
        if (_def == null) return;
        if (!ReferenceEquals(_borderDef, _def))
        {
            _borderDef = _def;
            _borderGeometry = null;
            var shapes = TarkovOverlay.Maps.Local.MapBorders.Project(_def.Local?.Registration.Map ?? _def.Key, _def.Projection);
            if (shapes.Count > 0)
            {
                var g = new StreamGeometry { FillRule = FillRule.EvenOdd };
                using (var ctx = g.Open())
                {
                    foreach (var shape in shapes)
                    {
                        if (shape.Count < 3) continue;
                        ctx.BeginFigure(new Point(shape[0].X, shape[0].Y), false, true);
                        for (int i = 1; i < shape.Count; i++) ctx.LineTo(new Point(shape[i].X, shape[i].Y), true, true);
                    }
                }
                g.Freeze();
                _borderGeometry = g;
            }
        }
        if (_borderGeometry == null) return;
        var m = new Matrix(_scale, 0, 0, _scale, _ox, _oy);
        dc.PushTransform(new MatrixTransform(m));
        // Pen thickness is transformed too; divide by scale so the outline keeps a constant screen width.
        double k = _scale > 1e-6 ? _scale : 1e-6;
        dc.DrawGeometry(null, ScalePen(BorderHaloPen, k), _borderGeometry);
        dc.DrawGeometry(null, ScalePen(BorderLinePen, k), _borderGeometry);
        dc.Pop();
    }

    private static Pen ScalePen(Pen pen, double scale)
    {
        var p = pen.Clone();
        p.Thickness = pen.Thickness / scale;
        p.Freeze();
        return p;
    }

    private static readonly Brush PillBrush = B(Color.FromRgb(10, 12, 14), 175);
    private static readonly Pen PillEdge = new Pen(B(Colors.White, 40), 1).Frozen();

    /// <summary>Dark translucent rounded "pill" behind a label (the tarkov.dev satellite look).</summary>
    private static void Pill(DrawingContext dc, FormattedText ft, Point textTopLeft, double padX = 7, double padY = 2)
    {
        var r = new Rect(textTopLeft.X - padX, textTopLeft.Y - padY, ft.WidthIncludingTrailingWhitespace + 2 * padX, ft.Height + 2 * padY);
        dc.DrawRoundedRectangle(PillBrush, PillEdge, r, r.Height / 2, r.Height / 2);
    }

    private void DrawAttribution(DrawingContext dc)
    {
        if (_def == null || _image == null) return;
        var ft = Text(_def.Local != null ? "Local rendered map (from this PC)" : _def.Attribution + " · CC BY-NC-SA 4.0", 10, B(Colors.White, 200), bold: false);
        var p = new Point(ActualWidth - ft.Width - 10, ActualHeight - ft.Height - 5);
        Pill(dc, ft, p, 6, 1);
        dc.DrawText(ft, p);
    }

    /// <summary>Generated floor currently drawn ("surface", "underground", "floor_1", ...). Null when no local floor is shown.</summary>
    public string? ShownFloor { get; set; }

    private const double OtherFloorOpacity = 0.38;

    /// <summary>Draws a point marker. Other floors stay visible, dimmed, with an up or down arrow. Never hidden.</summary>
    private void DrawFloorPoint(DrawingContext dc, Vec3 position, Action draw)
    {
        var side = FloorAwareness.Compare(_def?.Local, ShownFloor, position);
        bool other = side is FloorSide.Below or FloorSide.Above;
        if (other) dc.PushOpacity(OtherFloorOpacity);
        draw();
        if (other) dc.Pop();
        if (!other) return;
        var s = ToScreen(position);
        if (s.X < -40 || s.Y < -40 || s.X > ActualWidth + 40 || s.Y > ActualHeight + 40) return;
        DrawFloorArrow(dc, s, side == FloorSide.Above);
    }

    private static readonly Brush ArrowFill = B(Color.FromRgb(255, 236, 150));
    private static readonly Pen ArrowEdge = new Pen(Brushes.Black, 0.8).Frozen();

    private static void DrawFloorArrow(DrawingContext dc, Point s, bool up)
    {
        double x = s.X + 8, y = s.Y - 7;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            if (up)
            {
                ctx.BeginFigure(new Point(x, y - 4), true, true);
                ctx.LineTo(new Point(x + 3.4, y + 2.2), true, false);
                ctx.LineTo(new Point(x - 3.4, y + 2.2), true, false);
            }
            else
            {
                ctx.BeginFigure(new Point(x, y + 4), true, true);
                ctx.LineTo(new Point(x + 3.4, y - 2.2), true, false);
                ctx.LineTo(new Point(x - 3.4, y - 2.2), true, false);
            }
        }
        g.Freeze();
        dc.DrawGeometry(ArrowFill, ArrowEdge, g);
    }

    private void DrawLabels(DrawingContext dc)
    {
        var brush = Satellite ? B(Colors.White) : B(Colors.White, 150);
        var placed = new List<Rect>();
        var candidates = new List<(MapLabel Label, Point S, FormattedText Ft, Rect Box, double Size)>();
        foreach (var l in _def!.Labels)
        {
            if (!FloorAwareness.LabelVisible(_def.Local, ShownFloor, l)) continue;
            var s = ToScreen(_def.Projection.ToMap(l.X, l.Z));
            if (s.X < -200 || s.Y < -50 || s.X > ActualWidth + 200 || s.Y > ActualHeight + 50) continue;
            // tarkov.dev label sizes are tuned for its zoom levels; scale gently with zoom, clamped
            double size = Math.Clamp((l.Size > 0 ? l.Size : 100) / 100.0 * 13 * Math.Sqrt(_scale / 2.0), 9, Satellite ? 18 : 24);
            var ft = Text(l.Text, size, brush);
            candidates.Add((l, s, ft, LabelBox(s, ft, l.Rotation), size));
        }
        // Larger names win when two labels overlap at this zoom.
        foreach (var c in candidates.OrderByDescending(c => c.Label.Size).ThenByDescending(c => c.Size))
        {
            if (placed.Any(p => p.IntersectsWith(c.Box))) continue;
            placed.Add(c.Box);
            bool rot = Math.Abs(c.Label.Rotation) > 0.5;
            if (rot) dc.PushTransform(new RotateTransform(c.Label.Rotation, c.S.X, c.S.Y));
            var tl = new Point(c.S.X - c.Ft.Width / 2, c.S.Y - c.Ft.Height / 2);
            if (Satellite) Pill(dc, c.Ft, tl);
            dc.DrawText(c.Ft, tl);
            if (rot) dc.Pop();
        }
    }

    private static Rect LabelBox(Point s, FormattedText ft, double rotation)
    {
        double w = ft.Width, h = ft.Height;
        if (Math.Abs(rotation) > 0.5)
        {
            double r = rotation * Math.PI / 180.0;
            double c = Math.Abs(Math.Cos(r)), n = Math.Abs(Math.Sin(r));
            double bw = w * c + h * n, bh = w * n + h * c;
            return new Rect(s.X - bw / 2, s.Y - bh / 2, bw, bh);
        }
        return new Rect(s.X - w / 2, s.Y - h / 2, w, h);
    }

    private void DrawExtract(DrawingContext dc, ExtractMarker x)
    {
        var s = ToScreen(x.Position);
        if (s.X < -150 || s.Y < -40 || s.X > ActualWidth + 150 || s.Y > ActualHeight + 40) return;
        var c = ColorFor(x.Kind);
        bool notListed = _listed != null && x.Kind != ExtractKind.Transit && !_listed.Contains(x.Id);
        byte a = notListed ? (byte)90 : (byte)255;
        var fill = B(c, a);
        // outline polygon (extract zone) when zoomed in enough to be useful
        if (!IsLabyrinthView && x.Outline.Count >= 3 && _scale > 2 && !notListed) // 1.2.7: no zone box for exits not on your list
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(ToScreen(x.Outline[0]), true, true);
                for (int i = 1; i < x.Outline.Count; i++) ctx.LineTo(ToScreen(x.Outline[i]), true, false);
            }
            g.Freeze();
            dc.DrawGeometry(B(c, 40), new Pen(B(c, 150), 1), g);
        }
        if (x.Kind == ExtractKind.Transit)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(s.X, s.Y - 8), true, true);
                ctx.LineTo(new Point(s.X + 8, s.Y), true, false);
                ctx.LineTo(new Point(s.X, s.Y + 8), true, false);
                ctx.LineTo(new Point(s.X - 8, s.Y), true, false);
            }
            g.Freeze();
            dc.DrawGeometry(fill, new Pen(Brushes.Black, 1.5), g);
        }
        else
        {
            dc.DrawEllipse(fill, new Pen(Brushes.Black, 1.5), s, 7, 7);
            if (x.Kind == ExtractKind.CoOp) dc.DrawEllipse(null, new Pen(B(Colors.White, a), 1.5), s, 3, 3);
            if (x.Notes.Count > 0) dc.DrawEllipse(B(Colors.White, a), null, new Point(s.X + 6, s.Y - 6), 2.5, 2.5); // has requirements
        }
        if (notListed)
        {
            var pen = new Pen(B(Colors.Black, 200), 2);
            dc.DrawLine(pen, new Point(s.X - 5, s.Y - 5), new Point(s.X + 5, s.Y + 5));
            dc.DrawLine(pen, new Point(s.X + 5, s.Y - 5), new Point(s.X - 5, s.Y + 5));
        }
        if (NoText) return;
        var ft = Text(x.Name, 11.5, B(c, a));
        var tp = new Point(s.X + 12, s.Y - ft.Height / 2);
        if (Satellite) Pill(dc, ft, tp, 5, 1);
        else dc.DrawGeometry(null, HaloPen, ft.BuildGeometry(tp));
        dc.DrawText(ft, tp);
    }


    private void DrawLoot(DrawingContext dc, LootMarker l)
    {
        var s = ToScreen(l.Position);
        if (s.X < -40 || s.Y < -40 || s.X > ActualWidth + 40 || s.Y > ActualHeight + 40) return;
        var fill = B(l.Color);
        if (l.Kind == LootKind.LockedByKey)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(s.X, s.Y - 7), true, true);
                ctx.LineTo(new Point(s.X + 6, s.Y + 5), true, false);
                ctx.LineTo(new Point(s.X - 6, s.Y + 5), true, false);
            }
            g.Freeze();
            dc.DrawGeometry(fill, new Pen(Brushes.Black, 1.4), g);
        }
        else if (l.Kind == LootKind.ContainerType)
        {
            dc.DrawRectangle(fill, new Pen(Brushes.Black, 1.4), new Rect(s.X - 5, s.Y - 5, 10, 10));
        }
        else
        {
            dc.DrawEllipse(fill, new Pen(Brushes.Black, 1.4), s, 5.5, 5.5);
        }
    }

    private static readonly Pen DangerEdge = new Pen(Brushes.Black, 1.4).Frozen();
    private static readonly Pen DangerMark = new Pen(Brushes.White, 1.8).Frozen();

    /// <summary>Boss: red diamond with a "!". Raiders/rogues: orange diamond. Sniper scav: purple downward triangle with a dot.</summary>
    private void DrawDanger(DrawingContext dc, DangerMarker z)
    {
        var s = ToScreen(z.Spot.Position);
        if (s.X < -40 || s.Y < -40 || s.X > ActualWidth + 40 || s.Y > ActualHeight + 40) return;
        var fill = B(DangerColor(z.Spot.Kind));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            if (z.Spot.Kind == TarkovOverlay.Maps.Danger.DangerKind.Sniper)
            {
                ctx.BeginFigure(new Point(s.X - 7, s.Y - 5), true, true);
                ctx.LineTo(new Point(s.X + 7, s.Y - 5), true, false);
                ctx.LineTo(new Point(s.X, s.Y + 7), true, false);
            }
            else
            {
                double r = z.Spot.Kind == TarkovOverlay.Maps.Danger.DangerKind.Boss ? 8 : 7;
                ctx.BeginFigure(new Point(s.X, s.Y - r), true, true);
                ctx.LineTo(new Point(s.X + r, s.Y), true, false);
                ctx.LineTo(new Point(s.X, s.Y + r), true, false);
                ctx.LineTo(new Point(s.X - r, s.Y), true, false);
            }
        }
        g.Freeze();
        dc.DrawGeometry(fill, DangerEdge, g);
        if (z.Spot.Kind == TarkovOverlay.Maps.Danger.DangerKind.Sniper)
            dc.DrawEllipse(Brushes.White, null, new Point(s.X, s.Y - 1.5), 1.6, 1.6);
        else
        {
            dc.DrawLine(DangerMark, new Point(s.X, s.Y - 4), new Point(s.X, s.Y + 1));
            dc.DrawEllipse(Brushes.White, null, new Point(s.X, s.Y + 3.4), 1.1, 1.1);
        }
    }

    private static readonly Pen LockEdge = new Pen(Brushes.Black, 1.3).Frozen();
    private static readonly Pen LockShackle = new Pen(B(LockColor), 2.2).Frozen();
    private static readonly Pen PowerPen = new Pen(B(Color.FromRgb(0x4F, 0xD8, 0xD8)), 1.6).Frozen();

    /// <summary>A small padlock (body + shackle); a cyan underline when the lock needs power.</summary>
    private void DrawLock(DrawingContext dc, LockMarker k)
    {
        var s = ToScreen(k.Lock.Position);
        if (s.X < -40 || s.Y < -40 || s.X > ActualWidth + 40 || s.Y > ActualHeight + 40) return;
        var shackle = new StreamGeometry();
        using (var ctx = shackle.Open())
        {
            ctx.BeginFigure(new Point(s.X - 3.2, s.Y - 1), false, false);
            ctx.LineTo(new Point(s.X - 3.2, s.Y - 4), true, false);
            ctx.ArcTo(new Point(s.X + 3.2, s.Y - 4), new Size(3.2, 3.2), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(s.X + 3.2, s.Y - 1), true, false);
        }
        shackle.Freeze();
        dc.DrawGeometry(null, HaloPen, shackle);
        dc.DrawGeometry(null, LockShackle, shackle);
        dc.DrawRoundedRectangle(B(LockColor), LockEdge, new Rect(s.X - 5.5, s.Y - 1.5, 11, 8), 1.5, 1.5);
        dc.DrawEllipse(Brushes.Black, null, new Point(s.X, s.Y + 2.3), 1.2, 1.2);
        if (k.Lock.NeedsPower) dc.DrawLine(PowerPen, new Point(s.X - 6, s.Y + 8.5), new Point(s.X + 6, s.Y + 8.5));
    }

    private static readonly Pen DocEdge = new Pen(Brushes.Black, 1.3).Frozen();
    private static readonly Brush DocFold = B(Colors.White, 210);

    /// <summary>A small sheet of paper with a folded corner, filled with the document type's colour.</summary>
    private void DrawDoc(DrawingContext dc, DocMarker d)
    {
        var s = ToScreen(d.Spot.Position);
        if (s.X < -40 || s.Y < -40 || s.X > ActualWidth + 40 || s.Y > ActualHeight + 40) return;
        double w = 10, h = 13, f = 4;
        double l = s.X - w / 2, t = s.Y - h / 2;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(l, t), true, true);
            ctx.LineTo(new Point(l + w - f, t), true, false);
            ctx.LineTo(new Point(l + w, t + f), true, false);
            ctx.LineTo(new Point(l + w, t + h), true, false);
            ctx.LineTo(new Point(l, t + h), true, false);
        }
        g.Freeze();
        dc.DrawGeometry(B(d.Color), DocEdge, g);
        var fold = new StreamGeometry();
        using (var ctx = fold.Open())
        {
            ctx.BeginFigure(new Point(l + w - f, t), true, true);
            ctx.LineTo(new Point(l + w - f, t + f), true, false);
            ctx.LineTo(new Point(l + w, t + f), true, false);
        }
        fold.Freeze();
        dc.DrawGeometry(DocFold, DocEdge, fold);
        if (d.Spot.Kinds.Count > 1) // two document types can roll here: second colour as a stripe
            dc.DrawRectangle(B(Color.FromRgb((byte)(DocColorRgb(d.Spot.Kinds[1]) >> 16), (byte)(DocColorRgb(d.Spot.Kinds[1]) >> 8), (byte)DocColorRgb(d.Spot.Kinds[1]))), null, new Rect(l + 1, t + h - 4.5, w - 2, 3.5));
        if (d.Spot.Marker == null) dc.DrawEllipse(Brushes.Black, null, new Point(l + w / 2, t + h / 2 + 1), 1.4, 1.4); // no matched screenshot
    }

    private static uint DocColorRgb(TarkovOverlay.Maps.Docs.DocKind k) => TarkovOverlay.Maps.Docs.DocumentKinds.Info(k).Rgb;

    public static Color DocColor(TarkovOverlay.Maps.Docs.DocKind k)
    {
        var v = DocColorRgb(k);
        return Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    private void DrawQuest(DrawingContext dc, QuestMarker q)
    {
        var s = ToScreen(q.Spot.Position);
        if (s.X < -40 || s.Y < -40 || s.X > ActualWidth + 40 || s.Y > ActualHeight + 40) return;
        if (!IsLabyrinthView && q.Spot.Outline.Count >= 3)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(ToScreen(q.Spot.Outline[0]), true, true);
                for (int i = 1; i < q.Spot.Outline.Count; i++) ctx.LineTo(ToScreen(q.Spot.Outline[i]), true, false);
            }
            g.Freeze();
            dc.DrawGeometry(B(q.Color, 45), new Pen(B(q.Color, 170), 1.2), g);
        }
        // square marker; hollow = one of several possible spawn spots; small = optional
        double r = q.Optional ? 4.5 : 6;
        var rect = new Rect(s.X - r, s.Y - r, 2 * r, 2 * r);
        dc.PushTransform(new RotateTransform(45, s.X, s.Y));
        if (q.Spot.PossibleSpawn) dc.DrawRectangle(B(Colors.Black, 160), new Pen(B(q.Color), 2.2), rect);
        else dc.DrawRectangle(B(q.Color), new Pen(Brushes.Black, 1.5), rect);
        dc.Pop();
        if (!q.Active) dc.DrawEllipse(null, new Pen(B(Colors.White, 120), 1), s, r + 4, r + 4);
        if (q.Primary)
        {
            // Gold star so a starred compass objective stands out from other quest diamonds.
            var star = new StreamGeometry();
            using (var ctx = star.Open())
            {
                for (int i = 0; i < 5; i++)
                {
                    double a = -Math.PI / 2 + i * 4 * Math.PI / 5;
                    var pt = new Point(s.X + Math.Cos(a) * (r + 5), s.Y + Math.Sin(a) * (r + 5));
                    if (i == 0) ctx.BeginFigure(pt, true, true);
                    else ctx.LineTo(pt, true, false);
                }
            }
            star.Freeze();
            dc.DrawGeometry(B(Color.FromRgb(0xE8, 0xB8, 0x4A), 230), new Pen(Brushes.Black, 0.9), star);
        }
    }

    private static readonly Pen PlayerRingOuter = new Pen(B(Colors.Black, 230), 6).Frozen();
    private static readonly Pen PlayerRingInner = new Pen(Brushes.White, 3).Frozen();

    /// <summary>1.8.0: a squadmate: blue dot with a heading wedge, name and age. Older than 2 min → faded.</summary>
    private void DrawSquad(DrawingContext dc, SquadMarker q)
    {
        var s = ToScreen(q.Position);
        if (s.X < -30 || s.Y < -30 || s.X > ActualWidth + 30 || s.Y > ActualHeight + 30) return;
        var now = DateTimeOffset.Now;
        bool stale = q.IsStale(now);
        byte a = stale ? (byte)120 : (byte)255;
        double heading = _def!.Projection.ScreenHeading(q.Position.X, q.Position.Z, q.Yaw);
        var wedge = new StreamGeometry();
        using (var ctx = wedge.Open())
        {
            ctx.BeginFigure(new Point(s.X, s.Y - 22), true, true);
            ctx.LineTo(new Point(s.X + 7, s.Y - 9), true, false);
            ctx.LineTo(new Point(s.X - 7, s.Y - 9), true, false);
        }
        wedge.Freeze();
        dc.PushTransform(new RotateTransform(heading, s.X, s.Y));
        dc.DrawGeometry(B(SquadColor, a), new Pen(B(Colors.Black, a), 1.5), wedge);
        dc.Pop();
        dc.DrawEllipse(B(SquadColor, a), new Pen(B(Colors.White, a), 2), s, 7, 7);
        // Elevation vs our last screenshot position: a chevron beside the dot when they are more than 3 m above/below us.
        var elev = SquadElevation.Compute(_player?.Position, q.Position, q.HasHeight);
        if (elev is { DifferentFloor: true })
        {
            bool up = elev.Level == TarkovOverlay.Maps.Compass.SquadLevel.Above;
            double ex = s.X + 15, ey = s.Y;
            var chev = new StreamGeometry();
            using (var ctx = chev.Open())
            {
                if (up)
                {
                    ctx.BeginFigure(new Point(ex - 5, ey + 3), false, false);
                    ctx.LineTo(new Point(ex, ey - 3), true, false);
                    ctx.LineTo(new Point(ex + 5, ey + 3), true, false);
                }
                else
                {
                    ctx.BeginFigure(new Point(ex - 5, ey - 3), false, false);
                    ctx.LineTo(new Point(ex, ey + 3), true, false);
                    ctx.LineTo(new Point(ex + 5, ey - 3), true, false);
                }
            }
            chev.Freeze();
            dc.DrawGeometry(null, new Pen(B(Colors.Black, a), 4.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, chev);
            dc.DrawGeometry(null, new Pen(B(Colors.White, a), 2.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, chev);
        }
        if (NoText) return;
        string cue = SquadElevation.LabelCue(elev);
        var ft = Text(q.Name + (cue.Length > 0 ? " · " + cue : "") + " · " + MapPanel.Ago(q.Age(now)), 11, B(Colors.White, a), bold: true);
        var tp = new Point(s.X - ft.Width / 2, s.Y + 11);
        if (Satellite) Pill(dc, ft, tp, 5, 1);
        else dc.DrawGeometry(null, HaloPen, ft.BuildGeometry(tp));
        dc.DrawText(ft, tp);
    }

    private void DrawPlayer(DrawingContext dc, PlayerMarker p)
    {
        var s = ToScreen(p.Position);
        double heading = _def!.Projection.ScreenHeading(p.Position.X, p.Position.Z, p.Yaw);
        var view = new Rect(0, 0, ActualWidth, ActualHeight);
        if (!view.Contains(s) && ActualWidth > 40 && ActualHeight > 40)
        {
            // off-screen: arrow at the edge pointing to it
            var c = new Point(ActualWidth / 2, ActualHeight / 2);
            var dx = s.X - c.X; var dy = s.Y - c.Y;
            var k = Math.Min((ActualWidth / 2 - 18) / Math.Max(Math.Abs(dx), 1e-6), (ActualHeight / 2 - 18) / Math.Max(Math.Abs(dy), 1e-6));
            var e = new Point(c.X + dx * k, c.Y + dy * k);
            var ang = Math.Atan2(dy, dx) * 180 / Math.PI + 90;
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(e.X, e.Y - 14), true, true);
                ctx.LineTo(new Point(e.X + 10, e.Y + 8), true, false);
                ctx.LineTo(new Point(e.X - 10, e.Y + 8), true, false);
            }
            g.Freeze();
            dc.PushTransform(new RotateTransform(ang, e.X, e.Y));
            dc.DrawGeometry(B(PlayerColor), new Pen(Brushes.White, 2), g);
            dc.Pop();
            return;
        }
        // big, high-contrast: black+white ring, heading arrow, filled dot
        dc.DrawEllipse(null, PlayerRingOuter, s, 15, 15);
        dc.DrawEllipse(null, PlayerRingInner, s, 15, 15);
        var arrow = new StreamGeometry();
        using (var ctx = arrow.Open())
        {
            ctx.BeginFigure(new Point(s.X, s.Y - 30), true, true);
            ctx.LineTo(new Point(s.X + 10, s.Y - 12), true, false);
            ctx.LineTo(new Point(s.X - 10, s.Y - 12), true, false);
        }
        arrow.Freeze();
        dc.PushTransform(new RotateTransform(heading, s.X, s.Y));
        dc.DrawGeometry(B(PlayerColor), new Pen(Brushes.Black, 2), arrow);
        dc.Pop();
        dc.DrawEllipse(B(PlayerColor), new Pen(Brushes.White, 2.5), s, 9, 9);
        if (NoText) return;
        var age = DateTimeOffset.Now - p.At;
        var ft = Text("You · " + MapPanel.Ago(age), 11.5, Brushes.White, bold: true);
        var tp = new Point(s.X - ft.Width / 2, s.Y + 18);
        if (Satellite) Pill(dc, ft, tp, 6, 1);
        else dc.DrawGeometry(null, HaloPen, ft.BuildGeometry(tp));
        dc.DrawText(ft, tp);
    }

    private void DrawHover(DrawingContext dc, object h)
    {
        if (NoText || _pictureCardOpen) return;
        if (DescribeHover(h) is not { } tip) return;
        var tt = Text(tip.Title, 12.5, B(tip.Color));
        var tb = Text(tip.Body, 11.5, Theme.Text, bold: false, maxWidth: 300);
        double w = Math.Max(tt.Width, tb.Width) + 16, hgt = tt.Height + tb.Height + 14;
        var (x0, y0) = HoverCardPlacement.Place(w, hgt, _mouse.X, _mouse.Y, ActualWidth, ActualHeight);
        dc.DrawRectangle(Theme.Card, new Pen(Theme.CardEdge, 1), new Rect(x0, y0, w, hgt));
        dc.DrawText(tt, new Point(x0 + 8, y0 + 6));
        dc.DrawText(tb, new Point(x0 + 8, y0 + 8 + tt.Height));
    }

    private void DrawStaticKey(DrawingContext dc, StaticKeyMarker sk)
    {
        var s = ToScreen(sk.Spot.Position);
        if (s.X < -60 || s.Y < -40 || s.X > ActualWidth + 60 || s.Y > ActualHeight + 40) return;
        // Key glyph: ring on left + shaft & two teeth to the right, with a dark outline for legibility
        var gold = B(StaticKeyColor);
        var darkHalo = new Pen(B(Colors.Black, 215), 3.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        var keyPen = new Pen(gold, 1.9) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        var shaft = new StreamGeometry();
        using (var ctx = shaft.Open())
        {
            ctx.BeginFigure(new Point(s.X - 1.5, s.Y), false, false);
            ctx.LineTo(new Point(s.X + 7.5, s.Y), true, false);
            ctx.BeginFigure(new Point(s.X + 4.5, s.Y), false, false);
            ctx.LineTo(new Point(s.X + 4.5, s.Y + 3.2), true, false);
            ctx.BeginFigure(new Point(s.X + 7.0, s.Y), false, false);
            ctx.LineTo(new Point(s.X + 7.0, s.Y + 2.6), true, false);
        }
        shaft.Freeze();
        dc.DrawEllipse(null, darkHalo, new Point(s.X - 4.5, s.Y), 3.4, 3.4);
        dc.DrawGeometry(null, darkHalo, shaft);
        dc.DrawEllipse(B(Color.FromRgb(0x18, 0x16, 0x12), 210), keyPen, new Point(s.X - 4.5, s.Y), 3.4, 3.4);
        dc.DrawGeometry(null, keyPen, shaft);
        if (NoText || !ShowLabels) return;
        var ft = Text(sk.Spot.ShortName, 10, B(Color.FromRgb(0xFF, 0xEC, 0xA8)), bold: true);
        var tp = new Point(s.X - ft.Width / 2, s.Y + 6.5);
        if (Satellite) Pill(dc, ft, tp, 4, 0.5);
        else dc.DrawGeometry(null, HaloPen, ft.BuildGeometry(tp));
        dc.DrawText(ft, tp);
    }

    private void DrawLabyrinthPin(DrawingContext dc, LabyrinthPinMarker lp)
    {
        var m = lp.Marker;
        var col = LabyrinthColor(m.Kind);
        byte alpha = lp.ActiveRoom ? (byte)255 : (byte)70;
        var s = ToScreen(m.Position);

        // Labyrinth hazards are shown only as small pins and labels.
        if (s.X < -60 || s.Y < -40 || s.X > ActualWidth + 60 || s.Y > ActualHeight + 40) return;

        var fill = B(col, alpha);
        var edge = new Pen(B(Colors.Black, lp.ActiveRoom ? (byte)230 : (byte)85), 1.8) { LineJoin = PenLineJoin.Round };

        switch (m.Kind)
        {
            case LabyrinthMarkerKind.KeySpawn:
            {
                // Gold diamond
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(new Point(s.X, s.Y - 8), true, true);
                    ctx.LineTo(new Point(s.X + 7.5, s.Y), true, false);
                    ctx.LineTo(new Point(s.X, s.Y + 8), true, false);
                    ctx.LineTo(new Point(s.X - 7.5, s.Y), true, false);
                }
                g.Freeze();
                dc.DrawGeometry(fill, edge, g);
                break;
            }
            case LabyrinthMarkerKind.ToolSpawn:
            {
                // Cyan circle
                dc.DrawEllipse(fill, edge, s, 7.2, 7.2);
                break;
            }
            case LabyrinthMarkerKind.LockedDoor:
            case LabyrinthMarkerKind.BurnDoor:
            {
                // Rounded square for doors
                dc.DrawRoundedRectangle(fill, edge, new Rect(s.X - 7, s.Y - 7, 14, 14), 2.5, 2.5);
                break;
            }
            case LabyrinthMarkerKind.Switch:
            {
                // Hexagon for buttons / levers / valve pipe
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    for (int i = 0; i < 6; i++)
                    {
                        double ang = Math.PI / 3 * i - Math.PI / 6;
                        var pt = new Point(s.X + Math.Cos(ang) * 7.8, s.Y + Math.Sin(ang) * 7.8);
                        if (i == 0) ctx.BeginFigure(pt, true, true);
                        else ctx.LineTo(pt, true, false);
                    }
                }
                g.Freeze();
                dc.DrawGeometry(fill, edge, g);
                break;
            }
            case LabyrinthMarkerKind.Hazard:
            {
                // Warning triangle
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(new Point(s.X, s.Y - 7.5), true, true);
                    ctx.LineTo(new Point(s.X + 7.5, s.Y + 6), true, false);
                    ctx.LineTo(new Point(s.X - 7.5, s.Y + 6), true, false);
                }
                g.Freeze();
                dc.DrawGeometry(fill, edge, g);
                break;
            }
        }

        // The numbered badge is part of the pin itself.
        if (NoText || !lp.ActiveRoom) return;
        if (m.StepNumber is { } stepNum)
        {
            var numFt = Text(stepNum.ToString(CultureInfo.InvariantCulture), 10, Brushes.Black, bold: true);
            dc.DrawText(numFt, new Point(s.X - numFt.Width / 2, s.Y - numFt.Height / 2));
        }
    }

    private void DrawLabyrinthLabels(DrawingContext dc)
    {
        if (NoText || _labyrinth.Count == 0) return;
        var occupied = new List<Rect>();
        foreach (var lp in _labyrinth)
        {
            if (!lp.ActiveRoom) continue;
            var s = ToScreen(lp.Marker.Position);
            occupied.Add(new Rect(s.X - 9, s.Y - 9, 18, 18));
        }

        // Doors and controls get first choice; duplicate overlapping hazards share one label.
        var order = _labyrinth
            .Where(lp => lp.ActiveRoom)
            .OrderBy(lp => lp.Marker.Kind switch
            {
                LabyrinthMarkerKind.LockedDoor or LabyrinthMarkerKind.BurnDoor or LabyrinthMarkerKind.Switch => 0,
                LabyrinthMarkerKind.Hazard => 2,
                _ => 1,
            });
        var hazardLabels = new List<(LabyrinthMarker Marker, Point Point)>();
        foreach (var lp in order)
        {
            var m = lp.Marker;
            var s = ToScreen(m.Position);
            if (s.X < 0 || s.Y < 0 || s.X > ActualWidth || s.Y > ActualHeight) continue;
            var label = LabyrinthPuzzleCatalog.DisplayLabel(m);

            if (!ShowLabels)
            {
                // The numbered badges inside the pins remain visible when labels are hidden.
                continue;
            }

            if (m.Kind == LabyrinthMarkerKind.Hazard)
            {
                if (hazardLabels.Any(h => h.Marker.Chamber == m.Chamber && h.Marker.Label == m.Label && (h.Point - s).Length < 60))
                    continue;
                hazardLabels.Add((m, s));
            }

            var text = m.StepNumber is { } n ? $"{n.ToString(CultureInfo.InvariantCulture)}. {label}" : label;
            var ft = Text(text, 10.5, Brushes.White, bold: true);
            double w = ft.WidthIncludingTrailingWhitespace + 10, h = ft.Height + 3;
            var candidates = new List<Point>
            {
                new(s.X + 12, s.Y - h / 2),
                new(s.X - 12 - w, s.Y - h / 2),
                new(s.X - w / 2, s.Y + 11),
                new(s.X - w / 2, s.Y - 11 - h),
            };
            for (int ring = 1; ring <= 5; ring++)
            {
                double dy = ring * (h + 3);
                candidates.Add(new Point(s.X + 12, s.Y - h / 2 + dy));
                candidates.Add(new Point(s.X + 12, s.Y - h / 2 - dy));
                candidates.Add(new Point(s.X - 12 - w, s.Y - h / 2 + dy));
                candidates.Add(new Point(s.X - 12 - w, s.Y - h / 2 - dy));
                candidates.Add(new Point(s.X - w / 2, s.Y + 11 + dy));
                candidates.Add(new Point(s.X - w / 2, s.Y - 11 - h - dy));
            }

            Rect best = Rect.Empty;
            double bestScore = double.MaxValue;
            for (int i = 0; i < candidates.Count; i++)
            {
                var c = candidates[i];
                double x = Math.Clamp(c.X, 2, Math.Max(2, ActualWidth - w - 2));
                double y = Math.Clamp(c.Y, 2, Math.Max(2, ActualHeight - h - 2));
                var rect = new Rect(x, y, w, h);
                double score = i * 0.5;
                foreach (var o in occupied)
                {
                    var overlap = Rect.Intersect(rect, o);
                    if (!overlap.IsEmpty) score += 1000 + overlap.Width * overlap.Height;
                }
                if (score < bestScore)
                {
                    bestScore = score;
                    best = rect;
                }
                if (score < 1000 && i < 4) break;
            }
            occupied.Add(best);
            var near = new Point(
                Math.Clamp(s.X, best.Left, best.Right),
                Math.Clamp(s.Y, best.Top, best.Bottom));
            if ((near - s).Length > 15)
            {
                dc.DrawLine(new Pen(B(LabyrinthColor(m.Kind), 210), 1.1), s, near);
            }
            var tp = new Point(best.Left + 5, best.Top + 1.5);
            Pill(dc, ft, tp, 5, 1.5);
            dc.DrawText(ft, tp);
        }
    }
}

internal static class FreezeExt
{
    public static T Frozen<T>(this T f) where T : Freezable { f.Freeze(); return f; }
}
