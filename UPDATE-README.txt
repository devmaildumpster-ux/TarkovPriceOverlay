Tarkov Price Overlay 1.4.1 (applies over 1.0.0 – 1.4.0, self-contained build)

INSTALL (update)
From 1.2.8 on, you can use Update now and the overlay installs this for you and restarts. To install by hand:
1. Close Tarkov Price Overlay (if "Minimize to tray" is on: right-click the tray icon › Quit).
2. Copy every file and folder in TarkovPriceOverlay-update-1.4.1.zip (including "licenses") into
   <your install folder>\TarkovPriceOverlay\self-contained
   and choose "Replace the files in the destination". Copy everything, not just the exe.
3. Start TarkovPriceOverlay.exe (overlay.log / smoke test says 1.4.1.0).
   Settings, tracked items, quest progress and map settings are kept.
New users: download TarkovPriceOverlay-win-x64.zip and run TarkovPriceOverlay\self-contained\TarkovPriceOverlay.exe.
Framework-dependent users: use Update now (it takes the full zip) or replace your framework-dependent folder from the full zip.

FIX: CLOSE NAMES NO LONGER SHOW "SEVERAL POSSIBLE MATCHES" WHEN THE TOOLTIP IS CLEAR
- Hovering a short, distinct name that has a 1-character neighbour (for example 7.62x39mm SP vs HP, or
  AR-15 Colt A2 vs A1 pistol grips, or Dorm room 204 vs 206 keys) could show a "Several possible matches"
  picker even when the tooltip looked perfectly readable. A small OCR slip — a missing caliber "x"
  ("7.62 39mm SP"), a Latin/Cyrillic look-alike ("Р" for "P"), or the last letter of a short suffix getting
  clipped against the tooltip frame — made the exact name miss, and the matcher then refused to pick the
  closer of the two neighbours.
- The overlay now:
  - Treats typographic × and Cyrillic/Greek letters that look like Latin ones as the Latin letter, so a
    clean read still hits the exact catalog name.
  - Restores a dropped caliber "x" ("7.62 39mm", "5.45-39", "9 19mm") when that produces a complete
    catalog name (ammo, magazines, barrels, weapons, and other items with a caliber in the name).
  - Completes a unique 1–2 letter suffix that only one item has ("7.62x39mm S" → SP), without guessing
    when two items complete the same prefix ("7.62x39mm P" still asks you to pick SP or HP).
  - Suggests a unique 1-character-off name as a strong possible match when it is clearly closer than the
    runner-up and the digits still agree (calibers, capacities and key numbers stay distinct).
- Genuine ties are unchanged: identical catalog names, two equally close neighbours, garbled OCR, and
  names that differ only by a digit still show the picker or stay unmatched.

ALSO
- Includes everything from 1.0.1–1.4.0 (quest & hideout flags, icon tiebreaker, exit-list fix, ammo chart,
  Update now, update check, …).
