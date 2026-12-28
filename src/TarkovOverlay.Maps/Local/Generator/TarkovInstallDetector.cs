using System.Runtime.Versioning;
using TarkovOverlay.Maps.Logs;

namespace TarkovOverlay.Maps.Local.Generator;

/// <summary>Finds the game's EscapeFromTarkov_Data folder (the generator reads the installed game files from it).</summary>
public static class TarkovInstallDetector
{
    public const string DataFolderName = "EscapeFromTarkov_Data";

    /// <summary>True when the folder looks like EscapeFromTarkov_Data (has globalgamemanagers).</summary>
    public static bool IsDataFolder(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        try { return File.Exists(Path.Combine(dir, "globalgamemanagers")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    /// <summary>
    /// Accepts the data folder itself, the install folder that contains it, or EscapeFromTarkov.exe's folder,
    /// and returns the full path of EscapeFromTarkov_Data, or null.
    /// </summary>
    public static string? ResolveDataFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var p = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            if (File.Exists(p)) p = Path.GetDirectoryName(p) ?? p;
            p = p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (IsDataFolder(p)) return Path.GetFullPath(p);
            var child = Path.Combine(p, DataFolderName);
            if (IsDataFolder(child)) return Path.GetFullPath(child);
            var build = Path.Combine(p, "build", DataFolderName);
            if (IsDataFolder(build)) return Path.GetFullPath(build);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return null;
    }

    /// <summary>Auto-detects EscapeFromTarkov_Data: configured game folder, then the same places the log reader checks
    /// (running game, uninstall registry keys, BSG launcher settings, Steam libraries, common install folders).</summary>
    public static string? Detect(string? configuredGameFolder = null, Action<string>? log = null)
    {
        if (ResolveDataFolder(configuredGameFolder) is { } configured) return configured;
        foreach (var (dir, source) in EftInstallLocator.Candidates(configuredGameFolder))
        {
            if (ResolveDataFolder(dir) is { } data)
            {
                log?.Invoke($"mapgen: found {DataFolderName} at {data} (from {source})");
                return data;
            }
        }
        if (OperatingSystem.IsWindows())
            foreach (var dir in RegistryInstallLocations())
                if (ResolveDataFolder(dir) is { } data) return data;
        return null;
    }

    [SupportedOSPlatform("windows")]
    private static IEnumerable<string> RegistryInstallLocations()
    {
        var res = new List<string>();
        foreach (var hive in new[] { Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryHive.CurrentUser })
            foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 })
            {
                try
                {
                    using var b = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, view);
                    using var uninstall = b.OpenSubKey(@"SOFTWAREMicrosoftWindowsCurrentVersionUninstall")
                        ?? b.OpenSubKey(@"SOFTWAREWOW6432NodeMicrosoftWindowsCurrentVersionUninstall");
                    if (uninstall == null) continue;
                    foreach (var name in uninstall.GetSubKeyNames())
                    {
                        try
                        {
                            using var k = uninstall.OpenSubKey(name);
                            if (k?.GetValue("DisplayName") is string dn && dn.Contains("Escape from Tarkov", StringComparison.OrdinalIgnoreCase) &&
                                k.GetValue("InstallLocation") is string loc && loc.Length > 0) res.Add(loc);
                        }
                        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
                    }
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
            }
        return res;
    }
}
