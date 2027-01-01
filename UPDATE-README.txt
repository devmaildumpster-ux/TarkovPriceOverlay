Tarkov Price Overlay 1.9.2 (applies over 1.0.0 – 1.9.2-beta.4, self-contained build)

INSTALL (update)
From 1.2.8 on, you can use Update now and the overlay installs this for you and restarts. To install by hand:
1. Close Tarkov Price Overlay (if "Minimize to tray" is on: right-click the tray icon › Quit).
2. Copy every file and folder in TarkovPriceOverlay-update-1.9.2.zip (including "licenses" and "mapgen") into
   <your install folder>\TarkovPriceOverlay\self-contained
   and choose "Replace the files in the destination". Copy everything, not just the exe.
3. Start TarkovPriceOverlay.exe (overlay.log / smoke test says 1.9.2.0).
   Settings, tracked items, quest progress and map settings are kept.
New users: download TarkovPriceOverlay-win-x64.zip and run TarkovPriceOverlay\self-contained\TarkovPriceOverlay.exe.
Framework-dependent users: use Update now (it takes the full zip) or replace your framework-dependent folder from the full zip.

NEW IN 1.9.2 (SINCE 1.9.1)
MAPS
- On local maps, store and location names now show only on the floor you are viewing, so names
  from different floors no longer pile on top of each other. This works on every map with floors.
- Loot finder items, loose loot, containers and other point markers on your floor stay at full
  brightness. Markers on other floors remain visible but dimmed, with an up arrow for a higher
  floor or a down arrow for a lower floor.
- Overlapping location names are reduced by keeping the larger name. Zoom in to see more.
- Names without floor data stay visible on every floor.
- This works with maps you already generated. You don't need to generate them again.

SQUAD HOSTING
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
- Fixed a problem where a squadmate could keep seeing an older position or roster when several
  squadmates updated their positions at the same time. The host now always sends the latest state,
  and sends the welcome message before any squad positions when someone joins.

FIRST-RUN WALKTHROUGH
- A new Walkthrough opens on a fresh install. It guides new users through price checks and hotkeys,
  the overlay's appearance, the map, HD maps, quests, squad sharing, game mode, updates and
  Troubleshooting, and can open the matching screen for each step.
- Tick "Don't show this on launch" to stop it opening by itself. Existing users updating from an
  earlier version won't see it automatically. Anyone can open it from
  Settings > Troubleshooting > Help > Show walkthrough.

LOG PRIVACY
- Logs are now scrubbed before they are written to overlay.log and error.log, including updater entries.
  Personal folders (including OneDrive and Documents) are replaced with %USERPROFILE%, and usernames,
  PC names, IP addresses, email addresses, squad invites, access keys and tokens are removed.
- Squad logs no longer include the host's port or any part of its certificate fingerprint, and error
  messages from a squad host are scrubbed too.
- Entries written by earlier versions are unchanged. Check logs before sharing them.

ALSO
- Includes everything from 1.0.1–1.9.1.
