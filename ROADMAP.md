# Roadmap

What's coming to Tarkov Price Overlay. No dates, just what's being worked on and what's planned next.
Ideas and feedback are welcome: open an issue.

## Done

- **Update check on launch + GitHub Releases** (1.2.6). When the app starts, it checks the latest release on GitHub
  and shows a small "Update available" strip. Since 1.2.8, **Update now** downloads, checks and installs the update
  for you. New versions are published as
  [GitHub Releases](https://github.com/devmaildumpster-ux/TarkovPriceOverlay/releases). *Status: Done*
- **Ammo chart** (1.3.0). A hotkey (Ctrl+Alt+A) and an Ammo… button open a chart for the caliber you last hovered.
  Every round is compared side by side (penetration, damage, armor damage, frag chance, speed, tracer, and this
  mode's flea / trader prices), with color-coded effectiveness against armor classes 1–6. The hover card also shows
  the caliber, pen, damage and a class bar at a glance. *Status: Done*
- **Icon short-name tiebreaker** (1.3.1). When a hover would have shown a "Possible match" or "Several" card, the
  overlay also reads the short name painted on the item icon and uses it to pick the right item when it can (for
  example a unique short name, or one candidate among several). A verified full-name match is never changed, and
  a bad icon read is ignored if it disagrees with the tooltip. Items that share a short name (loose ammo and its
  packs, both labeled "M995") still show the picker. *Status: Done*
- **Quest & hideout flags** (1.4.0). Price and "Possible match" cards highlight at the top when a hovered item is
  needed for your active quests (read automatically from Tarkov's game logs + Map › Quests…), your other
  not-yet-done quests, or unbuilt hideout upgrades — showing counts, Found-in-Raid status, and both PvP and PvE
  progress. Hideout station levels are entered manually in Hideout levels… (Map › Hideout…) because Tarkov's logs
  do not record hideout upgrades. *Status: Done*
- **Quest tracker, wiki pictures and loot finder** (1.5.0). The overlay reads every Tarkov `log_*` session
  folder at start (not just the latest one) so Active quests started in earlier sessions are selected, and
  a folder's PvE/PvP session mode applies to quest messages written before the "Session mode" line. Hovering
  a quest marker on the map shows Tarkov Wiki location pictures (cached under wiki-cache; trader portraits
  and icons are skipped). The Map window's Loot finder marks possible loose spawns and the locks a key
  opens; container types (Jacket, Safe, …) are shown only when you search the container itself, because
  tarkov.dev does not publish item-to-container loot tables. *Status: Done*
- **FPS compass** (1.6.0). Each in-raid PrtScn shows a click-through heading tape on the game monitor
  (world-axis N/E/S/W, nearest available extract, primary or nearest quest objective, 8-second fade).
  Since 1.8.2, optional live tracking turns the tape with raw mouse movement (Win32 Raw Input, passive)
  while Tarkov is in front and the cursor is hidden; the sensitivity (degrees per mouse count) is
  auto-calibrated from consecutive screenshots or set by hand. The tape redraws on display refresh.
  The next screenshot snaps the heading back to exact.
  *Status: Done*

## Planned

### Prices and items
- **Barter & craft value.** Show when bartering or crafting with an item is worth more than selling it on the flea.
  *Status: Planned*
- **Price trend.** A small 24-hour / 7-day trend arrow on cards, so you can see whether to sell now or hold.
  *Status: Planned*
- **Live inventory value.** A running tally of what your current inventory is worth that updates live as you add
  and remove items. *Status: Planned*

### Map

- **Locked rooms and key prices on the map.** The 1.5.0 Loot finder already marks the door or room a searched
  key opens. Still planned: a full locked-room overlay with every key and what that key costs, without searching
  first. *Status: Planned*
- **Extract requirements.** Show what each of your extracts needs: paying, a switch, no backpack and so on.
  *Status: Planned*

### App

- **PvP / PvE profile switch.** Switch between PvP and PvE prices without opening Settings. *Status: Planned*
- **Crash & error report button.** An opt-in button that saves a diagnostic file you can share when something
  goes wrong. Nothing is ever uploaded automatically. *Status: Planned*
