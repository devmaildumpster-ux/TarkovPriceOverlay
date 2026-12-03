namespace TarkovOverlay.Maps.Position;

/// <summary>
/// 1.7.1: when may the map view switch by itself? Picking a map in the dropdown (to research objectives before a raid)
/// pins the choice against everything that was already known at that moment: the last position screenshot and the raid
/// state. Re-drawing the picked map re-evaluates the old screenshot, and the game log keeps raising raid events, so
/// without the pin the view snapped straight back to the old raid's map. Only a NEW position fix or a NEW raid state
/// (a different phase or map) lets Auto-follow take over again.
/// </summary>
public sealed class MapFollowPolicy
{
    private string? _pinnedFix;
    private string? _pinnedRaid;
    private bool _pinned;

    public static string FixKey(string? file, long seenAtTicks, double x, double y, double z) =>
        $"{file}|{seenAtTicks}|{x:0.###},{y:0.###},{z:0.###}";

    public static string RaidKey(string phase, string? map) => $"{phase}|{map}";

    public bool IsPinned => _pinned;

    /// <summary>The user chose a map. <paramref name="fixKey"/> / <paramref name="raidKey"/> describe what is current right now.</summary>
    public void UserPicked(string? fixKey, string raidKey) { _pinned = true; _pinnedFix = fixKey; _pinnedRaid = raidKey; }

    /// <summary>May a position fix switch the map? False for the screenshot that was already there when the user picked.</summary>
    public bool ShouldFollowFix(string fixKey) => !_pinned || _pinnedFix != fixKey;

    /// <summary>May the raid state switch the map? False while the raid state is the same as when the user picked.</summary>
    public bool ShouldFollowRaid(string raidKey) => !_pinned || _pinnedRaid != raidKey;
}
