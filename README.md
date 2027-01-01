<div align="center">

# Tarkov Raid Companion

**Everything you need for the raid, in one overlay.**

A free, open-source in-raid companion for Escape from Tarkov on Windows. Follow your position across detailed maps and floors, find loot and keys, track quests and extracts, and check what an item is worth without leaving the game.

[**Download for Windows**](https://github.com/devmaildumpster-ux/TarkovPriceOverlay/releases/latest) · [Install](#install--quick-start) · [Features](#feature-tour) · [Hotkeys](#settings--hotkeys) · [Changelog](CHANGELOG.md)

</div>

The companion switches to your raid's map automatically and updates your position whenever you take a screenshot in Tarkov. It works out of the box with standard maps, and you can optionally generate detailed HD maps from your own game install. Downloads and the executable are currently named `TarkovPriceOverlay`.

## Highlights

<p align="center">
  <img src="docs/images/interchange-floors.jpg" alt="Interchange mall map with store names and loot markers, shown on one floor" width="760">
</p>

<p align="center"><em>Interchange mall, shown in the 1.9.2 beta: names for the current floor, with loot on other floors dimmed and marked with arrows.</em></p>

| Feature | What it does |
|---|---|
| **Maps that follow your raid** | Automatic map and floor switching, your position and facing, extracts, transits, bosses, and snipers. |
| **Loot finder and keys** | Search for an item to see where it can spawn. Show fixed key spawns, locked doors, containers, and documents. |
| **Quests, hideout, and ammo** | Track quest and hideout progress without an account, with objective markers and location pictures. Compare every round in a caliber. |
| **Compass and squad** | An in-game compass points toward extracts and objectives. Optionally share your position with your squad. |
| **Item and price cards** | Hover an item to see whether you need it, its stats, and its flea and trader value. |

<table>
  <tr>
    <td align="center" width="65%"><img src="docs/images/labyrinth-helper.jpg" alt="Labyrinth escape helper with numbered map markers and steps"><br><em>Step-by-step escape helper for The Labyrinth</em></td>
    <td align="center" width="35%"><img src="docs/images/item-card.png" alt="Hover card showing an item's active quest and prices" width="250"><br><em>Item card with quest needs and prices (sample data)</em></td>
  </tr>
</table>

## Install & quick start

1. Download `TarkovPriceOverlay-win-x64.zip` from the [latest release](https://github.com/devmaildumpster-ux/TarkovPriceOverlay/releases/latest) and extract it to a folder you can write to, such as `C:\Tools`.
2. Run `TarkovPriceOverlay\self-contained\TarkovPriceOverlay.exe`. It includes everything it needs. If Windows SmartScreen warns you because the app is unsigned, click **More info → Run anyway**.
3. In Tarkov, set **Settings › Graphics › Screen mode** to **Borderless** or **Windowed**.
4. Enter a raid. The **MAP** tab switches to your map automatically. Press Tarkov's screenshot key (**PrtScn** by default) to show where you are.
5. Hover an item until its name tooltip appears to see its item card.

The game folder is usually detected automatically. If it isn't, set it in **SETTINGS › Map & Screenshots**. To catch the tracker up on existing quests, open **QUESTS** and use **Import from game logs**.

### Requirements

- Windows 10 (1809 or newer) or Windows 11, 64-bit.
- Tarkov in Borderless or Windowed mode for overlays drawn over the game.
- **English OCR language pack** for Windows, recommended for reading item names. Without it, the app uses its bundled Tesseract engine, which is slower and less accurate. To add the pack, run this in an administrator PowerShell: `Add-WindowsCapability -Online -Name "Language.OCR~~~en-US~0.0.1.0"`
- [Microsoft Visual C++ 2015–2022 Redistributable (x64)](https://aka.ms/vs/17/release/vc_redist.x64.exe), used by Tesseract.
- The smaller `framework-dependent` folder is an alternative if you already have the [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0).
- Optional: a graphics card and free disk space if you want to [generate HD maps](#generate-your-own-hd-maps).

## Feature tour

### Maps, position, and extracts

- **Auto-follow:** reads Tarkov's log files to open the map of your raid, and distinguishes PMC from Scav and PvP, PvE, and Seasonal modes.
- **Your position:** each Tarkov screenshot records your position and facing in its file name. The app places an arrow on the map and switches to the matching floor. You can also choose a map or floor yourself.
- **Map styles:** switch between Satellite and Vector maps, or use your own [locally generated HD maps](#generate-your-own-hd-maps). Drag to pan, scroll to zoom, and double-click to fit the map.
- **Extracts and transits:** color-coded PMC, Scav, shared, and co-op extracts, plus transits to other maps. Hover an extract to see its requirements, such as a fee, an item, a switch, or a flare.
- **Exit-list reader (experimental, off by default):** double-tap **O** in a raid and the app reads the exit list on screen, then fades and crosses out extracts that aren't available in that raid.
- **Danger zones:** optional layers show bosses, Raiders, Rogues, other hostile groups, and AI snipers, with spawn chances and timing when known.
- **Second monitor:** **Pop out** moves the map into its own window, which remembers its monitor and size. Press **F11** there for fullscreen.

### Loot finder, keys, and documents

- **Loot finder:** search for an item by name to mark the places where it can spawn. Marks show loose loot, the doors opened by a searched key, or containers such as jackets and safes. If the current map has none, the app lists other maps that do. Loose loot marks are possible spawns, not guarantees.
- **Static keys and keycards:** a dedicated layer marks fixed key and keycard spawn locations on every map.
- **Locked doors:** show locked doors and hover one to see the key it needs and nearby loot and containers. Item cards for keys also list the maps and locks they open and the quests that need them.
- **Documents:** the **Docs** layer shows possible Battle Pass document spawns, with location pictures where available.

**In the 1.9.2 beta:** on local HD maps, store and location names appear only on the floor you're viewing. All loot spots remain visible: bright on your floor, dimmed with an up or down arrow on other floors. Zoom in to reveal more names. This works with maps you've already generated.

<p align="center">
  <img src="docs/images/factory-floor-switching.gif" alt="Animation switching between three Factory floors with floor-aware markers" width="760"><br>
  <em>Switching Factory floors in the 1.9.2 beta</em>
</p>

### Quests and hideout

- Quest progress updates automatically from Tarkov's logs as you start, complete, or fail quests. No account is required, and progress is stored separately for each game mode.
- Active quests are selected on the map automatically and removed when completed. You can pick other quests manually or browse every available quest on the map.
- Hover a quest marker for its objective and location pictures from the Tarkov Wiki.
- The **Hideout** tracker records the station levels you've built, so item cards stop reminding you about completed upgrades.
- Track outstanding item needs, including how many must be found in raid. Items still needed for Kappa are marked with a **KAPPA** badge.
- Optional read-only sync with [TarkovTracker](https://tarkovtracker.org) is available if you enter a token.

### Compass and squad

<img src="docs/images/compass.png" alt="In-game compass showing an extract, a quest objective, and squadmates" width="900">

<sub>Compass preview with sample data.</sub>

Taking a screenshot shows a temporary compass at the top of the game. It points to the **nearest extract** and your **primary quest objective**, and turns as you turn. Right-click a quest marker to make it your primary objective. The compass fades after 8 seconds by default, and both its duration and live tracking can be changed in Settings.

With optional **Squad** sharing, you can join a compatible squad host using an invite they send you — or host your own squad directly from the overlay (in the 1.9.2 beta), create single-use pairing invites, and manage paired members. Each screenshot shares your position over TLS, and squadmates on the same map appear on your map and compass, with distance and whether they are above or below you. Paired clients reconnect automatically if the connection drops.

### Labyrinth helper

In The Labyrinth, the app detects your starting room from your screenshot, or you can choose one yourself. **Labyrinth Escape** lists the steps out of that room in order and marks the matching keys, tools, switches, doors, and hazards on the map.

### Items, prices, and ammo

- **Hover cards:** rest the mouse on an item to open a click-through card. It puts active quest and hideout needs first, then shows useful stats for ammo, keys, medicine, food, armor, and headsets.
- **Prices:** flea price, flea price after the listing fee, best trader payout, cheapest place to buy, and value per inventory slot. Stacks show the value of the whole stack when the count can be read. At a trader, the card also shows that trader's offer.
- **Price history:** a 7-day price chart and 48-hour trend, with prices kept separate for PvP, PvE, and Seasonal play.
- **Search in game:** press **Alt + backtick** to open a search bar over Tarkov without going to the main window.
- **Ammo chart:** compare every round of a caliber by penetration against armor classes 1–6, damage, other stats, and price.
- **More details:** expand a card for all quests, crafts, barters, and hideout uses; pop out a floating card; or open the item on the Tarkov Wiki or tarkov.dev. You can also read an item from a saved screenshot.

If a name can't be read reliably, the app shows possible matches instead of guessing. Prices refresh every 20 minutes and are cached, so the app keeps working with clearly labeled older data when you're offline.

See the [detailed user reference](docs/user-reference.md) for more on reading cards, exit colors, and screenshot handling.

## Generate your own HD maps

The built-in generator is optional. It reads your own Escape from Tarkov install and renders detailed top-down maps on your PC, with separate interior and underground floors. If you skip this step, the app continues to use the standard tarkov.dev maps.

**Close Escape from Tarkov before generating, and keep it closed until the generator finishes.** The generator won't start while the game or its BattlEye service is running, so the two don't compete for graphics memory.

1. Close Tarkov.
2. Open **SETTINGS › Map & Screenshots › Local rendered maps › Generate HD Maps…**.
3. Check the game folder and choose where to save the maps. By default, they're saved on the drive where Tarkov is installed.
4. Choose **High**, **Balanced**, or **Fast**, then select all maps, only the missing ones, or individual maps.
5. Click **Generate selected**.

- **Supported maps (14):** Customs, Interchange, Woods, Shoreline, Reserve, Lighthouse, Streets of Tarkov, Ground Zero, Factory, Labs, Terminal, Icebreaker, End of the Line, and The Labyrinth.
- **How long it takes:** time varies with your PC, the map, and the quality setting. Even large maps should take minutes. Balanced and Fast render more quickly than High. The generator shows live progress and an estimate of the time remaining. Starting with a single map is a good way to see how long it takes on your PC.
- **First run:** the generator downloads a runtime of about 64 MB from GitHub, verifies it, and reuses it afterward. You don't need to install Python.
- **Disk space:** the generator creates a temporary cache while it works. By default, it deletes that cache after each map, which saves about 10 GB. Lower quality settings use less disk space and render faster.
- **Cancel and resume:** you can cancel at any time. Start the same map again with the same folder and settings to pick up where it left off.
- **Switching back:** untick **Use locally rendered maps when available** to return to the standard maps. Older generated maps still work, and the app tells you if regenerating would improve them.

## Settings & hotkeys

Open **SETTINGS** to change options. Every change is applied and saved immediately.

| Tab | What's there |
|---|---|
| **Overlay & Card** | Game mode, shortcuts, auto-read behavior, card size and opacity, which card fields to show, and quest and hideout filters. |
| **Map & Screenshots** | Game and screenshot folders, automatic map and floor switching, local HD maps, compass, exit-list reader, and screenshot cleanup. |
| **Troubleshooting** | Data refresh, text recognition status, test card, logs, version, and updates. |

Every shortcut can be changed or cleared. The **Controls** button in the app shows your current keys, and `CONTROLS.txt` ships with the same default list.

| Common control | Default |
|---|---|
| Update your position and floor | **PrtScn** (Tarkov's screenshot key) |
| Switch Satellite / Vector map | **Ctrl+Alt+M** |
| Show, expand, or collapse an item card | Rest the mouse on an item, or press the **backtick** key |
| Search for an item in game | **Alt + backtick** |
| Open the ammo chart | **Ctrl+Alt+A** |
| Open the last item on the Wiki / tarkov.dev | **Ctrl+Alt+W** / **Ctrl+Alt+D** |

<details>
<summary><strong>Full list of default controls</strong></summary>

<!-- controls:start -->

**Price cards (in game)**

| Control | What it does |
|---|---|
| Rest the mouse on an item | Auto-read on hover (on by default): when Tarkov's name tooltip appears (after 350 ms), the price card shows by itself. |
| `` ` (backtick) `` | Price shortcut: hover an item until its name tooltip shows, then press it for the price card next to the mouse. |
| Same key again | With a card showing (mouse still): expand / collapse the full list of quests, crafts, barters and hideout needs. |
| `` Ctrl+` / Ctrl+Shift+F8 `` | Used as the price shortcut instead of the backtick if another app already has it (the top bar shows which one you got). |
| Move the mouse | Hides the card (past 6 px). It also hides after 7 s (15 s when expanded). The card never takes focus; clicks go through it. |
| Ctrl+Alt+W | Open the Tarkov Wiki page of the last item looked up. |
| Ctrl+Alt+D | Open the last item looked up on tarkov.dev. |
| Ctrl+Alt+A | Open the ammo chart for the caliber you last hovered or looked up. Every round of that caliber is compared side by side (penetration, damage, armor classes, prices). Esc closes it. Also the AMMO tab in the main window. |

**Quick search bar (in game)**

| Control | What it does |
|---|---|
| `` Alt+` `` | Open / close the search bar over the game. |
| Type | Filter by item name or short name. |
| ↑ / ↓ | Pick a result. |
| Enter or double-click | Show that item's price card. |
| Esc | Close the bar and give the keyboard back to the game. |
| Click outside the bar | Closes it. |

**Map**

| Control | What it does |
|---|---|
| Ctrl+Alt+M | Switch the map Satellite ↔ Vector from in game (never takes focus; docked or popped out). |
| Satellite / Vector button | Same switch on the map toolbar (greyed out on maps that have only one style). |
| Mouse wheel | Zoom in / out at the mouse. |
| Left-drag | Pan the map. |
| Double-click the map | Fit the whole map (also More ▾ › Fit whole map). |
| Hover a pin | Show the exit / transit / quest spot name and details. |
| Map box | Pick a map. Auto-follow (tick box) switches to the raid's map by itself. |
| Floor box | Pick a floor / underground level. Auto layer switching from screenshots: All floors & underground (Settings… › Map & Screenshots); a floor you pick stays until your next screenshot. |
| Layers ▾ | Show or hide map layers: Auto-follow, Exits, Quests, Loot finder, Docs (Season 2), Season 1 (archived pass), Bosses, Snipers, Locks and Me (your position dot). |
| Pop out / Dock | Open the map in its own window (remembers monitor and size), or put it back. |
| F11 or Fullscreen | In the popped-out map: borderless fullscreen on that monitor. |
| Esc | Leave fullscreen (popped-out map). |

**Screenshots & position (in raid)**

| Control | What it does |
|---|---|
| PrtScn | Tarkov's own Screenshot key (Tarkov Settings › Controls). Each screenshot puts your dot and facing on the map, switches the floor, and (when enabled) shows the FPS compass tape on the game monitor for a few seconds. Bind it if nothing happens. |
| More ▾ › Test position from latest screenshot | Re-reads the newest screenshot and says what happened (folder, file, position). |
| O | Experimental exit-list reader (off by default; Settings… › Map & Screenshots): after you press O in raid it reads the exit list and fades and crosses out (⊗) the map's exits that aren't on it. |
| FPS compass | Click-through heading tape on the game monitor after PrtScn (nearest extract in green, primary quest in gold). Fades after 8 seconds by default; a new screenshot resets it. Settings… › Map & Screenshots: on/off, live mouse tracking, mouse sensitivity (auto-calibrated from consecutive screenshots), auto-fade seconds. |
| Right-click a quest marker | Set as primary compass objective. More ▾ › Clear primary compass objective removes it. If none is starred, the tape uses the nearest active quest objective on this map. |

**Buttons, menus & windows**

| Control | What it does |
|---|---|
| Tabs (top bar) | ITEMS (search, results, tracked requirements, item details) and MAP (the full-width map). QUESTS, AMMO and SETTINGS open the quest tracker, ammo chart and settings. |
| Ammo (tab) | Opens the ammo chart: pick a caliber and compare every round (penetration, damage, armor classes 1–6, flea and trader prices for this PvP/PvE mode). Shortcut: the ammo-chart key above. Also More ▾ › Ammo chart…. |
| Controls | This list (also More ▾, the tray menu and Settings…). Shows your current keys. |
| Settings (tab) | Settings (also click the PvP/PvE badge): Overlay & Card, Map & Screenshots, Troubleshooting. Changes apply right away. |
| Settings… › Record… / Clear / Default | Change a shortcut: click Record… and press the new keys (Esc cancels), Clear to turn it off, Default to restore it. |
| Refresh (round arrow button) | Download fresh prices now. |
| More ▾ (map) | Exits for auto / PMC / Scav, Show transits, Browse all quests, Area names, Fit whole map, Quest tracker…, Hideout tracker…, Ammo chart…, Test position…, Clear primary compass objective, Map settings…, Controls & hotkeys. |
| Quests… | Quest tracker. Double-click or Space marks a quest done / not done. |
| Hideout… | Hideout tracker: the station levels you've built (cards skip those needs). |
| Deselect all / Only my active quests / Active on this map | Quick quest-pin choices under the map. |
| Hover a quest marker | Shows Tarkov Wiki location pictures (cached; works offline after the first load). |
| Loot finder | Type an item on the map to mark possible loose spawns, the locks a key opens, or container-type locations. |
| Pop out card / Load price history / Wiki / tarkov.dev | Buttons under the item card in the main window. |
| Popped-out card | Drag to move; double-click or Esc closes it. |
| − / + / × | Tracked items: one handed in, one more, stop tracking. |
| Update available: Update now / Release page / Skip this version / × | Shows under the top bar when a newer version is on GitHub. Update now downloads it from GitHub, checks it, installs it and restarts the overlay (settings kept; Cancel stops the download); Release page opens it in your browser instead; Skip hides that version; × hides it until next launch. Also in Settings… › Troubleshooting › Updates, where Release channel picks Stable (main) or Beta (prereleases). |

**Tray icon (when Minimize to tray is on)**

| Control | What it does |
|---|---|
| Click / double-click | Show the main window. |
| Right-click | Menu: Open, Settings…, Controls & hotkeys, Quit. |

<!-- controls:end -->

</details>

By default, new position screenshots are cleaned up automatically, keeping the newest 5. You can change this under **Map & Screenshots › Position screenshot cleanup**, or turn it off. Only Tarkov position screenshots in that folder are affected.

## Updates

The app checks GitHub when it starts. When an update is available, click **Update now**: the app downloads it, verifies its checksum, installs it, and restarts. Your settings, tracked items, and quest progress are kept. If an installation fails, the previous files are restored. You can also skip a version or turn off automatic checks.

Choose a channel in **SETTINGS › Troubleshooting › Updates › Release channel**:

| Channel | What you get |
|---|---|
| **Stable (main)** | Default. Only full stable releases. |
| **Beta (prereleases)** | The newest release, including prereleases, so you can try new features early. Betas may have bugs. |

Switching from Beta back to Stable offers the latest stable release, even if it is older than the beta you're running. To update by hand, download the zip from [Releases](https://github.com/devmaildumpster-ux/TarkovPriceOverlay/releases). See the [changelog](CHANGELOG.md) for what changed in each version.

## FAQ & troubleshooting

**Is it safe to use with the game?**  
The app never reads game memory, injects into the game, inspects network packets, or sends input to the game. It reads screen pixels, Tarkov's log files, and screenshot file names. This is an unofficial fan project.

**My position doesn't appear on the map.**  
Make sure **Screenshot** is bound in Tarkov's **Settings › Controls**. If Windows 11 uses Print Screen to open screen capture, turn that off in **Settings › Accessibility › Keyboard** or bind another key in Tarkov. Use **More ▾ › Test position from latest screenshot** on the map to see which folder was checked, and set the folder manually if needed.

**The item card doesn't appear over the game.**  
Switch Tarkov from exclusive Fullscreen to **Borderless**. Use **Settings › Troubleshooting › Test card (in 3 s)** to test it. If auto-read doesn't respond, wait until Tarkov's item tooltip appears and keep the mouse still.

**The backtick key stopped typing in other apps.**  
While the app uses the backtick as a global shortcut, other apps don't receive that key. Change or clear the shortcut in Settings, or close the app.

**Some location names are missing.**  
In the 1.9.2 beta, names on local HD maps appear only on their own floor, and overlapping names are reduced. Zoom in or switch floors to see more. Check that **Area names** is enabled in the map's **More ▾** menu.

**The map generator won't start or stopped partway.**  
Close Tarkov and make sure BattlEye is no longer running, then check that the output drive has free space. Restart the same map with the same folder and settings to resume.

**An update failed.**  
The update bar explains why. Common causes are GitHub rate limits, antivirus holding a file, or installing in a folder that needs administrator rights, such as Program Files. Move the app to a writable folder or download the release manually.

**How do I close the app completely?**  
Close the main window. If **Minimize to tray** is enabled, right-click the tray icon and choose **Quit**.

Logs are in `%LOCALAPPDATA%\TarkovPriceOverlay`, also available through **Settings › Troubleshooting › Open log folder**. More diagnostics are in [detailed troubleshooting](docs/troubleshooting.md).

## Privacy, credits & license

### Privacy

No account is needed. Screen text is recognized locally, and settings, progress, caches, generated maps, and logs are stored on your PC. New log entries are scrubbed of personal folders, usernames, PC names, IP addresses and secrets before they are written ([log privacy](docs/user-reference.md#log-privacy)). Diagnostic captures are saved only when you choose to export them.

The app connects to the internet to download item data, prices, and maps from tarkov.dev and GitHub; location pictures and document data from the Tarkov Wiki and tarkovdocsmap.com; and updates and the optional map generator runtime from GitHub. If you choose to join or host a squad, positions are exchanged with your squadmates over an encrypted connection; hosting accepts incoming connections on the port you choose. If you enter a TarkovTracker token, the app reads your progress from TarkovTracker.

### Credits

- [tarkov.dev](https://tarkov.dev) for item, price, quest, and map data. Vector maps by Shebuka ([tarkov-dev-svg-maps](https://github.com/the-hideout/tarkov-dev-svg-maps), CC BY-NC-SA 4.0); satellite maps by tarkov.dev and its contributors, with Icebreaker by TarkovBOT.eu.
- [Tarkov Wiki](https://escapefromtarkov.fandom.com) and [Tarkov Documents Map](https://tarkovdocsmap.com) for location pictures and document information.
- **TarkovLootDesk**, for playable map border outlines and squad auto-reconnect, used with permission. Local map rendering and interior layers were inspired by **atlas** and TarkovLootDesk.
- Open-source components, including Tesseract, are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Escape from Tarkov is a trademark of Battlestate Games. This project is not affiliated with Battlestate Games or tarkov.dev.

### License

Free software under the **GNU General Public License v3.0 or later** (GPL-3.0-or-later), distributed without any warranty. See [LICENSE](LICENSE).

Copyright (c) 2026 devmaildumpster-ux

Want to contribute or build it yourself? See [development](docs/development.md) and the [roadmap](ROADMAP.md).

## Disclaimer

**Use at your own risk.** This software is provided "as is", without warranty of any kind, express or implied. To the fullest extent the law allows, the author and contributors are not liable for any damage, data loss, hardware or software problems, lost progress, or any other harm that comes from downloading, installing, or using it. That includes anything that happens to your PC, your game, or your account.

This is an unofficial fan-made tool. It is not made, endorsed, or supported by Battlestate Games. Third-party tools can conflict with a game's terms of service or anti-cheat. You are responsible for deciding whether to use it and for following the game's rules. If you host a squad, you are responsible for your own network and port-forwarding setup.

The full warranty disclaimer and limitation of liability are in sections 15 and 16 of the [LICENSE](LICENSE).
