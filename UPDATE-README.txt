Tarkov Price Overlay 1.8.1 (applies over 1.0.0 – 1.8.0, self-contained build)

INSTALL (update)
From 1.2.8 on, you can use Update now and the overlay installs this for you and restarts. To install by hand:
1. Close Tarkov Price Overlay (if "Minimize to tray" is on: right-click the tray icon › Quit).
2. Copy every file and folder in TarkovPriceOverlay-update-1.8.1.zip (including "licenses") into
   <your install folder>\TarkovPriceOverlay\self-contained
   and choose "Replace the files in the destination". Copy everything, not just the exe.
3. Start TarkovPriceOverlay.exe (overlay.log / smoke test says 1.8.1.0).
   Settings, tracked items, quest progress and map settings are kept.
New users: download TarkovPriceOverlay-win-x64.zip and run TarkovPriceOverlay\self-contained\TarkovPriceOverlay.exe.
Framework-dependent users: use Update now (it takes the full zip) or replace your framework-dependent folder from the full zip.

FIXED IN 1.8.1
- The main window no longer opens off-screen after the overlay was closed while minimized. Windows' minimized
  position (-32000, -32000) is no longer saved; the overlay remembers where the window was before. On start a
  saved position is used only if the title bar can be reached on one of your monitors, otherwise the window
  opens centered. Already saved -32000 positions are ignored automatically. The map pop-out gets the same check.

ALSO
- Includes everything from 1.0.1–1.8.0 (squad location sharing and squadmate pips on the compass, compass
  north matching the map, map dropdown manual pick, lookup crash fix, picture card and tooltip overlap fix,
  Bosses, Snipers and Locks layers, richer item cards, Battle Pass document spawn markers, FPS compass,
  self-update).
