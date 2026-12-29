# OpenDMap

A free, open source map editor for Conquer Online clients. It works on your own PC: no account, no internet.

- **Paint the ground** with the client's textures or your own pictures, copy pieces of ground from one map to another, make holes.
- **Paint water** with soft shores, make water of what is painted into a map, and change its colour.
- **Place, move and delete** pictures, scenes, effects, sounds and exits. Bring in your own pictures as objects.
- **Backgrounds** behind the ground or over it, which can move by themselves.
- **Cells:** blocked, height and ground type.
- **New maps**, empty or from another one.
- **Check, install and put back.** Or export the files, or only the one a server needs.

Your client stays as it is until you press Install. The old files are kept in a folder `OpenDMap` inside the client and can be put back.

You need your own Conquer client. This project contains no game files.

## Using it

Open a client folder (the one with `Conquer.exe`), then pick a map by its name or number. The [guide](docs/guide.md) goes task by task;
in the program it is on F1.

`OpenDMap <client folder> [map]` opens a map right away. This saves a picture of one, with what is in brackets if you like:

    OpenDMap --picture <client folder> <map> <out.png> [width height [x y zoom]] [layers]

Without x and y, in pixels of the ground, it shows the whole map. Layers are Blocked, Heights, GroundTypes, Exits, Effects, Sounds and
Grid.

## What was tried

| Client | Files | In the game |
|---|---|---|
| a rewritten 5017 client | read and written | Painted ground of both kinds, own objects and backgrounds seen, in maps made for the test |
| 5017 | read and written | **not tried** |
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
- The game shows no small map and no name for a new number. Where an exit leads is set on the server.
- Scenes, effects and sounds can be placed but not made.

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
