Tarkov Price Overlay 1.9.0-beta.10 BETA (applies over 1.0.0 – 1.9.0-beta.9, self-contained build)

INSTALL (update)
From 1.2.8 on, you can use Update now and the overlay installs this for you and restarts. To install by hand:
1. Close Tarkov Price Overlay (if "Minimize to tray" is on: right-click the tray icon › Quit).
2. Copy every file and folder in TarkovPriceOverlay-update-1.9.0-beta.10.zip (including "licenses") into
   <your install folder>\TarkovPriceOverlay\self-contained
   and choose "Replace the files in the destination". Copy everything, not just the exe.
3. Start TarkovPriceOverlay.exe (overlay.log / smoke test says 1.9.0.0).
   Settings, tracked items, quest progress and map settings are kept.
New users: download TarkovPriceOverlay-win-x64.zip and run TarkovPriceOverlay\self-contained\TarkovPriceOverlay.exe.
Framework-dependent users: use Update now (it takes the full zip) or replace your framework-dependent folder from the full zip.

NEW IN 1.9.0-beta.10 (BETA)
- This is a beta prerelease. Only copies whose Release channel is set to "Beta (prereleases)" are offered it.
- If you have a saved squad pairing, the overlay now rejoins your squad automatically when it starts,
  including after an update.
- If the squad host isn't online yet, the overlay keeps trying quietly in the background: after 5, 10,
  20 and 30 seconds, then once a minute. Press Join to try again right away.
- If a paired squad session drops and the normal reconnect gives up, the overlay keeps retrying the
  same way instead of making you rejoin by hand.
- Automatic rejoining stops when you press Leave, remove the pairing, or the host rejects your access.
- New "Rejoin automatically on startup" checkbox in the Squad window, on by default. Turn it off to
  join manually. One-room invites never rejoin automatically.

NEW IN 1.9.0-beta.9 (BETA)
- This is a beta prerelease. Only copies whose Release channel is set to "Beta (prereleases)" are offered it.
- The HD Map Generator now includes Terminal, Icebreaker and The Labyrinth (14 maps total).
  - Terminal: 25 px/m outdoor surface and 50 px/m interiors on High.
  - Icebreaker: 50 px/m everywhere on High.
  - The Labyrinth: 80 px/m everywhere on High for trap visibility (50 px/m on Balanced, 32 px/m on Fast).
- Local map discovery recognizes generated maps for Terminal, Icebreaker and The Labyrinth, and the
  scene filters select the right game scenes for all three maps.

NEW IN 1.9.0-beta.8 (BETA)
- This is a beta prerelease. Only copies whose Release channel is set to "Beta (prereleases)" are offered it.
- Tiled map runs skip the redundant 8K surface image, the 4K floor PNGs and the unused layers preview
  sheet, saving about 40–45 MB and several extra render passes per map. New tiles-only maps and
  older maps both load.
- Empty interior and underground floor tiles and super-tile blocks are skipped before they reach the
  GPU, using a dilated low-resolution occupancy mask of each floor.
- Fully opaque interior floor tiles are saved as high-quality JPEG (quality 92, 4:4:4); tiles along
  transparent floor edges stay PNG, and each tile's format is recorded in _tiles.json.
- One persistent MSAA framebuffer is reused across super-tile blocks, and the per-block GPU sync
  (ctx.finish()) is removed.
- Terrain height files (scene.json and terrain_*_h.npy) are kept in <map>/terrain/ when the
  extraction cache is cleaned up automatically, so automatic floor switching on outdoor maps
  keeps working.

NEW IN 1.9.0-beta.7 (BETA)
- This is a beta prerelease. Only copies whose Release channel is set to "Beta (prereleases)" are offered it.
- The output folder you choose in the HD Map Generator is now saved immediately when you change it.
- Opaque surface tiles, 2K overviews and the 8K fallback image are now saved as high-quality JPEG
  (quality 92, 4:4:4): about 3.5–3.8x smaller and about 20x faster to save. Transparent interior
  floors stay PNG, and maps already rendered as PNG still load as before.
- On High, every interior and underground floor on every map renders at 50 px/m, while the outdoor
  surface of the 8 big outdoor maps (Woods, Shoreline, Lighthouse, Streets, Reserve, Customs,
  Interchange and End of the Line) renders at 25 px/m. Labs, Factory and Ground Zero stay at
  50 px/m everywhere.
- The renderer's maximum zoom canvas size was raised to 131,072 px so large maps reach the full
  50 px/m inside buildings.

NEW IN 1.9.0-beta.6 (BETA)
- This is a beta prerelease. Only copies whose Release channel is set to "Beta (prereleases)" are offered it.
- The live compass now pauses while Tarkov's inventory or menus are open, even when Tarkov hides the
  Windows cursor and draws its own cursor. Moving the mouse there no longer turns the compass.
- Tracking resumes shortly after you return to first-person looking around.

NEW IN 1.9.0-beta.5 (BETA)
- This is a beta prerelease. Only copies whose Release channel is set to "Beta (prereleases)" are offered it.
- The local HD Map Generator renders map tiles 2.5–3x faster with super-tile GPU batching: a block of
  tiles is rendered in one GPU pass with a shared ambient occlusion border.
- Tile PNG files are saved by multiple worker threads in parallel, with a bounded queue.
- Live progress still updates the tile counts for each layer after every super-tile block.
- With no local maps folder set, generated maps now default to TarkovPriceOverlay-Maps on the drive where
  Escape from Tarkov is installed, or the fixed drive with the most free space, instead of %LOCALAPPDATA%.
- The 3D cache, Python environment, pip downloads and temporary files stay inside the chosen output
  folder. The _tmp folder is deleted after each run.

NEW IN 1.9.0-beta.4 (BETA)
- This is a beta prerelease. Only copies whose Release channel is set to "Beta (prereleases)" are offered it.
- New "Generate HD Maps…" button in Settings… › Map & Screenshots › Local rendered maps builds detailed
  tiled top-down maps on your PC from your own Escape from Tarkov install.
- Choose all 11 maps or just some (Select all, Select none, Missing only); each map shows its detail
  level and status (Ready (tiled), Legacy 8K, Not generated).
- Live progress: overall bar and elapsed time, current-step bar (extraction, floors, tiles), a status
  for each map, a log, and Cancel.
- Quality presets: High (50 / 32 / 24 px/m, default), Balanced (32 / 24 / 16 px/m), Fast (16 px/m),
  with 4x MSAA and 8x anisotropic filtering.
- Each map's temporary 3D cache is deleted after rendering by default (saves about 10 GB). Python 3 is
  set up automatically on the first run, and generating is blocked while Tarkov is running.
- Finished maps are picked up right away: the local maps folder is set to the output and local maps
  are turned on.
- The generator scripts ship in a "mapgen" folder next to the overlay and contain no game assets.

NEW IN 1.9.0-beta.3 (BETA)
- This is a beta prerelease. Only copies whose Release channel is set to "Beta (prereleases)" are offered it.
- Locally rendered maps can use a tile pyramid: a small overview plus only the visible 512 px detail
  tiles, so zooming in stays sharp (up to 16 pixels per metre) without loading the whole image.
- Local maps use less CPU and memory: fast scaling, pictures freed while the map is hidden, and
  maps without tiles decoded at no more than 4096 px. This fixes slow item lookups and the price
  card not appearing while a large local map was loaded.
- Locally rendered maps draw an amber outline around the playable area. Toggle "Map borders" in the
  map's ⋯ menu (on by default). Playable border outlines from TarkovLootDesk, used with permission.

NEW IN 1.9.0-beta.2 (BETA)
- This is a beta prerelease. Only copies with Release channel set to "Beta (prereleases)" are offered it.
- Seasonal PvP Flea prices are shown in euros (€). Price history charts and the hover card chart use
  only one currency, so prices from before and after the switch are never mixed into one trend.
- The map recognizes End of the Line. tarkov.dev has no drawing for it yet; the overlay says so.
  If the game log names a location the overlay doesn't recognize, the previous map is cleared.
- The map dropdown now includes newly published tarkov.dev maps as well as the built-in maps.
- UNTAR patrols, QRF and security appear on the Bosses layer; UNTAR snipers appear on the Snipers layer.
- Seasonal vehicle extracts are described as paid in euros, and the Woods transits to End of the Line
  have a readable label.
- Docs now shows Season 2 documents. Until tarkov.dev publishes Season 2 positions, the map shows a
  notice instead of the old Season 1 spots. To see those, turn on Layers › Season 1 (archived pass).
- Squad sharing reconnects automatically if the connection drops, retrying for up to three minutes.
  The map shows "Reconnecting…" and dims the last known squad positions. Press Leave to stop retrying.
  Auto-reconnect adapted from traecneh/TarkovLootDesk, used with the author's permission.
- Optional local rendered maps: loads 8192 px top-down maps rendered locally on your PC (including
  End of the Line) with interior and underground floor layers composited over a dimmed exterior.
  Automatic floor switching follows each screenshot's (x, y, z) via _layers.json (plus an Auto /
  Surface / Underground / 1F / 2F / 3F... selector on the toolbar). Configure or disable in
  Settings… › Map & Screenshots › Local rendered maps; falls back to tarkov.dev maps when absent.
  Inspired by ConocoFieldsForever/atlas and traecneh/TarkovLootDesk (used with permission).
- The first start after this update refreshes saved map, quest, document and item icon data once.

NEW IN 1.9.0-beta.1 (BETA)
- New: the hover card shows a small poe.ninja-style chart of the item's Flea price over the last 7 days,
  under the "Flea 24h avg" row, with the 7-day change next to it (e.g. "+14% 7d"). Green means up,
  red means down, grey means roughly flat.
- The card appears as fast as before; the chart is filled in once the history loads, without the card
  moving. History is cached for 25 minutes, so repeat hovers show it right away.
- Turn it off in Settings… › Overlay & Card › Card fields: "7-day price sparkline on hover card".

NEW IN 1.8.4
- Fixed: in 1.8.3 the hover card stopped appearing when you rested the mouse on an item. The new
  angled tabs redrew themselves in an endless loop that kept the app busy, so auto-read on hover
  almost never ran. The backtick price shortcut was not affected. Auto-read works again.
- Fixed: the Flea price trend ("± 3% vs 48h") overlapped the subtitle under "Flea 24h avg" on the
  hover card and item details. The trend now has its own line under the subtitle.
- New: Settings… › Troubleshooting › Updates › Release channel: "Stable (main)" (default) or
  "Beta (prereleases)". Beta also offers prereleases so you can test upcoming changes first.
  Switching back to Stable offers the latest stable release, even if it is older than your beta.

ALSO
- Includes everything from 1.0.1–1.8.4 (the 1.8.3 Tarkov-style look, Flea price trend and squad elevation on the map, compass mouse tracking and smooth redraws, slashed-zero item
  matching, main window no longer opens off-screen after closing while minimized, squad location sharing
  and squadmate pips on the compass, compass north matching the map, map dropdown manual pick, lookup
  crash fix, picture card and tooltip overlap fix, Bosses, Snipers and Locks layers, richer item cards,
  Battle Pass document spawn markers, FPS compass, self-update).
