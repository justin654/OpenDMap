# Guide

Nothing in the client changes until you press **Install**. Your work goes into a project, a file of its own (`.odmap`).

## Open a map

1. **Open a client folder…**: the folder with `Conquer.exe`. The last one opens by itself the next time, the ones before it are
   under **File**, **Recent clients**.
2. Click a map in the panel **Maps**. **Find** looks for a name or a number.

The tools stand at the left edge of the window, what you can set for the one in your hand stands above the map. Rest the mouse on an
icon for its name and key. All that can be done stands in the menus too, with its key.

Move the view by dragging with **Move view** (H), or with any tool by dragging with the middle button. The mouse wheel zooms.
A click on the small map goes there. Below it are a slider and a box for the zoom in percent.

## Arrange the window

**Paint**, **Objects** and **Cells**, at the top right, are three workspaces (Ctrl+1, Ctrl+2, Ctrl+3). Each has the panels for its
work and gives you the tool of it that you used last. **Objects** shows the library and what is selected, **Paint** the textures,
**Cells** leaves the most room for the map. A tool taken by its button or key brings its workspace along, and the map keeps its size.

- Click the name of a panel to fold it, and again to open it. Where several share a place, that brings one to the front, and the
  small arrow before them folds them.
- Right click a name and choose **Close** to put a panel away. The menu **Window** brings it back.
- Drag the edges between the panels and the map. Esc puts an edge back while you drag it.
- Drag a panel by its name to put it somewhere else: above, below or beside another one, on the names of others to share their
  place, or to an empty edge of the map. What is orange is where it will land; Esc leaves it where it was. Drag the free part beside
  the names to move all of them.
- F9 folds what is below the map and opens it again. F11 leaves only the map, and brings the panels back.

Each workspace keeps what you change in it, also for the next start. **Window**, **Reset workspace** gives the one you see its first
arrangement back.

## Paint a road

1. Take **Paint** (T). The client's textures are in the panel **Textures** below the map. If it is folded, click the picture of the
   texture above the map.
2. Click a texture. Those that the map uses most come first, then the client's, folder by folder. The groups beside them are the same
   folders; **In this map** has all that are on it. **Find** and the slider for the size of the pictures are at the right above them.
3. Drag with **Brush** over the map. For a straight piece click where it begins, then hold Shift and click where it ends.

The right button (or the **Erase** toggle `7` beside **Brush / Area / Fill**) erases painted strokes back to the original ground with the
same **Size**, **Soft edge** and **Strength** so you can feather and refine edges. Type a number, drag
its slider, or drag its name to the left or right, with Shift in steps of ten. A double click on the name brings back the usual number.

- **Area** paints a rectangle, **Fill** all ground of the same colour that touches. **Tolerance** says how much the colour may differ,
  and with Shift it fills everywhere on the map.
- **Spline** (`8`) lays a smooth curved road, mountain trail, or winding river: click control points along the map, drag any point to
  reshape the curve, tick **Banks** to scatter active **Library** / **Scatter** props along both shoulders or riverbanks, and press
  Enter (Shift+Enter to close a loop) or **Apply** to paint it.
- **Edge / Shore** wraps **Brush** and **Area** strokes in an outer border material (such as stone, canyon rock, cobble, or sand). Over
  existing terrain, the border feathers naturally into surrounding ground without leaving ring scars across overlapping strokes; over
  empty sky (or chasms cut with **Empty**), grass/floor extends right to the brink and extrudes a shaded 2.5D vertical cliff wall downward
  (**Rocky**, **Spire** stalactites, **Mesa** canyon strata, **Podium** carved masonry, or **Flat** 2D border).
  Pick an edge texture from the **Edge** button on the paint bar, Shift+click / right-click any tile in **Textures**, or **Alt+Shift+click**
  directly on any open map to sample its ground/cliff texture as your Edge.
- **Squares** paints in steps of 16 pixels, without a soft edge. **Fill** then takes whole squares, and ends in steps beside water too.
- **Stochastic** (9) synthesizes a seamless 1024 × 1024 histogram-preserving variation tile for any paintable ground, edge, or water texture so large fields and plazas never show a repeating 256-pixel grid.
- Alt+click takes the texture from the map (Alt+Shift+click takes it as the **Edge / Shore** material).
- **Empty**, beside the textures, makes a hole. The backgrounds show through it.
- Some maps have blended ground. There a texture goes to corners 64 pixels apart and fades by itself. **Fine** paints pixels
  there too.

Paint changes only what is seen. Cells stay blocked or free as they are, except under water.

## Paint water

1. Take **Water** (W) and drag with **Brush**. The shore is as soft as **Soft edge** says (set **Soft edge** to `0` for a crisp hard
   shoreline, or pick a **Shore** bank texture on the paint bar / via Shift+click in **Textures** to lay a solid stone, sand, or mud bank
   around and under new water automatically).
2. The water moves, and nobody can walk on it. Untick **Block** above the map to leave the cells as they are. A map without a
   background gets a sky, which moves behind the water and goes with the last of it.

The land below stays: the right button brings it back.

- Water that is part of the picture: click its bright part with **Fill**, then go along its bank with a small **Brush**. Water in the
  shade needs a click of its own, with **Tolerance** at about 10. If the water runs over the bank, undo it and lower **Tolerance**.
- Water that the map has already: press **Take map's water** in **Layers**. It gets the look of the water in your hand, and
  the right button makes a hole in it.
- In maps of the newest clients the water is a background below holes in the ground. New water gets its colour. To make it smaller,
  paint land over it. In **Layers** it has an eye of its own.
- In front of a background that stands still the water is solid and stands still too. A lower **Opacity** lets the background through.

A click on **Water** in the panel **Layers** shows the waters of the map as small squares. The framed one is in your hand: you paint
with it, and **Colour**, **Picture** and **Opacity** change it wherever it is on the map. **+** makes a new one. To give a pond another
look, choose that one and click the pond with **Fill**.

All waters have the same **Drift**. The eye hides them all.

## Copy a piece of ground

1. Take **Paint**, then **Stamp**, and drag over the piece. It can come from another map of the same client.
2. Click where it should go. The right button puts the stamp away, Alt+drag picks up another piece.

**Ground**, **Cells** and **Things** say what comes along. A piece can be up to 100 cells wide and high.

## Place things

Take **Place** (P). The panel **Library** has the client's pictures, scenes, effects, sounds, and 3D **NPCs** & **Monsters**, in groups. Click one, then click on the
map as often as you like. The right button stops. Or drag one from the library onto the map. **In this map** has all that is on it, and
**Recent** what was placed last.

With **Select** (V):

| | |
|---|---|
| Select | Click, or drag a box. Click again for the thing below. Shift adds |
| Move | Drag. Arrow keys: one cell. Shift+arrow: ten. Ctrl+arrow: one pixel |
| Copy | Ctrl+drag, or Ctrl+C and Ctrl+V, also into another map |
| Change numbers | **Properties**, then Enter. With several things selected all of them get the number |
| Flip, rotate or scale | **Flip horizontal** (Ctrl+Shift+H), **Rotate 90°** (Ctrl+R) or **Transform…** (Ctrl+T) |
| Place more of it | Right click, **More of this** |

The panel **Layers** shows what is on the map. A click on an eye hides or shows it. Effects and sounds are hidden at first.

## Presets: multi-piece objects, walls, fences and floors

- **Automatic kits and prefabs:** Open **Presets** in **Library** and press **Auto-find kits…** (Ctrl+Alt+K) to scan the client for
  matching **/** and **\** walls, fences, railings, roofs, corners and multi-slice structure prefabs. Or right click any wall or fence
  picture in **Library** and choose **Auto-make kit…** to gather its matching family pieces automatically.
- **From a map or by hand:** Select pieces on a map (such as a sliced altar, a wall with its roof, or a corner of a fence) and press
  Ctrl+Shift+K (or right click and choose **Make preset…**). Choose **Prefab (whole group)** to place a multi-slice object in one
  click, or **Autotile kit** to adjust **/** and **\** wall segments, corners, posts and floor tiles.
- Presets stay in **Library** under **Presets**, and can be shared with **Import…** and **Export…** there (or under **Map**, **Presets**).

With an **Autotile kit** in your hand:

- **Line** (1): drag from start to end for a straight wall or an L-corner. Hold Shift to flip which way the corner bends.
- **Path** (2): click corner after corner to draw a connected fence or wall. Click the first corner again to close the loop, or press
  Enter or the right button to finish.
- **Room** (3): drag a rectangle to build all four walls, four corners and the tiled floor inside in one step.
- **Block** (5): automatically blocks the cells under the walls you build.

## Scatter foliage, build scenes, mirror arenas and test jumps

- **Scatter brush:** Hold a tree, rock or bush in **Place** and press **Scatter** (4), then press **+ Family** above the map (or right
  click any item in **Library** and choose **Load family into scatter** or **Add family to scatter brush**) to load all its matching
  sibling variants automatically, or choose **Add to scatter brush** to mix individual props before dragging across the map.
- **Walkable .scene builder:** Paint cell heights and blocked cells under selected bridge or building pictures, then press Ctrl+Shift+L
  (**Map**, **Make scene…**) to compile them into a Conquer `.scene` object.
- **Symmetry mode:** Press **Symmetry** (Ctrl+Shift+Y, or right click the button) to mirror painting, cells, objects and autotile walls
  across X, Y, all 4 quadrants or 180 degrees for balanced PvP arenas.
- **16-cell jump leak check:** Right click a spawn cell and choose **Test jump reach here** (**View**, **Jump reachability**, Ctrl+J) to see every cell reachable by
  walking (teal) versus 16-cell Conquer jumping over walls (orange).
- **3D NPCs, Monsters, Server spawns & SQL:** Browse 3D `.c3` **NPCs** and **Monsters** directly in **Library** (with rendered 3D
  thumbnails, idle standby animations under **Animate** `Shift+5`, and 8-way facing rotation via **Properties** or `Ctrl+R`) to test
  sightlines and market stalls on the map without polluting client `.DMap` files. Press Ctrl+Shift+M (**Map**, **Server spawns…**) to
  manage NPCs, monster generator zones, and portal targets and export ready-to-run MySQL SQL (`cq_npc`, `cq_generator`, `cq_passway`),
  JSON, or CSV.
- **Ambient lighting, layer tints & per-sprite tint:** With nothing selected, **Properties** lets you set map-wide `.OtherData`
  **Tints** (**Ground** and **Sprites** ARGB colour + `0–255` overbright **Light**, plus per-background **Tint…** in **Layers**),
  a server **Daylight** preset (`cq_map` colour, exported automatically in **Server spawns…** SQL), and **Zones…** (`Ctrl+Shift+R`).
  With pictures selected, **Tint / light** in **Properties** sets per-sprite `.OtherData` ARGB colour modulation, translucency, and
  overbright **Light** (`128` = `1.0x`, `255` = `2.0x`).
- **Map & music regions:** Press Ctrl+Shift+R (**Map**, **Map & music regions…**, or **Zones…** in **Properties**) to view and edit
  `ini/region.ini` / `region.json` zones (PK protection, weather, region banners) and `ini/MusicRegion.ini` / `MusicRegion.json`
  soundtrack zones (including multi-track `.mp3` / `.wav` playlists and audio preview). Changes stay inside your `.odmap` project with
  full Ctrl+Z undo until **Install…** writes them and backs up the client's original files.
- **Portal graph & exit navigation:** Press Ctrl+Shift+G (**Map**, **Portal graph…**) to view an interactive world map graph of exits
  and `cq_passway` links, import a server `cq_passway.sql` dump, link exit destinations, or double-click any map node, portal arrow, or
  placed **Exit** on the map canvas to jump straight to the destination map and cell.
- **MCP server for AI tools:** Press Ctrl+Alt+M (**Tools**, **MCP server…**) to copy the `--mcp` configuration for Claude, Cursor or VS Code and toggle the live window bridge (with Read-Only and Disk-Export permission switches and full Ctrl+Z undo).

## Your own picture as an object

1. Drop a picture on the map, or press Ctrl+P. PNG, JPEG, GIF, BMP, WebP, DDS and TGA can be read.
2. Choose **Object**. Drag the cross to where the picture touches the ground.
3. **Import**, then click on the map.

- A GIF moves, with up to 16 pictures. So do several files with **One animation**.
- **See-through** makes one colour of the picture clear: choose **Pick** and click that colour.
- **Lying** objects lie flat below the players. Only maps with file format 1006 can hold them; with nothing selected,
  **Properties** says which one the map has.

It stays in the library under **Own**. Right click it there and choose **Delete**, if the map doesn't use it any more.

## Your own picture on the ground

Press Ctrl+P and choose:

- **Texture** to paint with it. It repeats, and its edges are made to fit.
- **Stamp** to put it down as it is, once with every click.
- **Ground picture** to lay it over the whole ground.

## Put a sky behind an island

1. **File**, **New map…**, with the ground **Empty**. Or make holes in a map with **Paint** and **Empty**.
2. Paint the island.
3. In the panel **Layers**, press **+**. Choose a sky, or **Import…** for a picture of your own.
4. **Map**, **Block where there is no ground** (Ctrl+K), so that nobody walks on the sky.

Click a background in **Layers** for its numbers, across and down. **Speed** says how fast it goes along when the view moves: 100 is
as fast as the ground, less looks further away. **Drift** lets it move by itself.

In the list the front one is on top. Drag a background above **Water** to lay it over the ground.

## Blocked cells, heights and ground types

| Tool | Left button | Right button |
|---|---|---|
| **Blocked cells** (B) | blocks (`5`), or sets walkable `0x04` surface flag (`6`) | frees (`5`), or clears `0x04` flag (`6`) |
| **Heights** (E) | sets, raises or lowers the height | sets 0, or the other way round |
| **Ground types** (G) | sets the type | sets 0 |

**Brush**, **Area** and **Fill** work as with Paint. With **Heights** and **Ground types** Alt+click takes the value of a cell.
**View**, **Cell flags** (Shift+F) overlays walkable `0x04` secondary surface flags in blue alongside blocked cells.

Players jump over a blocked strip that is one cell wide. To close an area off, make it wider than a jump.

A ground type is a number each cell has. The bottom line shows the one under the mouse, and **View**, **Ground types** shows all of
them in colours.

Buildings and bridges have cells of their own, which cover the map's. What you change there counts only once the building is gone.

## Exits

Take **Place an exit** (X), then click a cell. Each exit gets the next free number. Type another above the map before you place it, or
in the panel **Properties** afterwards. Where it leads is set on the server.

## Effects and sounds

Choose **Effects** or **Sounds** in the **Library** and click on the map to place them.

- Press the play button at the top (**Animate**, Shift+5) to loop 3D map effects (including parallax sky/foreground effects and 3D
  exit portal whirlpools), animated pictures and drifting backgrounds. Turn it off whenever you want the map to stand still while you work.
- Press the speaker button beside it (**Play sounds**, Shift+9) to hear the map's spatial `.wav` / `.mp3` sounds and `MusicRegion`
  soundtracks fade in and out as you move around. You can also select a sound and press **Play** in **Properties** (or `▶` inside
  **Map & music regions…**) to hear it once.

## Make a new map

In the menu **File**:

- **New map…** makes an empty one, or one on the ground of another map.
- **Copy under a new number…** copies the open map with all your changes and leaves the first one as it is.

Tick **Include in-game minimap radar** in **Install…** or **Export…** to generate the `.dds` radar picture and register the map's
number in `ani/MiniMap`.

## Put the map into your client

1. **Check** (F8) lists what may be wrong. Click a line to go there.
2. **Install…** (Ctrl+I) shows every file it will change, then does it.
3. Restart the game.

The painted map gets a ground of its own. Other maps on the same ground keep the old one.

**Export…** (Ctrl+E) writes the same files into a folder or a ZIP file, to pass the map on, or writes the server `.DMap` file.
**File**, **Export picture…** (Ctrl+Shift+P) saves the whole map or the current view as a PNG picture or a DDS texture for a client
minimap.

## Undo an install

Press **Put back** right after it. Later: **File**, **Installs…**, choose the install, then **Put the old files back**.

The old files are kept in the folder `OpenDMap` inside the client. Without that folder they can't be put back.

## Give the map to your server

**File**, **Export for a server…** writes the one `.DMap` file a server needs, with cells and exits. The server needs it after
every change to them, or it won't agree with the client about blocked cells. The number of a new map isn't in that file.

## Go back

Ctrl+Z undoes, Ctrl+Y does it again. The panel **History** lists all steps: click one to go there, or press Ctrl+H and go
through them with the arrow keys.

After a crash, work that was not saved is offered the next time. **File**, **Bring back unsaved work…** shows it too.

## All keys

| | |
|---|---|
| Move view, Select, Place, Paint, Water | H, V, P, T, W |
| Blocked cells, Heights, Ground types | B, E, G |
| Place an exit | X |
| **Paint and cells:** Brush, Area, Fill | 1, 2, 3 |
| **Preset kit:** Line, Path, Room, Block | 1, 2, 3, 5 |
| **Place:** Scatter, Block | 4, 5 |
| **Paint:** Stamp, Fine, Squares, Erase, Spline, Stochastic | 4, 5, 6, 7, 8, 9 |
| **Water:** Block, Squares, Erase, Spline, Stochastic | 5, 6, 7, 8, 9 |
| **Blocked and Ground types:** Erase | 4 |
| **Blocked:** Block mask, Cell flag 0x04 | 5, 6 |
| **Heights:** Set, Raise, Lower | 4, 5, 6 |
| **Stamp from a map:** Ground, Cells, Things | 5, 6, 7 |
| Size | `[` and `]` |
| Soft edge | Shift+`[` and Shift+`]` |
| Stop, put the stamp away, let go of the selection | Esc |
| Undo, Redo, History | Ctrl+Z, Ctrl+Y, Ctrl+H |
| Cut, Copy, Paste, Duplicate | Ctrl+X, Ctrl+C, Ctrl+V, Ctrl+D |
| Select all, Delete | Ctrl+A, Delete |
| Transform, Rotate 90° | Ctrl+T, Ctrl+R |
| Flip horizontal, Flip vertical | Ctrl+Shift+H, Ctrl+Shift+V |
| Import pictures | Ctrl+P |
| Add background | Ctrl+B |
| Move a background in the list up, down | Alt+Up, Alt+Down |
| Block where there is no ground | Ctrl+K |
| Jump reachability | Ctrl+J |
| Symmetry | Ctrl+Shift+Y |
| Make preset, Auto-find kits | Ctrl+Shift+K, Ctrl+Alt+K |
| Make scene, Server spawns, Map & music regions, Portal graph, MCP server | Ctrl+Shift+L, Ctrl+Shift+M, Ctrl+Shift+R, Ctrl+Shift+G, Ctrl+Alt+M |
| Save, Save as, Open project | Ctrl+S, Ctrl+Shift+S, Ctrl+O |
| New map, Copy under a new number | Ctrl+N, Ctrl+Shift+N |
| Check, Install, Installs | F8, Ctrl+I, Ctrl+Shift+I |
| Export, Export for a server, Export picture | Ctrl+E, Ctrl+Shift+E, Ctrl+Shift+P |
| Open a client folder | Ctrl+Shift+O |
| Bring back unsaved work | Ctrl+Shift+B |
| Workspaces: Paint, Objects, Cells | Ctrl+1, Ctrl+2, Ctrl+3 |
| Browser, Only the map | F9, F11 |
| Find, Go to a cell, Copy cell, Missing | Ctrl+F, Ctrl+G, Ctrl+Shift+C, Ctrl+M |
| Whole map, True size | Home, Ctrl+0 |
| Zoom in, Zoom out | +, - |
| Move the view | Arrow keys, or Space and drag |
| **View:** Grid, Blocked, Cell flags | Shift+R, Shift+B, Shift+F |
| **View:** Heights, Ground types | Shift+E, Shift+G |
| **View:** Backgrounds, Ground, Water | Shift+1, Shift+2, Shift+W |
| **View:** Lying objects, Standing objects and scenes | Shift+3, Shift+4 |
| **View:** Animate, Play sounds | Shift+5, Shift+9 |
| **View:** Exits, Effects, Sounds, Regions | Shift+6, Shift+7, Shift+8, Shift+Z |
| Guide, About | F1, Shift+F1 |
