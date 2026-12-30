Tarkov Price Overlay 1.9.1-beta.6 BETA (applies over 1.0.0 – 1.9.1-beta.5, self-contained build)

INSTALL (update)
From 1.2.8 on, you can use Update now and the overlay installs this for you and restarts. To install by hand:
1. Close Tarkov Price Overlay (if "Minimize to tray" is on: right-click the tray icon › Quit).
2. Copy every file and folder in TarkovPriceOverlay-update-1.9.1-beta.6.zip (including "licenses" and "mapgen") into
   <your install folder>\TarkovPriceOverlay\self-contained
   and choose "Replace the files in the destination". Copy everything, not just the exe.
3. Start TarkovPriceOverlay.exe (overlay.log / smoke test says 1.9.1.0).
   Settings, tracked items, quest progress and map settings are kept.
New users: download TarkovPriceOverlay-win-x64.zip and run TarkovPriceOverlay\self-contained\TarkovPriceOverlay.exe.
Framework-dependent users: use Update now (it takes the full zip) or replace your framework-dependent folder from the full zip.

NEW IN 1.9.1-beta.6 (BETA)
- This is a beta prerelease. Only copies whose Release channel is set to "Beta (prereleases)" are offered it.
- Fixed dark rectangular blocks that appeared along the edges of the playable area on Lighthouse,
  Shoreline, Customs, Interchange, Reserve, Woods, Streets and Ground Zero at some zoom levels.
  This works with maps you have already generated.
- Newly generated maps now fill these outer areas with lower-resolution terrain at every zoom level.
- Factory basement fake rooms, which cannot be entered, now appear as empty dark areas with their
  wall outlines, so the walkable basement corridors are easier to tell apart. Re-generate Factory
  to get this change.
- Because all maps share one render version, the overlay will prompt you to re-generate all 14 maps
  generated with an older version. Only Factory's rendered map changes in this release.
  Existing maps still work until you redo them, so you can re-generate maps whenever you want.

NEW IN 1.9.1-beta.5 (BETA)
- This is a beta prerelease. Only copies whose Release channel is set to "Beta (prereleases)" are offered it.
- Ground Zero now shows its roads, sidewalks and courtyards, and has a separate underground layer
  showing the tunnels and parking.
- Interchange now shows separate mall floors and the underground garage without the roof covering
  them, and the previously missing OLI, IDEA and Goshan building sections are restored.
- Interior and underground floors on every map show cut walls as dark outlines, like a floor plan.
  Doorways stay open, and trees and outdoor clutter are not outlined.
- Reserve tarmac and other vertex-painted ground surfaces now show their proper asphalt texture
  instead of large pebbles.
- Shoreline and other outdoor maps now include previously missing surrounding land. Sea water is
  shown only at the actual coast.
- Areas outside the playable border are included at a lower resolution, so edges look continuous,
  while the playable area keeps full detail.
- All 14 maps generated with an older version will prompt you to re-generate them to get these fixes.
  Existing maps still work until you redo them, so you can re-generate maps whenever you want.
- Playable map border outlines from TarkovLootDesk, used with permission.

NEW IN 1.9.1-beta.4 (BETA)
- This is a beta prerelease. Only copies whose Release channel is set to "Beta (prereleases)" are offered it.
- The Labyrinth now has an escape helper for the start room. Choose where you started to see
  the levers, valves and doors in the order you need to use them, with matching markers on the map.
  Labyrinth puzzle positions from tarkov.dev.
- Permanent markers show where keys can spawn in fixed locations on each map.
- The large colored zone overlays have been removed from the Labyrinth view.
- Regenerated indoor maps (Factory, Labs and The Labyrinth) are easier to read: walkable floors,
  walls and doorways are clearer, and overhead objects and unused character models are removed.
- Regenerated indoor and outdoor maps no longer show black streaks, dark rectangles or black blobs
  caused by decals and shadow effects. Road markings such as crosswalks and lane lines remain.
- Maps rendered with an older version will prompt you to re-generate them to get these visual fixes.
  Existing maps still work until you redo them, so you can re-generate maps whenever you want.
- Playable map border outlines from TarkovLootDesk, used with permission.

NEW IN 1.9.1-beta.3 (BETA)
- This is a beta prerelease. Only copies whose Release channel is set to "Beta (prereleases)" are offered it.
- The map generator no longer needs Python installed on your PC. The first time you generate a map,
  it downloads a ready-to-use runtime (about 64 MB), checks the download and reuses it after that.
- This fixes the "Failed to build installable wheels" error some people got while the generator
  was setting up its Python packages, because everything it needs now comes ready to run.
- The generator log shows symbols and other characters correctly instead of garbled text.
  Download errors now explain what went wrong and what to do.
- Maps you already generated still load. You don't need to generate them again.

NEW IN 1.9.1-beta.2 (BETA)
- This is a beta prerelease. Only copies whose Release channel is set to "Beta (prereleases)" are offered it.
- Map generation is many times faster, especially on large indoor maps such as Interchange.
  Big maps should now take minutes instead of hours.
- Shading now runs on the graphics card, each area only draws the objects inside it, and
  zoomed-out map levels are made by shrinking the detailed tiles instead of rendering them again.
- If map generation is stopped or crashes, start the same map again with the same output folder
  and settings and the generator picks up where it left off. This also works for unfinished maps
  started with the previous versions.
- The generator saves each map tile completely before keeping it, so an interruption doesn't leave
  a half-written tile behind.
- The HD Map Generator now shows how many tiles it makes per second and about how much time is left.
- Maps you already generated still load. You don't need to generate them again.

NEW IN 1.9.1-beta.1 (BETA)
- This is a beta prerelease. Only copies whose Release channel is set to "Beta (prereleases)" are offered it.
- Local maps of Factory, Labs and The Labyrinth now face the same way as the standard maps on
  tarkov.dev instead of appearing sideways.
- Factory, Labs and The Labyrinth open on the ground floor and hide roof-only layers, so you see
  the inside of the map instead of the roof.
- Automatic floor switching no longer falls back to the roof view when you are between floors.
- These display fixes apply automatically to maps you already generated. You don't need to
  generate them again.
- Ground Zero generates successfully now. The generator opens each game file only once, fixing
  the "Too many open files" error that stopped Ground Zero from generating.
- When a map fails to generate, the HD Map Generator shows the actual error.
- Optional: generate Factory again for a cleaner indoor render. A new render shows the ground
  floor in the base image, removes the tunnel outside the playable area and adds a separate layer
  for the upper catwalks. The generator shows a hint for older indoor maps that would benefit.

NEW IN 1.9.0 (SINCE 1.8.4)
7-DAY PRICE SPARKLINE ON THE HOVER CARD
- The hover card shows a small chart of the item's Flea price over the last 7 days, under the
  "Flea 24h avg" row, with the 7-day change next to it. Green means the price rose, red means it fell,
  and grey means it stayed within 1%.
- The chart loads without delaying or moving the card, and price history is cached for 25 minutes.
  Items without enough price history show no chart.
- Turn it off in Settings… › Overlay & Card › Card fields: "7-day price sparkline on hover card".

BUILT-IN HD MAP GENERATOR (OPTIONAL)
- Settings… › Map & Screenshots › Local rendered maps › Generate HD Maps… builds detailed top-down
  maps on your own PC from your own Escape from Tarkov install. No game-derived map images are shipped
  or downloaded.
- Supports 14 maps, including Terminal, Icebreaker and The Labyrinth. Pick all maps, only missing
  ones, or individual maps, and choose High, Balanced or Fast quality.
- A live progress tracker shows overall progress, the current step, each map's status and a log.
  You can cancel at any time. Generating is blocked while Escape from Tarkov is running.
- Interior and underground floors are separate layers. The map switches floors automatically from the
  coordinates in your position screenshot, or you can pick a floor manually.
- An amber outline marks the playable area. Turn it on or off with "Map borders" in the map's ⋯ menu.
  Playable map border outlines from TarkovLootDesk, used with permission.
- On High, every interior and underground floor renders at 50 px/m. The outdoor surface of the big
  outdoor maps renders at 25 px/m. Labs, Factory, Ground Zero and Icebreaker render at 50 px/m
  everywhere. The Labyrinth renders at 80 px/m everywhere so traps are easier to see
  (50 px/m on Balanced, 32 px/m on Fast).
- The map loads only the detail tiles that are visible, so zooming stays sharp while using less
  memory. Local maps use much less CPU and memory, fixing slow item lookups and a price card that
  could fail to appear while a large local map was loaded.

FASTER MAP GENERATION AND SMALLER MAP FILES
- Rendering several tiles in one graphics-card pass makes tile rendering 2.5–3x faster. The generator
  also skips empty tiles and tiles outside the playable area, and reuses graphics memory between passes.
- Opaque tiles and overviews are saved as high-quality JPEG, which takes much less disk space and saves
  faster. Transparent floor edges stay PNG. Redundant full-size images are no longer saved.
- Maps you already generated, including older PNG maps, still load. Generating them again is optional.
- By default, maps are saved on the drive where Escape from Tarkov is installed. A chosen output
  folder is saved immediately, and temporary files stay in that folder and are cleaned up afterwards.
- Terrain height data is kept when the temporary cache is cleaned up, so automatic floor switching
  on outdoor maps keeps working.

SQUAD
- Squad sharing reconnects automatically if the connection drops, retrying for up to three minutes.
  The map shows "Reconnecting…" and dims the last known squad positions.
  Auto-reconnect adapted from TarkovLootDesk, used with the author's permission.
- If you have a saved squad pairing, the overlay rejoins your squad automatically when it starts,
  including after an update. If the host isn't online, or the normal reconnect gives up, it keeps
  trying quietly in the background. Press Join to try again right away.
- Automatic rejoining stops when you press Leave, remove the pairing, or the host rejects your access.
  Turn off "Rejoin automatically on startup" in the Squad window to join manually.
  One-room invites never rejoin automatically.

TARKOV 1.4.0.0: SEASON 2 AND END OF THE LINE
- Seasonal PvP Flea prices are shown in euros (€), and price charts never mix euros with older prices.
- The map recognizes End of the Line and lists newly published tarkov.dev maps. If the game log names
  an unknown location, the previous map is cleared.
- UNTAR patrols, QRF and security appear on the Bosses layer; UNTAR snipers appear on the Snipers layer.
- Seasonal vehicle extracts are described as paid in euros, and the Woods transits to End of the Line
  have a readable label.
- Docs shows Season 2 documents. Until tarkov.dev publishes their positions, the map shows a notice.
  Old Season 1 spots are under Layers › Season 1 (archived pass).
- The first start after this update refreshes saved map, quest, document and item icon data once.

FIXES
- The live compass now pauses while Tarkov's inventory or menus are open, so moving the mouse there
  no longer turns the compass.
- The updater is now built without the build machine's debug file path.

CREDITS
- Local map rendering and interior layer concepts inspired by atlas and TarkovLootDesk
  (used with permission).

ALSO
- Includes everything from 1.0.1–1.8.4.
