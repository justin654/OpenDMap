# The list of maps

**ini/GameMap.dat**: a count, then for each map its number, the length of the path, the path, and how many pixels wide a piece
of its ground is (128 or 256). Several numbers can share a file. Lists may name a `.7z` where only the `.DMap` is there.

**ini/GameMap.json** (some 5017 clients): the same as a JSON list with `DocumentId`, `FileName` and `PuzzleGridSize`.

What gives names to pictures is in [tables.md](tables.md).
