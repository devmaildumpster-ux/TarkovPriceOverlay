# Changelog

See [Releases](https://github.com/devmaildumpster-ux/TarkovPriceOverlay/releases) for downloads, including beta releases.

## Stable release notes

- [1.9.2](changelogs/CHANGELOG-1.9.2.txt)
- [1.9.1](changelogs/CHANGELOG-1.9.1.txt)
- [1.9.0](changelogs/CHANGELOG-1.9.0.txt)
- [1.8.4](changelogs/CHANGELOG-1.8.4.txt)
- [1.8.3](changelogs/CHANGELOG-1.8.3.txt)
- [1.8.2](changelogs/CHANGELOG-1.8.2.txt)
- [1.8.1](changelogs/CHANGELOG-1.8.1.txt)
- [1.8.0](changelogs/CHANGELOG-1.8.0.txt)
- [1.7.0](changelogs/CHANGELOG-1.7.0.txt)
- [1.6.2](changelogs/CHANGELOG-1.6.2.txt)
- [1.6.1](changelogs/CHANGELOG-1.6.1.txt)
- [1.6.0](changelogs/CHANGELOG-1.6.0.txt)
- [1.5.0](changelogs/CHANGELOG-1.5.0.txt)
- [1.4.1](changelogs/CHANGELOG-1.4.1.txt)
- [1.4.0](changelogs/CHANGELOG-1.4.0.txt)
- [1.3.1](changelogs/CHANGELOG-1.3.1.txt)
- [1.3.0](changelogs/CHANGELOG-1.3.0.txt)
- [1.2.8](changelogs/CHANGELOG-1.2.8.txt)
- [1.2.7](changelogs/CHANGELOG-1.2.7.txt)
- [1.2.6](changelogs/CHANGELOG-1.2.6.txt)
- [1.2.5](changelogs/CHANGELOG-1.2.5.txt)
- [1.2.4](changelogs/CHANGELOG-1.2.4.txt)
- [1.2.3](changelogs/CHANGELOG-1.2.3.txt)
- [1.2.2](changelogs/CHANGELOG-1.2.2.txt)
- [1.2.1](changelogs/CHANGELOG-1.2.1.txt)
- [1.2.0](changelogs/CHANGELOG-1.2.0.txt)
- [1.1.4](changelogs/CHANGELOG-1.1.4.txt)
- [1.1.3](changelogs/CHANGELOG-1.1.3.txt)
- [1.1.2](changelogs/CHANGELOG-1.1.2.txt)
- [1.1.1](changelogs/CHANGELOG-1.1.1.txt)
- [1.1.0](changelogs/CHANGELOG-1.1.0.txt)
- [1.0.7](changelogs/CHANGELOG-1.0.7.txt)
- [1.0.6](changelogs/CHANGELOG-1.0.6.txt)
- [1.0.5](changelogs/CHANGELOG-1.0.5.txt)
- [1.0.4](changelogs/CHANGELOG-1.0.4.txt)
- [1.0.3](changelogs/CHANGELOG-1.0.3.txt)

Beta release notes are available in the [changelogs folder](changelogs/).

## Earlier release notes from the previous README

These notes describe each version as it was released. Some behavior has changed since then. See the [README](README.md) and later release notes for current behavior.

### New in 1.3.1

- **Icon short-name tiebreaker.** When the tooltip name is messy or is a short name shared by several items, the
  overlay also reads the short name painted on the item icon. A unique short name (or one that only one of the
  possible items has) resolves the card on its own, so you don't have to pick in the main window. A verified
  full-name match is left alone. Items that share a short name (for example loose M995 and its ammo packs) still
  show the "Several possible matches" card.
- **Exit-list reading fix (timed V-Ex & bright sky).** Pressing `O` in raid now upscales small HUD rows and
  isolates bright or green active/timed rows (such as `Road to North V-Ex 0:00:28`) from bright sky behind the
  list, with Tesseract as a second pass and sturdier label/timer stripping.

### New in 1.3.0

- **Ammo chart.** A new **Ammo…** button and the **Ctrl+Alt+A** shortcut (changeable in Settings…) open a chart of
  every round in a caliber, side by side: damage, penetration, armor damage %, frag chance, speed, tracer, plus
  flea and trader-buy prices for the current PvP / PvE mode. Armor classes 1–6 are color-coded (green = usually
  pens, yellow = 50/50, red = almost never). Pick a caliber, search, sort, or show only tracers / rounds sold by
  traders. The shortcut uses the caliber of the last ammo you hovered or looked up and doesn't take focus from the
  game; Esc closes the chart. The price card for a round (or an ammo pack) also shows its caliber, pen, damage and
  a class bar at a glance. Data comes from the same cached tarkov.dev catalog as prices, so it respects the outage
  gate and needs no extra download.

### New in 1.2.8

- **Update now: the app updates itself.** The update strip (and Settings… › Troubleshooting › Updates) has an
  **Update now** button. It downloads the update from this repo's latest GitHub release with a progress bar and a
  **Cancel** button, and refuses anything that isn't from GitHub over HTTPS. It checks the file's SHA-256 against
  GitHub's checksum (and `SHA256SUMS.txt` when the release has one), unpacks it to
  `%LOCALAPPDATA%\TarkovPriceOverlay\update`, checks the files inside are the expected version, then closes the overlay.
  A small helper (`TarkovPriceOverlay.Updater.exe`) backs up the files it replaces, copies the new ones in, puts
  everything back if anything fails, and restarts the overlay, which then shows "Updated to X.Y.Z". Settings, caches
  and logs are never touched. Self-contained installs get the small update zip, framework-dependent ones the full zip.
  If the folder needs admin rights (for example under Program Files) you get a clear message instead of a UAC prompt;
  move the folder somewhere you own. Every step is in `overlay.log` (lines starting `update:` and `updater:`).

### New in 1.2.7

- **Exit list fix (O key).** Exits with "Exfil" in their name (Railway Exfil, Saferoom Exfil, …) were crossed out on
  the map even when they were on your in-game list, and a row missed in the first screen read was never re-read.
  Now only the "EXFIL01" row label is ignored, both reads always count, and exits tarkov.dev lists twice (PMC + Scav
  copies) are matched either way. Exits that aren't on your list stay faded with ⊗, now without their zone box.

### New in 1.2.6

- **Update check on launch.** The app asks GitHub once for the latest release (in the background, 5 s timeout, cached
  for 6 h). If there's a newer version, a green "Update available" strip shows under the top bar with **Download**
  (opens the release page; nothing downloads or installs by itself), **Skip this version** and **×**. Silent when
  offline or rate-limited; never takes focus. Settings… › Troubleshooting › Updates turns it off or checks now.
- First public release on GitHub, licensed GPL-3.0-or-later.

### New in 1.2.5

- **tarkov.dev outages are handled quietly.** When tarkov.dev is down (server errors, "server unavailable"
  replies, timeouts, rate limiting) or your internet is out, the app stops sending requests. It checks with one
  small request after 1, 2, 5 and 10 minutes, then every 15 minutes (±20 % so many users don't all check at
  once, and longer if tarkov.dev asks for that). As soon as it's back it refreshes prices once by itself.
- The top bar says e.g. **"tarkov.dev is down — showing prices from 10:25 AM (2 h ago) · next check in 4 min"**.
  Cards and the quick search bar show a small "tarkov.dev down · prices from 2 h ago" line, and **the last
  prices stay on the cards**. "No internet connection" shows instead when your PC is offline. Nothing pops up and
  nothing takes focus.
- **Refresh prices** while it's down does one check right away (at most once every 30 seconds) instead of a full
  download.
- If tarkov.dev answers but its flea-market scanner has stopped (the newest scan of every item is over 2 hours old),
  the top bar says so ("tarkov.dev's flea scans stopped at 2:28 AM"), and cards say "tarkov.dev not updating".
- Your last prices are saved on disk and load at startup even when tarkov.dev is down; their age is shown.
- overlay.log records each change: down (and why), every check and when the next one is due, and recovery.

### New in 1.2.4

- **Fewer "Possible match" cards, and they always show a price.** Fixes the card you get on long names that Tarkov
  wraps onto two lines (e.g. "AR-10 KAC QDC 7.62x51 Flash / Suppressor Kit"):
  - OCR look-alikes are now treated as the same letter when that can only mean one item: l/I/1, O/0/Q, S/5, B/8,
    Z/2, G/6, "rn"/m ("7.62x5l", "ODC", "Klt", "FIash" now verify).
  - Two-line names read in the wrong order still verify; a lost second line gives a possible match.
  - A "Possible match" card now shows the Flea and Trader values, why the read wasn't exact, and up to two other
    items it might be (with prices). It is still marked "Possible match": verify in the main window.
  - If a tooltip has two name lines but only the first was read, and that first line is itself an item
    (e.g. "… scope" vs "… scope (FDE)"), it is shown as a possible match instead of a confident card.
  - overlay.log now records what each OCR pass read for every lookup, so a wrong or "possible" card can be explained.
  - Whole-catalog check (every tarkov.dev item): 0 confident wrong items for every misread class tested.

### New in 1.2.3

- **Controls & hotkeys** window: every hotkey, mouse control and button, grouped (price cards, quick search, map,
  screenshots, menus, tray), with your **current** keys ("(not set)" when cleared). Opens from **? Controls** in the
  top bar, **More ▾ › Controls & hotkeys…**, the tray menu and **Settings… › Controls & hotkeys…**, and once by itself
  on first launch (it doesn't take focus). `CONTROLS.txt` next to the exe has the same list with the default keys.

### New in 1.2.2

- **The map switches floors from your screenshot.** Your height in each screenshot's file name plus tarkov.dev's floor
  outlines pick the floor you're on, exactly like tarkov.dev does for a marker: Reserve Bunkers, Customs Underground,
  Factory Tunnels, Ground Zero Garage, Streets/Shoreline Underground, Labs Technical, Icebreaker lower decks, and the
  upper floors of buildings. Back on the surface it returns to Main (and to the satellite picture). A short
  "Layer: Bunkers" hint shows; nothing ever takes focus. A floor you pick by hand stays until your next screenshot.
  Settings › Map & Screenshots › *Auto-switch map layer on screenshot*: All floors & underground (default) /
  Underground only / Off (manual).

### New in 1.2.1

- **Satellite map by default** wherever tarkov.dev has its rendered top-down tiles (Customs, Woods, Shoreline,
  Interchange, Reserve, Factory, Ground Zero, The Lab, The Labyrinth, Icebreaker); Streets of Tarkov, Lighthouse and
  Terminal stay on the vector drawing (the only one tarkov.dev has). Sharper too: about 4000 px across (zoom 4).
- **Satellite / Vector button** on the map toolbar (docked or popped out), and a global shortcut **Ctrl+Alt+M** that
  switches it from inside the game without alt-tabbing (it never takes focus). A short "Map: Satellite" hint shows on
  the map. Settings › Map & Screenshots: *Default to the satellite map where available* and the shortcut (Record… /
  Clear / Default).
- Area names and exit labels get dark rounded backdrops on the satellite picture so they stay readable.

### New in 1.2.0

- **Quest & hideout progress:** quests marked Done in **Map › Quests…** and hideout levels set in **Map › Hideout…** are left off cards (the card says how many were hidden). FIR counts show in the Quests/Hideout titles; a **KAPPA** badge marks items a Kappa-required quest still needs (tarkov.dev `kappaRequired`: Collector and its chain). Toggles: Settings… › *Filter needs by my quest & hideout progress*, *Show non-FIR needs*, *Kappa badge*.
- **Auto PvP / PvE:** follows Tarkov's log ("Session mode: …") and switches prices, cards and the map; logged in overlay.log as `mode auto-detect`. Toggle: *Auto-detect PvP / PvE from Tarkov's logs*.
- **Wiki / tarkov.dev:** buttons on the detail card and the search card; shortcuts for the last item: **Ctrl+Alt+W** (Wiki), **Ctrl+Alt+D** (tarkov.dev). Not Ctrl+Shift+W/D because browsers use those. Change, clear or turn off in Settings….
- **In-game search bar:** **Alt+`** opens a search bar on Tarkov's monitor; ↑↓ Enter for the full card, Esc to go back to the game.
- **Card options:** pick which rows the card shows, card opacity 40–100 % (default 95 %), optional minimize to tray (right-click the tray icon: Open / Settings… / Quit).
- **Graphics.ini:** Tarkov's display setting is used to place the search bar; Settings… › Troubleshooting shows the monitor it found.
