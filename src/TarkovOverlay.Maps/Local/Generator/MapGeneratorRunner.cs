using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace TarkovOverlay.Maps.Local.Generator;

public enum MapRunState { Queued, Extracting, Rendering, Done, Failed, Canceled }

/// <summary>Progress snapshot for the generator window.</summary>
public sealed record MapGeneratorUpdate(
    string Phase, string MapId, int MapIndex, int MapCount, double StepFraction, string StepText, string OverallText, string? EtaText = null);

public sealed record MapGeneratorResult(bool Completed, bool Canceled, IReadOnlyDictionary<string, MapRunState> Maps, string? Error);

/// <summary>
/// Runs the bundled Python generator for the selected maps, one after another: set up a private Python
/// environment, extract each map from the installed game files, render its tiles, optionally delete the cache.
/// </summary>
public sealed class MapGeneratorRunner
{
    public static readonly string[] GameProcessNames = { "EscapeFromTarkov", "EscapeFromTarkov_BE", "BEService", "BEService_x64" };

    private readonly MapGeneratorOptions _o;
    private Process? _current;
    private readonly object _gate = new();

    public MapGeneratorRunner(MapGeneratorOptions options) => _o = options;

    /// <summary>Progress updates (raised on a background thread).</summary>
    public event Action<MapGeneratorUpdate>? Progress;
    /// <summary>Every output line of the child processes, plus runner messages.</summary>
    public event Action<string>? Log;
    /// <summary>A map's state changed.</summary>
    public event Action<string, MapRunState>? MapStateChanged;
    /// <summary>A map finished successfully and its tiles are on disk (the overlay can reload it).</summary>
    public event Action<string>? MapCompleted;

    /// <summary>Names of running Tarkov / BattlEye processes (empty when the game is closed).</summary>
    public static IReadOnlyList<string> RunningGameProcesses()
    {
        var found = new List<string>();
        foreach (var name in GameProcessNames)
        {
            try
            {
                var ps = Process.GetProcessesByName(name);
                if (ps.Length > 0 && !found.Contains(name)) found.Add(name);
                foreach (var p in ps) p.Dispose();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        }
        return found;
    }

    public const string GameRunningMessage = "Escape from Tarkov is running. Close the game (and its BattlEye service) before generating maps, so the generator does not compete with the game for GPU memory.";

    /// <summary>Locates the bundled generator scripts next to the app (mapgen folder), or null.</summary>
    public static string? FindToolsFolder(string? baseDir = null)
    {
        baseDir ??= AppContext.BaseDirectory;
        foreach (var c in new[] { Path.Combine(baseDir, "mapgen"), Path.Combine(baseDir, "tools", "mapgen") })
            if (File.Exists(Path.Combine(c, "extract_map.py")) && File.Exists(Path.Combine(c, "render_map.py"))) return c;
        return null;
    }

    private bool _tempCreated;

    public async Task<MapGeneratorResult> RunAsync(CancellationToken ct)
    {
        try { return await RunCoreAsync(ct).ConfigureAwait(false); }
        finally
        {
            if (_tempCreated)
            {
                _tempCreated = false;
                await CleanTempAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task CleanTempAsync()
    {
        var temp = _o.TempFolder;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (Directory.Exists(temp))
                {
                    if (attempt > 0 && (File.GetAttributes(temp) & FileAttributes.ReparsePoint) == 0)
                    {
                        var opts = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
                        foreach (var f in Directory.EnumerateFiles(temp, "*", opts))
                            if ((File.GetAttributes(f) & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, FileAttributes.Normal);
                    }
                    Directory.Delete(temp, recursive: true);
                }
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 4)
                {
                    Log?.Invoke("Could not delete the temporary files folder: " + ex.Message);
                    return;
                }
                await Task.Delay(200).ConfigureAwait(false);
            }
        }
    }

    internal void ConfigureEnvironment(ProcessStartInfo psi)
    {
        var temp = Path.GetFullPath(_o.TempFolder);
        Directory.CreateDirectory(temp);
        var pip = Path.Combine(temp, "pip-cache");
        Directory.CreateDirectory(pip);
        psi.Environment["TEMP"] = temp;
        psi.Environment["TMP"] = temp;
        psi.Environment["TMPDIR"] = temp;
        psi.Environment["PIP_CACHE_DIR"] = pip;
        psi.Environment["XDG_CACHE_HOME"] = Path.Combine(temp, "cache");
        psi.Environment["PYTHONPYCACHEPREFIX"] = Path.Combine(temp, "pycache");
    }

    private async Task<MapGeneratorResult> RunCoreAsync(CancellationToken ct)
    {
        var states = new Dictionary<string, MapRunState>();
        _states = states;
        var maps = MapGeneratorCommandBuilder.NormalizeSelection(_o.Maps);
        foreach (var m in maps) states[m] = MapRunState.Queued;
        _mapErrors.Clear();
        try
        {
            if (maps.Count == 0) return new MapGeneratorResult(false, false, states, "No maps selected.");
            if (TarkovInstallDetector.ResolveDataFolder(_o.EftDataFolder) is not { } data)
                return new MapGeneratorResult(false, false, states, "EscapeFromTarkov_Data was not found. Pick your Escape from Tarkov install folder.");
            _o.EftDataFolder = data;
            if (string.IsNullOrWhiteSpace(_o.OutputFolder)) return new MapGeneratorResult(false, false, states, "Choose an output folder.");
            if (!File.Exists(MapGeneratorCommandBuilder.ExtractScript(_o)) || !File.Exists(MapGeneratorCommandBuilder.RenderScript(_o)))
                return new MapGeneratorResult(false, false, states, "The bundled map generator files (mapgen folder) are missing. Reinstall or update the overlay.");
            if (RunningGameProcesses().Count > 0) return new MapGeneratorResult(false, false, states, GameRunningMessage);

            _o.OutputFolder = Path.GetFullPath(_o.OutputFolder);
            Directory.CreateDirectory(_o.OutputFolder);
            _tempCreated = true;
            Directory.CreateDirectory(_o.TempFolder);
            var pyEnv = await SetupPythonAsync(maps.Count, ct).ConfigureAwait(false);
            if (pyEnv == null) return new MapGeneratorResult(false, false, states, "Python 3.10 or newer was not found. Install Python from python.org (tick \"Add python.exe to PATH\") and try again.");

            var failed = false;
            for (var i = 0; i < maps.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var map = maps[i];
                if (RunningGameProcesses().Count > 0)
                {
                    Log?.Invoke(GameRunningMessage);
                    for (var j = i; j < maps.Count; j++) SetState(states, maps[j], MapRunState.Canceled);
                    return new MapGeneratorResult(false, false, states, GameRunningMessage);
                }
                var ok = await RunMapAsync(pyEnv.Value.Python, pyEnv.Value.Isolated, map, i, maps.Count, ct).ConfigureAwait(false);
                if (!ok) failed = true;
            }
            return new MapGeneratorResult(!failed, false, states, failed ? FailureSummary(maps, states, _mapErrors) : null);
        }
        catch (OperationCanceledException)
        {
            foreach (var m in maps) if (states[m] is MapRunState.Queued or MapRunState.Extracting or MapRunState.Rendering) SetState(states, m, MapRunState.Canceled);
            Log?.Invoke("Canceled.");
            return new MapGeneratorResult(false, true, states, "Canceled.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or MapGeneratorRuntimeException or System.ComponentModel.Win32Exception)
        {
            Log?.Invoke("Generator error: " + ex.Message);
            return new MapGeneratorResult(false, false, states, ex.Message);
        }
    }

    private void SetState(Dictionary<string, MapRunState> states, string map, MapRunState s)
    {
        states[map] = s;
        MapStateChanged?.Invoke(map, s);
    }

    private async Task<bool> RunMapAsync(string python, bool isolated, string map, int index, int count, CancellationToken ct)
    {
        var name = MapGeneratorCatalog.Find(map)?.DisplayName ?? map;
        var cache = MapGeneratorCommandBuilder.CacheDir(_o, map);
        var output = MapGeneratorCommandBuilder.MapOutputDir(_o, map);
        Directory.CreateDirectory(cache);
        Directory.CreateDirectory(output);
        var states = _states!;
        try
        {
            var haveCache = _o.ReuseExistingCache && File.Exists(Path.Combine(cache, "scene.json"));
            if (haveCache && CacheLacksMaterialShaders(Path.Combine(cache, "scene.json")))
            {
                Log?.Invoke($"[{name}] Existing extraction cache predates shader-based decal rendering; extracting again.");
                haveCache = false;
            }
            if (haveCache) Log?.Invoke($"[{name}] Reusing existing extraction cache.");
            else
            {
                SetState(states, map, MapRunState.Extracting);
                Report("extract", map, index, count, 0, $"Extracting {name}…");
                Log?.Invoke($"[{name}] Extracting game files…");
                var (code, errLines) = await RunProcessAsync(MapGeneratorCommandBuilder.Extract(python, _o, map, isolated), map, index, count, ct).ConfigureAwait(false);
                if (code != 0 || !File.Exists(Path.Combine(cache, "scene.json")))
                {
                    Log?.Invoke($"[{name}] Extraction failed (exit code {code}).");
                    RecordError(map, errLines, code, "extraction");
                    SetState(states, map, MapRunState.Failed);
                    return false;
                }
            }

            SetState(states, map, MapRunState.Rendering);
            Report("render", map, index, count, 0, $"Rendering {name}…");
            Log?.Invoke($"[{name}] Rendering…");
            var manifest = Path.Combine(output, $"{map}_tiles.json");
            var before = File.Exists(manifest) ? File.GetLastWriteTimeUtc(manifest) : DateTime.MinValue;
            var (rc, renderErr) = await RunProcessAsync(MapGeneratorCommandBuilder.Render(python, _o, map, isolated), map, index, count, ct).ConfigureAwait(false);
            // A manifest left over from an earlier run must not count as success.
            var fresh = File.Exists(manifest) && File.GetLastWriteTimeUtc(manifest) > before;
            if (rc != 0 || !fresh)
            {
                Log?.Invoke($"[{name}] Rendering failed (exit code {rc}).");
                RecordError(map, renderErr, rc, "rendering");
                SetState(states, map, MapRunState.Failed);
                return false;
            }
            if (_o.CleanCacheAfterEachMap)
            {
                PreserveTerrain(cache, output, name);
                DeleteCache(cache, name);
            }
            SetState(states, map, MapRunState.Done);
            Log?.Invoke($"[{name}] Done.");
            MapCompleted?.Invoke(map);
            Report("done", map, index, count, 1, $"{name} done");
            return true;
        }
        catch (OperationCanceledException)
        {
            SetState(states, map, MapRunState.Canceled);
            throw;
        }
    }

    private Dictionary<string, MapRunState>? _states;
    private readonly Dictionary<string, string> _mapErrors = new();

    /// <summary>Short, path-trimmed reason for each map that failed in the last run (map id -> error line).</summary>
    public IReadOnlyDictionary<string, string> MapErrors => _mapErrors;

    private void PreserveTerrain(string cache, string output, string name)
    {
        try
        {
            var copied = PreserveTerrainFiles(cache, output);
            if (copied > 0) Log?.Invoke($"[{name}] Saved terrain height data ({copied} file{(copied == 1 ? "" : "s")}) for automatic floor switching.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Log?.Invoke($"[{name}] Could not preserve terrain height data: {ex.Message}");
        }
    }

    internal static bool CacheLacksMaterialShaders(string scenePath)
    {
        try
        {
            using var stream = File.OpenRead(scenePath);
            using var doc = System.Text.Json.JsonDocument.Parse(stream);
            var root = doc.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object) return false;
            if (root.TryGetProperty("has_material_shaders", out var flag) &&
                flag.ValueKind == System.Text.Json.JsonValueKind.True) return false;
            return root.TryGetProperty("materials", out var materials) &&
                   materials.ValueKind == System.Text.Json.JsonValueKind.Array &&
                   materials.GetArrayLength() > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Copies scene.json and terrain height arrays from the temporary extraction cache into &lt;mapOutDir&gt;/terrain/
    /// so terrain-relative automatic floor switching keeps working after the large 3D cache is deleted.
    /// Returns the number of terrain height files copied (0 for indoor maps without terrain).
    /// </summary>
    internal static int PreserveTerrainFiles(string cacheDir, string mapOutputDir)
    {
        var scenePath = Path.Combine(cacheDir, "scene.json");
        if (!File.Exists(scenePath)) return 0;
        var heightFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.GetFiles(cacheDir, "terrain_*_h.npy"))
            heightFiles.Add(Path.GetFileName(f));
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(LocalMapDiscovery.ReadJson(scenePath));
            if (doc.RootElement.TryGetProperty("terrains", out var ts) && ts.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var t in ts.EnumerateArray())
                    if (t.TryGetProperty("height_npy", out var hn) && hn.ValueKind == System.Text.Json.JsonValueKind.String && hn.GetString() is { Length: > 0 } hname)
                        if (File.Exists(LocalMapDiscovery.ChildFile(cacheDir, hname)))
                            heightFiles.Add(hname);
        }
        catch (Exception ex) when (LocalMapDiscovery.IsFileError(ex)) { }
        if (heightFiles.Count == 0) return 0;
        var terrainDir = Path.Combine(mapOutputDir, "terrain");
        Directory.CreateDirectory(terrainDir);
        File.Copy(scenePath, Path.Combine(terrainDir, "scene.json"), overwrite: true);
        int count = 0;
        foreach (var name in heightFiles)
        {
            var src = Path.Combine(cacheDir, name);
            if (!File.Exists(src)) continue;
            File.Copy(src, Path.Combine(terrainDir, name), overwrite: true);
            count++;
        }
        return count;
    }

    private void DeleteCache(string cache, string name)
    {
        try
        {
            if (Directory.Exists(cache)) Directory.Delete(cache, recursive: true);
            Log?.Invoke($"[{name}] Deleted temporary 3D cache.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log?.Invoke($"[{name}] Could not delete the temporary cache: {ex.Message}");
        }
    }

    private void Report(string phase, string map, int index, int count, double step, string text, string? etaText = null)
    {
        var name = MapGeneratorCatalog.Find(map)?.DisplayName ?? map;
        var overall = count == 0 ? 0 : (index + Math.Clamp(step, 0, 1)) / count;
        var label = map.Length == 0 ? text : $"Map {index + 1} of {count} — {name} ({overall * 100:0}%)";
        Progress?.Invoke(new MapGeneratorUpdate(phase, map, index, count, Math.Clamp(step, 0, 1), text, label, etaText));
    }

    // Weight of each phase inside one map, used for the per-map step fraction shown overall.
    private static double MapFraction(string phase, double f) => phase switch
    {
        "extract" => 0.02 + 0.23 * f,
        "save" => 0.25 + 0.05 * f,
        "load" => 0.30 + 0.02 * f,
        "render" => 0.32 + 0.06 * f,
        "floors" => 0.38 + 0.07 * f,
        "overview" => 0.45,
        "tiles" => 0.45 + 0.55 * f,
        "done" => 1,
        _ => 0,
    };

    private void RecordError(string map, IReadOnlyList<string> stderr, int code, string step)
    {
        var reason = MapGeneratorErrors.LastMeaningfulError(stderr)
            ?? (code != 0 ? $"{step} stopped with exit code {code}" : $"{step} finished without writing its output");
        _mapErrors[map] = reason;
    }

    /// <summary>Summary shown when one or more maps failed, naming each map and its error.</summary>
    internal static string FailureSummary(IEnumerable<string> maps, IReadOnlyDictionary<string, MapRunState> states, IReadOnlyDictionary<string, string> errors)
    {
        var parts = new List<string>();
        foreach (var m in maps)
        {
            if (!states.TryGetValue(m, out var st) || st != MapRunState.Failed) continue;
            var name = MapGeneratorCatalog.Find(m)?.DisplayName ?? m;
            parts.Add(errors.TryGetValue(m, out var e) && e.Length > 0 ? $"{name}: {e}" : name);
        }
        return parts.Count == 0 ? "Some maps failed. See the log for details." : "Failed: " + string.Join("; ", parts);
    }

    private async Task<(int Code, List<string> Stderr)> RunProcessAsync(MapGeneratorCommand cmd, string map, int index, int count, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(cmd.FileName)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            WorkingDirectory = _o.ToolsFolder, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in cmd.Arguments) psi.ArgumentList.Add(a);
        psi.Environment["PYTHONUNBUFFERED"] = "1";
        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        ConfigureEnvironment(psi);
        using var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var name = MapGeneratorCatalog.Find(map)?.DisplayName ?? map;
        var stderr = new List<string>();
        var tileClock = new Stopwatch();
        int tileBaseDone = -1;
        void OnLine(string? line)
        {
            if (line == null) return;
            var prog = MapGeneratorProgressParser.Parse(line);
            if (prog != null)
            {
                string? eta = ExtractEta(prog.Detail);
                if (prog.Phase == "tiles")
                {
                    if (!tileClock.IsRunning) { tileClock.Start(); tileBaseDone = prog.Done; }
                    else if (eta == null && prog.Total > prog.Done)
                    {
                        eta = ComputeFallbackEta(prog.Done - tileBaseDone, prog.Total - prog.Done, tileClock.Elapsed.TotalSeconds);
                    }
                }
                else if (tileClock.IsRunning)
                {
                    tileClock.Reset();
                    tileBaseDone = -1;
                }
                var text = StepText(prog, name, eta);
                Report(prog.Phase, map, index, count, MapFraction(prog.Phase, prog.Fraction), text, eta);
                return;
            }
            Log?.Invoke(line);
        }
        p.OutputDataReceived += (_, e) => OnLine(e.Data);
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (stderr) stderr.Add(e.Data); OnLine(e.Data); };
        p.Start();
        lock (_gate) _current = p;
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try
        {
            using (ct.Register(() => KillTree(p)))
                await p.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            p.WaitForExit();
            ct.ThrowIfCancellationRequested();
            lock (stderr) return (p.ExitCode, new List<string>(stderr));
        }
        finally
        {
            lock (_gate) if (_current == p) _current = null;
        }
    }

    internal static string? ExtractEta(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail)) return null;
        var open = detail.LastIndexOf('(');
        var close = detail.LastIndexOf(')');
        if (open < 0 || close <= open) return null;
        var inside = detail.Substring(open + 1, close - open - 1).Trim();
        return inside.Contains("left", StringComparison.OrdinalIgnoreCase) || inside.Contains("tiles/s", StringComparison.OrdinalIgnoreCase)
            ? inside : null;
    }

    internal static string? ComputeFallbackEta(int processed, int remaining, double elapsedSeconds)
    {
        if (processed < 8 || remaining <= 0 || elapsedSeconds < 1.0) return null;
        var rate = processed / elapsedSeconds;
        if (rate <= 0.01) return null;
        var sec = (int)Math.Round(remaining / rate);
        string eta = sec < 60 ? $"{sec}s"
            : sec < 3600 ? $"{sec / 60}m {sec % 60:00}s"
            : $"{sec / 3600}h {(sec % 3600) / 60:00}m";
        return $"{rate:0.0} tiles/s, ~{eta} left";
    }

    internal static string StepText(MapGeneratorProgress p, string mapName, string? eta = null) => p.Phase switch
    {
        "extract" => $"Extracting scenes: {p.Done} / {p.Total}",
        "save" => $"Saving extracted cache: {p.Done} / {p.Total}",
        "tiles" => $"Rendering {(p.Detail.Contains(':') ? PrettyLayer(p.Detail.Split(':')[0]) : "tiles")} tiles: {p.Done:N0} / {p.Total:N0}" + (string.IsNullOrEmpty(eta) ? "" : $" ({eta})"),
        "floors" => p.Detail.Length > 0 ? Capitalize(p.Detail) + $" ({p.Done} / {p.Total})" : $"Rendering floor layers: {p.Done} / {p.Total}",
        _ => p.Detail.Length > 0 ? Capitalize(p.Detail) : MapGeneratorProgressParser.PhaseLabel(p.Phase),
    };

    private static string PrettyLayer(string lid)
    {
        lid = lid.Trim();
        if (lid == "surface") return "surface";
        return lid;
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);

    private static void KillTree(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or AggregateException) { }
    }

    /// <summary>Kills the active child process tree (used by Cancel).</summary>
    public void CancelActiveProcess()
    {
        lock (_gate) if (_current != null) KillTree(_current);
    }

    // ---- Python environment ---------------------------------------------------------------------

    internal async Task<(string Python, bool Isolated)?> SetupPythonAsync(int mapCount, CancellationToken ct)
    {
        // Prefer the self-contained bundled runtime on Windows (or whenever a test supplies a RuntimeSpec).
        if (OperatingSystem.IsWindows() || _o.RuntimeSpec != null)
        {
            var spec = _o.RuntimeSpec ?? MapGeneratorRuntime.DefaultSpec;
            var rtRoot = _o.EffectiveRuntimeRootFolder;
            Report("setup", "", 0, mapCount, 0, "Checking map generator runtime…");
            try
            {
                var rtPy = await MapGeneratorRuntime.EnsureAsync(
                    spec,
                    rtRoot,
                    (text, frac) => Report("setup", "", 0, mapCount, frac, text),
                    line => Log?.Invoke(line),
                    ct,
                    _o.RuntimeHttpHandler,
                    _o.RuntimeTestOrigin).ConfigureAwait(false);

                if (await CheckImportsAsync(rtPy, isolated: true, ct).ConfigureAwait(false))
                {
                    Log?.Invoke("Bundled map generator runtime ready.");
                    Report("setup", "", 0, mapCount, 1, "Map generator runtime ready");
                    return (rtPy, true);
                }

                Log?.Invoke("Bundled map generator runtime failed its package check.");
                throw new MapGeneratorRuntimeException(MapGeneratorRuntime.UnpackFailedMessage);
            }
            catch (OperationCanceledException) { throw; }
            catch (MapGeneratorRuntimeException ex)
            {
                // Fall back to an already-working legacy venv if one exists; never try to pip-install from scratch.
                var fallback = await TryExistingVenvAsync(ct).ConfigureAwait(false);
                if (fallback != null)
                {
                    Log?.Invoke($"Could not use bundled runtime ({ex.Message}); falling back to existing local Python environment.");
                    Report("setup", "", 0, mapCount, 1, "Python environment ready");
                    return (fallback, false);
                }
                throw;
            }
        }

        return await SetupLegacyVenvAsync(mapCount, ct).ConfigureAwait(false);
    }

    internal async Task<string?> TryExistingVenvAsync(CancellationToken ct)
    {
        var venv = _o.VenvFolder;
        var venvPy = VenvPython(venv);
        if (!File.Exists(venvPy)) return null;
        return await CheckImportsAsync(venvPy, isolated: false, ct).ConfigureAwait(false) ? venvPy : null;
    }

    private async Task<(string Python, bool Isolated)?> SetupLegacyVenvAsync(int mapCount, CancellationToken ct)
    {
        Report("setup", "", 0, mapCount, 0, "Looking for Python 3…");
        var venv = ChooseVenvFolder();
        var venvPy = VenvPython(venv);
        var stamp = Path.Combine(venv, ".requirements.sha256");
        var req = MapGeneratorCommandBuilder.RequirementsFile(_o);
        var hash = File.Exists(req) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(req))) : "";
        if (File.Exists(venvPy) && File.Exists(stamp) && (await File.ReadAllTextAsync(stamp, ct).ConfigureAwait(false)).Trim() == hash &&
            await CheckImportsAsync(venvPy, isolated: false, ct).ConfigureAwait(false))
        {
            Log?.Invoke("Python environment ready.");
            Report("setup", "", 0, mapCount, 1, "Python environment ready");
            return (venvPy, false);
        }

        if (!File.Exists(venvPy))
        {
            var basePy = await FindPythonAsync(ct).ConfigureAwait(false);
            if (basePy == null) return null;
            Log?.Invoke($"Creating Python environment in {venv}…");
            Report("setup", "", 0, mapCount, 0.1, "Creating Python environment…");
            Directory.CreateDirectory(Path.GetDirectoryName(venv)!);
            var code = await RunSetupAsync(basePy.Value.File, basePy.Value.Prefix.Append("-m").Append("venv").Append(venv).ToList(), ct).ConfigureAwait(false);
            if (code != 0 || !File.Exists(venvPy))
            {
                Log?.Invoke($"Could not create the Python environment (exit code {code}).");
                return null;
            }
        }
        Log?.Invoke("Installing Python packages (first run only, needs internet)…");
        Report("setup", "", 0, mapCount, 0.3, "Installing Python packages…");
        await RunSetupAsync(venvPy, new[] { "-m", "pip", "install", "--upgrade", "pip" }, ct).ConfigureAwait(false);
        var ic = await RunSetupAsync(venvPy, new[] { "-m", "pip", "install", "-r", req }, ct).ConfigureAwait(false);
        if (ic != 0 || !await CheckImportsAsync(venvPy, isolated: false, ct).ConfigureAwait(false))
        {
            Log?.Invoke($"Installing the generator's Python packages failed (exit code {ic}).");
            throw new InvalidOperationException("Installing the generator's Python packages failed. Check your internet connection and the log.");
        }
        await File.WriteAllTextAsync(stamp, hash, ct).ConfigureAwait(false);
        Report("setup", "", 0, mapCount, 1, "Python environment ready");
        return (venvPy, false);
    }

    internal string ChooseVenvFolder()
    {
        var preferred = _o.VenvFolder;
        try
        {
            Directory.CreateDirectory(_o.OutputFolder);
            var probe = Path.Combine(_o.OutputFolder, ".mapgen-write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return preferred;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException("The output folder is not writable. Choose another output folder. " + ex.Message, ex);
        }
    }

    public static string VenvPython(string venv) =>
        OperatingSystem.IsWindows() ? Path.Combine(venv, "Scripts", "python.exe") : Path.Combine(venv, "bin", "python");

    private async Task<(string File, string[] Prefix)?> FindPythonAsync(CancellationToken ct)
    {
        var candidates = OperatingSystem.IsWindows()
            ? new[] { ("py", new[] { "-3" }), ("python", Array.Empty<string>()), ("python3", Array.Empty<string>()) }
            : new[] { ("python3", Array.Empty<string>()), ("python", Array.Empty<string>()) };
        foreach (var (file, prefix) in candidates)
        {
            try
            {
                var args = prefix.Append("-c").Append("import sys; print(sys.version_info[0], sys.version_info[1])").ToList();
                var (code, output) = await CaptureAsync(file, args, ct).ConfigureAwait(false);
                var parts = output.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (code == 0 && parts.Length >= 2 && int.TryParse(parts[0], out var major) && int.TryParse(parts[1], out var minor) && major == 3 && minor >= 10)
                {
                    Log?.Invoke($"Found Python {major}.{minor} ({file}).");
                    return (file, prefix);
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        }
        return null;
    }

    private async Task<bool> CheckImportsAsync(string python, bool isolated, CancellationToken ct)
    {
        if (_o.ImportChecker != null)
            return await _o.ImportChecker(python, isolated, ct).ConfigureAwait(false);
        try
        {
            var args = isolated
                ? new[] { "-I", "-c", "import UnityPy, moderngl, numpy, PIL, scipy, texture2ddecoder" }
                : new[] { "-c", "import UnityPy, moderngl, numpy, PIL, scipy, texture2ddecoder" };
            var (code, _) = await CaptureAsync(python, args, ct).ConfigureAwait(false);
            return code == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    private async Task<(int Code, string Output)> CaptureAsync(string file, IReadOnlyList<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["PYLAUNCHER_ALLOW_INSTALL"] = "0";
        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        ConfigureEnvironment(psi);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start " + file);
        lock (_gate) _current = p;
        try
        {
            var outTask = p.StandardOutput.ReadToEndAsync(ct);
            var errTask = p.StandardError.ReadToEndAsync(ct);
            using (ct.Register(() => KillTree(p)))
                await p.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return (p.ExitCode, await outTask.ConfigureAwait(false) + await errTask.ConfigureAwait(false));
        }
        finally { lock (_gate) if (_current == p) _current = null; }
    }

    private async Task<int> RunSetupAsync(string file, IReadOnlyList<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["PYTHONUNBUFFERED"] = "1";
        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PIP_DISABLE_PIP_VERSION_CHECK"] = "1";
        ConfigureEnvironment(psi);
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) Log?.Invoke(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) Log?.Invoke(e.Data); };
        p.Start();
        lock (_gate) _current = p;
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try
        {
            using (ct.Register(() => KillTree(p)))
                await p.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            p.WaitForExit();
            ct.ThrowIfCancellationRequested();
            return p.ExitCode;
        }
        finally { lock (_gate) if (_current == p) _current = null; }
    }
}

/// <summary>Picks the error to show for a failed generator script from its stderr.</summary>
public static class MapGeneratorErrors
{
    private static readonly System.Text.RegularExpressions.Regex ExceptionLine =
        new(@"^(?<type>[A-Za-z_][\w.]*(?:Error|Exception|Exit|Interrupt))\s*:\s*(?<msg>.*)$", System.Text.RegularExpressions.RegexOptions.Compiled);
    // Windows drive paths, UNC paths and POSIX paths: keep only the last component.
    private static readonly System.Text.RegularExpressions.Regex PathLike =
        new(@"(?:[A-Za-z]:[\\/]|\\\\|(?<![\w.])/(?=[\w.~-]+/))[^\s'""<>|]*[\\/](?<last>[^\s'\\""<>|/]*)", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// The last Python exception line (e.g. "OSError: [Errno 24] Too many open files"), otherwise the last
    /// meaningful stderr line; null when stderr has nothing useful. Paths are shortened to file names.
    /// </summary>
    public static string? LastMeaningfulError(IEnumerable<string> stderrLines)
    {
        string? lastException = null, lastOther = null;
        foreach (var raw in stderrLines)
        {
            var line = (raw ?? "").Trim();
            if (line.Length == 0 || line.StartsWith("@@PROGRESS|", StringComparison.Ordinal)) continue;
            if (line.StartsWith("Traceback (most recent call last)", StringComparison.Ordinal)
                || line.StartsWith("During handling of the above exception", StringComparison.Ordinal)
                || line.StartsWith("The above exception was the direct cause", StringComparison.Ordinal)
                || line.StartsWith("File \"", StringComparison.Ordinal)
                || line.All(c => c is '^' or '~' or ' '))
                continue;
            if (ExceptionLine.IsMatch(line)) lastException = line;
            else lastOther = line;
        }
        var chosen = lastException ?? lastOther;
        if (chosen == null) return null;
        chosen = ShortenPaths(chosen);
        const int max = 200;
        if (chosen.Length > max) chosen = chosen.Substring(0, max - 1) + "…";
        return chosen;
    }

    /// <summary>Replaces directory paths with their final file or folder name.</summary>
    public static string ShortenPaths(string text) =>
        PathLike.Replace(text, m => m.Groups["last"].Value.Length > 0 ? m.Groups["last"].Value : "…");
}
