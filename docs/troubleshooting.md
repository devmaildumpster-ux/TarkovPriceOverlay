# Detailed troubleshooting

[← Back to the README](../README.md)

See the [FAQ](../README.md#faq--troubleshooting) for common problems. The preserved notes below contain additional diagnostic details. Some older notes are outdated; for example, the app now has an optional tray icon.

## Troubleshooting

- **Short item names (Chainlet, Bolts, Awl)**: Tarkov's tooltip for these is small and often sits above-right of the pointer. Since 1.0.7 tooltips down to ~28 px wide (100% scale) are recognised; older versions needed 64 px and showed no card.
- **Closing the app**: closing the main window quits the app completely (there is no tray icon). Since 1.0.6 no `TarkovPriceOverlay` process stays in Task Manager; the shutdown steps are written to `overlay.log` (lines starting `shutdown:`). If any part hangs, the app force-exits 3 s after the window closes.
- **Lookup works (main window updates) but no card in game**: switch Tarkov's screen mode to **Borderless** (Settings › Graphics › Screen mode). Exclusive Fullscreen hides every overlay window.
  - **Test card (in 3 s)** (Settings… › Troubleshooting) shows the selected item's card beside your cursor 3 s after you click it and keeps it up for 5 s, even if you move. Click it, switch to Tarkov, and hold still.
  - **Hide the card when the mouse moves** and **Mouse may drift N px** (Settings…, pixels at 100% scale, default 6) control how easily the card hides. There is also a 250 ms grace period after it appears. Since 1.1.4 the same tolerance applies while an item is still being read (it used to be a fixed 2 px, so slight hand jitter during a slow read could drop the card).
  - The log at `%LOCALAPPDATA%\TarkovPriceOverlay\logs\overlay.log` records each lookup and each card show/hide: bounds in physical pixels and DIPs, monitor and DPI, the foreground window, and why the card hid. Use **Settings… › Troubleshooting › Open log folder** to find it. Since 1.1.4 a hover that finds no tooltip logs why (the closest dark boxes and why each was rejected). It rotates at 1 MB and keeps 3 old files.

- **"Item tooltip not visible"**: wait for the name tooltip to appear first. Keep the cursor still until the card shows.
- **No card at all**: check the shortcut status in the main window. Another app may own the key, in which case a fallback is used.
- **Wrong or unknown item**: open the main window's "Last lookup" panel to see what was read.
  - "Export last capture…" saves the title crop and a text report, but only when you click it. Nothing is saved automatically.
  - `TarkovPriceOverlay.exe --diagnose shot.png --cursor 1200,640 [--mode pve] [--scale 1.25]` runs the same pipeline on a full-monitor screenshot and writes `shot.png.diag.txt`.
- Errors are logged to `%LOCALAPPDATA%\TarkovPriceOverlay\error.log`.
- **Update now failed**: the strip says why, and nothing was changed (a failed install is rolled back). Common causes:
  GitHub rate limits (try later), the install folder needs admin rights (move it out of Program Files), or antivirus
  holding a file. The replaced files of the last update are kept in `%LOCALAPPDATA%\TarkovPriceOverlay\update\backup`.
  You can always download the zip from the release page by hand.

## Screenshot position

See the [detailed user reference](user-reference.md#map-and-quests-11).
