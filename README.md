# OpenDMap

A free, open source map editor for Conquer Online clients. It works on your own PC: no account, no internet.

![OpenDMap main workspace showing a map canvas, Small map, Properties, Layers, and Library panels](docs/images/editor.png)

- **Paint the ground** with the client's textures or your own pictures, refine edges with a soft **Erase** brush, copy pieces of ground from one map to another, and make holes.
- **Paint water** with soft shores, make water of what is painted into a map, and change its colour.
- **Autotile walls, fences and floors** (`Line`, `Path`, `Room`) with sub-cell pixel stitching, auto-discover kits and multi-slice prefabs from client assets, and scatter multi-prop foliage families in one click.
- **Place, transform, move and delete** pictures, walkable `.scene` bridges/buildings, looping 3D `.c3` effects (with live library thumbnails), spatial `.wav` sounds and exits—including horizontal/vertical flip, 90° rotate, and arbitrary scale/rotation (`Ctrl+T`).
- **Arena symmetry & Conquer 16-cell jump checker:** live 2-way / 4-way / 180° mirror mode, plus walk vs. 16-cell jump leak visualization.
- **Server planner & in-game radar:** plan NPCs, monster generator zones and portal targets with MySQL SQL / JSON / CSV export, and generate in-game `ani/MiniMap` `.dds` radars on install or export.
- **Check, install and put back.** Or export the files, or only the one a server needs.

![OpenDMap autotile kit builder with live isometric room preview and piece picker](docs/images/kit-builder.png)
*Visual autotile kit and prefab builder (`Ctrl+Shift+K`, or right-click any wall/fence in the library → Auto-make kit…).*

Your client stays as it is until you press Install. The old files are kept in a folder `OpenDMap` inside the client and can be put back.

You need your own Conquer client. This project contains no game files.

## Download

Download the latest `OpenDMap-*-win-x64.zip` from the **Releases** page, extract it anywhere, and run `OpenDMap.exe`. No `.NET` runtime installation is required.

> **Note on Windows SmartScreen:** Release binaries are not code-signed yet. If Windows shows *"Windows protected your PC"* on first
> start, click **More info** and **Run anyway**.

## Using it

Open a client folder (the one with `Conquer.exe`), then pick a map by its name or number—or drop a client folder or `.odmap`
project file onto the window. The [guide](docs/guide.md) goes task by task; in the program it is on F1.

`OpenDMap <client folder> [map]` opens a map right away, and `OpenDMap <project.odmap>` opens a saved project. This saves a picture of
a map from the command line, with what is in brackets if you like:

    OpenDMap --picture <client folder> <map> <out.png> [width height [x y zoom]] [layers]

Without x and y, in pixels of the ground, it shows the whole map. Layers are Blocked, Heights, GroundTypes, Exits, Effects, Sounds and
Grid.

## Quick shortcuts

| Action | Shortcut |
|---|---|
| Move view, Select, Place, Paint, Water | `H`, `V`, `P`, `T`, `W` |
| Blocked cells, Heights, Ground types, Exit | `B`, `E`, `G`, `X` |
| Flip horizontal, Rotate 90°, Free Transform | `Ctrl+Shift+H`, `Ctrl+R`, `Ctrl+T` |
| Make preset, Auto-find autotile kits | `Ctrl+Shift+K`, `Ctrl+Alt+K` |
| Scatter brush (while placing) | `4` |
| Symmetry mode, 16-cell Jump reachability | `Ctrl+Shift+Y`, `Ctrl+J` |
| Make walkable `.scene`, Server spawns & SQL | `Ctrl+Shift+L`, `Ctrl+Shift+M` |
| Animate 3D effects, Play ambient sounds | `Shift+5`, `Shift+9` |
| Full keyboard reference & guide | `F1` ([docs/guide.md](docs/guide.md)) |

## What was tried

| Client | Files | In the game |
|---|---|---|
| 5517 | read and written | **not tried** |
| 7878 | read and written | **not tried** |
| 5016 | maps read | **not tried** |

"Read and written" means: every map of these clients opens, and the files we write are read back the same. Whether the original
programs show them the same is still open. If you try it, please tell what you saw.

The program itself was tried on Windows. The builds for Linux and Mac were never started.

## Limits

- A new map has 8 to 2028 cells a side.
- An own object is at most 1024 pixels wide and high, and has at most 16 pictures.
- A piece of ground to copy is at most 100 cells wide and high.
- Map title text for a new number and portal destinations are configured on the server (`Server spawns…` exports SQL/JSON/CSV templates; `Install…` and `Export…` can generate the client's `ani/MiniMap` radar).
- 3D effects and sounds can be previewed and placed, while custom `.scene` bridges and buildings can be compiled from map pictures and cells.

## Building

Needs the .NET 10 SDK or later.

    dotnet run --project src/OpenDMap.App
    dotnet test --project tests/OpenDMap.Tests
    sh scripts/release.sh win-x64

The last one makes a folder and a ZIP file in `artifacts/release` that run without .NET. More in [CONTRIBUTING.md](CONTRIBUTING.md); the
file formats are described in [docs/formats](docs/formats/README.md).

## License

[GPL v3 or later](LICENSE). The libraries it uses are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Conquer Online belongs to
its owners; this project has nothing to do with them.

Built with the help of AI coding tools to keep Conquer Online map editing free and open source for the community.
