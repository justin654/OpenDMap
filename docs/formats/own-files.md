# What OpenDMap adds

## In a client

| Files | What |
|---|---|
| `data/map/puzzle/odm/<hash>.dds` | Pictures |
| `ani/odm-<hash>.json` or `.ani` | [Tables](tables.md), in the form the client has |
| `map/puzzle/odm-<hash>.pul` | Ground of pieces, and backgrounds |
| `map/puzzlesave/odm-<hash>.pux` | Blended ground |
| `OpenDMap/installs/` | The files that installs replaced |

The hash is the first 16 digits of the SHA-256 of the content. So the same picture is there only once, and none of these files
is ever changed for another map. Of the client's own files an install writes the map with its
`.OtherData` and, for a new number, the list of maps.

## A project

A `.odmap` file is a ZIP.

| Entry | What |
|---|---|
| `project.json` | The format (2; 1 is still read), the map's name and number, and the user's own things |
| `map.dmap`, `map.otherdata` | The map as it is now |
| `original.dmap`, `original.otherdata` | As it was in the client |
| `paint/` | What was painted: `paint.json`, `tiles.bin` for pixels, `corners.bin` for blended ground |
| `files/` | The files above that the map needs, under their paths in the client |

Pictures of the client itself are not in it. A project needs the same client again.
