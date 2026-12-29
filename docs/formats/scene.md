# .scene: a building or bridge

A count, then for each part:

| Bytes | What |
|---|---|
| Text(256) | The picture table |
| Text(64) | The name in it |
| 4 + 4 | Pixel offset x, y |
| 4 | Milliseconds per frame |
| 4 + 4 | Width and height in cells |
| 4 | Thickness. We don't use it |
| 4 + 4 | Cell x, y, counted from the scene's own cell |
| 4 | Raise: height above the ground. We don't use it |
| 12 each | The cells: blocked, ground type, height |

The cells run **backwards**: the first is the part's own cell, the next lies one to the left of it (x - 1), the next row one
further back (y - 1). They replace the map's own cells.
