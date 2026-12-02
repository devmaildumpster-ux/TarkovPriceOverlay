using TarkovOverlay.Maps.Data;

namespace TarkovOverlay.Maps.Loot;

/// <summary>1.6.3: where a key opens something, from the map feed's locks ("Customs ×2 (door)", "Reserve (door, needs power)").</summary>
public static class KeyAccess
{
    public static IReadOnlyList<string> Doors(MapFeed feed, string keyId)
    {
        var res = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in feed.Maps)
        {
            var locks = m.Locks.Where(l => string.Equals(l.KeyId, keyId, StringComparison.Ordinal)).ToList();
            if (locks.Count == 0 || !seen.Add(m.Name)) continue; // map variants (Ground Zero 21+, …) share a name: list once
            var kinds = locks.Select(l => string.IsNullOrWhiteSpace(l.LockType) ? "lock" : l.LockType!.ToLowerInvariant()).Distinct().ToList();
            if (locks.Any(l => l.NeedsPower)) kinds.Add("needs power");
            res.Add($"{m.Name}{(locks.Count > 1 ? $" ×{locks.Count}" : "")} ({string.Join(", ", kinds)})");
        }
        return res;
    }
}
