# The file formats

One page for each kind of file, in our own words. The code is written from these pages.

| Page | Files |
|---|---|
| [dmap.md](dmap.md) | `.DMap` and `.7z`: a map |
| [pul.md](pul.md) | `.pul`: ground made of numbered pieces |
| [pux.md](pux.md) | `.pux`: painted ground |
| [scene.md](scene.md) | `.scene`: a building or bridge |
| [c3.md](c3.md) | `.c3` and `ini/3DEffect`: 3D map effects and particles |
| [gamemap.md](gamemap.md) | `GameMap.dat` / `.json`: the list of maps |
| [tables.md](tables.md) | `.ani` / `.json`: the tables that give names to pictures |
| [packages.md](packages.md) | `.wdf`, `.tpi` with `.tpd` |
| [pictures.md](pictures.md) | `.dds`, `.tga`, `.msk` |
| [places.md](places.md) | Where everything goes on the screen, and what covers what |
| [own-files.md](own-files.md) | What OpenDMap adds to a client, and its projects |

**How we know.** Each fact comes from reading the files of real clients: 5016 (maps only), 5517 and 7878. A
layout counts as known when every file of that kind in all three is read to its last byte and written back the same.
Where something was judged by eye or is a guess, the page says so. "Seen in the game" means tried in a running game with files
made for it, but not in a retail client. That was not done so far.

All numbers are little-endian. "Text(n)" is n bytes of GBK text that ends at the first zero byte. The bytes behind that zero
are often leftovers; we keep them.
