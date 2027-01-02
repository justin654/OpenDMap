# .DMap: a map

A `.7z` in `map/map` is the same file, alone in a 7-Zip archive.

| Bytes | What |
|---|---|
| 8 | Version as int (1003 to 1006) and 4 more bytes. The oldest files have the letters `DMAP` here instead; we call them 1001 |
| Text(260) | The ground file, `.pul` or `.pux` |
| 4 + 4 | Width and height in cells |
| rows | See below |
| 4 | Number of exits, then 12 bytes each: x, y, number |
| list | **From 1006:** pictures lying on the ground |
| list | Objects |
| 4 | Number of layers, then the layers |
| 8 | **From 1005:** always 0 where seen. 5517's one map of version 1005 ends without them |

**A row** is one cell after another, 6 bytes each: mask (`0x01` = blocked/unwalkable, `0x04` = walkable secondary surface flag),
ground type, height (signed). After the row comes a check number of 4 bytes, the sum over the row, for cell x in row y:

    blocked * (type + y + 1) + (height + 2) * (x + 1 + type)

Note: Newer `Conquer.exe` (`v7878`) checks whether the map filename stem ends in `_new` (`m_bIsNewMap`) before reading
`CoverObject.Extra` (`0x00c789a1`) and `MapLayer.Extra` (`0x00c776cc`), so `v1005`/`v1006` custom maps should end in `_new`.

**A layer**: index, kind (4 where seen), move rate x, move rate y, then from 1005 three more ints (160, 5, 6 in nearly every
map: probably the alpha and two blend modes for type 28), then a list of objects.

**The index** says how far in front a layer lies. The game starts with three things from back to front: the ground, the lying
pictures, and everything that stands with the players. It puts in one layer after the other, in the order of the file, each
at the place its index says. Past the end means the end.

| Indexes in the file | From back to front |
|---|---|
| 0, 1 | 0, 1, ground, lying, standing |
| 0, 2 | 0, ground, 2, lying, standing |
| 1 | ground, 1, lying, standing |
| 2 | ground, lying, 2, standing |
| 1, 0 | 0, ground, 1, lying, standing |
| 0, 1, 2, 3, 4, 7 | 0, 1, 2, 3, 4, ground, lying, 7, standing |
| 5, 6 | ground, lying, standing, 5, 6 |

Seen in the game with 13 maps made for it. In 5517 all layers of listed maps lie below the ground; 14 listed maps of 7878
have one above it.

OpenDMap writes a new layer with kind 4, both rates 30 and the three ints 160, 5, 6.

**A list of objects** is a count, then for each an int with its type, then:

| Type | What | Fields |
|---|---|---|
| 1 | Scene | Text(260) file, x, y in cells |
| 3 | Scene sprite | Text(260) table, Text(128) name, cell x, y, offset x, y in pixels, milliseconds per frame, show way (`C2DMapSceneObj` on parallax `SceneLayer`) |
| 4 | Picture | Text(260) table, Text(128) name, cell x, y, base width, height in cells, offset x, y in pixels, milliseconds per frame; from 1005 (when `_new`) one more int |
| 24 | Picture lying on the ground | the same as 4 |
| 8 | Background | Text(260) ground file |
| 28 | Blended background | the same as 8. Not seen in any map so far |
| 10 | Effect | Text(64) name, x, y in world pixels. Maps below 1005 use this kind, later ones 19; so an effect copied between them has to change its kind |
| 19 | Turned effect | the same as 10; from 1005 also six floats: rotation x, y, z (radians; `Conquer.exe` overwrites float 1 with float 2 as X-tilt and uses float 3 as Z-spin), scale x, y, z. 7878's `newbie` is version 1004 and has type 19 **without** them |
| 15 | Sound | Text(260) file, x, y in world pixels, range, volume. No version 1006 map we know has one, but it was heard in the game there too (tried with `water.wav`) |

**`.OtherData`** beside some maps (323 in 7878) is text like an .ini: more about the map's pictures and layers. `[TerrainLayer0]` (lying + ground `Puzzle*`), `[InteractiveLayer0]` (standing), and `[SceneLayer{Index}]` (parallax backgrounds & Type 3 sprites) hold layer-wide `Alpha, Light, Red, Green, Blue` and `PuzzleAlpha, PuzzleLight, PuzzleRed, PuzzleGreen, PuzzleBlue`, where `Light` (`0..255`, `128 = 1.0x`, `255 = 2.0x`) sets `Sprite_SetHighLightFactor` overbright/darkening. Sections with `MapObjAmount=` list `MapObjIndex0=` by the picture's **position** in the map's list (`*Layer0` for per-sprite `Alpha/Light/Red/Green/Blue`, `*PicSize0` for pre-load culling `Width/Height`).

`.Part` files are text left by an old tool.
