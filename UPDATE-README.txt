Tarkov Price Overlay 1.6.1 (applies over 1.0.0 – 1.6.0, self-contained build)

INSTALL (update)
From 1.2.8 on, you can use Update now and the overlay installs this for you and restarts. To install by hand:
1. Close Tarkov Price Overlay (if "Minimize to tray" is on: right-click the tray icon › Quit).
2. Copy every file and folder in TarkovPriceOverlay-update-1.6.1.zip (including "licenses") into
   <your install folder>\TarkovPriceOverlay\self-contained
   and choose "Replace the files in the destination". Copy everything, not just the exe.
3. Start TarkovPriceOverlay.exe (overlay.log / smoke test says 1.6.1.0).
   Settings, tracked items, quest progress and map settings are kept.
New users: download TarkovPriceOverlay-win-x64.zip and run TarkovPriceOverlay\self-contained\TarkovPriceOverlay.exe.
Framework-dependent users: use Update now (it takes the full zip) or replace your framework-dependent folder from the full zip.

NEW IN 1.6.1
- Hovering a 1×1 ammo round such as 5.56x45mm FMJ no longer pops "Several possible matches" for the
  M4A1 rifle, upper receiver and front sight in the cells around it. The overlay now prefers Tarkov's
  black framed name tooltip over stash-cell labels, and looks at the highlighted cell under the
  cursor — its grid size and (for a short list of candidates) its picture, compared with cached
  tarkov.dev icons — to break remaining ties and to reject a clearly wrong shape. A verified
  full-name read is never overridden. Icons are fetched only for those candidates and cached under
  %LOCALAPPDATA%\TarkovPriceOverlay\icon-cache\ so later raids work offline. You can turn this off
  in Settings… › Overlay: "Match the highlighted item icon (cell size + picture) to break ties"
  (on by default).

ALSO
- Includes everything from 1.0.1–1.6.0 (FPS compass, quest log sync, wiki hover pictures, map loot
  finder, close-name matching, short-name hover cards, exit-list and double-O fixes).
