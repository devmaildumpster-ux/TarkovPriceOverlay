# Detailed user reference

[← Back to the README](../README.md)

> The sections below preserve the detailed reference from the previous README. Some descriptions are historical: the main window is now divided into ITEMS and MAP tabs, some menu entries have moved into Layers ▾ or More ▾, and an optional tray icon is available. For current controls, open **Controls** in the app or see [CONTROLS.txt](../CONTROLS.txt).

## Original overview

Hover an item in Escape from Tarkov until its name tooltip appears, press the shortcut, and a small
click-through price card appears next to the cursor: flea price, flea net after fee, best trader payout,
buy-back price, value per inventory slot, and what the item is needed for (quests, hideout, crafts, barters).

Data comes from Tarkov.dev. The app only reads screen pixels around the cursor when you press the shortcut.
It never reads game memory, injects, or sends input to the game.

## Download & install

1. Open the **[latest release](https://github.com/devmaildumpster-ux/TarkovPriceOverlay/releases/latest)** and download
   **`TarkovPriceOverlay-win-x64.zip`** (under *Assets*).
2. Unzip it anywhere, for example `C:\Tools`. Inside you get:
   ```
   TarkovPriceOverlay\
     self-contained\TarkovPriceOverlay.exe        <- run this one (no .NET install needed)
     framework-dependent\TarkovPriceOverlay.exe   <- smaller; needs the .NET 8 Desktop Runtime
     README.md, CONTROLS.txt, THIRD-PARTY-NOTICES.md, LICENSE.txt
   ```
   (Windows "Extract All" may add an outer `TarkovPriceOverlay-win-x64\` folder; that's fine.)
3. Run **`TarkovPriceOverlay\self-contained\TarkovPriceOverlay.exe`**. Windows SmartScreen may warn because the exe is
   unsigned: click **More info → Run anyway**.

**Updates:** the app checks GitHub for a newer release when it starts and shows a small "Update available" strip.
Since 1.2.8, **Update now** installs it for you: it downloads the release file from GitHub, checks its SHA-256,
replaces the program files and restarts the overlay (settings, tracked items and quest progress are kept). **Release
page** opens the release in your browser instead. The check and Update now are also in **Settings… › Troubleshooting ›
Updates**. Versions up to 1.2.7 only have the Download button, so install 1.2.8 by hand once.

## Quick start for a new user

1. Install as above and run `TarkovPriceOverlay\self-contained\TarkovPriceOverlay.exe`.
2. In Tarkov, set **Settings › Graphics › Screen mode** to **Borderless** (or Windowed). Price cards can't draw over
   exclusive Fullscreen.
3. Hover an item until Tarkov's name tooltip appears: the price card shows by itself (or press `` ` ``, the backtick).
4. For your position on the map: make sure Tarkov has a **Screenshot** key bound (Settings › Controls; PrtScn by
   default) and press it in raid.
5. If the main window says text reading or Tesseract is unavailable: install the Windows **English OCR language pack**
   and the **Microsoft Visual C++ 2015–2022 Redistributable (x64)** (see Requirements below). Most PCs already have both.
6. The **? Controls** button at the top of the app lists every key and button with your current keys
   (it also opens by itself the first time). The same list is in `CONTROLS.txt` next to the exe.
7. On a fresh install, a **Walkthrough** opens by itself: a short guided tour (Next, Back, Skip, Finish) of hotkeys,
   the price card, the map, HD maps, quests, squad, game mode, the update channel and Troubleshooting. **Take me there**
   opens the matching screen and outlines the control. Tick **Don't show this on launch** if you don't want it.
   Users updating from an earlier version don't get it automatically. Open it any time from
   **Settings › Troubleshooting › Help › Show walkthrough**.

## Requirements

- Windows 10 (1809 or newer) or Windows 11, x64.
- Run Tarkov in **Borderless** (or Windowed) mode. In exclusive **Fullscreen** the lookup can still work (the main window updates) but **the price card cannot be drawn over the game**. No normal overlay window can.
- **English OCR language pack** for Windows OCR, the primary engine. Most English Windows installs already have it.
  - To add it: Settings → Time & language → Language & region → add/choose English (United States) → Language options → install basic typing/handwriting/OCR. Or run in an admin PowerShell:
    `Add-WindowsCapability -Online -Name "Language.OCR~~~en-US~0.0.1.0"`
  - Without it, the bundled Tesseract engine is used on its own (somewhat slower and less accurate).
- **Microsoft Visual C++ 2015–2022 Redistributable (x64)**, needed by the bundled Tesseract. Most gaming PCs already have it.
  - Download: https://aka.ms/vs/17/release/vc_redist.x64.exe
  - The main window says if it is missing.
- **.NET 8 Desktop Runtime (x64)**, needed only by the `framework-dependent` folder. The `self-contained` folder includes it.
  - Download: https://dotnet.microsoft.com/download/dotnet/8.0

## Use

- **Main window layout (1.1.4):** a slim header shows the mode badge (PvP / PvE / Season), the shortcut, whether auto-hover is on, and the price status, with **Refresh prices** and **Settings…** on the right. Below: the map (whole left column), search/results/tracked, and the detail card.
- **Settings…** (header button, or click the mode badge) has three tabs. Every change applies and saves immediately:
  - **Overlay & Card:** shortcut on/off, game mode, card size (1×/2×/3×), always show the full list, hide the card when the mouse moves + drift tolerance, auto-read on hover + rest time + tooltip wait, the value-colour legend, and the Borderless note.
  - **Map & Screenshots:** the old Map settings (game folder, log reading, screenshot folder, position screenshot cleanup, auto-switch map, exit-list OCR). **Map › More ▾ › Map settings…** opens this tab.
  - **Troubleshooting:** price status + Refresh, Windows OCR / Tesseract status, **Test card (in 3 s)**, **Open saved image…**, **Open log folder**, version.
- Pick your **mode** in **Settings… › Overlay & Card**: Regular PvP, PvE, or Seasonal PvP. Prices, cards and (outside a raid) the map's data follow it; during a raid the map follows the raid's mode from the game log.
- **Shortcut:** the app tries these in order and shows which one it got:
  1. `` ` `` (backtick)
  2. `Ctrl+` ``
  3. `Ctrl+Shift+F8`
- **While the backtick is registered, it does not type in other apps** (Discord, browser). Untick **Settings… › Shortcut › Enabled** to release it (remembered across restarts), or close the app.
- **Auto-read on hover** (on by default): rest the mouse on an item in Tarkov. When its name tooltip appears, the card shows by itself.
  - The app polls only the cursor position while Tarkov is the foreground window.
  - After the mouse rests (default 350 ms), it checks the screen near the cursor every 50 ms for up to 600 ms for Tarkov's dark tooltip. It runs the full read only if one appears.
  - The same spot won't read again until you move.
  - Non-item tooltips that don't match anything are ignored silently.
  - The rest time and tooltip wait are in **Settings… › Overlay & Card**. Untick auto-read there to use the shortcut only.
- **Shortcut:** with a card showing, press it to expand/collapse the full list. With no card showing, it does a manual lookup: hover an item, wait for Tarkov's name tooltip, then press the shortcut.
  - The card goes away when you move the mouse or after 7 seconds.
  - It never takes focus and clicks pass through it.
- **Expand the card:** the card shows up to 2 rows per section, with "+N more". Press the shortcut **again** without moving the mouse to expand it. The expanded card lists every quest first (with how many are needed and FIR), then crafts and barters, then hideout. Press once more to collapse.
  - This reuses the last lookup, so no new screen reading happens.
  - Very long lists switch to two columns and shrink to fit the screen.
  - Moving the mouse still hides the card. An expanded card otherwise stays up for 15 s.
  - Tick **Always show the full list** in Settings… to get the expanded card on the first press.
- **Card size** (Settings…): 1×, 2× (default) or 3×. The card shrinks automatically if it would not fit on the monitor.
- If the name cannot be read reliably, the card says so and offers possible matches instead of guessing. Pick the right item in the main window's results list.
- **Main window:**
  - Search by name or short name.
  - Full detail card with all quests, hideout levels, crafts and barters.
  - **Track** quest and hideout needs; tracked items are flagged KEEP on the hover card.
  - 7-day flea history, a pop-out floating card, and **Open saved image…** to read an item name from a screenshot.
- Catalog data refreshes every 20 minutes and is cached in `%LOCALAPPDATA%\TarkovPriceOverlay`, so the app also works offline with older prices (clearly labelled).

## Map and quests (1.1)

The map lives in the main window, under the settings in the first column, and grows with the window (drag the
divider to the right of it to make it wider). Nothing is drawn over the game.

- **Which map**: the app reads Tarkov's own log files (`<game folder>\Logs\log_…\*application.log` and
  `*notifications.log`) and switches to the raid's map as soon as Tarkov loads it (**Auto-follow**). It also sees
  raid start/end, PMC vs Scav in PvP raids (PMC raids have a countdown) and PvE vs PvP. The game folder is found automatically
  (BSG launcher settings, registry, Steam, running game); if not, set it in **More ▾ › Map settings…** (= Settings… › Map & Screenshots).
- **Exits**: green = PMC, yellow = Scav, blue = both, purple = co-op, cyan diamond = transit. A white dot means
  there's a requirement: hover the exit for it (paid, item, flare, switch, paracord…). With the side on Auto, every
  exit is shown in menus and in PvE, and only your side's during a PvP raid (or pick PMC/Scav under **More ▾**); the
  status line says "all exits" / "PMC exits" / "Scav exits". Experimental: **Map settings › read the exit list when I
  press O** dims the exits that aren't on your list this raid.
- **Quests**: only the quests you pick are drawn; nothing picked = no quest pins. Quests you start in the game (or
  mark active) are picked automatically and drop off when done. Tick/untick them under **Quests on this map**
  (with **Deselect all** / **Only my active quests**) or in **Quests…** (Map column, **Deselect all**,
  **Select shown** / **Deselect shown** for the filtered list, and a **<map> only** filter). Filled square = the
  spot, hollow = one of several possible spots, ring = not accepted yet. Hover for the objective. To look at every
  unlocked quest on a map, turn on **More ▾ › Browse: also show every available quest** (off by default).
- **Quest progress**: built in, no account needed. While the overlay runs it reads the "quest started / completed /
  failed" messages Tarkov writes to its log, so it keeps itself up to date. First time: open **Quests…**, select the
  quest you're currently on in each trader line and click **I'm on this quest** (marks everything before it done),
  and/or **Import from game logs**. Progress is kept per mode (PvP/PvE). TarkovTracker sync is optional and read-only.
- **Your position**: press **PrtScn** in raid. Tarkov names each screenshot with your position and facing, and the
  app puts a red arrow there with the time it was taken. Screenshots are read from
  `Documents\Escape from Tarkov\Screenshots` (configurable). Your last position is saved
  (`maps\last-position.json`), so the dot survives a restart for 3 h even without the file.
- **Screenshot cleanup** (**Map settings › Position screenshot cleanup**): **Keep newest 5** (default), **Delete right
  after reading**, **Move to Recycle Bin** (keeps the newest 5) or **Off (keep all)**. Runs on each new position
  screenshot and once at start-up. It only ever touches files directly in that folder whose name is a Tarkov
  position screenshot (`2026-11-23[14-05]_x, y, z_…png/.jpg`); other screenshots, other files and sub-folders are
  never touched.
- **No dot?** **More ▾ › Test position from latest screenshot** re-reads the newest file in the screenshots folder
  and says what happened (folder used, file name, position read, drawn or why not). Common causes: Tarkov has no
  screenshot key bound or it's bound as "SysReq" (the status line warns; rebind "Screenshot" in Tarkov's
  Settings › Controls); Windows 11's "Use the Print screen key to open screen capture" setting grabbing PrtScn
  (turn it off under Settings › Accessibility › Keyboard, or bind Tarkov's screenshot to another key); Documents
  moved to OneDrive or another drive (found automatically; since 1.1.2 also `X:\Documents\...` on any fixed drive, e.g. `D:\Documents`; or set the folder in Map settings).
  Every step is logged in `overlay.log` (lines starting `map:`).
- **Pop out**: the map opens in its own normal window (remembers its monitor and size). **F11** or **Fullscreen**
  there = borderless fullscreen on that monitor, **Esc** to leave. **Back to main window** returns it.
- **Satellite / Vector**: toolbar button or **Ctrl+Alt+M** (changeable in Settings › Map & Screenshots). Pins, exits
  and your dot use the same projection in both, so they sit on the same spots. A floor that exists in only one style
  (e.g. Interchange floors: vector only; Customs 4th floor: satellite only) is shown in that style.
- Mouse: drag to pan, wheel to zoom, double-click to fit.
- Map data and drawings come from tarkov.dev and are cached in `%LOCALAPPDATA%\TarkovPriceOverlay\maps`
  (first open of a map downloads 0.3–2 MB for the vector drawing, 5–25 MB of satellite tiles; later opens and
  switching styles are instant). Map © Tarkov.dev / Shebuka (CC BY-NC-SA 4.0), Icebreaker by TarkovBOT.eu. `TarkovPriceOverlay.exe --map-selftest [folder]` renders every map with
  its exits and quest spots to PNGs as a check.

## Reading the card

- **Stacks** (ammo, money and other stackable items): the app also reads the small count in the bottom-right corner of the hovered cell. This happens only after the name is verified, so the count can never change which item is shown.
  - **This stack · N**: what the pile you're hovering is worth. The value is the better of trader total and fresh flea net total, and the ▼●▲★ rating uses it, since a stack fills one cell. The small text shows the trader and flea-net totals and the price each.
  - **Full stack · M**: what a full stack would sell for.
  - The Flea, Trader and Buy rows are then marked "· each".
  - If the count can't be read safely (hidden by the name tooltip, unclear, or more than a full stack), the card keeps the per-unit prices and says "Stack count not read". It never guesses.
  - **Tip:** if the card says the count is hidden by the tooltip, hover nearer the item's **bottom-right corner** (on or just left of the count) so the name tooltip opens outside the cell.
  - With auto-read on, the count is taken from a frame grabbed while the mouse rests, before Tarkov's tooltip appears, so the tooltip can't hide it. This works in the trader screen too, where the tooltip opens right at the pointer and usually covers the count.

- **Trader screen** (selling): the tooltip there is a little lighter, opens at the pointer tip (right, or above-right), and has a second line. That line is a gold offer ("₽ 35 118") or a red "The trader cannot buy this item."
  - Only the first line is used as the item name.
  - When the gold line reads cleanly as a rouble amount, the card's first row is **This trader offers ₽35,118**. It is left out if the read isn't clean or the OCR engines disagree.
  - Price tags and check marks on the items are ignored.

- **Same-name items** (tarkov.dev lists some items several times under one name):
  - **Dogtags** (BEAR, USEC, Marked) get one card. It shows the flea and trader **range** across the tag variants, the **base tag** value, and "value depends on level". The hover tooltip only says "Dogtag BEAR", and the level appears only in Tarkov's inspect window, so the exact variant can't be picked from a hover.
  - Other same-name entries also get one card, with a range, when they're all priced within 10% of each other or none has a price (e.g. "Sealed weapon case").
  - Otherwise the card asks you to pick in the main window, and each line shows what differs: variant #, flea and trader price.
  - Prices come from the catalog for the **game mode** chosen in the main window (PvP by default), so PvE entries never mix into PvP lookups, or the other way round.

- **Flea**: Tarkov.dev's recent average flea price. It is marked stale if the last scan is over 2 hours old, and shows a level requirement when one applies.
- **Flea net**: what you would receive after the estimated listing fee, if you listed at that price.
- **Trader**: best trader cash payout.
- **Buy**: cheapest cash trader offer. "≈" means an approximate flea low.
- **Per slot**: the better of trader payout and fresh flea net, divided by the item's footprint in slots.
  - ▼ Low · ● Decent · ▲ Good · ★ Premium
  - Trader thresholds: 5k / 10k / 15k ₽ per slot
  - Flea net thresholds: 15k / 30k / 75k ₽ per slot
- **Status**: KEEP (tracked need) · FLEA IF ELIGIBLE · TRADER · CHECK.

## Log privacy

Starting with 1.9.2-beta.4, the app scrubs new entries before writing them to `overlay.log` or `error.log`, including entries written by the updater to `overlay.log`. User profile, OneDrive, and Documents paths are replaced with `%USERPROFILE%`. The Windows username, PC name, IPv4 and IPv6 addresses, email addresses, squad invites, access keys, and tokens (including TarkovTracker tokens) are removed. App version numbers are kept.

Scrubbing recognizes common patterns, so check logs before sharing them. Logs can still show custom folders outside these locations, such as a game installed on another drive, as well as in-game maps and positions. Entries written by earlier versions are not rewritten. To remove those, close the app and delete the old log files in `%LOCALAPPDATA%\TarkovPriceOverlay\logs` and `%LOCALAPPDATA%\TarkovPriceOverlay\error.log`.

## Squad sharing (joining & hosting)

Open **Squad** from the map toolbar (main window or pop-out).

- **Joining a squad:** enter your display name, paste the `lootdesk-direct://` pairing invite from your host, and click **Pair** once. Your access key is saved encrypted with Windows DPAPI. Next time, just click **Join** (or leave **Rejoin automatically on startup** ticked). One-session `lootdesk-squad://` guest room invites can be used directly with **Join**.
- **Hosting a squad (1.9.2 beta):** switch to the **Host a squad** tab, confirm your TCP port (default `52487`) and public address (auto-detected, or enter a DDNS hostname), and click **Host**.
  - Click **Create invite (copy)** to generate a single-use `lootdesk-direct://` pairing invite (expires in 15 minutes) and copy it to the clipboard. Compatible with both this overlay and TarkovLootDesk clients.
  - Click **Guest room invite (copy)** for a session-only `lootdesk-squad://` invite that doesn't save a permanent pairing.
  - **Router & Windows Firewall:** when you start hosting, the overlay attempts automatic port forwarding via UPnP IGD or NAT-PMP and removes the mapping when you stop hosting. If your router doesn't support automatic mapping, forward the chosen TCP port to your PC manually in your router settings. Use **Allow in Firewall** to add an inbound Windows Defender Firewall rule (prompts for admin permission).
  - **Members:** the **Paired members** list shows who is online/offline and lets you **Revoke** a member at any time (immediately disconnecting them and deleting their key).
  - **Security:** new entries in `overlay.log`, `error.log`, and updater log entries are scrubbed before they are written. Squad invites, access keys, tokens, and IP addresses are removed, including from error text sent by the squad host. Squad log entries don't include the host's port or certificate fingerprint. See [Log privacy](#log-privacy). Self-signed TLS certificates and member keys are stored protected with Windows DPAPI, and failed pairing attempts are rate-limited.
