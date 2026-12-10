Tarkov Price Overlay 1.8.0 (applies over 1.0.0 – 1.7.0, self-contained build)

INSTALL (update)
From 1.2.8 on, you can use Update now and the overlay installs this for you and restarts. To install by hand:
1. Close Tarkov Price Overlay (if "Minimize to tray" is on: right-click the tray icon › Quit).
2. Copy every file and folder in TarkovPriceOverlay-update-1.8.0.zip (including "licenses") into
   <your install folder>\TarkovPriceOverlay\self-contained
   and choose "Replace the files in the destination". Copy everything, not just the exe.
3. Start TarkovPriceOverlay.exe (overlay.log / smoke test says 1.8.0.0).
   Settings, tracked items, quest progress and map settings are kept.
New users: download TarkovPriceOverlay-win-x64.zip and run TarkovPriceOverlay\self-contained\TarkovPriceOverlay.exe.
Framework-dependent users: use Update now (it takes the full zip) or replace your framework-dependent folder from the full zip.

NEW IN 1.8.0
- Squad location sharing (first release): click "Squad" on the map toolbar, type a display name, paste the
  invite from your squad host and click Pair once. After that, your host clicks Host and you click Join.
  While joined, every in-raid PrtScn shares your position, and squadmates on the same map show as blue dots
  with name and age on the map (main tab and pop-out) and as blue pips on the FPS compass, with ▲ or ▼
  when they're more than 3 m higher or lower than you. The host must forward TCP 52487; people who join
  need no ports. Your pairing is saved encrypted with your Windows account; invites and keys are never logged.
- The FPS compass's N/E/S/W now match the map's north on every map (it was upside down on the 180°-rotated
  maps such as Customs and Woods, and 90° off on Factory, The Lab and The Labyrinth).
- A map you pick by hand in the map dropdown no longer snaps back to the old raid's map.
- Fixed a lookup crash ("The calling thread must be STA…") that could stop the price card from appearing.
  When a tooltip isn't found, the log now records more detail to help diagnose it.

ALSO
- Includes everything from 1.0.1–1.7.0 (picture card and tooltip overlap fix, Bosses and Snipers layers,
  richer item cards with key-to-door info, Locks layer, Battle Pass document spawn markers,
  Obdolbos/tooltip OCR fixes, highlighted-cell icon recognition, FPS compass, quest log sync, wiki hover
  pictures, map loot finder, close-name matching, self-update).
