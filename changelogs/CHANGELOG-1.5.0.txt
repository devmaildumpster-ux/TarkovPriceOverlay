Tarkov Price Overlay 1.5.0 (applies over 1.0.0 – 1.4.1, self-contained build)

INSTALL (update)
From 1.2.8 on, you can use Update now and the overlay installs this for you and restarts. To install by hand:
1. Close Tarkov Price Overlay (if "Minimize to tray" is on: right-click the tray icon › Quit).
2. Copy every file and folder in TarkovPriceOverlay-update-1.5.0.zip (including "licenses") into
   <your install folder>\TarkovPriceOverlay\self-contained
   and choose "Replace the files in the destination". Copy everything, not just the exe.
3. Start TarkovPriceOverlay.exe (overlay.log / smoke test says 1.5.0.0).
   Settings, tracked items, quest progress and map settings are kept.
New users: download TarkovPriceOverlay-win-x64.zip and run TarkovPriceOverlay\self-contained\TarkovPriceOverlay.exe.
Framework-dependent users: use Update now (it takes the full zip) or replace your framework-dependent folder from the full zip.

FIX: ACTIVE QUESTS FROM EARLIER SESSIONS ARE SELECTED
- Tarkov's logs are not a full snapshot of your quest list. They only record a system message when a quest is
  started, failed or finished, while that game session's log folder still exists. The game deletes old log_*
  folders, so anything that happened before the remaining logs, or a partial hand-in, will not show up. Hideout
  builds are still not in the logs (set those in Hideout levels…).
- The live watcher still tails only the newest log folder (so the current raid stays instant), but the overlay
  used to leave Active quests from older folders off the map until you clicked Import from game logs in
  Quests…. It now reads every remaining log_* folder automatically at start (when "Update quest progress
  automatically from the game's quest messages" is on).
- If a folder's "Session mode: Pve" (or Regular) line was written after some quest messages, those earlier
  messages were applied to the app's current PvP/PvE mode instead of that session's mode. They now use the
  folder's session mode. Quest message type written as the string "10" (not just the number 10) is also read.
- Factory / Night Factory / Infected Factory share quest pins on the same drawing, and Ground Zero / Ground
  Zero 21+ / the tutorial do too, so an objective tagged for only one variant is not dropped when you have
  the other selected. "Active on this map" adds every started quest that has an objective here, without
  clearing pins from other maps. "Only my active quests" still shows every started quest, all maps.

NEW: WIKI LOCATION PICTURES WHEN YOU HOVER A QUEST MARKER
- Hover a quest marker on the Map window and the overlay loads location pictures from that quest's Tarkov
  Wiki page (escapefromtarkov.fandom.com, using the task's wikiLink). Trader portraits, icons, logos and
  other wiki chrome are skipped. Pictures are cached under %LOCALAPPDATA%\TarkovPriceOverlay\wiki-cache\
  and reused offline. If the wiki cannot be reached and nothing is cached, the text tooltip still works.
- When a page has several pictures you can step through them and open the wiki page. Fetches are
  asynchronous and never freeze the map.

NEW: MAP LOOT FINDER
- Tick "Loot finder" on the map toolbar, type an item name (autocomplete from the catalog) and the map
  marks possible locations of that loot on the current map. If this map has none, the status line lists
  which other maps do.
- What tarkov.dev actually provides, and what the marks mean:
  - Loose spawns (lootLoose): a world position where this item is one of the things that can appear
    (often among many). These are possible spawns, not guaranteed ones.
  - Locks: a door or room opened by the key you searched for.
  - Container types (lootContainers): positions of Jackets, Safes, Dead Scavs and similar. The API does
    not include item-to-container loot tables, so searching "LEDX" will not mark every jacket — only
    loose spots that list LEDX, and you can search "Jacket" itself to see jacket locations.
- Hover a mark to read that distinction. Clear removes the marks.

ALSO
- Includes everything from 1.0.1–1.4.1 (close-name matching, short-name hover cards, exit-list and
  double-O fixes, quest & hideout flags, icon tiebreaker, ammo chart, self-update).
