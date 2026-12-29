# Packages

Files lying loose in the client's folder win over those in packages.

## .wdf

`PFDW`, the number of files, and where the list starts (4 bytes each). The list has 16 bytes for each file: the number of its
name, where it starts, its size, and 4 bytes we don't use. The files are not packed.

There are no names, only a number worked out from each path (lower case, forward slashes). **Those steps are part of the
format:** any other arithmetic would not find the files. So our `NameNumber` gives the same results as the game's own
routine, as every program that reads these packages must.

## .tpi and .tpd

Used by later clients. The `.tpi` is the list, the `.tpd` beside it holds the contents.

The `.tpi` starts with `NetDragonDatPkg`. At byte 32 are where the list starts and the number of files. Each entry:

| Bytes | What |
|---|---|
| 1 + n | Length of the path, then the path |
| 2 | Number of blocks |
| 4 | Size of the file |
| 4 | Not used by us |
| 12 each | The blocks: packed size, real size, where it is in the `.tpd` |

Blocks are packed with zlib. A block whose two sizes are equal and that doesn't start with byte 0x78 is stored as it is.
