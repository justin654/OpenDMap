# .pux: painted ground

Blocks of 256 x 256 pixels, each with textures that blend into each other.

| Bytes | What |
|---|---|
| 16 | `TqTerrain`, then zeros |
| 4 | Version |
| 4 + 4 | Columns and rows, in blocks |
| 4 | Version of the first texture list, then that list |
| 4 | Version of a second list, then that list. Empty in all but 14 of the 93 files of 7878, and no block uses it there |
| 4 | Number of blocks, always columns x rows |
| blocks | Row by row: 1 byte with the number of parts, then 6 bytes each |

**A texture list** is a count of 2 bytes, then for each texture three texts (each a length of 2 bytes, then the text): a label,
the picture table, the name in it. Then five ints, in every file seen 5, 6, 4, 1, -1. Files list many more textures than they use.

**A part** is the texture's number (2 bytes) and 4 bytes with one bit for each of the 5 x 5 corners of the block,
64 pixels apart: bit `x + 5 * y` says the texture is painted there. Between corners it fades in triangles: each square of 64 pixels
is split from its lower left to its upper right corner. Seen in the game.

**Drawing:** the first part is seen wherever any part of the block is painted; the others lie over it in order. Textures run
on from block to block, each in its own size: one of 512 x 512 pixels covers four blocks. Any size works. Seen in the game.

A block without parts is a hole: the backgrounds show through it. The game's own files have up to 35 parts in a block; 255
were drawn in the game too.

Blocks are always 256 pixels, also where the [list of maps](gamemap.md) says 128. The map's backgrounds go by the list.

Of the map files listed in 7878, 93 of 281 stand on painted ground. In 5017 it is 4 of 137, in 5517 none.
