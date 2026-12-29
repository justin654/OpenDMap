# Where everything goes

A cell is a diamond of 64 x 32 pixels. A map of W x H cells is a world of 64 W x 32 H pixels.

| What | Where |
|---|---|
| Middle of cell (x, y) | (32 W + 32 (x - y), 16 + 16 (x + y)) |
| Ground of w x h pixels | left = 32 W - w / 2, top = 16 + 16 H - h / 2, and 16 less if H is even |
| Picture (types 4, 24) | its top left corner is at the middle of its cell minus its offset |
| Part of a scene | its top left corner is at the middle of (scene's cell + part's cell), plus the part's pixel offset |
| Effects, sounds | world pixels, as they are |
| Background | its middle is at the middle of the world. It follows the view more slowly: at rate 30 it moves 30 pixels for every 100 |

A picture stands on its base: base width x height cells, running backwards from its own cell.

## What covers what

From back to front: backgrounds, the ground, pictures lying on it, then everything that stands. A background can also lie further in
front: see the index of a layer in [dmap.md](dmap.md).

**Standing.** Only pictures that overlap matter to each other. For each such pair, compare the cells they stand on:

1. If one is behind on one axis and not in front on the other, it is behind.
2. If their cells overlap on both axes, the front row decides, then the front column.
3. If the axes disagree, the one whose nearest corner (column + row) is further back is behind.
4. If all is equal, the first in the file is on top.

The pairs form a graph, which is drawn from back to front (`DrawOrder.cs`). Where pictures cover each other in a circle, the
one furthest back is drawn first.

**Lying.** Newer maps list these in drawing order: the last is on top. Copies of the same maps in 5017 clients hold the
same pictures in no order, and that client sorts them. We tell them apart by the overlapping pairs whose order is beyond
doubt. In 7878's 88 maps at least 69% of those pairs are in the right order in the file, in the two shuffled ones 51% and 55%. Below 62%
we sort as above, but where the axes disagree the column decides. This makes 5017 a client that sorts, and 5517 and 7878 clients that
don't; it decides where in the list a new lying picture goes.

These rules were found by comparing pictures; they are our own and not taken from any game's code.
