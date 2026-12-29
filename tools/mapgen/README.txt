HD Map Generator (bundled with Tarkov Price Overlay)
====================================================

These scripts build detailed top-down maps of Escape from Tarkov on your own PC,
from the game files in your own install (EscapeFromTarkov_Data). Use
Settings > Map & Screenshots > "Generate HD Maps..." in the overlay; it runs
these scripts for you and shows progress.

Files
  extract_map.py      Reads the installed game files and writes a temporary 3D cache.
  render_map.py       Renders the surface, interior/underground floors and the detail tile pyramid on the GPU.
  requirements.txt    Python packages the scripts need (bundled in the on-demand Windows runtime zip).
  build_runtime.py    Reproducible builder for TarkovPriceOverlay-mapgen-runtime-win-x64-<ver>.zip (not shipped with the app).
  borders/<map>.json  Playable-area outlines used to skip detail tiles far outside the playable area.

Border outlines are from TarkovLootDesk, used with permission.

Both scripts print machine-readable progress lines for the overlay:
  @@PROGRESS|<phase>|<done>|<total>|<detail>

The game must be closed while generating. The generated maps stay on your PC.
