Tarkov Price Overlay 1.9.2-beta.4 BETA (applies over 1.0.0 – 1.9.2-beta.3, self-contained build)

INSTALL (update)
From 1.2.8 on, you can use Update now and the overlay installs this for you and restarts. To install by hand:
1. Close Tarkov Price Overlay (if "Minimize to tray" is on: right-click the tray icon › Quit).
2. Copy every file and folder in TarkovPriceOverlay-update-1.9.2-beta.4.zip (including "licenses" and "mapgen") into
   <your install folder>\TarkovPriceOverlay\self-contained
   and choose "Replace the files in the destination". Copy everything, not just the exe.
3. Start TarkovPriceOverlay.exe (overlay.log / smoke test says 1.9.2.0).
   Settings, tracked items, quest progress and map settings are kept.
New users: download TarkovPriceOverlay-win-x64.zip and run TarkovPriceOverlay\self-contained\TarkovPriceOverlay.exe.
Framework-dependent users: use Update now (it takes the full zip) or replace your framework-dependent folder from the full zip.

NEW IN 1.9.2-beta.4 (BETA)
- This is a beta prerelease. Only copies whose Release channel is set to "Beta (prereleases)" are offered it.
- Logs are now scrubbed before they are written to overlay.log and error.log, including updater entries.
  Personal folders (including OneDrive and Documents) are replaced with %USERPROFILE%, and usernames,
  PC names, IP addresses, email addresses, squad invites, access keys and tokens are removed.
- Squad logs no longer include the host's port or any part of its certificate fingerprint, and error
  messages from a squad host are scrubbed too.
- Entries written by earlier versions are unchanged. Check logs before sharing them.
- The Walkthrough's Troubleshooting step now mentions that logs are scrubbed.
- Includes everything from 1.9.2-beta.3.

NEW IN 1.9.2-beta.3 (BETA)
- This is a beta prerelease. Only copies whose Release channel is set to "Beta (prereleases)" are offered it.
- A new Walkthrough opens on a fresh install. It guides new users through price checks and hotkeys,
  the overlay's appearance, the map, HD maps, quests, squad sharing, game mode, updates and
  Troubleshooting, and can open the matching screen for each step.
- Tick "Don't show this on launch" to stop it opening by itself. Existing users updating from an
  earlier version won't see it automatically. Anyone can open it from
  Settings > Troubleshooting > Help > Show walkthrough.
- Fixed a squad hosting problem: when several squadmates updated their positions at the same time,
  a squadmate could keep seeing an older position or roster. The host now always sends the latest
  state, and sends the welcome message before any squad positions when someone joins.
- Includes everything from 1.9.2-beta.2.

NEW IN 1.9.2-beta.2 (BETA)
- This is a beta prerelease. Only copies whose Release channel is set to "Beta (prereleases)" are offered it.
- You can now host a squad directly in the overlay. Open Squad on the map toolbar, choose
  Host a squad, enter your display name and click Host.
- Create invite (copy) copies a single-use pairing invite to your clipboard. It expires after
  15 minutes. Guest room invite (copy) creates an invite that lasts for the current hosting session.
- The host and up to 7 squadmates share positions from in-raid screenshots. The host can see
  paired members and revoke their access.
- The port is TCP 52487 by default and can be changed before starting. The overlay tries to open
  the port on your router automatically and removes that mapping when hosting stops. If that
  fails, forward the TCP port manually. Allow in Firewall adds a Windows Firewall rule.
- Connections are encrypted. The host's certificate and saved member keys are protected by Windows.
- To host, close any other squad host using the same port first.
- Includes everything from 1.9.2-beta.1.

NEW IN 1.9.2-beta.1 (BETA)
- This is a beta prerelease. Only copies whose Release channel is set to "Beta (prereleases)" are offered it.
- On local maps, store and location names now show only on the floor you are viewing, so names
  from different floors no longer pile on top of each other. This works on every map with floors.
- Loot finder items, loose loot, containers and other point markers on your floor stay at full
  brightness. Markers on other floors remain visible but dimmed, with an up arrow for a higher
  floor or a down arrow for a lower floor.
- Overlapping location names are reduced by keeping the larger name. Zoom in to see more.
- Names without floor data stay visible on every floor.
- This works with maps you already generated. You don't need to generate them again.

NEW IN 1.9.1 (SINCE 1.9.0)
CLEARER INTERIOR AND UNDERGROUND MAPS
- Local maps of Factory, Labs and The Labyrinth now face the same way as the standard maps on
  tarkov.dev instead of appearing sideways.
- Factory, Labs and The Labyrinth open on the ground floor and hide roof-only layers. Automatic
  floor switching no longer falls back to the roof view when you are between floors.
  These display fixes also apply to maps you already generated.
- Indoor maps show walkable floors, walls and doorways more clearly. Interior and underground
  floors on every map show cut walls as dark outlines, like a floor plan, while doorways stay open.
- Interchange shows separate mall floors and the underground garage, and the previously missing
  OLI, IDEA and Goshan building sections are restored.
- Factory basement fake rooms, which cannot be entered, appear as empty dark areas with their
  wall outlines, making the walkable basement corridors easier to tell apart.
- Ground Zero shows its roads, sidewalks and courtyards, and has a separate underground layer
  showing the tunnels and parking.
- Removed black streaks, dark rectangles and black blobs caused by decals and shadow effects.
  Road markings remain. Reserve tarmac and other vertex-painted ground surfaces show their proper
  texture instead of large pebbles.

MAP EDGES AND SURROUNDING TERRAIN
- Areas outside the playable border are included at a lower resolution, while the playable area
  keeps full detail. Shoreline and other outdoor maps include previously missing surrounding land,
  and sea water is shown only at the actual coast.
- Fixed dark rectangular blocks that appeared along the edges of the playable area at some zoom
  levels on Lighthouse, Shoreline, Customs, Interchange, Reserve, Woods, Streets and Ground Zero.
  This fix also applies to maps generated in 1.9.1-beta.5.

MAP HELPERS AND MARKERS
- The Labyrinth has an escape helper for the start room. Choose where you started to see the
  levers, valves and doors in the order you need to use them, with matching markers on the map.
  Labyrinth puzzle positions from tarkov.dev.
- Permanent markers show where keys can spawn in fixed locations on each map.
- The large colored zone overlays have been removed from the Labyrinth view.

FASTER, SIMPLER MAP GENERATION
- Map generation is many times faster, especially on large indoor maps such as Interchange.
  Big maps should now take minutes instead of hours.
- The generator no longer needs Python installed on your PC. The first time you generate a map,
  it downloads a ready-to-use runtime (about 64 MB), checks the download and reuses it after that.
- If map generation is stopped or crashes, start the same map again with the same output folder
  and settings to pick up where it left off. Tiles are saved completely, so an interruption doesn't
  leave a half-written tile behind.
- The generator shows how many tiles it makes per second and about how much time is left.
- Ground Zero no longer fails with the "Too many open files" error. The generator shows the actual
  error when a map fails to generate, and its logs and download errors are easier to read.

RE-GENERATING MAPS
- All 14 maps generated with an older version will prompt you to re-generate them to get these
  visual fixes. Existing maps still work until you redo them, so you can re-generate maps whenever
  you want. Close Escape from Tarkov before generating maps.

CREDITS
- Playable map border outlines from TarkovLootDesk, used with permission.

ALSO
- Includes everything from 1.0.1–1.9.0.
