using TarkovOverlay.Core.Catalog;
using TarkovOverlay.Core.Detection;
using TarkovOverlay.Core.Geometry;
using TarkovOverlay.Core.Matching;
using TarkovOverlay.Tests.Fixtures;
using Xunit;

namespace TarkovOverlay.Tests;

/// <summary>
/// 1.7.1: overlay.log showed "auto lookup …: error: The calling thread must be STA, because many UI components require this."
/// LookupController resumed on a thread-pool thread after <c>IconVisualTiebreaker.ApplyAsync(...).ConfigureAwait(false)</c>
/// (the icon download hops threads) and then built the WPF card there. These tests pin the premise (ApplyAsync can leave the
/// caller's context) and guard the App source so the lookup flow can never resume off the UI thread again.
/// </summary>
public class LookupThreadingTests
{
    private sealed class SlowIcons : IItemIconSource
    {
        public async Task<RgbImage?> GetAsync(CatalogItem item, CancellationToken ct = default)
        {
            await Task.Delay(30, ct).ConfigureAwait(false); // a real download: continues on a pool thread
            var img = new RgbImage(16, 16); img.Fill(new PixelRect(0, 0, 16, 16), 90, 120, 60);
            return img;
        }
    }

    /// <summary>A "UI thread": one dedicated thread running posted callbacks, like a WPF dispatcher.</summary>
    private sealed class UiContext : SynchronizationContext, IDisposable
    {
        private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback, object?)> _q = new();
        public Thread Thread { get; }
        public UiContext() { Thread = new Thread(() => { SetSynchronizationContext(this); foreach (var (cb, st) in _q.GetConsumingEnumerable()) cb(st); }) { IsBackground = true }; Thread.Start(); }
        public override void Post(SendOrPostCallback d, object? state) => _q.Add((d, state));
        public Task<T> Run<T>(Func<Task<T>> f)
        {
            var tcs = new TaskCompletionSource<T>();
            Post(async _ => { try { tcs.SetResult(await f()); } catch (Exception e) { tcs.SetException(e); } }, null);
            return tcs.Task;
        }
        public void Dispose() => _q.CompleteAdding();
    }

    private static async Task<(bool OnUi, MatchResult R)> Flow(UiContext ui, bool configureAwaitFalse)
    {
        var pool = LiveCatalog.RegularContext.Items.Match("Safe").Items;
        Assert.True(pool.Count > 1);
        var current = new MatchResult(MatchKind.Several, pool, "Safe");
        var cellIcon = new RgbImage(16, 16); cellIcon.Fill(new PixelRect(0, 0, 16, 16), 90, 120, 60);
        return await ui.Run(async () =>
        {
            var t = IconVisualTiebreaker.ApplyAsync(current, null, new SlowIcons(), true, cellIcon);
            var r = configureAwaitFalse ? await t.ConfigureAwait(false) : await t;
            return (Thread.CurrentThread == ui.Thread, r);
        });
    }

    [Fact]
    public async Task ApplyAsync_resumes_on_the_callers_thread_unless_ConfigureAwait_false_is_used()
    {
        using var ui = new UiContext();
        var plain = await Flow(ui, false);
        Assert.True(plain.OnUi, "a plain await must resume on the UI thread (where the WPF card can be built)");
        var bad = await Flow(ui, true);
        Assert.False(bad.OnUi, "ConfigureAwait(false) after ApplyAsync leaves the UI thread: this is the v1.7.0 STA bug");
    }

    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "TarkovPriceOverlay.sln")) && !Directory.Exists(Path.Combine(dir.FullName, "src", "TarkovOverlay.App"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray());
    }

    [Fact]
    public void LookupController_never_resumes_off_the_UI_thread_and_marshals_card_display()
    {
        var src = File.ReadAllText(RepoFile("src", "TarkovOverlay.App", "Services", "LookupController.cs"));
        var code = string.Join('\n', src.Split('\n').Where(l => !l.TrimStart().StartsWith("//")));
        Assert.DoesNotContain("ConfigureAwait(false)", code); // anything after it may run on a pool thread; ShowCard builds WPF elements
        Assert.Contains("_ui.CheckAccess()", code);           // Show() marshals to the dispatcher as a backstop
    }
}

/// <summary>Source guard: MapPanel must route manual picks and auto-switches through MapFollowPolicy.</summary>
public class MapPanelFollowWiringTests
{
    [Fact]
    public void MapPanel_pins_manual_picks_and_gates_both_auto_switches()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "TarkovOverlay.App"))) dir = dir.Parent;
        var src = File.ReadAllText(Path.Combine(dir!.FullName, "src", "TarkovOverlay.App", "Map", "MapPanel.cs"));
        Assert.Contains("_follow.UserPicked(", src);
        Assert.Contains("_follow.ShouldFollowFix(", src);
        Assert.Contains("_follow.ShouldFollowRaid(", src);
    }
}
