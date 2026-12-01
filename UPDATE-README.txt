Tarkov Price Overlay 1.6.2 (applies over 1.0.0 – 1.6.1, self-contained build)

INSTALL (update)
From 1.2.8 on, you can use Update now and the overlay installs this for you and restarts. To install by hand:
1. Close Tarkov Price Overlay (if "Minimize to tray" is on: right-click the tray icon › Quit).
2. Copy every file and folder in TarkovPriceOverlay-update-1.6.2.zip (including "licenses") into
   <your install folder>\TarkovPriceOverlay\self-contained
   and choose "Replace the files in the destination". Copy everything, not just the exe.
3. Start TarkovPriceOverlay.exe (overlay.log / smoke test says 1.6.2.0).
   Settings, tracked items, quest progress and map settings are kept.
New users: download TarkovPriceOverlay-win-x64.zip and run TarkovPriceOverlay\self-contained\TarkovPriceOverlay.exe.
Framework-dependent users: use Update now (it takes the full zip) or replace your framework-dependent folder from the full zip.

NEW IN 1.6.2
- Hovering a 1×1 item such as the Obdolbos cocktail injector no longer pops "Several possible matches" for
  three unrelated "(Green)" items (flare cartridge, Balaclava, keycard). The tooltip detector no longer
  accepts a stash cell as a tooltip, the icon reader no longer feeds syringe artwork or this overlay's own card
  to OCR, and a short name read off the icon must now agree with a readable tooltip name before it can create
  a card. overlay.log shows what was read and why anything was ignored.
- Tick "Docs" on the map toolbar (saved with your other map settings; no shortcut) to mark possible Battle
  Pass document spawns. Positions come from tarkov.dev. Hover a marker for the name, description, required
  key, floor, and a screenshot from the community Tarkov Documents Map (tarkovdocsmap.com) when the two
  maps line up. Pictures are cached under %LOCALAPPDATA%\TarkovPriceOverlay\docs-cache\. If a picture
  cannot be matched or the site is offline, markers still work and you can browse that map's pictures of
  the same type.

ALSO
- Includes everything from 1.0.1–1.6.1 (highlighted-cell icon recognition, FPS compass, quest log sync, wiki
  hover pictures, map loot finder, close-name matching, short-name hover cards, exit-list and double-O fixes).
