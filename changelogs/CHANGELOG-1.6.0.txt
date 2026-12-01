Tarkov Price Overlay 1.6.0 (applies over 1.0.0 – 1.5.0, self-contained build)

INSTALL (update)
From 1.2.8 on, you can use Update now and the overlay installs this for you and restarts. To install by hand:
1. Close Tarkov Price Overlay (if "Minimize to tray" is on: right-click the tray icon › Quit).
2. Copy every file and folder in TarkovPriceOverlay-update-1.6.0.zip (including "licenses") into
   <your install folder>\TarkovPriceOverlay\self-contained
   and choose "Replace the files in the destination". Copy everything, not just the exe.
3. Start TarkovPriceOverlay.exe (overlay.log / smoke test says 1.6.0.0).
   Settings, tracked items, quest progress and map settings are kept.
New users: download TarkovPriceOverlay-win-x64.zip and run TarkovPriceOverlay\self-contained\TarkovPriceOverlay.exe.
Framework-dependent users: use Update now (it takes the full zip) or replace your framework-dependent folder from the full zip.

NEW: FPS COMPASS ON PRTSCN
- Each in-raid position screenshot (Tarkov's own PrtScn / Screenshot key, the one that already puts your
  dot and facing on the map) also shows a click-through, non-activating FPS compass tape near the top of
  the Tarkov game monitor. It never steals focus or blocks clicks. There is no crosshair.
- The tape is a traditional heading rose (N, NE, E, SE, S, SW, W, NW, degree ticks, a center caret with
  your heading in degrees). North is Tarkov's world +Z, East is +X — the same axes as the in-game compass
  and the yaw in the screenshot file name. Some 2D map drawings are rotated (Customs is 180°), so "up" on
  those maps is not world North; the tape still uses world North.
- A green marker is your nearest available extract, with its short name and distance in metres (for
  example "Outskirts 240m"). When you have read the exit list with double-O, only those extracts are
  considered. Otherwise it uses your PMC / Scav / Auto side. Transits are ignored unless no regular
  extract remains. A target behind you sits on the left or right edge of the tape with a ◄ or ► arrow.
- A gold marker is your primary quest objective. Right-click a quest pin on the Map window and choose
  "Set as primary compass objective" (a gold star marks it). More ▾ › Clear primary compass objective
  removes it. The pin is kept until you clear it, including in later raids. If nothing is starred, the
  tape falls back to the nearest active-and-selected objective on this map that has coordinates, then
  any active one, then any selected one.
- The tape fades out smoothly after 8 seconds (3–20 s in Settings… › Map & Screenshots). A new
  screenshot resets the timer and snaps the heading back to the exact yaw from the file name.

NEW: LIVE SCREEN-ROTATION TRACKING
- While the tape is visible, and only while Tarkov is the foreground window, the overlay captures a
  thin horizontal band in the upper-middle of the game window (~20–38% of its height, downscaled to
  256×32) about 18 times a second and measures how far the world shifted left or right. That pixel
  shift is turned into degrees using your Tarkov vertical FOV (default 63°, 50–75 in Map settings)
  converted to horizontal FOV from the game window's aspect: hFov = 2 × atan(tan(vFov/2) × aspect).
  Turning right makes the world slide left, so the heading increases — the same sign as Tarkov's yaw.
- Tracking stops the moment the tape fades, so the CPU cost over a whole raid is negligible. If you
  alt-tab, capture pauses (the last heading is kept) until Tarkov is in front again.
- Honest limits: very fast flicks, dark hallways, close walls or bushes can still introduce a little
  drift, which the next PrtScn snaps right back. You can turn live tracking off and use snapshot-only
  headings if you prefer.

SETTINGS
- Settings… › Map & Screenshots: "Show the FPS compass when I take a position screenshot" (on by
  default), "Live screen-rotation tracking" (on by default), Tarkov FOV 50–75 (default 63), auto-fade
  seconds (default 8).

ALSO
- Includes everything from 1.0.1–1.5.0 (quest log sync, wiki hover pictures, map loot finder,
  close-name matching, short-name hover cards, exit-list and double-O fixes, quest & hideout flags,
  icon tiebreaker, ammo chart, self-update).
