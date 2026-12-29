using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using TarkovOverlay.Core.Updates;
using TarkovOverlay.Maps.Local.Generator;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

public sealed class MapGeneratorRuntimeTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "tpo-rt-test-" + Guid.NewGuid().ToString("N"));
    private static readonly Uri TestOrigin = new("http://127.0.0.1:18765/");

    public MapGeneratorRuntimeTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        try { if (Directory.Exists(_tmp)) Directory.Delete(_tmp, recursive: true); } catch { }
    }

    private static (byte[] ZipBytes, string Sha256) MakeRuntimeZip(string version, bool includePython = true, bool includeTraversal = false)
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (includePython)
            {
                var py = z.CreateEntry("python.exe");
                using var w = new StreamWriter(py.Open(), Encoding.UTF8);
                w.Write("fake-python-" + version);
            }
            var meta = z.CreateEntry("runtime.json");
            using (var w = new StreamWriter(meta.Open(), Encoding.UTF8))
                w.Write($"{{\"runtimeVersion\":\"{version}\",\"pythonVersion\":\"3.12.10\"}}");
            var pkg = z.CreateEntry("Lib/site-packages/marker.txt");
            using (var w = new StreamWriter(pkg.Open(), Encoding.UTF8))
                w.Write("ok");
            if (includeTraversal)
            {
                var bad = z.CreateEntry("../escape.txt");
                using var w = new StreamWriter(bad.Open(), Encoding.UTF8);
                w.Write("nope");
            }
        }
        var bytes = ms.ToArray();
        var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        return (bytes, sha);
    }

    private static MapGeneratorRuntimeSpec MakeSpec(string version, string sha, long len, string? url = null) => new(
        Version: version,
        PythonVersion: "3.12.10",
        AssetName: $"TarkovPriceOverlay-mapgen-runtime-win-x64-{version}.zip",
        DownloadUrl: url ?? $"http://127.0.0.1:18765/TarkovPriceOverlay-mapgen-runtime-win-x64-{version}.zip",
        Sha256: sha,
        ExpectedBytes: len);

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _fn;
        public int Calls { get; private set; }
        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) => _fn = fn;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(_fn(request));
        }
    }

    [Fact]
    public void DefaultSpec_UsesAllowedGitHubReleaseUrlAndValidSha()
    {
        var spec = MapGeneratorRuntime.DefaultSpec;
        Assert.Equal("v1", spec.Version);
        Assert.True(Uri.TryCreate(spec.DownloadUrl, UriKind.Absolute, out var uri));
        Assert.True(UpdatePackage.IsAllowedDownload(uri!, testOrigin: null, firstHop: true));
        Assert.True(ReleaseInfo.IsSha256Hex(spec.Sha256));
        Assert.True(spec.ExpectedBytes > 0);
    }

    [Fact]
    public async Task EnsureAsync_DownloadsVerifiesUnpacksAndPrunesOldVersions()
    {
        var root = Path.Combine(_tmp, "rt");
        var oldDir = Path.Combine(root, "v0");
        Directory.CreateDirectory(oldDir);
        File.WriteAllText(Path.Combine(oldDir, "python.exe"), "old");

        var (zipBytes, sha) = MakeRuntimeZip("v1");
        var spec = MakeSpec("v1", sha, zipBytes.Length);
        using var handler = new StubHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith(".zip"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var progressTexts = new List<string>();
        var py = await MapGeneratorRuntime.EnsureAsync(
            spec, root, (text, _) => progressTexts.Add(text), _ => { }, CancellationToken.None, handler, TestOrigin);

        Assert.Equal(Path.Combine(root, "v1", "python.exe"), py);
        Assert.True(File.Exists(py));
        Assert.True(MapGeneratorRuntime.IsInstalled(root, spec));
        Assert.False(Directory.Exists(oldDir));
        Assert.Contains(progressTexts, t => t.Contains("Downloading map generator runtime", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, handler.Calls);

        // Second call reuses installed runtime without downloading again.
        var py2 = await MapGeneratorRuntime.EnsureAsync(
            spec, root, null, null, CancellationToken.None, handler, TestOrigin);
        Assert.Equal(py, py2);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task EnsureAsync_RejectsHashMismatchAndLeavesNoPartialInstall()
    {
        var root = Path.Combine(_tmp, "rt-bad-sha");
        var (zipBytes, _) = MakeRuntimeZip("v1");
        var wrongSha = new string('0', 64);
        var spec = MakeSpec("v1", wrongSha, zipBytes.Length);
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) });

        var ex = await Assert.ThrowsAsync<MapGeneratorRuntimeException>(() =>
            MapGeneratorRuntime.EnsureAsync(spec, root, null, null, CancellationToken.None, handler, TestOrigin));

        Assert.Equal(MapGeneratorRuntime.ChecksumMismatchMessage, ex.Message);
        Assert.False(MapGeneratorRuntime.IsInstalled(root, spec));
        Assert.False(Directory.Exists(Path.Combine(root, "v1")));
        Assert.Empty(Directory.GetFiles(root, ".download-*.part"));
    }

    [Fact]
    public async Task EnsureAsync_RejectsPathTraversalInZip()
    {
        var root = Path.Combine(_tmp, "rt-traversal");
        var (zipBytes, sha) = MakeRuntimeZip("v1", includePython: true, includeTraversal: true);
        var spec = MakeSpec("v1", sha, zipBytes.Length);
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) });

        var ex = await Assert.ThrowsAsync<MapGeneratorRuntimeException>(() =>
            MapGeneratorRuntime.EnsureAsync(spec, root, null, null, CancellationToken.None, handler, TestOrigin));

        Assert.Equal(MapGeneratorRuntime.UnpackFailedMessage, ex.Message);
        Assert.False(File.Exists(Path.Combine(_tmp, "escape.txt")));
        Assert.False(Directory.Exists(Path.Combine(root, "v1")));
    }

    [Fact]
    public async Task EnsureAsync_RejectsDisallowedUrl()
    {
        var root = Path.Combine(_tmp, "rt-bad-url");
        var spec = MakeSpec("v1", new string('a', 64), 100, url: "https://evil.example.com/runtime.zip");

        var ex = await Assert.ThrowsAsync<MapGeneratorRuntimeException>(() =>
            MapGeneratorRuntime.EnsureAsync(spec, root, null, null, CancellationToken.None));

        Assert.Equal(MapGeneratorRuntime.DownloadFailedMessage, ex.Message);
    }

    [Fact]
    public async Task EnsureAsync_OfflineFailureReturnsPlainMessage()
    {
        var root = Path.Combine(_tmp, "rt-offline");
        var spec = MakeSpec("v1", new string('a', 64), 100);
        using var handler = new StubHandler(_ => throw new HttpRequestException("No such host is known."));

        var ex = await Assert.ThrowsAsync<MapGeneratorRuntimeException>(() =>
            MapGeneratorRuntime.EnsureAsync(spec, root, null, null, CancellationToken.None, handler, TestOrigin));

        Assert.Equal(MapGeneratorRuntime.DownloadFailedMessage, ex.Message);
    }

    [Fact]
    public async Task SetupPythonAsync_PrefersBundledRuntimeAndUsesIsolatedMode()
    {
        var root = Path.Combine(_tmp, "rt-prefer");
        var (zipBytes, sha) = MakeRuntimeZip("v1");
        var spec = MakeSpec("v1", sha, zipBytes.Length);
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) });

        var o = new MapGeneratorOptions
        {
            OutputFolder = Path.Combine(_tmp, "out"),
            RuntimeRootFolder = root,
            RuntimeSpec = spec,
            RuntimeHttpHandler = handler,
            RuntimeTestOrigin = TestOrigin,
            ImportChecker = (_, _, _) => Task.FromResult(true),
        };
        var runner = new MapGeneratorRunner(o);

        var env = await runner.SetupPythonAsync(1, CancellationToken.None);

        Assert.NotNull(env);
        Assert.Equal(Path.Combine(root, "v1", "python.exe"), env!.Value.Python);
        Assert.True(env.Value.Isolated);
    }

    [Fact]
    public async Task SetupPythonAsync_FallsBackOnlyToExistingWorkingVenv()
    {
        var outDir = Path.Combine(_tmp, "out-fb");
        var venvPy = MapGeneratorRunner.VenvPython(Path.Combine(outDir, ".mapgen-venv"));
        Directory.CreateDirectory(Path.GetDirectoryName(venvPy)!);
        File.WriteAllText(venvPy, "fake-venv");

        var spec = MakeSpec("v1", new string('a', 64), 100);
        using var failHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

        // 1. Working existing venv -> falls back cleanly.
        var oWorking = new MapGeneratorOptions
        {
            OutputFolder = outDir,
            RuntimeRootFolder = Path.Combine(_tmp, "rt-fail-1"),
            RuntimeSpec = spec,
            RuntimeHttpHandler = failHandler,
            RuntimeTestOrigin = TestOrigin,
            ImportChecker = (py, _, _) => Task.FromResult(py == venvPy),
        };
        var env = await new MapGeneratorRunner(oWorking).SetupPythonAsync(1, CancellationToken.None);
        Assert.NotNull(env);
        Assert.Equal(venvPy, env!.Value.Python);
        Assert.False(env.Value.Isolated);

        // 2. Broken existing venv (imports fail) -> throws plain runtime error, does NOT use broken venv.
        var oBroken = new MapGeneratorOptions
        {
            OutputFolder = outDir,
            RuntimeRootFolder = Path.Combine(_tmp, "rt-fail-2"),
            RuntimeSpec = spec,
            RuntimeHttpHandler = failHandler,
            RuntimeTestOrigin = TestOrigin,
            ImportChecker = (_, _, _) => Task.FromResult(false),
        };
        var ex1 = await Assert.ThrowsAsync<MapGeneratorRuntimeException>(() =>
            new MapGeneratorRunner(oBroken).SetupPythonAsync(1, CancellationToken.None));
        Assert.Equal(MapGeneratorRuntime.DownloadFailedMessage, ex1.Message);

        // 3. No venv at all -> throws plain runtime error.
        var oNone = new MapGeneratorOptions
        {
            OutputFolder = Path.Combine(_tmp, "out-empty"),
            RuntimeRootFolder = Path.Combine(_tmp, "rt-fail-3"),
            RuntimeSpec = spec,
            RuntimeHttpHandler = failHandler,
            RuntimeTestOrigin = TestOrigin,
            ImportChecker = (_, _, _) => Task.FromResult(true),
        };
        var ex2 = await Assert.ThrowsAsync<MapGeneratorRuntimeException>(() =>
            new MapGeneratorRunner(oNone).SetupPythonAsync(1, CancellationToken.None));
        Assert.Equal(MapGeneratorRuntime.DownloadFailedMessage, ex2.Message);
    }

    [Fact]
    public void CommandBuilder_AddsIsolatedFlagOnlyForBundledRuntime()
    {
        var o = new MapGeneratorOptions
        {
            EftDataFolder = "/eft",
            OutputFolder = "/out",
            ToolsFolder = "/tools",
        };
        var extBundled = MapGeneratorCommandBuilder.Extract("python.exe", o, "factory", isolated: true);
        var extVenv = MapGeneratorCommandBuilder.Extract("python.exe", o, "factory", isolated: false);
        Assert.Equal("-I", extBundled.Arguments[0]);
        Assert.Equal("-u", extBundled.Arguments[1]);
        Assert.Equal("-u", extVenv.Arguments[0]);

        var renBundled = MapGeneratorCommandBuilder.Render("python.exe", o, "factory", isolated: true);
        var renVenv = MapGeneratorCommandBuilder.Render("python.exe", o, "factory", isolated: false);
        Assert.Equal("-I", renBundled.Arguments[0]);
        Assert.Equal("-u", renBundled.Arguments[1]);
        Assert.Equal("-u", renVenv.Arguments[0]);
    }
}
