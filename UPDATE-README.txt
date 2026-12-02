Tarkov Price Overlay 1.7.0 (applies over 1.0.0 – 1.6.2, self-contained build)

INSTALL (update)
From 1.2.8 on, you can use Update now and the overlay installs this for you and restarts. To install by hand:
1. Close Tarkov Price Overlay (if "Minimize to tray" is on: right-click the tray icon › Quit).
2. Copy every file and folder in TarkovPriceOverlay-update-1.7.0.zip (including "licenses") into
   <your install folder>\TarkovPriceOverlay\self-contained
   and choose "Replace the files in the destination". Copy everything, not just the exe.
3. Start TarkovPriceOverlay.exe (overlay.log / smoke test says 1.7.0.0).
   Settings, tracked items, quest progress and map settings are kept.
New users: download TarkovPriceOverlay-win-x64.zip and run TarkovPriceOverlay\self-contained\TarkovPriceOverlay.exe.
Framework-dependent users: use Update now (it takes the full zip) or replace your framework-dependent folder from the full zip.

NEW IN 1.7.0
- The map's picture card (quest wiki photos and document-spawn screenshots) no longer covers the marker's
  text tooltip. Title and details sit at the top of the same card, and the separate canvas tooltip is hidden
  while the picture card is open. The card still stays inside the map and off the marker near edges and corners.
- Tick "Bosses" and "Snipers" on the map toolbar (saved, off by default, no shortcut) to mark high-danger
  areas. Boss, Raider, Rogue and other special-group zones are diamonds (red for bosses, orange for groups);
  AI sniper scav spots are purple triangles. Hover a marker for raid or wave chance, the chance for that
  area if it spawns, timing (Cultist Priest night window 22:00–07:00, timed waves, switch or lever triggers),
  escorts, areas tarkov.dev has no position for, roaming bosses such as Partisan, and the floor. Positions
  come from tarkov.dev. Terminal's four sniper spots come from the MIT-licensed tarkov-dev maps_static data.
- Item hover cards add one compact row of use stats, without changing price, per-slot, ammo or quest and
  hideout rows. Keys show uses, the maps and lock types they open (including "needs power") once map data
  is loaded, and the quests that need them. Medkits show HP, heal per use, cures and bleed costs;
  painkillers show uses, duration and energy or hydration penalties; food and drink show energy and
  hydration; armor and helmets show class, durability, zones in plain words, material and penalties;
  headsets show ambient volume, gain and distance.
- Tick "Locks" on the map toolbar (saved, off by default, no shortcut) to mark every locked door as a gold
  padlock (a cyan underline if it needs power). Hover one for the required key with its flea and trader
  price, uses and quest use; the floor, height and a nearby named exit or switch; and the containers and
  loose spawns tarkov.dev places within about 10 m on the same floor, highest-value loose items first.
  These are labelled as nearby possible spawns, not a loot table for the room (tarkov.dev has no
  container-level loot table under a license we can use).

ALSO
- Includes everything from 1.0.1–1.6.2 (Battle Pass document spawn markers, Obdolbos/tooltip OCR fixes,
  highlighted-cell icon recognition, FPS compass, quest log sync, wiki hover pictures, map loot finder,
  close-name matching, short-name hover cards, exit-list and double-O fixes).
