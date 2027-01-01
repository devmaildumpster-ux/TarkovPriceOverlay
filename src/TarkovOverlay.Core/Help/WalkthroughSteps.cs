namespace TarkovOverlay.Core.Help;

/// <summary>Where a walkthrough step's "Take me there" button goes.</summary>
public enum WalkthroughTarget
{
    None,
    Controls,
    SettingsOverlay,
    SettingsMap,
    SettingsTroubleshooting,
    MapTab,
    Quests,
    Squad,
}

/// <param name="UiLabels">Labels, headings and settings names the step talks about. A test checks each still exists in the app's UI source.</param>
/// <param name="Hotkeys">Default shortcut chords the step mentions. A test checks each is still a default.</param>
public sealed record WalkthroughStep(string Title, string Body, WalkthroughTarget Target, string? TargetLabel, string? HighlightText)
{
    public IReadOnlyList<string> UiLabels { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Hotkeys { get; init; } = Array.Empty<string>();
}

/// <summary>The first-run walkthrough pages. Labels and default keys match the app's own UI.</summary>
public static class WalkthroughSteps
{
    public static IReadOnlyList<WalkthroughStep> All { get; } = new[]
    {
        new WalkthroughStep("Welcome",
            "This short tour shows the parts of the overlay you are most likely to want to look at or change.\n\n" +
            "Use Next and Back to move through it, or Skip to close it. Take me there opens the real screen for a step and outlines the control it talks about.\n\n" +
            "You can open this tour again any time from Settings › Troubleshooting › Help › Show walkthrough.",
            WalkthroughTarget.None, null, null)
        {
            UiLabels = new[] { "Show walkthrough", "Troubleshooting", "Help" },
        },

        new WalkthroughStep("Price checks and hotkeys",
            "Hover an item in Tarkov until its name tooltip appears: the price card shows by itself.\n\n" +
            "The price shortcut is ` (backtick). If another app already uses it, the overlay falls back to Ctrl+` and then Ctrl+Shift+F8. " +
            "With a card showing, the same key expands or collapses it.\n\n" +
            "Other default shortcuts:\n" +
            "• Alt+`  search\n" +
            "• Ctrl+Alt+W  wiki\n" +
            "• Ctrl+Alt+D  tarkov.dev\n" +
            "• Ctrl+Alt+M  map Satellite ↔ Vector\n" +
            "• Ctrl+Alt+A  ammo chart\n\n" +
            "The Controls button at the top of the app lists every key with your current shortcuts.",
            WalkthroughTarget.Controls, "Open Controls & hotkeys", "Controls")
        {
            UiLabels = new[] { "Controls" },
            Hotkeys = new[] { "`", "Ctrl+`", "Ctrl+Shift+F8", "Alt+`", "Ctrl+Alt+W", "Ctrl+Alt+D", "Ctrl+Alt+M", "Ctrl+Alt+A" },
        },

        new WalkthroughStep("Overlay position and appearance",
            "Settings › Overlay & Card holds the price card options: Size (1×, 2×, 3×), Always show the full list, " +
            "Hide the card when the mouse moves, Card opacity, and Show the card automatically when an item's name tooltip appears.\n\n" +
            "The Shortcut section on the same page turns the price shortcut on or off. Move and resize the main window as you like; its position is remembered.",
            WalkthroughTarget.SettingsOverlay, "Open Overlay & Card", "Price card")
        {
            UiLabels = new[] { "Overlay & Card", "Price card", "Size", "Always show the full list", "Hide the card when the mouse moves", "Card opacity", "Show the card automatically when an item's name tooltip appears", "Shortcut" },
        },

        new WalkthroughStep("The map panel",
            "The Map tab shows the 2D map. Pick the map from the drop-down at the top left, and the floor from the floor box next to it.\n\n" +
            "Layers ▾ turns layers on and off, including Exits, quests and Static key spawns. Layers ▾ also has Loot finder, which marks where an item can spawn. " +
            "Auto-follow switches to the raid's map when Tarkov loads one.\n\n" +
            "Your position comes from in-raid screenshots: press Tarkov's screenshot key (PrtScn by default). " +
            "The options are under Settings › Map & Screenshots › Position screenshots.",
            WalkthroughTarget.MapTab, "Open the Map tab", "Layers ▾")
        {
            UiLabels = new[] { "Map", "Layers ▾", "Exits", "Static key spawns", "Loot finder", "Auto-follow", "Position screenshots", "Map & Screenshots" },
            Hotkeys = new[] { "PrtScn" },
        },

        new WalkthroughStep("Generating HD maps",
            "Settings › Map & Screenshots › Generate HD Maps… builds detailed local maps on this PC from your own Escape from Tarkov install.\n\n" +
            "Keep Tarkov closed while generating. The first run downloads the map generator runtime (about 64 MB); nothing else is downloaded.\n\n" +
            "Use locally rendered maps when available decides whether the map panel uses them.",
            WalkthroughTarget.SettingsMap, "Open Map & Screenshots", "Generate HD Maps…")
        {
            UiLabels = new[] { "Map & Screenshots", "Generate HD Maps…", "Use locally rendered maps when available" },
        },

        new WalkthroughStep("Quests and TarkovTracker",
            "The Quests tab opens the quest tracker. Mark quests done or active, and pick the ones shown on the map.\n\n" +
            "If you already use TarkovTracker, open Optional: TarkovTracker sync at the bottom of the Quests window and paste a token with the \"Get progression\" permission. " +
            "The sync is read-only and the token stays on this PC. The built-in tracker works without it.",
            WalkthroughTarget.Quests, "Open Quests", null)
        {
            UiLabels = new[] { "Quests", "Optional: TarkovTracker sync" },
        },

        new WalkthroughStep("Squad: join or host",
            "On the Map tab, the Squad button opens squad location sharing.\n\n" +
            "Join a squad: paste an invite from a friend or a LootDesk host.\n" +
            "Host a squad: run the squad server from this overlay and send each squadmate a one-time pairing invite. " +
            "Squadmates then show on your map.",
            WalkthroughTarget.Squad, "Open Squad", "Squad")
        {
            UiLabels = new[] { "Squad", "Join a squad", "Host a squad" },
        },

        new WalkthroughStep("PvP / PvE game mode",
            "Settings › Overlay & Card › Game mode picks Regular PvP, PvE or Seasonal PvP. Prices, cards, tracked requirements and the map's data use this mode.\n\n" +
            "Auto-detect PvP / PvE from Tarkov's logs is on by default, so the app follows the mode Tarkov reports.",
            WalkthroughTarget.SettingsOverlay, "Open Game mode", "Game mode")
        {
            UiLabels = new[] { "Overlay & Card", "Game mode", "Regular PvP", "PvE", "Seasonal PvP", "Auto-detect PvP / PvE from Tarkov's logs" },
        },

        new WalkthroughStep("Update channel: Stable or Beta",
            "Settings › Troubleshooting › Updates has Release channel.\n\n" +
            "Stable (main) follows the latest normal release. Beta (prereleases) also offers prereleases so you can try new features first.\n\n" +
            "Check for updates on launch only looks for a release; nothing downloads until you press Update now.",
            WalkthroughTarget.SettingsTroubleshooting, "Open Troubleshooting", "Release channel")
        {
            UiLabels = new[] { "Troubleshooting", "Updates", "Release channel", "Stable (main)", "Beta (prereleases)", "Check for updates on launch", "Update now" },
        },

        new WalkthroughStep("Settings and Troubleshooting",
            "The Settings tab opens the settings window, with Overlay & Card, Map & Screenshots and Troubleshooting.\n\n" +
            "Troubleshooting shows price data, updates, Tarkov's monitor, text reading (OCR), a test card and the log. " +
            "New log entries are scrubbed of personal folders, usernames, IP addresses and secrets, but check a log before sharing it. " +
            "Controls & hotkeys… is at the bottom of the settings window.\n\n" +
            "That's the tour. Open it again from Settings › Troubleshooting › Help › Show walkthrough.",
            WalkthroughTarget.SettingsTroubleshooting, "Open Troubleshooting", "Troubleshooting")
        {
            UiLabels = new[] { "Settings", "Overlay & Card", "Map & Screenshots", "Troubleshooting", "Controls & hotkeys…", "Show walkthrough", "Help" },
        },
    };
}
