using TarkovOverlay.Core;
using TarkovOverlay.Core.Help;
using TarkovOverlay.Core.Settings;
using Xunit;

namespace TarkovOverlay.Tests;

public class WalkthroughTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tpo-walkthrough-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void FreshInstall_NoSettingsFile_AutoShows()
    {
        var paths = new AppPaths(_root);
        Assert.False(File.Exists(paths.SettingsFile));
        Assert.True(WalkthroughPolicy.ShouldAutoShow(File.Exists(paths.SettingsFile), new SettingsStore(paths).Load()));
    }

    [Fact]
    public void ExistingUser_WithSettingsFromEarlierVersion_DoesNotAutoShow()
    {
        var paths = new AppPaths(_root);
        Directory.CreateDirectory(_root);
        File.WriteAllText(paths.SettingsFile, "{ \"ShownControlsHelp\": true }");
        var existed = File.Exists(paths.SettingsFile);
        var s = new SettingsStore(paths).Load();
        Assert.True(existed);
        Assert.False(s.WalkthroughSeen);
        Assert.False(WalkthroughPolicy.ShouldAutoShow(existed, s));
    }

    [Fact]
    public void AfterClosing_DoesNotAutoShowOnNextFreshStart()
    {
        var s = new AppSettings();
        WalkthroughPolicy.RecordClosed(s, dontShowOnLaunch: false);
        Assert.True(s.WalkthroughSeen);
        Assert.False(s.HideWalkthroughOnLaunch);
        Assert.False(WalkthroughPolicy.ShouldAutoShow(false, s));
    }

    [Fact]
    public void DontShowOnLaunch_IsPersisted_AndRoundTrips()
    {
        var paths = new AppPaths(_root);
        var store = new SettingsStore(paths);
        var s = store.Load();
        Assert.False(s.HideWalkthroughOnLaunch);
        WalkthroughPolicy.RecordClosed(s, dontShowOnLaunch: true);
        store.Save(s);

        var again = new SettingsStore(paths).Load();
        Assert.True(again.HideWalkthroughOnLaunch);
        Assert.True(again.WalkthroughSeen);
        Assert.False(WalkthroughPolicy.ShouldAutoShow(false, again));

        again.HideWalkthroughOnLaunch = false;
        store.Save(again);
        Assert.False(new SettingsStore(paths).Load().HideWalkthroughOnLaunch);
    }

    [Fact]
    public void DontShowChecked_BlocksAutoShow_EvenOnFreshInstall()
    {
        var s = new AppSettings { HideWalkthroughOnLaunch = true };
        Assert.False(WalkthroughPolicy.ShouldAutoShow(false, s));
    }

    [Fact]
    public void Steps_CoverTheImportantFeatures_WithNavigation()
    {
        var steps = WalkthroughSteps.All;
        Assert.Equal(10, steps.Count);
        foreach (var title in new[] { "Price checks and hotkeys", "Overlay position and appearance", "The map panel",
                     "Generating HD maps", "Quests and TarkovTracker", "Squad: join or host", "PvP / PvE game mode",
                     "Update channel: Stable or Beta", "Settings and Troubleshooting" })
            Assert.Contains(steps, s => s.Title == title);
        Assert.All(steps.Skip(1), s => Assert.NotEqual(WalkthroughTarget.None, s.Target));
        Assert.Contains("Ctrl+Alt+M", steps[1].Body);
        Assert.Contains("Alt+`", steps[1].Body);
        Assert.Contains("Show walkthrough", steps[^1].Body);
    }
}
