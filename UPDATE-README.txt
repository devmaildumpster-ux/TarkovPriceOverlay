Tarkov Price Overlay 1.8.2 (applies over 1.0.0 – 1.8.1, self-contained build)

INSTALL (update)
From 1.2.8 on, you can use Update now and the overlay installs this for you and restarts. To install by hand:
1. Close Tarkov Price Overlay (if "Minimize to tray" is on: right-click the tray icon › Quit).
2. Copy every file and folder in TarkovPriceOverlay-update-1.8.2.zip (including "licenses") into
   <your install folder>\TarkovPriceOverlay\self-contained
   and choose "Replace the files in the destination". Copy everything, not just the exe.
3. Start TarkovPriceOverlay.exe (overlay.log / smoke test says 1.8.2.0).
   Settings, tracked items, quest progress and map settings are kept.
New users: download TarkovPriceOverlay-win-x64.zip and run TarkovPriceOverlay\self-contained\TarkovPriceOverlay.exe.
Framework-dependent users: use Update now (it takes the full zip) or replace your framework-dependent folder from the full zip.

FIXED IN 1.8.2
- Items whose name contains Tarkov's slashed zero (read as "@", e.g. "SR3M.13@ 3@-round") or a caliber read
  as "gx39" no longer stop at POSSIBLE MATCH; they are recognized as the exact item.
- The FPS compass now follows raw mouse movement instead of sampling screen pixels, only while Tarkov is in
  front and the cursor is hidden. Mouse sensitivity is auto-calibrated from consecutive screenshots, with a
  manual slider and an invert option in Settings… › Map & Screenshots. The tape redraws at your monitor's
  refresh rate, so it moves smoothly.

ALSO
- Includes everything from 1.0.1–1.8.1 (main window no longer opens off-screen after closing while
  minimized, squad location sharing and squadmate pips on the compass, compass north matching the map,
  map dropdown manual pick, lookup crash fix, picture card and tooltip overlap fix, Bosses, Snipers and
  Locks layers, richer item cards, Battle Pass document spawn markers, FPS compass, self-update).
