using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using TarkovOverlay.Core.Updates;

namespace TarkovOverlay.Maps.Local.Generator;

/// <summary>Pinned specification of the self-contained Windows x64 Python runtime zip.</summary>
public sealed record MapGeneratorRuntimeSpec(
    string Version,
    string PythonVersion,
    string AssetName,
    string DownloadUrl,
    string Sha256,
    long ExpectedBytes);

/// <summary>User-facing failure while obtaining or unpacking the bundled map generator runtime.</summary>
public sealed class MapGeneratorRuntimeException : Exception
{
    public MapGeneratorRuntimeException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Downloads, verifies (SHA-256), atomically unpacks, and cleans up the self-contained Windows x64
/// Python runtime for the HD map generator so users never need Python installed on their PC.
/// </summary>
public static class MapGeneratorRuntime
{
    public const string RuntimeVersion = "v1";
    public const string ReleaseTag = "mapgen-runtime-" + RuntimeVersion;
    public const string AssetFileName = "TarkovPriceOverlay-mapgen-runtime-win-x64-" + RuntimeVersion + ".zip";
    public const string RuntimeSha256 = "e4bb00bcd39d3ba83dac916c8408d4ca9f10b1d4fcc6a7f454b436d2a69621f4";
    public const long RuntimeExpectedBytes = 67_459_844;

    /// <summary>Hard safety bounds on the runtime archive.</summary>
    public const long MaxDownloadBytes = 300L * 1024 * 1024;
    public const long MaxUnpackedBytes = 1024L * 1024 * 1024;
    public const int MaxEntries = 20_000;

    public const string DownloadFailedMessage =
        "Couldn't download the map generator runtime. Check your internet connection and try again.";
    public const string ChecksumMismatchMessage =
        "The map generator runtime download failed verification (checksum mismatch). Please try again.";
    public const string UnpackFailedMessage =
        "Couldn't unpack the map generator runtime. Check free disk space and try again.";

    public static MapGeneratorRuntimeSpec DefaultSpec { get; } = new(
        Version: RuntimeVersion,
        PythonVersion: "3.12.10",
        AssetName: AssetFileName,
        DownloadUrl: $"https://github.com/{UpdateChecker.Owner}/{UpdateChecker.Repo}/releases/download/{ReleaseTag}/{AssetFileName}",
        Sha256: RuntimeSha256,
        ExpectedBytes: RuntimeExpectedBytes);

    /// <summary>Default install root: %LOCALAPPDATA%\TarkovPriceOverlay\mapgen-runtime.</summary>
    public static string DefaultRootFolder()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
            localAppData = Path.GetTempPath();
        return Path.Combine(localAppData, "TarkovPriceOverlay", "mapgen-runtime");
    }

    public static string VersionFolder(string rootFolder, string version) => Path.Combine(rootFolder, version);

    public static string RuntimePython(string versionFolder) =>
        Path.Combine(versionFolder, "python.exe");

    /// <summary>True when the expected runtime version is already unpacked and has python.exe + matching runtime.json.</summary>
    public static bool IsInstalled(string rootFolder, MapGeneratorRuntimeSpec spec)
    {
        var dir = VersionFolder(rootFolder, spec.Version);
        if (!File.Exists(RuntimePython(dir))) return false;
        return ReadInstalledVersion(dir) == spec.Version;
    }

    /// <summary>Reads <c>runtimeVersion</c> from <c>runtime.json</c> inside a runtime folder, or null.</summary>
    public static string? ReadInstalledVersion(string versionFolder)
    {
        var path = Path.Combine(versionFolder, "runtime.json");
        if (!File.Exists(path)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("runtimeVersion", out var v) && v.ValueKind == JsonValueKind.String)
                return v.GetString();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return null;
    }

    /// <summary>
    /// Ensures the pinned runtime is installed under <paramref name="rootFolder"/>, downloading, verifying,
    /// atomically unpacking, and pruning older runtime versions as needed. Returns the path to <c>python.exe</c>.
    /// </summary>
    public static async Task<string> EnsureAsync(
        MapGeneratorRuntimeSpec spec,
        string rootFolder,
        Action<string, double>? onProgress,
        Action<string>? log,
        CancellationToken ct,
        HttpMessageHandler? handler = null,
        Uri? testOrigin = null)
    {
        if (string.IsNullOrWhiteSpace(rootFolder))
            throw new MapGeneratorRuntimeException(UnpackFailedMessage);

        var versionDir = VersionFolder(rootFolder, spec.Version);
        var py = RuntimePython(versionDir);
        if (IsInstalled(rootFolder, spec))
        {
            CleanupOldVersions(rootFolder, spec.Version, log);
            onProgress?.Invoke("Map generator runtime ready", 1.0);
            return py;
        }

        Directory.CreateDirectory(rootFolder);
        var approxMb = Math.Max(1, (int)Math.Round(spec.ExpectedBytes / (1024.0 * 1024.0)));
        var zipPart = Path.Combine(rootFolder, $".download-{spec.Version}-{Guid.NewGuid():N}.zip.part");
        var stagingDir = Path.Combine(rootFolder, $".staging-{spec.Version}-{Guid.NewGuid():N}");

        try
        {
            onProgress?.Invoke($"Downloading map generator runtime (~{approxMb} MB)…", 0.0);
            log?.Invoke($"Downloading map generator runtime {spec.Version} (~{approxMb} MB)…");

            await DownloadAsync(spec, zipPart, (got, total) =>
            {
                var denom = total > 0 ? total : spec.ExpectedBytes;
                var frac = denom > 0 ? Math.Clamp((double)got / denom, 0, 1) : 0;
                var gotMb = got / (1024.0 * 1024.0);
                var totMb = denom / (1024.0 * 1024.0);
                var text = denom > 0
                    ? $"Downloading map generator runtime ({gotMb:0.0} / {totMb:0.0} MB)…"
                    : $"Downloading map generator runtime ({gotMb:0.0} MB)…";
                onProgress?.Invoke(text, frac * 0.75);
            }, log, ct, handler, testOrigin).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();
            onProgress?.Invoke("Verifying map generator runtime…", 0.80);
            log?.Invoke("Verifying map generator runtime checksum…");
            var actualSha = await ComputeSha256Async(zipPart, ct).ConfigureAwait(false);
            if (!string.Equals(actualSha, spec.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                log?.Invoke($"Runtime checksum mismatch: expected {spec.Sha256}, got {actualSha}.");
                throw new MapGeneratorRuntimeException(ChecksumMismatchMessage);
            }

            ct.ThrowIfCancellationRequested();
            onProgress?.Invoke("Unpacking map generator runtime…", 0.85);
            log?.Invoke("Unpacking map generator runtime…");
            ExtractAndValidate(zipPart, stagingDir, spec, ct);

            // Atomic move into place: replace any stale partial target folder cleanly.
            if (Directory.Exists(versionDir))
                Directory.Delete(versionDir, recursive: true);
            Directory.Move(stagingDir, versionDir);

            CleanupOldVersions(rootFolder, spec.Version, log);
            log?.Invoke($"Map generator runtime {spec.Version} (Python {spec.PythonVersion}) ready.");
            onProgress?.Invoke("Map generator runtime ready", 1.0);
            return py;
        }
        catch (OperationCanceledException) { throw; }
        catch (MapGeneratorRuntimeException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            log?.Invoke("Runtime unpack failed: " + ex.Message);
            throw new MapGeneratorRuntimeException(UnpackFailedMessage, ex);
        }
        finally
        {
            TryDeleteFile(zipPart);
            TryDeleteDirectory(stagingDir);
        }
    }

    /// <summary>Deletes any older runtime version folders (and leftover staging/download debris) under <paramref name="rootFolder"/>.</summary>
    public static int CleanupOldVersions(string rootFolder, string keepVersion, Action<string>? log = null)
    {
        if (!Directory.Exists(rootFolder)) return 0;
        int removed = 0;
        foreach (var dir in Directory.GetDirectories(rootFolder))
        {
            var name = Path.GetFileName(dir);
            if (string.Equals(name, keepVersion, StringComparison.OrdinalIgnoreCase)) continue;
            if (TryDeleteDirectory(dir))
            {
                removed++;
                log?.Invoke($"Removed old map generator runtime '{name}'.");
            }
        }
        foreach (var file in Directory.GetFiles(rootFolder, ".download-*.part"))
            TryDeleteFile(file);
        return removed;
    }

    internal static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
        var hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    internal static void ExtractAndValidate(string zipPath, string stagingDir, MapGeneratorRuntimeSpec spec, CancellationToken ct)
    {
        if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true);
        Directory.CreateDirectory(stagingDir);
        var root = Path.GetFullPath(stagingDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        using var zip = ZipFile.OpenRead(zipPath);
        if (zip.Entries.Count == 0)
            throw new MapGeneratorRuntimeException(UnpackFailedMessage);
        if (zip.Entries.Count > MaxEntries)
            throw new MapGeneratorRuntimeException(UnpackFailedMessage);

        long total = 0;
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var rel = UpdatePackage.SafeRelative(entry.FullName)
                ?? throw new MapGeneratorRuntimeException(UnpackFailedMessage);
            bool isDir = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
            if (isDir) continue;
            total += entry.Length;
            if (entry.Length < 0 || total > MaxUnpackedBytes)
                throw new MapGeneratorRuntimeException(UnpackFailedMessage);

            var dest = Path.GetFullPath(Path.Combine(stagingDir, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new MapGeneratorRuntimeException(UnpackFailedMessage);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);

            using var src = entry.Open();
            using var dst = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
            var buf = new byte[1 << 16];
            long written = 0;
            int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0)
            {
                written += n;
                if (written > entry.Length)
                    throw new MapGeneratorRuntimeException(UnpackFailedMessage);
                dst.Write(buf, 0, n);
            }
        }

        if (!File.Exists(RuntimePython(stagingDir)) || ReadInstalledVersion(stagingDir) != spec.Version)
            throw new MapGeneratorRuntimeException(UnpackFailedMessage);
    }

    private static async Task DownloadAsync(
        MapGeneratorRuntimeSpec spec,
        string destPart,
        Action<long, long>? onProgress,
        Action<string>? log,
        CancellationToken ct,
        HttpMessageHandler? handler,
        Uri? testOrigin)
    {
        if (!Uri.TryCreate(spec.DownloadUrl, UriKind.Absolute, out var uri)
            || !UpdatePackage.IsAllowedDownload(uri, testOrigin, firstHop: true))
        {
            log?.Invoke($"Refusing to download runtime from disallowed URL: {spec.DownloadUrl}");
            throw new MapGeneratorRuntimeException(DownloadFailedMessage);
        }

        var effectiveHandler = handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
        };
        using var http = new HttpClient(effectiveHandler, disposeHandler: handler == null)
        {
            Timeout = TimeSpan.FromMinutes(15),
        };

        try
        {
            for (int hop = 0; ; hop++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                req.Headers.UserAgent.Add(new ProductInfoHeaderValue("TarkovPriceOverlay", UpdateChecker.CurrentVersion.ToString()));
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
                using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                int code = (int)resp.StatusCode;
                if (code is 301 or 302 or 303 or 307 or 308)
                {
                    if (hop >= 5)
                    {
                        log?.Invoke("Too many redirects while downloading runtime.");
                        throw new MapGeneratorRuntimeException(DownloadFailedMessage);
                    }
                    var loc = resp.Headers.Location;
                    if (loc == null)
                    {
                        log?.Invoke("Redirect response had no Location header.");
                        throw new MapGeneratorRuntimeException(DownloadFailedMessage);
                    }
                    var next = loc.IsAbsoluteUri ? loc : new Uri(uri, loc);
                    if (!UpdatePackage.IsAllowedDownload(next, testOrigin, firstHop: false))
                    {
                        log?.Invoke($"Runtime download redirected to disallowed host: {next.GetLeftPart(UriPartial.Authority)}");
                        throw new MapGeneratorRuntimeException(DownloadFailedMessage);
                    }
                    uri = next;
                    continue;
                }

                if (!resp.IsSuccessStatusCode)
                {
                    log?.Invoke($"Runtime download failed with HTTP {code}.");
                    throw new MapGeneratorRuntimeException(DownloadFailedMessage);
                }

                long total = resp.Content.Headers.ContentLength ?? spec.ExpectedBytes;
                if (total > MaxDownloadBytes)
                {
                    log?.Invoke($"Runtime download exceeds size limit ({total} bytes).");
                    throw new MapGeneratorRuntimeException(DownloadFailedMessage);
                }

                await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var dst = new FileStream(destPart, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
                var buf = new byte[1 << 16];
                long got = 0;
                int n;
                var last = Stopwatch.StartNew();
                while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    got += n;
                    if (got > MaxDownloadBytes)
                    {
                        log?.Invoke("Runtime download exceeded size limit while streaming.");
                        throw new MapGeneratorRuntimeException(DownloadFailedMessage);
                    }
                    await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    if (last.ElapsedMilliseconds >= 100)
                    {
                        onProgress?.Invoke(got, total);
                        last.Restart();
                    }
                }
                onProgress?.Invoke(got, total);
                return;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            log?.Invoke("Runtime download timed out.");
            throw new MapGeneratorRuntimeException(DownloadFailedMessage);
        }
        catch (HttpRequestException ex)
        {
            log?.Invoke($"Runtime download network error: {ex.Message}");
            throw new MapGeneratorRuntimeException(DownloadFailedMessage, ex);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return false;
    }
}
