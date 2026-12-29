# .pul: ground made of pieces

| Bytes | What |
|---|---|
| 8 | `PUZZLE` or `PUZZLE2`, then zeros |
| Text(256) | The picture table |
| 4 + 4 | Columns and rows |
| 2 each | The pieces, row by row. Number n is the name `Puzzle<n>` in the table; 65535 is no piece |
| 4 + 4 | Only `PUZZLE2`: roll x, roll y. Most grounds are `PUZZLE2` with 0, 0 |

- A piece is 256 or 128 pixels wide and high. Only the [list of maps](gamemap.md) says which. It also counts for the map's
  backgrounds: `bp-flandlords-y_new` has a background of 80 x 48 pieces, which at 128 pixels is exactly its ground's size.
- For a map that isn't in the list: small pieces that reach at least about half of the cells' width or height are small.
  That is right for 357 of the 358 listed maps of 5517 and 7878 that use pieces.
- A picture of another size than the piece is stretched to it. Plain `.dds` and `.tga` pictures work as pieces too (seen in the game).
- A background with a roll moves by itself and repeats in all directions. Of the backgrounds in listed maps 4 of 35 have one
  in 5017, 12 of 39 in 5517 and 10 of 203 in 7878.
