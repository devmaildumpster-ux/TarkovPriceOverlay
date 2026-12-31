namespace TarkovOverlay.Core.Settings;

/// <summary>
/// First-run walkthrough: when it opens by itself.
/// A fresh install has no settings.json before the app starts. An existing user updating from an earlier version
/// already has one, so the tour never interrupts them; they can open it from Settings › Troubleshooting › Help.
/// </summary>
public static class WalkthroughPolicy
{
    /// <param name="settingsFileExistedAtStartup">settings.json existed before this launch loaded (and possibly saved) settings.</param>
    public static bool ShouldAutoShow(bool settingsFileExistedAtStartup, AppSettings settings) =>
        !settingsFileExistedAtStartup && !settings.WalkthroughSeen && !settings.HideWalkthroughOnLaunch;

    /// <summary>Called when the walkthrough closes for any reason (Finish, Skip, or the X).</summary>
    public static void RecordClosed(AppSettings settings, bool dontShowOnLaunch)
    {
        settings.WalkthroughSeen = true;
        settings.HideWalkthroughOnLaunch = dontShowOnLaunch;
    }
}
