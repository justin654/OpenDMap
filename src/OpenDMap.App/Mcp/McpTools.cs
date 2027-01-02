using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using SkiaSharp;

namespace OpenDMap.App;

internal enum Gate { Read, Edit, Export }

/// <summary>An exposed MCP tool: <see cref="Gate.Edit"/> tools need 'Allow map edits', <see cref="Gate.Export"/> tools also 'Allow exports'.</summary>
internal sealed record McpTool(string Name, string Description, Gate Gate, JsonObject Schema, Func<McpToolExecutor, JsonObject, CancellationToken, Task<McpToolResult>> Run);

/// <summary>OpenDMap's 18 MCP tools, run against any <see cref="IMcpTarget"/>.</summary>
internal sealed class McpToolExecutor(IMcpTarget target)
{
    public const string NoMap = "No map is open. Call open_map first.";
    private const StringComparison Nocase = StringComparison.OrdinalIgnoreCase;

    public static readonly ImmutableArray<McpTool> Tools =
    [
        Define<NoArgs>("get_status", Gate.Read, (x, _, _) => x.StatusAsync(),
            "Returns active MCP execution mode ('live_window' or 'headless'), open Conquer client path & format capabilities, open map dimensions/object counts, and active edit/export permissions."),
        Define<ListMapsArgs>("list_maps", Gate.Read, (x, a, _) => x.ListMapsAsync(a),
            "Searches or lists maps registered in the open Conquer client (GameMap.dat / GameMap.json / map/map)."),
        Define<OpenMapArgs>("open_map", Gate.Edit, (x, a, _) => x.OpenMapAsync(a),
            "Opens a client map by MapId or name, opens an existing .odmap project file, or creates a brand-new map."),
        Define<SearchLibraryArgs>("search_library", Gate.Read, (x, a, _) => x.SearchLibraryAsync(a),
            "Searches placeable assets in the client (Picture sprites, walkable Scenes, 3D .c3 Effects, .wav Sounds, 3D NPCs, and 3D Monsters) with exact table/ID, key, usage count, and bounds."),
        Define<SearchTexturesArgs>("search_textures", Gate.Read, (x, a, _) => x.SearchTexturesAsync(a),
            "Searches paintable ground textures in the open Conquer client for use with paint_ground."),
        Define<RenderArgs>("render_preview", Gate.Read, (x, a, stop) => x.RenderPreviewAsync(a, stop),
            "Renders either the entire map or a zoomed cell region to an inline PNG image so you can visually inspect terrain, water, wall joints, props, 3D effects, and 16-cell jump leaks."),
        Define<InspectArgs>("inspect_area", Gate.Read, (x, a, _) => x.InspectAreaAsync(a),
            "Reads cell states (blocked, height, groundType, ASCII walkability grid) and all placed objects, exits, and server spawns inside a cell rectangle."),
        Define<FocusArgs>("focus_view", Gate.Read, (x, a, _) => x.FocusViewAsync(a),
            "Pans and zooms the live OpenDMap editor viewport to a specific cell and optionally selects object IDs to highlight them for the user."),
        Define<EditCellsArgs>("edit_cells", Gate.Edit, (x, a, _) => x.EditCellsAsync(a),
            "Modifies Blocked (0 or 1), Height (-32768..32767), or GroundType (0..65535) cells across a rectangle, circle, line, or explicit cell list."),
        Define<PaintGroundArgs>("paint_ground", Gate.Edit, (x, a, _) => x.PaintGroundAsync(a),
            "Paints or soft-erases a ground texture (or 'Hole' for sky reveal) along a cell polyline path or rectangle, with an optional outer border/rim material."),
        Define<PaintWaterArgs>("paint_water", Gate.Edit, (x, a, _) => x.PaintWaterAsync(a),
            "Paints or soft-erases animated water (with optional hard shoreline & solid bank material, automatic walkable-cell blocking, and sky background) along a cell path or rectangle."),
        Define<PlaceArgs>("place_objects", Gate.Edit, (x, a, _) => x.PlaceObjectsAsync(a),
            "Places one or more Picture sprites, walkable Scenes, 3D Effects, spatial Sounds, Exits, or 3D test NPCs & Monsters (synced to .odmap ServerSpawns / cq_npc / cq_generator SQL without polluting .DMap) onto the map."),
        Define<ModifyArgs>("modify_objects", Gate.Edit, (x, a, stop) => x.ModifyObjectsAsync(a, stop),
            "Moves, deletes, transforms (flipHorizontal, flipVertical, rotateDegrees, scale — rotates 8-way facing on 3D NPCs), sets .OtherData per-sprite ARGB tint/opacity (SetTint), sets map-wide cq_map ambient lighting (SetAmbientLight), or compiles selected objects into a walkable .scene."),
        Define<AutotileArgs>("build_autotile", Gate.Edit, (x, a, _) => x.BuildAutotileAsync(a),
            "Assembles a pixel-stitched wall, fence, balustrade, hedgerow, or floor kit from a saved preset or any library picture seed (e.g. 'ct057', 'wall11a') and builds a Line, polygon Path, or closed Room."),
        Define<ScatterArgs>("scatter_foliage", Gate.Edit, (x, a, _) => x.ScatterFoliageAsync(a),
            "Auto-loads a clean sibling family of variants around a seed prop (filtering out sliced cliff fragments and pure shadows) and scatters them organically across a path or rectangle, skipping blocked and flooded cells."),
        Define<AuditArgs>("audit_map", Gate.Read, (x, a, stop) => x.AuditMapAsync(a, stop),
            "Runs MapChecks (missing files, format compatibility, elevation glitches) and Conquer's 16-cell JumpChecker from a start cell to detect unintended wall jump-leaks."),
        Define<SpawnArgs>("manage_server_spawns", Gate.Read, (x, a, _) => x.ManageSpawnsAsync(a),
            "Lists, adds, removes, clears, imports (from MySQL cq_npc / cq_generator / cq_passway SQL, CSV, or JSON), or inspects portal graph links for server-side NPCs, Monster Generators, Portal Passways, and Revive points."),
        Define<SaveArgs>("save_or_export", Gate.Export, (x, a, stop) => x.SaveOrExportAsync(a, stop),
            "Atomically saves the .odmap project file, exports a standalone server .DMap, writes server spawn .sql, or exports an in-game .dds minimap radar (requires 'Allow disk exports' permission; never modifies Conquer.exe client files directly)."),
    ];

    private sealed record Context(OpenClient Client, Library Lib, TextureLibrary Textures, IReadOnlyList<Preset> Presets);

    private sealed record Texture(PaintSource Source, string Name);

    public static McpTool? Find(string name) => Tools.FirstOrDefault(t => t.Name.Equals(name, Nocase));

    public async Task<McpToolResult> CallToolAsync(string name, JsonObject arguments, CancellationToken stop)
    {
        if (Find(name) is not { } tool)
            return Fail($"Unknown tool '{name}'. Call tools/list for available tools.");
        if (tool.Gate != Gate.Read && !target.AllowEdits)
            return ReadOnly(tool.Name);
        if (tool.Gate == Gate.Export && !target.AllowExports)
            return Fail($"Tool '{tool.Name}' is blocked because 'Allow saving / exporting files to disk' is disabled in Tools → MCP server… (Ctrl+Alt+M).");
        try
        {
            return await tool.Run(this, arguments, stop);
        }
        catch (Exception e) when (FileProblems.Is(e) || e is ArgumentException or InvalidOperationException or JsonException)
        {
            return Fail(e.GetBaseException().Message);
        }
    }

    private static McpTool Define<T>(string name, Gate gate, Func<McpToolExecutor, T, CancellationToken, Task<McpToolResult>> run, string description) =>
        new(name, description, gate, McpSchema.Of(typeof(T)), (x, arguments, stop) => run(x, arguments.Deserialize<T>(McpSchema.Arguments)!, stop));

    private static McpToolResult Fail(string message) => McpToolResult.Fail(message);

    private static McpToolResult Json(object payload, byte[]? png = null) => McpToolResult.Json(payload, png);

    private static McpToolResult ReadOnly(string name) =>
        Fail($"Tool '{name}' is blocked because OpenDMap MCP is in Read-Only mode. Enable 'Allow map edits' in Tools → MCP server… (Ctrl+Alt+M).");

    private async Task<Context> ClientAsync(string? openFirst = null)
    {
        if (!string.IsNullOrEmpty(openFirst))
            await target.OpenClientFolderAsync(openFirst);
        var (client, presets) = await target.GetClientAsync();
        if (client is null)
            throw new InvalidOperationException("No Conquer client folder is open. Pass clientFolder to list_maps or open_map.");
        return new(client, await client.Library, await client.Textures, presets);
    }

    private async Task<McpMapSnapshot> MapAsync() => await target.GetMapAsync() ?? throw new InvalidOperationException(NoMap);

    private async Task<(Context, McpMapSnapshot)> ClientAndMapAsync() => (await ClientAsync(), await MapAsync());

    /// <summary>One undoable "MCP: ..." step, optionally adding own files first and selecting what it made afterwards.</summary>
    private Task ApplyAsync(string step, Func<MapState, MapState> change, Func<IEnumerable<int>>? select = null, ImmutableDictionary<string, byte[]>? files = null) =>
        target.EditAsync(step, s =>
        {
            if (files is not null)
                s.Files.Add(files);
            s.Project.Editor.Apply($"MCP: {step}", change);
            if (select is not null)
                s.Project.Editor.Selection = [.. select()];
        });

    private async Task<McpToolResult> StatusAsync()
    {
        var (client, presets) = await target.GetClientAsync();
        var snap = await target.GetMapAsync();
        object? about = null;
        if (client is not null)
        {
            var facts = (await client.Library).Facts;
            about = new { root = client.Files.Root, mapCount = client.Maps.Count, newestMapVersion = facts.NewestVersion, sortsLying = facts.SortsLying, presetCount = presets.Count };
        }
        var permissions = new { allowEdits = target.AllowEdits, allowExports = target.AllowExports };
        return Json(new { mode = target.Mode, permissions, client = about, openMap = snap is null ? null : Summary(snap) });
    }

    private async Task<McpToolResult> ListMapsAsync(ListMapsArgs a)
    {
        var maps = (await ClientAsync(a.ClientFolder)).Client.Maps;
        var found = maps
            .Where(m => m.Name.Contains(a.Query, Nocase) || (m.Title?.Contains(a.Query, Nocase) == true)
                || m.Numbers.Any(n => n.ToString().Contains(a.Query, Nocase)) || m.File.Contains(a.Query, Nocase))
            .Take(Math.Clamp(a.Limit, 1, 200))
            .Select(m => new { name = m.Name, title = m.Title, mapIds = m.Numbers, file = m.File, pieceSize = m.PieceSize }).ToArray();
        return Json(new { totalClientMaps = maps.Count, returned = found.Length, maps = found });
    }

    private async Task<McpToolResult> OpenMapAsync(OpenMapArgs a)
    {
        var ctx = await ClientAsync(a.ClientFolder);
        if (!a.DiscardUnsaved && (await target.GetMapAsync())?.Project.Editor.Unsaved == true)
            throw new InvalidOperationException("The open map has unsaved edits. Save it first or pass discardUnsaved=true.");
        MapRequest request = a switch
        {
            { ProjectPath: { } path } when !string.IsNullOrWhiteSpace(path) => new MapRequest.File(path, a.DiscardUnsaved),
            { CreateNew: { } n } => new MapRequest.Create(NewMapOf(n, ctx), a.DiscardUnsaved),
            { MapNameOrId: { } query } when !string.IsNullOrWhiteSpace(query) => ClientMap(ctx.Client, query, a.DiscardUnsaved),
            _ => throw new ArgumentException("Specify mapNameOrId, projectPath, or createNew."),
        };
        return Json(Summary(await target.OpenMapAsync(request)));
    }

    private static NewMap NewMapOf(NewMapArgs n, Context ctx)
    {
        var ground = string.IsNullOrEmpty(n.GroundOf) ? null : ResolveClientMap(ctx.Client, n.GroundOf);
        return new(n.Name, (uint)Math.Max(1, n.MapId), Math.Clamp(n.Width, 8, 2028), Math.Clamp(n.Height, 8, 2028),
            ground?.PieceSize ?? 256, ground?.File, ctx.Lib.Facts.NewestVersion);
    }

    private static MapRequest.FromClient ClientMap(OpenClient client, string query, bool discard)
    {
        var item = ResolveClientMap(client, query);
        uint? number = uint.TryParse(query, out uint id) ? id : client.Files.Maps.FirstOrDefault(m => GameText.PathKey(m.File) == GameText.PathKey(item.File))?.Id;
        return new(item, number, discard);
    }

    private static MapItem ResolveClientMap(OpenClient client, string query)
    {
        string q = query.Trim();
        if (uint.TryParse(q, out uint id)
            && client.Files.Maps.FirstOrDefault(m => m.Id == id) is { } entry
            && client.Maps.FirstOrDefault(i => GameText.PathKey(i.File) == GameText.PathKey(entry.File)) is { } byId)
            return byId;
        return client.Maps.FirstOrDefault(m => m.Name.Equals(q, Nocase))
            ?? client.Maps.FirstOrDefault(m => m.Title?.Equals(q, Nocase) == true)
            ?? client.Maps.FirstOrDefault(m => GameText.NameOf(m.File).Equals(q, Nocase))
            ?? client.Maps.FirstOrDefault(m => m.Numbers.Any(n => n.ToString().Equals(q, Nocase)))
            ?? client.Maps.FirstOrDefault(m => m.Name.Contains(q, Nocase) || m.Title?.Contains(q, Nocase) == true)
            ?? throw new GameFileException($"No map matching '{query}' was found in this client.");
    }

    private async Task<McpToolResult> SearchLibraryAsync(SearchLibraryArgs a)
    {
        var ctx = await ClientAsync();
        var onlyOn = a.OnlyInMap ? (await MapAsync()).State : null;
        var items = ctx.Lib.Find(a.Query, a.Kind, onlyOn).Where(i => i.Kind != LibraryKind.Exit).Take(Math.Clamp(a.Limit, 1, 150)).Select(Describe).ToArray();
        return Json(new { count = items.Length, items });
    }

    private static object Describe(LibraryItem i)
    {
        var c = i.Example as CoverObject;
        return new
        {
            kind = i.Kind.ToString(), name = i.Name, table = string.IsNullOrEmpty(i.Table) ? null : i.Table, actorId = (i.Example as ServerSpawn)?.TypeOrLook,
            uses = i.Uses, offsetX = c?.OffsetX, offsetY = c?.OffsetY, baseWidth = c?.BaseWidth, baseHeight = c?.BaseHeight, onGround = c?.OnGround,
        };
    }

    private async Task<McpToolResult> SearchTexturesAsync(SearchTexturesArgs a)
    {
        var ctx = await ClientAsync();
        string[] words = [.. Library.Words(a.Query)];
        var textures = ctx.Textures.Items
            .Where(t => words.All(w => t.Name.Contains(w, Nocase) || t.Group.Contains(w, Nocase)))
            .Take(Math.Clamp(a.Limit, 1, 100))
            .Select(t => new { name = t.Name, group = t.Group, variants = t.Paths.Length, firstPath = t.Paths.FirstOrDefault() }).ToArray();
        return Json(new { count = textures.Length, textures });
    }

    private async Task<McpToolResult> RenderPreviewAsync(RenderArgs a, CancellationToken stop)
    {
        var snap = await MapAsync();
        int width = Math.Clamp(a.Width, 256, 2048), height = Math.Clamp(a.Height, 256, 2048);
        var layers = (a.Overlays ?? []).Aggregate(MapLayers.Pictures | MapLayers.Water | (a.HideMarkers ? MapLayers.None : MapLayers.Exits), (all, one) => all | one);
        var center = a is { CenterX: { } cx, CenterY: { } cy } ? (cx, cy) : ((int X, int Y)?)null;
        (double, double, double)? view = center is var (x, y) ? ToView(snap.State.Places.CellMiddle(x, y), Math.Clamp(a.Zoom, 0.15, 4.0)) : null;
        (int, int)? jump = a is { JumpStartX: { } jx, JumpStartY: { } jy } ? (jx, jy) : null;
        byte[] png = await RenderAsync(snap, width, height, view, layers, jump, Math.Clamp(a.TimeMs, 0, 600_000), stop);
        string centeredOnCell = center is var (ox, oy) ? $"{ox},{oy}" : "whole_map";
        return Json(new { map = snap.Project.Info.Name, imageSize = $"{width}x{height}", centeredOnCell, bytes = png.Length }, png);
    }

    private static (double, double, double) ToView((int X, int Y) world, double zoom) => (world.X, world.Y, zoom);

    private static Task<byte[]> RenderAsync(McpMapSnapshot snap, int width, int height, (double X, double Y, double Zoom)? view,
        MapLayers layers, (int X, int Y)? jump, long timeMs, CancellationToken stop)
    {
        var (state, files, pieceSize) = (snap.State, snap.Files, snap.Project.Info.PieceSize);
        return Task.Run(() =>
        {
            var scene = MapScene.Build(state, files, pieceSize);
            var ground = scene.GroundPlace;
            var window = view is var (x, y, zoom)
                ? MapWindow.Around(x, y, Math.Clamp(zoom, 0.05, 8.0), width, height)
                : MapWindow.Around(ground.MidX, ground.MidY, Math.Min((double)width / Math.Max(1, ground.Width), (double)height / Math.Max(1, ground.Height)), width, height);
            var frame = new FrameMaker(scene).Make(state, [], ToolPreview.None);
            if (jump is var (jx, jy) && state.Places.Contains(jx, jy))
                frame = frame with { JumpReach = JumpChecker.Analyze(state, scene.SceneCells, jx, jy) };
            using var pictures = new PictureStore(files) { Wait = true };
            using var painter = new MapPainter(pictures);
            using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            surface.Canvas.Clear(new SKColor(0x14, 0x14, 0x17));
            painter.Draw(surface.Canvas, window, frame, layers, time: timeMs);
            using var image = surface.Snapshot();
            using var png = image.Encode(SKEncodedImageFormat.Png, 90);
            return png.ToArray();
        }, stop);
    }

    private async Task<McpToolResult> InspectAreaAsync(InspectArgs a)
    {
        var (ctx, snap) = await ClientAndMapAsync();
        var state = snap.State;
        int left = Math.Clamp(a.Left, 0, state.Cells.Width - 1), top = Math.Clamp(a.Top, 0, state.Cells.Height - 1);
        var box = new CellRect(left, top,
            Math.Clamp(a.Right, left, Math.Min(state.Cells.Width - 1, left + 63)), Math.Clamp(a.Bottom, top, Math.Min(state.Cells.Height - 1, top + 63)));
        var grid = ScanGrid(snap, box);
        object[] Within(IEnumerable<Placed> placed, int most) =>
            [.. placed.Where(p => Inside(box, CellOf(state.Places, p.Thing))).Take(most).Select(p => DescribePlaced(state, p))];
        return Json(new
        {
            rect = new { left = box.Left, top = box.Top, right = box.Right, bottom = box.Bottom },
            blockedCells = grid.Blocked, flaggedCells = grid.Flagged, waterCells = grid.Water,
            heightRange = grid.MinHeight <= grid.MaxHeight ? new { min = grid.MinHeight, max = grid.MaxHeight } : null,
            legend = "'.'=walkable, '#'=blocked, '~'=water, '='=walkable scene deck",
            gridMask = grid.Mask,
            groundTextures = SampleGround(snap, box, ctx.Textures),
            objects = Within(state.Lying.Concat(state.Objects), 200),
            exits = Within(state.Exits, int.MaxValue),
            spawns = Within(state.PlacedSpawns, int.MaxValue),
        });
    }

    private sealed record Grid(int Blocked, int Flagged, int Water, short MinHeight, short MaxHeight, string Mask);

    /// <summary>Counts the first 32 rows of <paramref name="box"/> and draws their first 48 columns as text.</summary>
    private static Grid ScanGrid(McpMapSnapshot snap, CellRect box)
    {
        var state = snap.State;
        int blocked = 0, flagged = 0, water = 0;
        short min = short.MaxValue, max = short.MinValue;
        var mask = new StringBuilder();
        for (int y = box.Top; y <= Math.Min(box.Bottom, box.Top + 31); y++, mask.Append('\n'))
        {
            for (int x = box.Left; x <= box.Right; x++)
            {
                var seen = SceneGrid.Seen(state.Cells, snap.Scene.SceneCells, x, y);
                bool isBlocked = seen.Cell.IsBlocked, wet = state.Flooded?[x, y].IsBlocked == true;
                blocked += isBlocked ? 1 : 0;
                flagged += seen.Cell.HasSurfaceFlag ? 1 : 0;
                water += wet ? 1 : 0;
                short height = (short)Math.Clamp((int)seen.Cell.Height, short.MinValue, short.MaxValue);
                (min, max) = (Math.Min(min, height), Math.Max(max, height));
                if (x - box.Left < 48)
                    mask.Append(wet ? '~' : isBlocked ? '#' : seen.FromScene ? '=' : '.');
            }
        }
        return new(blocked, flagged, water, min, max, mask.ToString().TrimEnd('\n'));
    }

    /// <summary>Up to 12 distinct ground textures on a 6×6 sampling grid over <paramref name="box"/>.</summary>
    private static List<object> SampleGround(McpMapSnapshot snap, CellRect box, TextureLibrary textures)
    {
        var found = new List<object>();
        if (snap.Scene.Pixels is not { } pixels)
            return found;
        var state = snap.State;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var place = pixels.Base.Place;
        int stepX = Math.Max(1, (box.Right - box.Left + 1) / 6), stepY = Math.Max(1, (box.Bottom - box.Top + 1) / 6);
        for (int cy = box.Top; cy <= box.Bottom && found.Count < 12; cy += stepY)
        {
            for (int cx = box.Left; cx <= box.Right && found.Count < 12; cx += stepX)
            {
                var (wx, wy) = state.Places.CellMiddle(cx, cy);
                double gx = wx - place.Left, gy = wy - place.Top;
                string? path = pixels.At(state.Paint, gx, gy) is { Kind: PaintKind.Texture, Paths: [var painted, ..] } ? painted : pixels.PieceTextureAt((int)gx, (int)gy);
                if (path is null || !seen.Add(GameText.PathKey(path)))
                    continue;
                var family = textures.Of(path);
                found.Add(new { cell = Xy((cx, cy)), textureName = family is null ? null : $"{family.Group}/{family.Name}", ddsPath = path });
            }
        }
        return found;
    }

    private async Task<McpToolResult> FocusViewAsync(FocusArgs a)
    {
        bool focused = await target.FocusViewAsync(a.CellX, a.CellY, a.Zoom, a.SelectIds);
        return Json(new { focused, mode = target.Mode, cellX = a.CellX, cellY = a.CellY });
    }

    private async Task<McpToolResult> EditCellsAsync(EditCellsArgs a)
    {
        var places = (await MapAsync()).State.Places;
        ImmutableArray<(int X, int Y)> cells = [.. TargetCells(a, places)
            .SelectMany(c => Symmetry.Cells(a.Symmetry, places, c.X, c.Y, clampInside: true)).Where(c => places.Contains(c.X, c.Y)).Distinct()];
        if (cells.IsEmpty)
            return Fail("Provide rect, circle, or cells inside the map bounds.");
        CellChange change = a.Field == CellField.Height && a.Mode != HeightMode.Set
            ? new(CellField.Height, a.Mode == HeightMode.Lower ? -Math.Abs(a.Value) : Math.Abs(a.Value), Add: true)
            : new(a.Field, a.Value);
        await ApplyAsync($"Edit {cells.Length} {a.Field.ToString().ToLowerInvariant()} cells", s => CellEdits.Set(s, cells, change));
        return Json(new { editedCells = cells.Length, field = a.Field.ToString(), mode = a.Mode.ToString(), value = a.Value });
    }

    private static IEnumerable<(int X, int Y)> TargetCells(EditCellsArgs a, MapGeometry places)
    {
        var rect = a.Rect is { } r ? CellsIn(r.Sorted, places) : [];
        var circle = a.Circle is { } c ? CircleCells(c, places) : [];
        return rect.Concat(circle).Concat((a.Cells ?? []).Select(p => (p.X, p.Y)).Where(p => places.Contains(p.X, p.Y)));
    }

    private static IEnumerable<(int X, int Y)> CircleCells(CellCircle c, MapGeometry places)
    {
        int r = Math.Clamp(c.Radius, 0, 500);
        return CellsIn(new(c.CenterX - r, c.CenterY - r, c.CenterX + r, c.CenterY + r), places)
            .Where(p => (p.X - c.CenterX) * (p.X - c.CenterX) + (p.Y - c.CenterY) * (p.Y - c.CenterY) <= r * r);
    }

    private static IEnumerable<(int X, int Y)> CellsIn(CellRect r, MapGeometry places)
    {
        for (int y = Math.Max(0, r.Top); y <= Math.Min(places.Height - 1, r.Bottom); y++)
        {
            for (int x = Math.Max(0, r.Left); x <= Math.Min(places.Width - 1, r.Right); x++)
                yield return (x, y);
        }
    }

    private async Task<McpToolResult> PaintGroundAsync(PaintGroundArgs a)
    {
        var (ctx, snap) = await ClientAndMapAsync();
        var texture = a.Erase ? null
            : a.TextureName.Equals("Hole", Nocase) || a.TextureName.Equals("Empty", Nocase) ? new Texture(PaintSource.Hole, a.TextureName)
            : ResolveTexture(ctx.Textures, snap.Files, a.TextureName);
        var stroke = await StrokeAsync(a, ctx, snap, a.Erase ? "Erase ground" : $"Paint {texture?.Name}", (tool, _) =>
        {
            (tool.Source, tool.SourceName) = (texture?.Source, texture?.Name ?? "Original");
            (tool.Squares, tool.Fine) = (a.Squares, a.Fine);
        });
        return stroke is null
            ? Fail("Provide points (array of {x,y} cells) or rect ({left,top,right,bottom}) to paint.")
            : Json(new
            {
                painted = !a.Erase, erased = a.Erase, spline = a.Spline, stochastic = a.Stochastic, texture = texture?.Name,
                edgeTexture = stroke.EdgeName, edgeSize = stroke.EdgeSize, cliffStyle = a.CliffStyle.ToString(),
                hardEdge = stroke.HardEdge, waypoints = stroke.Waypoints,
            });
    }

    private async Task<McpToolResult> PaintWaterAsync(PaintWaterArgs a)
    {
        var (ctx, snap) = await ClientAndMapAsync();
        uint tint = WaterTint(a.ColourHex);
        var stroke = await StrokeAsync(a, ctx, snap, a.Erase ? "Erase water" : "Paint water", (tool, s) =>
        {
            var look = WaterEdits.LooksOn(s.State.Paint).FirstOrDefault() ?? s.Scene.Pixels?.Water?.Look ?? tool.Behind?.Look
                ?? (ctx.Textures.Waters is [var first, ..] ? new PaintSource(PaintKind.Water, [first]) : WaterEdits.Flat);
            (tool.Source, tool.SourceName, tool.Blocks) = (tint == 0 ? look : look with { Tint = tint }, "Water", a.Blocks);
        });
        return stroke is null
            ? Fail("Provide points (array of {x,y} cells) or rect ({left,top,right,bottom}) to paint water.")
            : Json(new
            {
                action = a.Erase ? "erased_water" : "painted_water", spline = a.Spline, stochastic = a.Stochastic,
                shoreTexture = stroke.EdgeName, shoreSize = stroke.EdgeSize, cliffStyle = a.CliffStyle.ToString(),
                hardEdge = stroke.HardEdge, waypoints = stroke.Waypoints, blocksCells = a.Blocks,
            });
    }

    private static uint WaterTint(string? hex) =>
        hex?.Trim().TrimStart('#') is { Length: 6 or 8 } digits && uint.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint colour)
            ? (digits.Length == 6 ? 0xC8000000u | colour : colour)
            : 0;

    private sealed record StrokeDone(string? EdgeName, int? EdgeSize, bool HardEdge, int Waypoints);

    /// <summary>Drags a configured <see cref="PaintTool"/> along the stroke; null when the arguments give no cells.</summary>
    private async Task<StrokeDone?> StrokeAsync(IStrokeArgs a, Context ctx, McpMapSnapshot snap, string step, Action<PaintTool, McpMapSnapshot> setUp)
    {
        var edge = a.Erase || string.IsNullOrEmpty(a.EdgeTexture) ? null : ResolveTexture(ctx.Textures, snap.Files, a.EdgeTexture);
        var cells = StrokeCells(a.Points, a.Rect, step: 2);
        if (cells.Count == 0)
            return null;
        var pool = BankPool(ctx.Lib, snap, a.BankPropSeed);
        await target.EditAsync(step, s =>
        {
            var tool = Brush(s, a, edge, pool);
            setUp(tool, s);
            PaintAlong(tool, s.State.Places, cells, a.Spline, a.ClosedSpline);
        });
        return new(edge?.Name, edge is null ? null : Math.Clamp(a.EdgeSize, 1, PaintTool.MaxEdgeSize), a.HardEdge ?? edge is not null, cells.Count);
    }

    private static PaintTool Brush(McpMapSnapshot s, IStrokeArgs a, Texture? edge, MapObject[] pool)
    {
        var pixels = s.Scene.Pixels ?? throw new InvalidOperationException("This map has no paintable ground.");
        bool hard = a.HardEdge ?? edge is not null;
        return new PaintTool(s.Project.Editor)
        {
            Pixels = pixels, Behind = WaterBehind.Of(s.State, pixels, s.Scene.PieceSize), Shape = PaintShape.Brush,
            EdgeSource = edge?.Source, EdgeName = edge?.Name ?? "", EdgeSize = Math.Clamp(a.EdgeSize, 1, PaintTool.MaxEdgeSize),
            EdgeHard = hard, EdgeOrganic = a.OrganicEdge ?? edge is not null, CliffStyle = a.CliffStyle,
            Size = Math.Clamp(a.Size, 1, 50), Soft = !a.Erase && edge is null && hard ? 0 : Math.Clamp(a.Soft, 0, 100), Strength = Math.Clamp(a.Strength, 1, 100),
            Stochastic = a.Stochastic, Erase = a.Erase, Symmetry = a.Symmetry,
            SplineProps = pool.Length > 0, SplinePropSpacing = Math.Clamp(a.BankSpacing, 2, 24), SplinePropPool = () => pool,
        };
    }

    private static Texture ResolveTexture(TextureLibrary textures, GameFiles files, string name)
    {
        var match = textures.Items.FirstOrDefault(t => t.Paths.Any(p => GameText.PathKey(p) == GameText.PathKey(name)) || $"{t.Group}/{t.Name}".Equals(name, Nocase))
            ?? textures.Items.FirstOrDefault(t => t.Name.Equals(name, Nocase))
            ?? textures.Items.FirstOrDefault(t => t.Name.Contains(name, Nocase) || $"{t.Group}/{t.Name}".Contains(name, Nocase));
        if (match is not null)
            return new(new PaintSource(PaintKind.Texture, match.Paths), $"{match.Group}/{match.Name}");
        if (files.FindPicture(name) is null)
            throw new GameFileException($"No ground texture matching '{name}'. Call search_textures or inspect_area first.");
        string key = GameText.PathKey(name);
        return new(new PaintSource(PaintKind.Texture, [key]), Path.GetFileNameWithoutExtension(key));
    }

    private static MapObject[] BankPool(Library lib, McpMapSnapshot snap, string? seed) =>
        string.IsNullOrWhiteSpace(seed) || Best(lib, seed) is not { } item ? [] : [.. Pool(Family(item, lib, snap))];

    private static IEnumerable<LibraryItem> Family(LibraryItem seed, Library lib, McpMapSnapshot snap) =>
        AutoKitFinder.FindScatterFamily(seed, lib, snap.State, snap.Files);

    private static IEnumerable<MapObject> Pool(IEnumerable<LibraryItem> family) => family.Select(i => i.Example).OfType<MapObject>().Distinct();

    /// <summary>The library item named exactly <paramref name="name"/> (and passing <paramref name="also"/>), else the best match.</summary>
    private static LibraryItem? Best(Library lib, string name, LibraryKind? kind = null, Func<LibraryItem, bool>? also = null)
    {
        var found = lib.Find(name, kind);
        return found.FirstOrDefault(i => i.Name.Equals(name, Nocase) && (also is null || also(i))) ?? (found.Count > 0 ? found[0] : null);
    }

    /// <summary>The cells to stroke: the given points, or a zig-zag over the rectangle every <paramref name="step"/> cells.</summary>
    private static List<(int X, int Y)> StrokeCells(CellPoint[]? points, CellBox? rect, int step)
    {
        if (points is { Length: > 0 })
            return [.. points.Select(p => (p.X, p.Y))];
        var cells = new List<(int X, int Y)>();
        if (rect?.Sorted is not { } r)
            return cells;
        bool forward = true;
        for (int y = r.Top; y <= r.Bottom; y += step, forward = !forward)
        {
            for (int k = 0; k * step <= r.Right - r.Left; k++)
                cells.Add((forward ? r.Left + k * step : r.Right - k * step, y));
        }
        return cells;
    }

    private static void PaintAlong(PaintTool tool, MapGeometry places, List<(int X, int Y)> cells, bool spline, bool closed)
    {
        if (!spline || cells.Count < 2)
        {
            Drag(tool, places, cells);
            return;
        }
        tool.Shape = PaintShape.Spline;
        foreach (var at in cells.Select(c => PointAt(places, c)))
        {
            tool.Down(at);
            tool.Up(at);
        }
        tool.CommitSpline(closed: closed);
    }

    private static void Drag(Tool tool, MapGeometry places, List<(int X, int Y)> cells)
    {
        tool.Down(PointAt(places, cells[0]));
        foreach (var cell in cells.Skip(1))
            tool.Move(PointAt(places, cell));
        tool.Up(PointAt(places, cells[^1]));
    }

    private static ToolPoint PointAt(MapGeometry places, (int X, int Y) cell)
    {
        var (x, y) = places.CellMiddle(cell.X, cell.Y);
        return new(x, y, false, false, false, false);
    }

    private sealed record Placing(Library Lib, MapState State, SymmetryMode Symmetry)
    {
        public MapGeometry Places => State.Places;
    }

    private async Task<McpToolResult> PlaceObjectsAsync(PlaceArgs a)
    {
        if (a.Items is not { Length: > 0 } items)
            return Fail("items must be a non-empty array.");
        if (items.Length > 1000)
            return Fail("Place at most 1,000 items per call.");
        var (ctx, snap) = await ClientAndMapAsync();
        var placing = new Placing(ctx.Lib, snap.State, a.Symmetry);
        var placed = items.Select(item => Place(placing, item)).ToArray();
        ImmutableArray<MapThing> things = [.. placed.SelectMany(p => p.Things)];
        ImmutableArray<(int X, int Y)> blocked = [.. placed.SelectMany(p => p.Blocked).Distinct()];
        ImmutableArray<int> ids = [];
        await ApplyAsync($"Place {things.Length} {(things.Length == 1 ? "object" : "objects")}", s =>
        {
            var next = ObjectEdits.Add(s, things, out ids);
            return blocked.IsEmpty ? next : CellEdits.Set(next, blocked, new(CellField.Blocked, 1));
        }, () => ids);
        return Json(new { placedCount = ids.Length, ids });
    }

    private static (MapThing[] Things, (int X, int Y)[] Blocked) Place(Placing p, PlaceItem item) => item.Kind switch
    {
        PlaceKind.Exit => (Exits(p, item), []),
        PlaceKind.Npc or PlaceKind.Monster => AtCells(p, item, clampInside: true, Actor(p, item)),
        PlaceKind.Effect => (AtPixels(p, item, (x, y) => new EffectObject { Name = new(64, item.Name), X = x, Y = y }.FitTo(p.State.Version)), []),
        PlaceKind.Sound => (AtPixels(p, item, Sound(p, item)), []),
        PlaceKind.Scene => AtCells(p, item, clampInside: false, Scene(p, item)),
        PlaceKind.Picture => AtCells(p, item, clampInside: false, Picture(p, item)),
        _ => throw new ArgumentOutOfRangeException(nameof(item)),
    };

    private static MapThing[] Exits(Placing p, PlaceItem item)
    {
        int number = item.ExitNumber ?? ObjectEdits.FreeNumber(p.State, 0);
        return [.. Symmetry.Cells(p.Symmetry, p.Places, item.X, item.Y).Select((c, i) => new Exit(c.X, c.Y, number + i))];
    }

    private static (MapThing[], (int X, int Y)[]) AtCells(Placing p, PlaceItem item, bool clampInside, Func<int, int, MapThing> make)
    {
        var cells = Symmetry.Cells(p.Symmetry, p.Places, item.X, item.Y, clampInside);
        return ([.. cells.Select(c => make(c.X, c.Y))], item.BlockCell ? [.. cells.Where(c => p.Places.Contains(c.X, c.Y))] : []);
    }

    private static MapThing[] AtPixels(Placing p, PlaceItem item, Func<int, int, MapThing> make)
    {
        var (x, y) = item.WorldPixels ? (item.X, item.Y) : p.Places.CellMiddle(item.X, item.Y);
        return [.. Symmetry.WorldPixels(p.Symmetry, p.Places, x, y).Select(w => make((int)Math.Round(w.X), (int)Math.Round(w.Y)))];
    }

    private static Func<int, int, MapThing> Sound(Placing p, PlaceItem item)
    {
        string file = item.Name.IndexOfAny(['/', '\\']) < 0 && Best(p.Lib, item.Name, LibraryKind.Sound)?.Example is SoundObject known ? known.File.Value : item.Name;
        int range = Math.Clamp(item.Range, 32, 10000), volume = Math.Clamp(item.Volume, 1, 100);
        return (x, y) => new SoundObject { File = new(260, file), X = x, Y = y, Range = range, Volume = volume };
    }

    private static Func<int, int, MapThing> Scene(Placing p, PlaceItem item)
    {
        string file = !item.Name.EndsWith(".scene", Nocase) && Best(p.Lib, item.Name, LibraryKind.Scene)?.Example is SceneObject known ? known.File.Value : item.Name;
        return (x, y) => new SceneObject { File = new(260, file), X = x, Y = y };
    }

    private static Func<int, int, MapThing> Actor(Placing p, PlaceItem item)
    {
        bool monster = item.Kind == PlaceKind.Monster;
        var found = Best(p.Lib, item.Name, monster ? LibraryKind.Monster : LibraryKind.Npc)?.Example as ServerSpawn
            ?? (int.TryParse(item.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) ? NewActor(monster, id)
            : throw new GameFileException($"{item.Kind} '{item.Name}' was not found in the client library. Call search_library with kind='{item.Kind}' first."));
        var actor = monster ? Monster(p, item, found) : Npc(item, found);
        return (x, y) => actor with { Name = item.Label ?? found.Name, X = x, Y = y };
    }

    private static ServerSpawn NewActor(bool monster, int id) => monster
        ? new() { Kind = ServerSpawnKind.Generator, Name = $"Monster {id}", TypeOrLook = id, SubTypeOrCount = 10, DirectionOrRest = 30, Width = 6, Height = 6 }
        : new() { Kind = ServerSpawnKind.Npc, Name = $"NPC {id}", TypeOrLook = id, SubTypeOrCount = 2, DirectionOrRest = 1, Width = 1, Height = 1 };

    private static ServerSpawn Monster(Placing p, PlaceItem item, ServerSpawn found) => found with
    {
        Width = Math.Clamp(item.Width ?? found.Width, 1, p.Places.Width), Height = Math.Clamp(item.Height ?? found.Height, 1, p.Places.Height),
        SubTypeOrCount = Math.Max(1, item.MaxCount ?? found.SubTypeOrCount), DirectionOrRest = Math.Max(1, item.RestSeconds ?? found.DirectionOrRest),
    };

    private static ServerSpawn Npc(PlaceItem item, ServerSpawn found) => found with
    {
        DirectionOrRest = Math.Clamp(item.Facing ?? found.DirectionOrRest, 0, 7), SubTypeOrCount = Math.Max(0, item.NpcType ?? found.SubTypeOrCount),
    };

    private static Func<int, int, MapThing> Picture(Placing p, PlaceItem item)
    {
        var template = Best(p.Lib, item.Name, LibraryKind.Picture, i => item.Ani is null || GameText.PathKey(i.Table) == GameText.PathKey(item.Ani))?.Example as CoverObject
            ?? (string.IsNullOrWhiteSpace(item.Ani)
                ? throw new GameFileException($"Picture '{item.Name}' was not found in the client library. Call search_library first or supply 'ani'.")
                : new CoverObject { Ani = new(260, item.Ani), Key = new(128, item.Name), BaseWidth = 1, BaseHeight = 1 });
        template = template with
        {
            OnGround = p.State.Version >= 1006 && (item.OnGround ?? template.OnGround),
            OffsetX = item.OffsetX ?? template.OffsetX, OffsetY = item.OffsetY ?? template.OffsetY,
        };
        return (x, y) => template with { X = x, Y = y };
    }

    private async Task<McpToolResult> ModifyObjectsAsync(ModifyArgs a, CancellationToken stop)
    {
        var snap = await MapAsync();
        var ids = TargetIds(a, snap.State);
        if (ids.IsEmpty && a.Action is not (ObjectAction.SetAmbientLight or ObjectAction.SetGroundTint or ObjectAction.SetLayerTint))
            return Fail("No matching objects found for the given 'ids' or 'inRect'.");
        return a.Action switch
        {
            ObjectAction.SetAmbientLight => await AmbientAsync(a.TintHex ?? "#FFFFFF"),
            ObjectAction.SetTint => await TintAsync(ids, a.TintHex, a.Light),
            ObjectAction.SetGroundTint => await HeaderTintAsync("Ground tint", a.TintHex, a.Light, (s, l) => PictureLooks.SetGroundLook(s, l)),
            ObjectAction.SetLayerTint => await LayerTintAsync(a.LayerIndex ?? -1, a.TintHex, a.Light),
            ObjectAction.Delete => await DeleteAsync(ids),
            ObjectAction.Move => await MoveAsync(ids, a.DeltaX, a.DeltaY),
            ObjectAction.Transform => await TransformAsync(snap, ids, a, stop),
            ObjectAction.MakeScene => await MakeSceneAsync(snap, ids),
            _ => throw new ArgumentOutOfRangeException(nameof(a)),
        };
    }

    private async Task<McpToolResult> AmbientAsync(string hex)
    {
        if (!PropertyPanel.TryParseColorHex(hex, allowAlpha: true, out uint parsed))
            return Fail("Invalid tintHex for SetAmbientLight; expected '#RRGGBB' (e.g. '#5872A8' or '#FFFFFF').");
        uint ambient = 0xFF000000u | (parsed & 0xFFFFFFu);
        await ApplyAsync("Ambient light", s => s with { AmbientLight = ambient });
        return Json(new { ambientLight = $"#{ambient & 0xFFFFFFu:X6}" });
    }

    private async Task<McpToolResult> TintAsync(ImmutableHashSet<int> ids, string? hex, int? lightVal)
    {
        uint? argb = null;
        if (hex is not null)
        {
            if (!PropertyPanel.TryParseColorHex(hex, allowAlpha: true, out uint parsed))
                return Fail("Invalid tintHex for SetTint; expected '#AARRGGBB' or '#RRGGBB' (e.g. '#B4FFFFFF').");
            argb = parsed;
        }
        byte? light = lightVal is null ? null : (byte)Math.Clamp(lightVal.Value, 0, 255);
        if (argb is null && light is null)
            argb = 0xFFFFFFFFu;
        await ApplyAsync($"Tint {ids.Count} pictures", s => PictureLooks.SetPictureLook(s, ids, argb, light), () => ids);
        return Json(new { tinted = ids.Count, tintHex = argb is { } c ? $"#{c:X8}" : null, light });
    }

    private Task<McpToolResult> LayerTintAsync(int layerIndex, string? hex, int? lightVal) =>
        HeaderTintAsync($"Layer {layerIndex} tint", hex, lightVal, (s, look) => layerIndex switch
        {
            >= 0 => PictureLooks.SetSceneLayerLook(s, layerIndex, look),
            -2 => PictureLooks.SetLayerSpritesLook(s, isLying: true, look),
            _ => PictureLooks.SetLayerSpritesLook(s, isLying: false, look),
        });

    private async Task<McpToolResult> HeaderTintAsync(string step, string? hex, int? lightVal, Func<MapState, LookColor, MapState> apply)
    {
        if (!PropertyPanel.TryParseColorHex(hex ?? "#FFFFFFFF", allowAlpha: true, out uint argb))
            return Fail("Invalid tintHex; expected '#AARRGGBB' or '#RRGGBB'.");
        byte light = (byte)Math.Clamp(lightVal ?? 128, 0, 255);
        var look = new LookColor(argb, light);
        await ApplyAsync(step, s => apply(s, look));
        return Json(new { step, tintHex = $"#{argb:X8}", light });
    }

    private async Task<McpToolResult> DeleteAsync(ImmutableHashSet<int> ids)
    {
        await ApplyAsync($"Delete {ids.Count} objects", s => ObjectEdits.Delete(s, ids), () => []);
        return Json(new { deleted = ids.Count });
    }

    private async Task<McpToolResult> MoveAsync(ImmutableHashSet<int> ids, int dx, int dy)
    {
        await ApplyAsync($"Move {ids.Count} objects ({dx},{dy})", s => MoveByCells(s, ids, dx, dy), () => ids);
        return Json(new { moved = ids.Count, deltaX = dx, deltaY = dy });
    }

    private async Task<McpToolResult> TransformAsync(McpMapSnapshot snap, ImmutableHashSet<int> ids, ModifyArgs a, CancellationToken stop)
    {
        var options = new TransformOptions(FlipHorizontal: a.FlipHorizontal, FlipVertical: a.FlipVertical,
            RotateDegrees: Math.Clamp(a.RotateDegrees, -180.0, 180.0), Scale: Math.Clamp(a.Scale, 0.25, 3.0), ScaleFootprint: true);
        if (options.IsIdentity)
            return Fail("Specify flipHorizontal, flipVertical, rotateDegrees, or scale != 1.0.");
        var done = TransformEdits.Apply(snap.State, ids, snap.Files, options, stop);
        await ApplyAsync($"Transform {done.TransformedCount} objects", _ => done.State, () => ids, done.Files);
        return Json(new { transformed = done.TransformedCount, bakedFiles = done.Files.Count });
    }

    private async Task<McpToolResult> MakeSceneAsync(McpMapSnapshot snap, ImmutableHashSet<int> ids)
    {
        var parts = snap.State.Objects.Where(p => ids.Contains(p.Id) && p.Thing is CoverObject or SceneObject).ToArray();
        if (parts.Length == 0)
            return Fail("MakeScene requires at least one standing Picture or Scene object.");
        var (built, anchor) = SceneBuilder.Build(snap.State, parts, path => ReadScene(snap.Files, path), includeArea: true);
        var (scene, ownPath, ownBytes) = SceneBuilder.PackageAsOwn(built, anchor.X, anchor.Y);
        var replaced = parts.Select(p => p.Id).ToHashSet();
        ImmutableArray<int> sceneId = [];
        await ApplyAsync("Compile walkable .scene", s => ObjectEdits.Add(ObjectEdits.Delete(s, replaced), [scene], out sceneId),
            () => sceneId, ImmutableDictionary<string, byte[]>.Empty.Add(ownPath, ownBytes));
        return Json(new { scenePath = ownPath, parts = built.Parts.Count, anchorX = anchor.X, anchorY = anchor.Y, id = sceneId.FirstOrDefault() });
    }

    private static SceneFile? ReadScene(LayeredFiles files, string path)
    {
        try
        {
            return files.ReadScene(path);
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            return null;
        }
    }

    /// <summary>The ids and/or rectangle pick objects (or, without either, a name or kind filter alone does), narrowed by the filters.</summary>
    private static ImmutableHashSet<int> TargetIds(ModifyArgs a, MapState state)
    {
        var box = a.InRect?.Sorted;
        bool picked = a.Ids is { Length: > 0 } || box is not null;
        bool filtered = !string.IsNullOrWhiteSpace(a.NameFilter) || a.KindFilter is not null;
        bool Chosen(Placed p) => picked ? a.Ids?.Contains(p.Id) == true || box is { } b && Inside(b, CellOf(state.Places, p.Thing)) : filtered;
        bool Passes(Placed p) => (a.KindFilter is null || KindOf(p.Thing) == a.KindFilter)
            && (string.IsNullOrWhiteSpace(a.NameFilter) || Label(p.Thing).Contains(a.NameFilter, Nocase));
        return [.. state.Lying.Concat(state.Objects).Concat(state.Exits).Concat(state.PlacedSpawns).Where(p => Chosen(p) && Passes(p)).Select(p => p.Id)];
    }

    private static bool Inside(CellRect r, (int X, int Y) c) => c.X >= r.Left && c.X <= r.Right && c.Y >= r.Top && c.Y <= r.Bottom;

    private static ThingKind? KindOf(MapThing thing) => thing switch
    {
        CoverObject { OnGround: true } => ThingKind.LyingPicture,
        CoverObject => ThingKind.Picture,
        SceneObject => ThingKind.Scene,
        EffectObject => ThingKind.Effect,
        SoundObject => ThingKind.Sound,
        Exit => ThingKind.Exit,
        ServerSpawn { Kind: ServerSpawnKind.Generator } => ThingKind.Monster,
        ServerSpawn => ThingKind.Npc,
        _ => null,
    };

    private static string Label(MapThing thing) => thing switch
    {
        CoverObject c => $"{c.Ani.Value}:{c.Key.Value}",
        SceneObject s => s.File.Value,
        EffectObject e => e.Name.Value,
        SoundObject s => s.File.Value,
        Exit e => e.Number.ToString(CultureInfo.InvariantCulture),
        ServerSpawn sp => $"{sp.Name}:{sp.TypeOrLook}",
        _ => "",
    };

    private static (int X, int Y) CellOf(MapGeometry places, MapThing thing) => thing switch
    {
        CoverObject c => (c.X, c.Y),
        SceneObject s => (s.X, s.Y),
        Exit e => (e.X, e.Y),
        ServerSpawn sp => (sp.X, sp.Y),
        EffectObject e => places.CellAt(e.X, e.Y),
        SoundObject s => places.CellAt(s.X, s.Y),
        _ => (0, 0),
    };

    private static MapState MoveByCells(MapState state, ImmutableHashSet<int> ids, int dx, int dy)
    {
        var (x0, y0) = state.Places.CellMiddle(0, 0);
        var (x1, y1) = state.Places.CellMiddle(dx, dy);
        MapThing Shift(MapThing thing) => thing switch
        {
            CoverObject c => c with { X = c.X + dx, Y = c.Y + dy },
            SceneObject s => s with { X = s.X + dx, Y = s.Y + dy },
            Exit e => e with { X = e.X + dx, Y = e.Y + dy },
            ServerSpawn sp => sp with { X = Math.Max(0, sp.X + dx), Y = Math.Max(0, sp.Y + dy) },
            EffectObject e => e with { X = e.X + x1 - x0, Y = e.Y + y1 - y0 },
            SoundObject s => s with { X = s.X + x1 - x0, Y = s.Y + y1 - y0 },
            _ => thing,
        };
        ImmutableArray<Placed> Moved(ImmutableArray<Placed> placed) => [.. placed.Select(p => ids.Contains(p.Id) ? p with { Thing = Shift(p.Thing) } : p)];
        return state with { Objects = Moved(state.Objects), Lying = Moved(state.Lying), Exits = Moved(state.Exits), PlacedSpawns = Moved(state.PlacedSpawns) };
    }

    private static object DescribePlaced(MapState state, Placed p) => p.Thing switch
    {
        CoverObject c => new
        {
            id = p.Id, kind = c.OnGround ? "LyingPicture" : "Picture", ani = c.Ani.Value, key = c.Key.Value, x = c.X, y = c.Y,
            baseW = c.BaseWidth, baseH = c.BaseHeight, tint = TintText(state.Looks?.TintOf(p.Id, c.OnGround)),
            light = state.Looks?.LightOf(p.Id, c.OnGround) is { } l && l != 128 ? (int?)l : null,
        },
        SceneObject s => new { id = p.Id, kind = "Scene", file = s.File.Value, x = s.X, y = s.Y },
        EffectObject e => new { id = p.Id, kind = "Effect", name = e.Name.Value, cell = Xy(state.Places.CellAt(e.X, e.Y)), worldX = e.X, worldY = e.Y },
        SoundObject s => new
        {
            id = p.Id, kind = "Sound", file = s.File.Value, cell = Xy(state.Places.CellAt(s.X, s.Y)), worldX = s.X, worldY = s.Y, range = s.Range, volume = s.Volume,
        },
        Exit e => new { id = p.Id, kind = "Exit", number = e.Number, x = e.X, y = e.Y },
        ServerSpawn sp => new
        {
            id = p.Id, kind = sp.Kind == ServerSpawnKind.Generator ? "Monster" : sp.Kind.ToString(), name = sp.Name, actorId = sp.TypeOrLook,
            x = sp.X, y = sp.Y, facingOrRest = sp.DirectionOrRest, typeOrCount = sp.SubTypeOrCount, width = sp.Width, height = sp.Height,
        },
        _ => new { id = p.Id, kind = p.Thing.GetType().Name },
    };

    private static string? TintText(uint? tint) => tint is null or 0xFFFFFFFFu ? null : $"#{tint:X8}";

    private static object Xy((int X, int Y) cell) => new { x = cell.X, y = cell.Y };

    private async Task<McpToolResult> BuildAutotileAsync(AutotileArgs a)
    {
        var (ctx, snap) = await ClientAndMapAsync();
        var kit = ctx.Presets.FirstOrDefault(p => p.Kind == PresetKind.Kit && p.Name.Equals(a.SeedOrPreset, Nocase))
            ?? AutoKitFinder.BuildForItem(
                Best(ctx.Lib, a.SeedOrPreset, LibraryKind.Picture) ?? throw new GameFileException($"No preset or library picture matching '{a.SeedOrPreset}'."),
                ctx.Client.Files, snap.Files, ctx.Lib, snap.State);
        kit = AutoKitFinder.EnrichPreset(kit, snap.Files);
        var plans = Plans(a, kit, snap.State.Places).ToList();
        ImmutableArray<MapThing> things = [.. plans.SelectMany(p => p.Things).Distinct()];
        ImmutableArray<(int X, int Y)> blocked = [.. plans.SelectMany(p => p.BlockedCells).Distinct()];
        if (things.IsEmpty && blocked.IsEmpty)
            return Fail("Autotile kit produced no objects for those coordinates.");
        ImmutableArray<int> ids = [];
        await ApplyAsync($"Build {kit.Name} ({a.Shape})", s =>
        {
            var fitted = s.Version >= 1006 ? things : [.. things.Select(t => t is CoverObject { OnGround: true } c ? c with { OnGround = false } : t)];
            var next = fitted.IsEmpty ? s : ObjectEdits.Add(s, fitted, out ids);
            return a.Blocks && !blocked.IsEmpty ? CellEdits.Set(next, blocked, new(CellField.Blocked, 1)) : next;
        }, () => ids);
        return Json(new { kitName = kit.Name, kitSummary = AutoKitFinder.DescribeKit(kit), placedPieces = ids.Length, blockedCells = a.Blocks ? blocked.Length : 0, ids });
    }

    private static IEnumerable<PresetPlan> Plans(AutotileArgs a, Preset kit, MapGeometry places)
    {
        List<(int X, int Y)> points = [.. (a.Points ?? []).Select(p => (p.X, p.Y))];
        if (a.Shape == KitShape.Line && points.Count < 2 && a.Rect?.Sorted is { } r)
            points = [(r.Left, r.Top), (r.Right, r.Bottom)];
        if (a.Shape != KitShape.Room && points.Count < 2)
            throw new ArgumentException($"build_autotile with shape='{a.Shape}' requires at least 2 points in 'points'{(a.Shape == KitShape.Line ? " or 'rect'" : "")}.");
        return a.Shape switch
        {
            KitShape.Room => Symmetry.Areas(a.Symmetry, places, a.Rect?.Sorted ?? throw new ArgumentException("build_autotile with shape='Room' requires 'rect' {left,top,right,bottom}."))
                .Select(area => KitBuilder.BuildRoom(kit, places, area, a.Blocks)),
            KitShape.Line => Symmetry.Lines(a.Symmetry, places, points[0], points[^1]).Select(l => KitBuilder.BuildLine(kit, places, l.From, l.To, a.FlipBend, a.Blocks)),
            KitShape.Path => Symmetry.Paths(a.Symmetry, places, points).Select(path => KitBuilder.BuildPath(kit, places, path, a.Closed, a.Blocks)),
            _ => throw new ArgumentOutOfRangeException(nameof(a)),
        };
    }

    private async Task<McpToolResult> ScatterFoliageAsync(ScatterArgs a)
    {
        var (ctx, snap) = await ClientAndMapAsync();
        var seed = Best(ctx.Lib, a.SeedName) ?? throw new GameFileException($"No library item matching '{a.SeedName}'.");
        var extras = (a.ExtraNames ?? []).Where(n => n.Length > 0).Select(n => Best(ctx.Lib, n)).OfType<LibraryItem>();
        var family = extras.Prepend(seed).SelectMany(item => Family(item, ctx.Lib, snap)).ToList();
        MapObject[] pool = [.. Pool(family)];
        if (pool.Length == 0)
            return Fail($"Item '{a.SeedName}' cannot be scattered.");
        var cells = StrokeCells(a.Points, a.Rect, step: 3);
        if (cells.Count == 0)
            return Fail("Provide 'points' or 'rect' to scatter across.");
        int scattered = 0;
        ImmutableArray<int> ids = [];
        await target.EditAsync($"Scatter {seed.Title} family", s =>
        {
            int before = s.State.Objects.Length;
            var tool = new PlaceTool(s.Project.Editor)
            {
                ScatterSize = Math.Clamp(a.BrushSize, 1, 30), ScatterSpacing = Math.Clamp(a.Spacing, 1, 20), Blocks = a.Blocks, Symmetry = a.Symmetry,
                Rng = a.RandomSeed is { } r ? new Random(r) : Random.Shared,
            };
            tool.LoadScatterPool(pool, replace: true);
            Drag(tool, s.State.Places, cells);
            (scattered, ids) = (Math.Max(0, s.State.Objects.Length - before), [.. s.Project.Editor.Selection]);
        });
        return Json(new { familyVariants = family.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), scatteredCount = scattered, ids });
    }

    private async Task<McpToolResult> AuditMapAsync(AuditArgs a, CancellationToken stop)
    {
        var (ctx, snap) = await ClientAndMapAsync();
        var state = snap.State;
        var findings = await Task.Run(() => MapChecks.Run(state, snap.Project.Original, snap.Files, ctx.Lib, stop, snap.Project.Info), stop);
        var jump = JumpChecker.Analyze(state, snap.Scene.SceneCells,
            Math.Clamp(a.JumpStartX ?? state.Cells.Width / 2, 0, state.Cells.Width - 1), Math.Clamp(a.JumpStartY ?? state.Cells.Height / 2, 0, state.Cells.Height - 1));
        var newFindings = findings.Where(f => !f.WasThere).Take(50)
            .Select(f => new { severity = f.Severity.ToString(), text = f.Text, cell = f.Cell is { } c ? Xy(c) : null, id = f.Id }).ToArray();
        var jumpAudit = new
        {
            startCell = Xy(jump.Start), summary = jump.Summary, walkedCells = jump.WalkedCells.Length, jumpOnlyCells = jump.JumpOnlyCells.Length,
            reachesVoidRim = jump.ReachesVoidRim, leaks = jump.Leaks.Take(25).Select(l => new { from = Xy(l.From), to = Xy(l.To) }).ToArray(),
        };
        return Json(new { checkFindingsCount = findings.Count, newFindings, jumpAudit });
    }

    private async Task<McpToolResult> ManageSpawnsAsync(SpawnArgs a)
    {
        if (a.Action is not (SpawnAction.List or SpawnAction.PortalGraph or SpawnAction.Regions) && !target.AllowEdits)
            return ReadOnly("manage_server_spawns");
        var (ctx, snap) = await ClientAndMapAsync();
        uint mapId = MapIdOf(snap, ctx.Client);
        if (a.Action == SpawnAction.PortalGraph)
            return PortalGraph(a, ctx.Client, snap, mapId);
        if (a.Action == SpawnAction.Regions)
            return RegionsInfo(ctx.Client, snap.State, mapId);
        var changed = ChangedSpawns(a, snap.State, mapId);
        if (changed is { } updated)
            await ApplyAsync($"{a.Action} server spawns", s => s with { Spawns = updated });
        var spawns = changed ?? snap.State.Spawns;
        string exportText = ServerExporter.Format(spawns, mapId, snap.Project.Info.Name, a.Format, snap.State.AmbientLight);
        return Json(new { mapId, spawnCount = spawns.Length, spawns, format = a.Format.ToString(), exportText });
    }

    private static McpToolResult RegionsInfo(OpenClient client, MapState state, uint mapId)
    {
        var ed = state.Regions?.WithMapId(mapId);
        var mapRegions = ed?.Map ?? MapRegionTable.Read(client.Files.Read).ForMap([mapId]);
        var musicRegions = ed?.Music ?? MusicRegionTable.Read(client.Files.Read).ForMap([mapId]);
        return Json(new
        {
            mapId,
            mapRegionCount = mapRegions.Length,
            mapRegions = mapRegions.Select(r => new { r.RegionType, kind = r.KindName, r.X, r.Y, r.Width, r.Height, r.Title, r.SubTitle, r.Data0, row = r.FormatRow() }).ToArray(),
            musicRegionCount = musicRegions.Length,
            musicRegions = musicRegions.Select(m => new { m.Section, m.X, m.Y, m.Width, m.Height, m.TitleMusic, tracks = m.Tracks }).ToArray(),
        });
    }

    private static uint MapIdOf(McpMapSnapshot snap, OpenClient client) =>
        MinimapPlan.MapIdsFor(snap.Project, client.Files) is [not 0 and var id, ..] ? id : snap.Project.Info.Number ?? 1000;

    /// <summary>The spawns after the action, or null when it changes nothing.</summary>
    private static ImmutableArray<ServerSpawn>? ChangedSpawns(SpawnArgs a, MapState state, uint mapId) => a.Action switch
    {
        SpawnAction.Import => ServerImporter.ParseSpawnsForMap(a.ImportText, mapId) is { IsEmpty: false } imported ? Imported(state, imported) : null,
        SpawnAction.Clear => ImmutableArray<ServerSpawn>.Empty,
        SpawnAction.Remove => state.Spawns.RemoveAll(sp => sp.Name.Equals(a.RemoveName, Nocase)) is var left && left.Length != state.Spawns.Length ? left : null,
        SpawnAction.Add => a.Spawns is { } added ? state.Spawns.AddRange(added.Select(NewSpawn)) : null,
        SpawnAction.List or SpawnAction.PortalGraph or SpawnAction.Regions => null,
        _ => throw new ArgumentOutOfRangeException(nameof(a)),
    };

    /// <summary>Adds <paramref name="imported"/>; a passway sits on its exit and replaces the passway with the same exit number.</summary>
    private static ImmutableArray<ServerSpawn> Imported(MapState state, ImmutableArray<ServerSpawn> imported)
    {
        var exits = state.Exits.Select(p => p.Thing).OfType<Exit>().GroupBy(e => e.Number).ToDictionary(g => g.Key, g => g.First());
        var spawns = state.Spawns.ToList();
        foreach (var sp in imported)
        {
            bool passway = sp.Kind == ServerSpawnKind.Passway;
            var placed = passway && exits.TryGetValue(sp.TypeOrLook, out var exit) ? sp with { X = exit.X, Y = exit.Y } : sp;
            if (passway)
                spawns.RemoveAll(old => old.Kind == ServerSpawnKind.Passway && old.TypeOrLook == placed.TypeOrLook);
            spawns.Add(placed);
        }
        return [.. spawns];
    }

    private static ServerSpawn NewSpawn(SpawnItem s)
    {
        bool generator = s.Kind == ServerSpawnKind.Generator;
        return new ServerSpawn
        {
            Kind = s.Kind, Name = s.Name ?? s.Kind.ToString(), EntityId = s.EntityId, X = s.X, Y = s.Y,
            Width = s.Width ?? (generator ? 8 : 1), Height = s.Height ?? (generator ? 8 : 1),
            TypeOrLook = s.TypeOrLook, SubTypeOrCount = s.SubTypeOrCount, DirectionOrRest = s.DirectionOrRest ?? (generator ? 60 : 2),
            TargetMapId = (uint)Math.Max(0, s.TargetMapId), TargetX = s.TargetX, TargetY = s.TargetY,
        }.Sanitize();
    }

    /// <summary>The client's portal links, overridden by imported cq_passway rows and then by this map's passway spawns.</summary>
    private static McpToolResult PortalGraph(SpawnArgs a, OpenClient client, McpMapSnapshot snap, uint mapId)
    {
        var builtIn = ClientPortals.Read(client.Files);
        var links = builtIn.Portals.ToList();
        var overrides = (a.ImportText.Length > 0 ? ServerImporter.ParsePortals(a.ImportText, mapId) : [])
            .Concat(snap.State.Spawns.Where(s => s.Kind == ServerSpawnKind.Passway).Select(s => new PortalLink(mapId, s.TypeOrLook, s.TargetMapId, s.TargetX, s.TargetY, s.Name)));
        foreach (var link in overrides)
        {
            links.RemoveAll(l => l.SourceMapId == link.SourceMapId && l.ExitNumber == link.ExitNumber);
            links.Add(link);
        }
        string? NameOf(uint id) => builtIn.DisplayNames.GetValueOrDefault(id) ?? client.Maps.FirstOrDefault(m => m.Numbers.Contains(id))?.Name;
        object? Target(PortalLink? l) => l is null ? null : new { targetMapId = l.TargetMapId, targetMapName = NameOf(l.TargetMapId), targetX = l.TargetX, targetY = l.TargetY };
        var exitsOnMap = snap.State.Exits.Select(p => p.Thing).OfType<Exit>()
            .Select(e => new { number = e.Number, x = e.X, y = e.Y, linked = Target(links.FirstOrDefault(l => l.SourceMapId == mapId && l.ExitNumber == e.Number)) }).ToArray();
        var portalLinks = links.Take(250).Select(l => new
        {
            sourceMapId = l.SourceMapId, sourceMapName = NameOf(l.SourceMapId), exitNumber = l.ExitNumber,
            targetMapId = l.TargetMapId, targetMapName = NameOf(l.TargetMapId), targetX = l.TargetX, targetY = l.TargetY,
        }).ToArray();
        return Json(new { mapId, mapName = snap.Project.Info.Name, exitsOnMap, portalLinksCount = links.Count, portalLinks });
    }

    private async Task<McpToolResult> SaveOrExportAsync(SaveArgs a, CancellationToken stop)
    {
        var (ctx, snap) = await ClientAndMapAsync();
        var state = snap.State;
        static Func<string, Task> Now(Action<string> write) => path =>
        {
            write(path);
            return Task.CompletedTask;
        };
        string Sql() => ServerExporter.Format(state.Spawns, MapIdOf(snap, ctx.Client), snap.Project.Info.Name, ServerExportFormat.Sql, state.AmbientLight);
        (string? Path, Func<string, Task> Write)[] outputs =
        [
            (a.ProjectPath, path => target.EditAsync($"Saved {Path.GetFileName(path)}", s => s.Project.Save(path))),
            (a.ServerDMapPath, Now(path => Exporter.ToServer(snap.Project, state, path))),
            (a.SqlPath, Now(path => UserFiles.SaveAtomic(path, Encoding.UTF8.GetBytes(Sql())))),
            (a.MinimapDdsPath, Now(path => UserFiles.SaveAtomic(path, MinimapMaker.MakeDds(snap.Scene, state.Paint, snap.Files, maxSide: 256)))),
            (a.PngPath, async path => UserFiles.SaveAtomic(path, await RenderAsync(snap, 1600, 1000, null, MapLayers.Pictures | MapLayers.Water, null, 1200, stop))),
        ];
        var written = new List<string>();
        foreach (var (path, write) in outputs)
        {
            if (string.IsNullOrEmpty(path))
                continue;
            await write(path);
            written.Add(Path.GetFullPath(path));
        }
        return written.Count == 0
            ? Fail("Provide at least one output path (projectPath, serverDMapPath, sqlPath, minimapDdsPath, or pngPath).")
            : Json(new { savedFiles = written });
    }

    private static object Summary(McpMapSnapshot snap)
    {
        var (st, info, editor) = (snap.State, snap.Project.Info, snap.Project.Editor);
        return new
        {
            name = info.Name, mapId = info.Number, projectPath = snap.Project.Path, width = st.Cells.Width, height = st.Cells.Height, version = st.Version,
            pieceSize = info.PieceSize, standingObjects = st.Objects.Length, lyingObjects = st.Lying.Length, exits = st.Exits.Length, serverSpawns = st.Spawns.Length,
            hasPaintedGround = st.Paint is not null, hasPaintedWater = st.Paint?.Water is not null, ambientLight = $"#{st.AmbientLight & 0xFFFFFFu:X6}",
            unsaved = editor.Unsaved, undoStep = editor.UndoName,
        };
    }
}
