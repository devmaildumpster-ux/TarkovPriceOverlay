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


FIX: SCAV EXIT LIST MARKS SHORT NAMES (GATE 3) AND DOUBLE-O IS RELIABLE
- On a Scav raid the game labels extracts EXIT01, EXIT02, EXIT03 (PMC raids use EXFIL01…). The overlay only
  stripped EXFIL labels, so a short name like "EXIT01 Gate 3" often failed to match while longer rows
  ("Camera Bunker Door", "Office Window") still did. The top row can also pick up the green
  "Find an extraction point" header. Both are handled now: EXIT/EXFIL/TRANSIT labels (and common OCR
  look-alikes) are stripped without touching real words like "Exit to Woods" or "Railway Exfil", the
  header is removed, and a complete extract name at the end of a line counts as an exact match. Short
  names on every map (D-2, ZB-14, Pier, Cliff, Hole, RUAF, Gate 0/2/3, …) benefit the same way.
- Double-tapping O to open the list could miss a quick tap (the key was only checked every 100 ms, and
  only while it was held down) or fire on the first tap (which only shows the raid timer) and then
  ignore a real double-tap for about 1.5 seconds. The overlay now looks for a double-tap, also notices
  taps that happen between checks, and will re-run the read if you tap O again while it is waiting.
- Auto (from the raid) used to show every exit in PvE, because the raid-log countdown is not a
  trustworthy PMC vs Scav signal there. After you open the list, the overlay now reads the row labels:
  EXIT01, EXIT02… means a Scav raid and EXFIL01… means a PMC raid. The map then hides the other side's
  exits (so Factory PMC gates are not left sitting dimmed next to your three Scav extracts) and the
  status line says "Scav exits" or "PMC exits" instead of "all exits". You can still pick PMC or Scav
  by hand under More ▾.
- On Woods (and any long muted-grey list) a read could light up only one extract — often the longest name,
  like "Power Line Passage (Flare)" — while Friendship Bridge, ZB-014, Bridge V-Ex and Outskirts stayed
  dimmed. The list uses thin grey lettering (~140–199, not white) on dark bars; a wide contrast filter was
  hollowing those 1-pixel strokes so the text reader only kept a long line. The overlay now finds the lime
  header, crops to that panel, thresholds the grey text so letters stay solid, always also reads the raw
  enlarged crop (not just the filtered copy), and treats common look-alikes in short codes (ZB-014 read as
  70-014) as a match. The capture is a little taller so the last transit rows are not clipped.

FIX: SHORT NAMES SHOW A CARD (LARGER SCAN, NARROW TOOLTIPS)
- Hovering a short item name (Bolts, Awl, Soap, F-1, AI-2, MRE, CAT, CMS, Milk, MP5, TT, …) sometimes
  showed no card even though the tooltip was on screen. Three things piled up:
  - The screenshot around the cursor only looked 125 px above and 245 px to the left, so a small
    tooltip sitting above a stash or flea cell, or slightly off to the side, was never captured.
  - A very narrow box (about 35–70 px wide) could be thrown out because its short title did not fill
    enough of the box, or because the mouse pointer's 16×24 zone sat on top of the letters and the
    overlay ignored every pixel in that rectangle — including the name.
  - A 2-letter read such as "F-1", "TT", "PM" or "5-7" (the compact form is only two characters)
    was discarded before the overlay could use it as an exact short name.
- The overlay now:
  - Looks 200 px above, 300 px left, 520 px right and 280 px below the cursor on the first pass
    (820×480), and retries in a taller 1200×500 window (220 px above) if needed.
  - Accepts narrow, padded short-name boxes, keeps title lettering that sits next to the pointer,
    and adds a margin plus extra 3×/4× reads when the cropped title is tiny.
  - Turns an exact 2-letter catalog short name into a card, but never for HUD words such as OK,
    Buy, All, PvE, PMC, LVL, EXP, KG, RUB, USD or EUR.


ALSO
- Includes everything from 1.0.1–1.4.0 (quest & hideout flags, icon tiebreaker, exit-list fix, ammo chart,
  Update now, update check, …).
