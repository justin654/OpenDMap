# What OpenDMap adds

## In a client

| Files | What |
|---|---|
| `data/map/puzzle/odm/<hash>.dds` | Pictures (imported or baked by flip, rotate and scale transforms) |
| `ani/odm-<hash>.json` or `.ani` | [Tables](tables.md), in the form the client has |
| `map/scene/odm-<hash>.scene` | Walkable [scenes](scene.md) compiled or transformed in the editor |
| `map/puzzle/odm-<hash>.pul` | Ground of pieces, and backgrounds |
| `map/puzzlesave/odm-<hash>.pux` | Blended ground |
| `data/minimap/<id>.dds` | Optional in-game radar texture registered in `ani/MiniMap` |
| `OpenDMap/installs/` | The files that installs replaced |

The hash is the first 16 digits of the SHA-256 of the content. So the same picture is there only once, and none of these files
is ever changed for another map. Of the client's own files an install writes the map with its
`.OtherData` and, for a new number, the list of maps.

### Painted water

In the table of a ground, `Water<n>` stands beside `Puzzle<n>` if there is painted water on that piece. It names a grey picture, a
quarter as wide and high as the piece: white is water, black is none. The clients' own tables have no such names. A client can use
them to draw waves on the water. The water that a map had from the start isn't marked.

## A project

A `.odmap` file is a ZIP.

| Entry | What |
|---|---|
| `project.json` | The format (2, or 3 with painted water; 1 is still read), the map's name and number, and the user's own things |
| `map.dmap`, `map.otherdata` | The map as it is now |
| `original.dmap`, `original.otherdata` | As it was in the client |
| `paint/` | What was painted: `paint.json`, `tiles.bin` for pixels, `corners.bin` for blended ground |
| `water/` | Painted water, in the same way; `cells.bin` has a bit for each cell, set if the water blocked it |
| `server.json` | Optional server NPCs, monster generator zones, portal targets and revive points planned on the map |
| `files/` | The files above that the map needs, under their paths in the client |

Pictures of the client itself are not in it. A project needs the same client again.
