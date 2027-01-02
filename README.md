# OpenDMap

A free, open source map editor for Conquer Online clients.

Your client stays untouched until you press **Install**. Replaced files are backed up inside `OpenDMap/` in your client folder and can be restored in one click.

## Download

Grab the latest `OpenDMap-*-win-x64.zip` from [**Releases**](https://github.com/justin654/OpenDMap/releases), extract it anywhere, and run `OpenDMap.exe` (self-contained; no `.NET` install needed).

> **Windows SmartScreen:** Builds are not code-signed yet. If Windows shows *"Windows protected your PC"* on first launch, click **More info** → **Run anyway**.

<p align="center">
  <img src="docs/images/editor.png" width="820" alt="OpenDMap workspace showing Jade Moon Sanctuary, Small map, Properties, Layers, and Library" />
</p>

## Features

- **Ground, water, stochastic tiling, curved splines & 2.5D world cliffs:** Paint with client textures or custom images, toggle **Stochastic** (`9`) 1024×1024 histogram-preserving variation tiling on any ground, edge, or water texture to eliminate repeating tile seams, lay smooth curved roads, trails, and rivers with the **Spline** tool (`8`, with optional automatic roadside/riverbank prop scattering), wrap strokes in **Edge / Shore** border materials (with shallow-water shelves and extruded 2.5D vertical world cliffs in `Rocky`, `Spire`, `Mesa`, and `Podium` profiles), sample ground/cliff textures from any map (`Alt+Shift+Click`), feather edges with a soft **Erase** brush, or stamp regions across maps.
- **Autotile walls, fences & floors:** Draw `Line`, `Path`, and `Room` enclosures with sub-cell pixel stitching, auto-discover kits from client assets (`Ctrl+Alt+K`), and scatter foliage families in one click.
- **Objects, `.OtherData` overbright tinting, regions & Free Transform:** Place, flip, rotate, and scale (`Ctrl+T`) 2D & parallax Type 3 sprites (with visual `.OtherData` per-sprite ARGB colour + `0–255` overbright `Light`, map-wide ground/sprite/sky layer tints, and `cq_map` ambient lighting presets), walkable `.scene` bridges/buildings, walkable `0x04` secondary surface cell flags (`Shift+F`), looping 3D `.c3` effects & live 3D `"Exit"` portal whirlpools (meshes, `SHAP`/`SMOT` ribbon trails, and `PTCL`/`PTC3` particle emitters across `.ini`, `.dbc`, `.json`, and `ini/c3.wdb`), spatial `.wav` + `.mp3` audio, and undoable `region.ini`/`.json` & `MusicRegion.ini`/`.json` zone editing (`Ctrl+Shift+R`).
- **PvP symmetry & 16-cell jump audit:** Live 2-way, 4-way, and 180° mirror editing (`Ctrl+Shift+Y`) plus Conquer 16-cell jump reachability & wall-leak checking (`Ctrl+J`).
- **3D NPC & Monster library, portal graph + server planner:** Browse & place live 3D `.c3` **NPCs** (`npc`, `NpcX` dressed human NPCs, `TerrainNpc` structures, and effect-driven NPCs) and **Monsters** directly on the map (with 3D thumbnails, 8-way facing rotation, idle animations, `.dbc`/`c3.wdb` support, and zero `.DMap` pollution), explore and link world maps in the interactive **Portal graph** (`Ctrl+Shift+G`, with `cq_passway.sql` import and double-click exit navigation), export/import MySQL SQL (`cq_npc`, `cq_generator`, `cq_passway`), JSON, or CSV (`Ctrl+Shift+M`), and generate `ani/MiniMap` `.dds` radars.
- **Built-in MCP server (`--mcp`):** Connect Claude, Cursor, Antigravity, or VS Code directly to `OpenDMap.exe --mcp` (configurable under **Tools → MCP server…**, `Ctrl+Alt+M`) with live undoable window bridging, Read-Only / Export safety permissions, and inline PNG visual previews.
- **Safe install & export:** Validate maps (`F8`), install with automatic rollback backups, or export standalone client packages and server `.DMap` files.

<table align="center">
  <tr>
    <td align="center" width="50%">
      <img src="docs/images/water-painting.gif" alt="Painting animated water with soft shores and soft erase" /><br />
      <sub><em>Soft-shore water painting &amp; soft erase</em></sub>
    </td>
    <td align="center" width="50%">
      <img src="docs/images/autotile-scatter.gif" alt="Dragging an autotile marble room and scattering foliage families" /><br />
      <sub><em>Pixel-stitched autotile rooms &amp; foliage scatter</em></sub>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <img src="docs/images/live-effects.gif" alt="Live looping 3D .c3 effects and library thumbnails" /><br />
      <sub><em>Live looping 3D <code>.c3</code> effects &amp; thumbnails</em></sub>
    </td>
    <td align="center" width="50%">
      <img src="docs/images/spatial-sound.gif" alt="Placing spatial .wav ambient sounds and tuning audible hearing range" /><br />
      <sub><em>Spatial <code>.wav</code> sounds &amp; audible hearing range</em></sub>
    </td>
  </tr>
</table>

<details>
  <summary>More previews: 16-cell Conquer jump-leak audit (<code>Ctrl+J</code>) &amp; visual autotile kit builder (<code>Ctrl+Shift+K</code>)</summary>
  <br />
  <table align="center">
    <tr>
      <td align="center" width="50%">
        <img src="docs/images/jump-reach.png" alt="16-cell Conquer jump reachability and wall-leak checker" /><br />
        <sub><em>16-cell jump-leak audit (<code>Ctrl+J</code>)</em></sub>
      </td>
      <td align="center" width="50%">
        <img src="docs/images/kit-builder.png" alt="OpenDMap visual autotile kit builder" /><br />
        <sub><em>Visual autotile kit builder (<code>Ctrl+Shift+K</code>)</em></sub>
      </td>
    </tr>
  </table>
</details>

## Using it

Open a client folder (the one with `Conquer.exe`), then pick a map by name or ID—or drag a client folder or `.odmap` project file onto the window. Press `F1` in the app (or read [docs/guide.md](docs/guide.md)) for the step-by-step guide.

Command-line shortcuts:

```text
OpenDMap <client folder> [map]
OpenDMap <project.odmap>
OpenDMap --picture <client folder> <map> <out.png> [width height [x y zoom]] [layers]
OpenDMap --mcp [--client <client folder>] [--project <project.odmap>] [--read-only]
```

*(For `--picture`, omitting `x y` renders the whole map. Optional layers: `Blocked`, `Heights`, `GroundTypes`, `Exits`, `Effects`, `Sounds`, `Grid`.)*

## Quick shortcuts

| Action | Shortcut |
|---|---|
| Move view, Select, Place, Paint, Water | `H`, `V`, `P`, `T`, `W` |
| Blocked cells, Heights, Ground types, Exit | `B`, `E`, `G`, `X` |
| Flip horizontal, Rotate 90°, Free Transform | `Ctrl+Shift+H`, `Ctrl+R`, `Ctrl+T` |
| Make preset, Auto-find autotile kits | `Ctrl+Shift+K`, `Ctrl+Alt+K` |
| Scatter brush (while placing) | `4` |
| Symmetry mode, 16-cell Jump reachability | `Ctrl+Shift+Y`, `Ctrl+J` |
| Curved road / river spline, Stochastic tiling | `8` (`Enter` to apply), `9` |
| Make walkable `.scene`, Server spawns, Regions, Portal graph | `Ctrl+Shift+L`, `Ctrl+Shift+M`, `Ctrl+Shift+R`, `Ctrl+Shift+G` |
| MCP server & live AI bridge settings | `Ctrl+Alt+M` |
| Animate 3D effects, Play ambient sounds & music | `Shift+5`, `Shift+9` |
| View walkable `0x04` cell flags, Map & music regions | `Shift+F`, `Shift+Z` |
| Full keyboard reference & guide | `F1` ([docs/guide.md](docs/guide.md)) |

## Compatibility & limits

| Client | Files | In-game |
|---|---|---|
| 4330 | read and written | not tried yet |
| 5016 | maps read | not tried yet |
| 5517 | read and written | not tried yet |
| 6090 / 6192 | read and written | not tried yet |
| 7878 | read and written | not tried yet |

Only Windows has a download for now. Linux and macOS should build from source but are untested.

- New maps support `8` to `2028` cells per side; ground stamps copy up to `100 × 100` cells.
- Custom imported sprites support up to `1024 × 1024` px and up to `16` animation frames.
- Map title strings and portal destinations live on the server (`Server spawns…` exports ready-to-run SQL/JSON/CSV templates).

## Building

Requires the .NET 10 SDK or later:

```sh
dotnet run --project src/OpenDMap.App
dotnet test --project tests/OpenDMap.Tests
sh scripts/release.sh win-x64
```

`scripts/release.sh` produces a self-contained folder and `.zip` in `artifacts/release`. See [CONTRIBUTING.md](CONTRIBUTING.md) for contributor guidelines and [docs/formats](docs/formats/README.md) for file format specifications.

## License

[GPL v3 or later](LICENSE). Third-party notices are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Conquer Online belongs to its respective owners; this project is not affiliated with them.

Built with the help of AI coding tools to keep Conquer Online map editing free and open source for the community.
