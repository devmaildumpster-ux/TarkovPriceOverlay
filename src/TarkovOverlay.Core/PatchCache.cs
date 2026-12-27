namespace TarkovOverlay.Core;

/// <summary>
/// One-time cache refresh after a game patch. Old files stay on disk as an offline fallback until a refresh succeeds.
/// </summary>
public static class PatchCache
{
    public const string Id = "tarkov-1.4.0.0";

    private static string Marker(string file) => file + "." + Id + ".refreshed";

    public static bool NeedsRefresh(string file) => !File.Exists(Marker(file));

    public static void MarkRefreshed(string file)
    {
        try
        {
            var marker = Marker(file);
            if (!File.Exists(marker))
                AppPaths.AtomicWrite(marker, s => { var b = System.Text.Encoding.UTF8.GetBytes(Id); s.Write(b, 0, b.Length); });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* try again on the next start */ }
    }
    private static readonly DateTime RetiredTime = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Marks existing cached files as outdated once, keeping them as an offline fallback.</summary>
    public static void RetireFiles(string dir, string marker, params string[] patterns)
    {
        try
        {
            if (File.Exists(marker)) return;
            bool ok = true;
            if (Directory.Exists(dir))
                foreach (var pattern in patterns)
                    foreach (var file in Directory.EnumerateFiles(dir, pattern, SearchOption.TopDirectoryOnly))
                    {
                        try { File.SetLastWriteTimeUtc(file, RetiredTime); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ok = false; }
                    }
            if (ok) AppPaths.AtomicWrite(marker, s => { var b = System.Text.Encoding.UTF8.GetBytes(Id); s.Write(b, 0, b.Length); });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* try again on the next start */ }
    }

    public static bool IsRetired(string file) => File.Exists(file) && File.GetLastWriteTimeUtc(file) == RetiredTime;
}
