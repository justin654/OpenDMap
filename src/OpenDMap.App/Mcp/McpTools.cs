using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>JSON Schema definitions for OpenDMap's 18 MCP tools.</summary>
internal static class McpToolCatalog
{
    public static readonly IReadOnlyList<McpToolDefinition> All =
    [
        new("get_status",
            "Returns active MCP execution mode ('live_window' or 'headless'), open Conquer client path & format capabilities, open map dimensions/object counts, and active edit/export permissions.",
            Obj()),

        new("list_maps",
            "Searches or lists maps registered in the open Conquer client (GameMap.dat / GameMap.json / map/map).",
            Obj(
                ("clientFolder", Str("Optional Conquer client folder path (containing Conquer.exe) to open first.")),
                ("query", Str("Optional substring or numeric MapId filter (e.g. '1002', 'arena', 'twin').")),
                ("limit", Int("Maximum results to return (1..200, default 50).")))),

        new("open_map",
            "Opens a client map by MapId or name, opens an existing .odmap project file, or creates a brand-new map.",
            Obj(
                ("clientFolder", Str("Optional Conquer client folder path to open if none is open yet.")),
                ("mapNameOrId", Str("Existing client map name or numeric MapId (e.g. '1002' or 'arena').")),
                ("projectPath", Str("Path to an existing .odmap project file to open.")),
                ("createNew", new JsonObject
                {
                    ["type"] = "object",
                    ["description"] = "Create a new map instead of opening an existing one.",
                    ["properties"] = new JsonObject
                    {
                        ["name"] = Str("New map file stem (e.g. 'jade_arena')."),
                        ["mapId"] = Int("New numeric MapId (e.g. 9500)."),
                        ["width"] = Int("Width in isometric cells (8..2028, e.g. 80)."),
                        ["height"] = Int("Height in isometric cells (8..2028, e.g. 80)."),
                        ["groundOf"] = Str("Optional existing map name/MapId whose ground (and dimensions) to start from; omit for a blank custom width × height canvas."),
                    },
                }),
                ("discardUnsaved", Bool("Discard unsaved edits on the currently open map if true (default false)."))),
            IsWriteTool: true),

        new("search_library",
            "Searches placeable assets in the client (Picture sprites, walkable Scenes, 3D .c3 Effects, .wav Sounds, 3D NPCs, and 3D Monsters) with exact table/ID, key, usage count, and bounds.",
            Obj(
                ("query", Str("Search keywords (e.g. 'tree', 'wall', 'storekeeper', 'pharmacist', 'pheasant', 'guard'). Empty lists top used assets.")),
                ("kind", EnumStr("Optional asset kind filter.", "Picture", "Scene", "Effect", "Sound", "Npc", "Monster")),
                ("onlyInMap", Bool("If true, restrict to assets already placed on the open map.")),
                ("limit", Int("Maximum items to return (1..150, default 40).")))),

        new("search_textures",
            "Searches paintable ground textures in the open Conquer client for use with paint_ground.",
            Obj(
                ("query", Str("Search keywords (e.g. 'grass', 'stone', 'sand', 'tile').")),
                ("limit", Int("Maximum textures to return (1..100, default 30).")))),

        new("render_preview",
            "Renders either the entire map or a zoomed cell region to an inline PNG image so you can visually inspect terrain, water, wall joints, props, 3D effects, and 16-cell jump leaks.",
            Obj(
                ("centerX", Int("Optional cell X to center the camera on (omit for whole-map overview).")),
                ("centerY", Int("Optional cell Y to center the camera on (omit for whole-map overview).")),
                ("zoom", Num("Camera zoom when centerX/centerY are set (0.15..4.0, default 0.85).")),
                ("width", Int("Output PNG width in pixels (256..2048, default 1024).")),
                ("height", Int("Output PNG height in pixels (256..2048, default 640).")),
                ("overlays", ArrStr("Optional diagnostic overlays: Blocked, Heights, GroundTypes, Exits, Effects, Sounds, Grid.")),
                ("hideMarkers", Bool("If true, hides Exit and Server Spawn marker labels for a cleaner map render.")),
                ("timeMs", Int("Optional animation timestamp in milliseconds for 3D .c3 effects and animated sprites (default 1200).")),
                ("jumpStartX", Int("Optional cell X from which to compute and draw the Conquer 16-cell walk/jump reachability overlay.")),
                ("jumpStartY", Int("Optional cell Y for the 16-cell jump reachability overlay.")))),

        new("inspect_area",
            "Reads cell states (blocked, height, groundType, ASCII walkability grid) and all placed objects, exits, and server spawns inside a cell rectangle.",
            WithReq(Obj(
                ("left", Int("Left cell X (inclusive).")),
                ("top", Int("Top cell Y (inclusive).")),
                ("right", Int("Right cell X (inclusive).")),
                ("bottom", Int("Bottom cell Y (inclusive)."))), "left", "top", "right", "bottom")),

        new("focus_view",
            "Pans and zooms the live OpenDMap editor viewport to a specific cell and optionally selects object IDs to highlight them for the user.",
            WithReq(Obj(
                ("cellX", Int("Target cell X.")),
                ("cellY", Int("Target cell Y.")),
                ("zoom", Num("Optional zoom level (0.1..4.0).")),
                ("selectIds", ArrInt("Optional placed object IDs to select."))), "cellX", "cellY")),

        new("edit_cells",
            "Modifies Blocked (0 or 1), Height (-32768..32767), or GroundType (0..65535) cells across a rectangle, circle, line, or explicit cell list.",
            WithReq(Obj(
                ("field", EnumStr("Cell property to edit.", "Blocked", "Height", "GroundType")),
                ("mode", EnumStr("How to apply value ('Set' for all fields, or 'Raise'/'Lower' for Height).", "Set", "Raise", "Lower")),
                ("value", Int("Value to set or delta to raise/lower (e.g. 1 to block, 0 to unblock).")),
                ("rect", RectSchema("Optional cell rectangle { left, top, right, bottom }.")),
                ("circle", new JsonObject
                {
                    ["type"] = "object",
                    ["description"] = "Optional circular cell region { centerX, centerY, radius }.",
                    ["properties"] = new JsonObject { ["centerX"] = Int("Center X"), ["centerY"] = Int("Center Y"), ["radius"] = Int("Radius in cells") },
                }),
                ("cells", PointsSchema("Optional explicit array of { x, y } cells.")),
                ("symmetry", SymmetrySchema())), "field", "value"),
            IsWriteTool: true),

        new("paint_ground",
            "Paints or soft-erases a ground texture (or 'Hole' for sky reveal) along a cell polyline path or rectangle, with an optional outer border/rim material.",
            Obj(
                ("textureName", Str("Texture name from search_textures (or 'Hole' to cut empty sky reveal; ignored when erase=true).")),
                ("points", PointsSchema("Polyline of { x, y } cell coordinates to stroke along.")),
                ("rect", RectSchema("Alternative cell rectangle { left, top, right, bottom } to paint across.")),
                ("size", Int("Brush diameter in cells (1..50, default 5).")),
                ("soft", Int("Soft edge feathering percent (0..100, default 55). When edgeTexture is set, blends inner material into the rim.")),
                ("strength", Int("Opacity/strength percent (1..100, default 100).")),
                ("squares", Bool("Snap to crisp 16px ground squares without feathering (default false).")),
                ("fine", Bool("On blended .pux grounds, paint pixels so soft and strength apply, instead of whole cell corners (default true).")),
                ("edgeTexture", Str("Optional outer border/rim texture name or sampled .dds path (e.g. 'canyon/canyon 01', 'desert/sand 10000') so islands/paths have a solid material rim instead of fading out.")),
                ("edgeSize", Int("Outer border/rim thickness in cells around the brush (1..15, default 2).")),
                ("cliffStyle", EnumStr("2.5D vertical world-cliff silhouette and rock relief shader over empty sky (default 'Rocky').", "Rocky", "Spire", "Mesa", "Podium", "Flat")),
                ("hardEdge", Bool("Crisp non-faded outer cliff against empty sky while blending naturally into existing land (default true when edgeTexture is set).")),
                ("organicEdge", Bool("World-space rocky/natural coastline irregularity so edges don't look like geometric ovals (default true when edgeTexture is set).")),
                ("spline", Bool("If true, fits a smooth centripetal Catmull-Rom curve through 'points' for natural winding roads or mountain trails (default false).")),
                ("closedSpline", Bool("If true with spline=true, closes the curve into a smooth continuous loop (default false).")),
                ("bankPropSeed", Str("Optional library prop seed name (e.g. 'tree12', 'flower39', 'nin-rock54') to scatter along both left and right road shoulders.")),
                ("bankSpacing", Int("Cell spacing between roadside props when bankPropSeed is set (2..24, default 4).")),
                ("erase", Bool("If true, soft-erases painted ground back to the original ground.")),
                ("symmetry", SymmetrySchema())),
            IsWriteTool: true),

        new("paint_water",
            "Paints or soft-erases animated water (with optional hard shoreline & solid bank material, automatic walkable-cell blocking, and sky background) along a cell path or rectangle.",
            Obj(
                ("points", PointsSchema("Polyline of { x, y } cell coordinates to stroke water along.")),
                ("rect", RectSchema("Alternative cell rectangle { left, top, right, bottom } to fill with water.")),
                ("size", Int("Brush diameter in cells (1..50, default 5).")),
                ("soft", Int("Shoreline softness percent (0..100, default 65; tightened automatically when edgeTexture + hardEdge are active).")),
                ("strength", Int("Water strength percent (1..100, default 100).")),
                ("blocks", Bool("Automatically block cells under deep water (default true).")),
                ("colourHex", Str("Optional custom water tint hex '#RRGGBB' or '#AARRGGBB'.")),
                ("edgeTexture", Str("Optional shoreline bank/riverbed texture name or sampled .dds path (e.g. 'island/lake 00', 'desert/sand 10000') painted around and under shallow water.")),
                ("edgeSize", Int("Shoreline bank thickness in cells outside the water (1..15, default 2).")),
                ("cliffStyle", EnumStr("2.5D vertical world-cliff silhouette if water bank meets empty sky (default 'Rocky').", "Rocky", "Spire", "Mesa", "Podium", "Flat")),
                ("hardEdge", Bool("Crisp outer bank against empty sky while blending softly into surrounding land (default true when edgeTexture is set).")),
                ("organicEdge", Bool("Natural coastline coves/ripples instead of a geometric oval (default true when edgeTexture is set).")),
                ("spline", Bool("If true, fits a smooth centripetal Catmull-Rom curve through 'points' for natural winding rivers or creeks (default false).")),
                ("closedSpline", Bool("If true with spline=true, closes the curve into a smooth continuous moat or ring lake (default false).")),
                ("bankPropSeed", Str("Optional library prop seed name (e.g. 'tree12', 'flower39', 'nin-rock54') to scatter along both riverbanks.")),
                ("bankSpacing", Int("Cell spacing between riverbank props when bankPropSeed is set (2..24, default 4).")),
                ("erase", Bool("If true, soft-erases painted water back to dry land.")),
                ("symmetry", SymmetrySchema())),
            IsWriteTool: true),

        new("place_objects",
            "Places one or more Picture sprites, walkable Scenes, 3D Effects, spatial Sounds, Exits, or 3D test NPCs & Monsters (synced to .odmap ServerSpawns / cq_npc / cq_generator SQL without polluting .DMap) onto the map.",
            WithReq(Obj(
                ("items", new JsonObject
                {
                    ["type"] = "array",
                    ["description"] = "Objects to place (max 1000 per call).",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["kind"] = EnumStr("Asset kind.", "Picture", "Scene", "Effect", "Sound", "Exit", "Npc", "Monster"),
                            ["name"] = Str("Key/name or numeric NPC/Monster ID (e.g. 'tree12', 'Storekeeper', 'Pharmacist', 'Pheasant', 'Guard')."),
                            ["label"] = Str("Optional custom in-game display name for Npc/Monster (e.g. 'Market Alchemist' while using 'Pharmacist' mesh)."),
                            ["ani"] = Str("Optional .ani/.json table for Picture (auto-resolved from library if omitted)."),
                            ["x"] = Int("Cell X (or optional world pixel X if worldPixels=true for Effect/Sound)."),
                            ["y"] = Int("Cell Y (or optional world pixel Y if worldPixels=true for Effect/Sound)."),
                            ["worldPixels"] = Bool("If true for Effect/Sound, x and y are world pixels instead of cell coordinates."),
                            ["onGround"] = Bool("For Picture on format 1006+: place flat on Lying layer below players."),
                            ["offsetX"] = Int("Optional custom sprite OffsetX in pixels (uses library/sprite default if omitted)."),
                            ["offsetY"] = Int("Optional custom sprite OffsetY in pixels (uses library/sprite default if omitted)."),
                            ["facing"] = Int("For Npc: 8-way Conquer compass facing direction 0..7 (default 1)."),
                            ["npcType"] = Int("For Npc: cq_npc type column (default 2 = Shopkeeper/Talker)."),
                            ["width"] = Int("For Monster: cq_generator spawn box width CX in cells (default 6)."),
                            ["height"] = Int("For Monster: cq_generator spawn box height CY in cells (default 6)."),
                            ["maxCount"] = Int("For Monster: max_per_gen count (default 10)."),
                            ["restSeconds"] = Int("For Monster: respawn rest_secs (default 30)."),
                            ["range"] = Int("For Sound: audible hearing radius in world pixels (default 1200)."),
                            ["volume"] = Int("For Sound: volume 1..100 (default 85)."),
                            ["exitNumber"] = Int("For Exit: portal passway index."),
                            ["blockCell"] = Bool("If true, also marks the anchor cell (x, y) as blocked."),
                        },
                        ["required"] = new JsonArray("kind", "x", "y"),
                    },
                }),
                ("symmetry", SymmetrySchema())), "items"),
            IsWriteTool: true),

        new("modify_objects",
            "Moves, deletes, transforms (flipHorizontal, flipVertical, rotateDegrees, scale — rotates 8-way facing on 3D NPCs), sets .OtherData per-sprite ARGB tint/opacity (SetTint), sets map-wide cq_map ambient lighting (SetAmbientLight), or compiles selected objects into a walkable .scene.",
            WithReq(Obj(
                ("action", EnumStr("Operation to perform.", "Delete", "Move", "Transform", "MakeScene", "SetTint", "SetAmbientLight")),
                ("ids", ArrInt("Explicit placed object IDs (from inspect_area or place_objects). Note: IDs renumber when reopening a .odmap/.DMap file.")),
                ("inRect", RectSchema("Alternative cell rectangle selecting matching objects inside { left, top, right, bottom }.")),
                ("nameFilter", Str("Optional case-insensitive substring filter on object key/file/effect/NPC name (e.g. 'Storekeeper', 'c-city20', 'tree'). Can be used alone or combined with ids/inRect.")),
                ("kindFilter", EnumStr("Optional object kind filter (can be used alone or combined with ids/inRect).", "Picture", "LyingPicture", "Scene", "Effect", "Sound", "Exit", "Npc", "Monster")),
                ("deltaX", Int("Cell X offset for Move.")),
                ("deltaY", Int("Cell Y offset for Move.")),
                ("flipHorizontal", Bool("For Transform: mirror horizontally (bakes deduplicated odm-* client sprite).")),
                ("flipVertical", Bool("For Transform: mirror vertically.")),
                ("rotateDegrees", Num("For Transform: rotation angle in degrees (-180..180).")),
                ("scale", Num("For Transform: scale factor (0.25..3.0, default 1.0).")),
                ("tintHex", Str("For SetTint ('#AARRGGBB' or '#RRGGBB', e.g. '#B4FFFFFF' for 70% alpha or '#FFFFFFFF' to clear) or SetAmbientLight ('#RRGGBB', e.g. '#5872A8' Moonlight Night or '#FFFFFF' Daylight)."))), "action"),
            IsWriteTool: true),

        new("build_autotile",
            "Assembles a pixel-stitched wall, fence, balustrade, hedgerow, or floor kit from a saved preset or any library picture seed (e.g. 'ct057', 'wall11a') and builds a Line, polygon Path, or closed Room.",
            WithReq(Obj(
                ("seedOrPreset", Str("Saved preset name or any library Picture key (e.g. 'ct057', 'altar04', 'wall11a').")),
                ("shape", EnumStr("Autotile construction shape.", "Line", "Path", "Room")),
                ("rect", RectSchema("For Room (or Line from top-left to bottom-right): { left, top, right, bottom }.")),
                ("points", PointsSchema("For Line (2 points) or Path (2+ corner points): array of { x, y } cells.")),
                ("closed", Bool("For Path: connect last point back to first point (default false).")),
                ("flipBend", Bool("For Line L-corners: flip which way the corner bends.")),
                ("blocks", Bool("Automatically block wall perimeter cells (default true).")),
                ("symmetry", SymmetrySchema())), "seedOrPreset", "shape"),
            IsWriteTool: true),

        new("scatter_foliage",
            "Auto-loads a clean sibling family of variants around a seed prop (filtering out sliced cliff fragments and pure shadows) and scatters them organically across a path or rectangle, skipping blocked and flooded cells.",
            WithReq(Obj(
                ("seedName", Str("Seed library item name (e.g. 'tree12', 'flower39', 'nin-rock54').")),
                ("extraNames", ArrStr("Optional extra library item names to mix into the scatter pool (e.g. mixing bushes with flowers).")),
                ("points", PointsSchema("Polyline of { x, y } cells to brush along.")),
                ("rect", RectSchema("Alternative cell rectangle { left, top, right, bottom } to scatter across.")),
                ("brushSize", Int("Scatter brush diameter in cells (1..30, default 6).")),
                ("spacing", Int("Minimum Euclidean cell spacing between props (1..20, default 4).")),
                ("blocks", Bool("Block anchor cells under scattered trunks/rocks (default false).")),
                ("randomSeed", Int("Optional deterministic integer RNG seed.")),
                ("symmetry", SymmetrySchema())), "seedName"),
            IsWriteTool: true),

        new("audit_map",
            "Runs MapChecks (missing files, format compatibility, elevation glitches) and Conquer's 16-cell JumpChecker from a start cell to detect unintended wall jump-leaks.",
            Obj(
                ("jumpStartX", Int("Optional walkable start cell X for 16-cell jump reachability & leak analysis (defaults to map center).")),
                ("jumpStartY", Int("Optional walkable start cell Y for 16-cell jump analysis.")))),

        new("manage_server_spawns",
            "Lists, adds, removes, clears, imports (from MySQL cq_npc / cq_generator / cq_passway SQL, CSV, or JSON), or inspects portal graph links for server-side NPCs, Monster Generators, Portal Passways, and Revive points.",
            WithReq(Obj(
                ("action", EnumStr("Operation to run ('List' and 'PortalGraph' are read-only; Add/Remove/Clear/Import require edit permission).", "List", "Add", "Remove", "Clear", "Import", "PortalGraph")),
                ("format", EnumStr("Export output text format to include in the response.", "Sql", "Json", "Csv")),
                ("removeName", Str("For Remove: spawn name to remove.")),
                ("importText", Str("For Import or PortalGraph: raw MySQL INSERT INTO cq_passway / cq_npc / cq_generator SQL, CSV, or JSON text.")),
                ("spawns", new JsonObject
                {
                    ["type"] = "array",
                    ["description"] = "For Add: server spawns to add.",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["kind"] = EnumStr("Spawn kind.", "Npc", "Generator", "Passway", "Revive"),
                            ["name"] = Str("Descriptive label (e.g. 'Arena Guard', 'Bandit Zone')."),
                            ["entityId"] = Int("Optional explicit database row ID (0 = auto)."),
                            ["x"] = Int("Cell X."),
                            ["y"] = Int("Cell Y."),
                            ["width"] = Int("For Generator: spawn rectangle width CX in cells (default 8)."),
                            ["height"] = Int("For Generator: spawn rectangle height CY in cells (default 8)."),
                            ["typeOrLook"] = Int("NPC lookface, Monster cq_monstertype ID, or Exit portal index."),
                            ["subTypeOrCount"] = Int("NPC type (e.g. 2) or max monsters in zone."),
                            ["directionOrRest"] = Int("NPC facing (0..7) or generator respawn seconds."),
                            ["targetMapId"] = Int("For Passway/Revive: destination MapId."),
                            ["targetX"] = Int("For Passway/Revive: destination cell X."),
                            ["targetY"] = Int("For Passway/Revive: destination cell Y."),
                        },
                        ["required"] = new JsonArray("kind", "name", "x", "y"),
                    },
                })), "action")),

        new("save_or_export",
            "Atomically saves the .odmap project file, exports a standalone server .DMap, writes server spawn .sql, or exports an in-game .dds minimap radar (requires 'Allow disk exports' permission; never modifies Conquer.exe client files directly).",
            Obj(
                ("projectPath", Str("Optional destination path to save the .odmap project file.")),
                ("serverDMapPath", Str("Optional destination path to write the standalone server .DMap file.")),
                ("sqlPath", Str("Optional destination path to write MySQL server spawns (.sql).")),
                ("minimapDdsPath", Str("Optional destination path to write the DXT1 .dds minimap radar texture.")),
                ("pngPath", Str("Optional destination path to write a rendered whole-map PNG overview."))),
            IsWriteTool: true,
            RequiresExport: true),
    ];

    public static McpToolDefinition? Find(string name) =>
        All.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static JsonObject Obj(params (string Name, JsonObject Schema)[] props)
    {
        var p = new JsonObject();
        foreach (var (name, schema) in props)
            p[name] = schema;
        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = p,
        };
    }

    private static JsonObject WithReq(JsonObject baseObj, params string[] names)
    {
        var arr = new JsonArray();
        foreach (string n in names) arr.Add(n);
        baseObj["required"] = arr;
        return baseObj;
    }

    private static JsonObject Str(string desc) => new() { ["type"] = "string", ["description"] = desc };
    private static JsonObject Int(string desc) => new() { ["type"] = "integer", ["description"] = desc };
    private static JsonObject Num(string desc) => new() { ["type"] = "number", ["description"] = desc };
    private static JsonObject Bool(string desc) => new() { ["type"] = "boolean", ["description"] = desc };

    private static JsonObject EnumStr(string desc, params string[] values)
    {
        var arr = new JsonArray();
        foreach (string v in values) arr.Add(v);
        return new() { ["type"] = "string", ["description"] = desc, ["enum"] = arr };
    }

    private static JsonObject ArrStr(string desc) =>
        new() { ["type"] = "array", ["description"] = desc, ["items"] = new JsonObject { ["type"] = "string" } };

    private static JsonObject ArrInt(string desc) =>
        new() { ["type"] = "array", ["description"] = desc, ["items"] = new JsonObject { ["type"] = "integer" } };

    private static JsonObject RectSchema(string desc) => new()
    {
        ["type"] = "object",
        ["description"] = desc,
        ["properties"] = new JsonObject
        {
            ["left"] = Int("Left cell X"),
            ["top"] = Int("Top cell Y"),
            ["right"] = Int("Right cell X"),
            ["bottom"] = Int("Bottom cell Y"),
        },
        ["required"] = new JsonArray("left", "top", "right", "bottom"),
    };

    private static JsonObject PointsSchema(string desc) => new()
    {
        ["type"] = "array",
        ["description"] = desc,
        ["items"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject { ["x"] = Int("Cell X"), ["y"] = Int("Cell Y") },
            ["required"] = new JsonArray("x", "y"),
        },
    };

    private static JsonObject SymmetrySchema() =>
        EnumStr("Optional live symmetry mirror mode.", "Off", "MirrorX", "MirrorY", "FourWay", "Rotational");
}

/// <summary>Executes OpenDMap's 18 MCP tools against any <see cref="IMcpTarget"/>.</summary>
internal sealed class McpToolExecutor(IMcpTarget target) : IMcpExecutor
{
    public IReadOnlyList<McpToolDefinition> Tools => McpToolCatalog.All;

    public async Task<McpToolResult> CallToolAsync(string name, JsonObject args, CancellationToken stop)
    {
        var def = McpToolCatalog.Find(name);
        if (def is null)
            return McpToolResult.Fail($"Unknown tool '{name}'. Call tools/list for available tools.");

        bool mutatingSpawn = name.Equals("manage_server_spawns", StringComparison.OrdinalIgnoreCase)
            && GetStr(args, "action") is { } actName
            && !actName.Equals("List", StringComparison.OrdinalIgnoreCase)
            && !actName.Equals("PortalGraph", StringComparison.OrdinalIgnoreCase);

        if ((def.IsWriteTool || mutatingSpawn) && !target.AllowEdits)
            return McpToolResult.Fail(
                $"Tool '{name}' is blocked because OpenDMap MCP is in Read-Only mode. Enable 'Allow map edits' in Tools → MCP server… (Ctrl+Alt+M).");

        if (def.RequiresExport && !target.AllowExports)
            return McpToolResult.Fail(
                $"Tool '{name}' is blocked because 'Allow saving / exporting files to disk' is disabled in Tools → MCP server… (Ctrl+Alt+M).");

        return def.Name switch
        {
            "get_status" => await GetStatusAsync(stop),
            "list_maps" => await ListMapsAsync(args, stop),
            "open_map" => await OpenMapAsync(args, stop),
            "search_library" => await SearchLibraryAsync(args, stop),
            "search_textures" => await SearchTexturesAsync(args, stop),
            "render_preview" => await RenderPreviewAsync(args, stop),
            "inspect_area" => await InspectAreaAsync(args, stop),
            "focus_view" => await FocusViewAsync(args, stop),
            "edit_cells" => await EditCellsAsync(args, stop),
            "paint_ground" => await PaintGroundAsync(args, stop),
            "paint_water" => await PaintWaterAsync(args, stop),
            "place_objects" => await PlaceObjectsAsync(args, stop),
            "modify_objects" => await ModifyObjectsAsync(args, stop),
            "build_autotile" => await BuildAutotileAsync(args, stop),
            "scatter_foliage" => await ScatterFoliageAsync(args, stop),
            "audit_map" => await AuditMapAsync(args, stop),
            "manage_server_spawns" => await ManageServerSpawnsAsync(args, stop),
            "save_or_export" => await SaveOrExportAsync(args, stop),
            _ => McpToolResult.Fail($"Unhandled tool '{name}'."),
        };
    }

    private async Task<McpToolResult> GetStatusAsync(CancellationToken stop)
    {
        var (client, lib, _, presets) = await target.GetClientContextAsync(stop);
        var snap = await target.GetMapAsync(stop);
        return McpToolResult.Json(new
        {
            mode = target.Mode,
            permissions = new { allowEdits = target.AllowEdits, allowExports = target.AllowExports },
            client = client is null ? null : new
            {
                root = client.Files.Root,
                mapCount = client.Maps.Count,
                newestMapVersion = lib?.Facts.NewestVersion,
                sortsLying = lib?.Facts.SortsLying,
                presetCount = presets.Count,
            },
            openMap = snap is null ? null : SummarizeMap(snap),
        });
    }

    private async Task<McpToolResult> ListMapsAsync(JsonObject args, CancellationToken stop)
    {
        if (GetStr(args, "clientFolder") is { Length: > 0 } folder)
            await target.OpenClientFolderAsync(folder, stop);

        var (client, _, _, _) = await target.GetClientContextAsync(stop);
        if (client is null)
            return McpToolResult.Fail("No Conquer client folder is open. Pass clientFolder to list_maps or open_map.");

        string query = GetStr(args, "query") ?? "";
        int limit = Math.Clamp(GetInt(args, "limit") ?? 50, 1, 200);
        var matches = client.Maps
            .Where(m => query.Length == 0
                || m.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || m.Numbers.Any(n => n.ToString().Contains(query, StringComparison.OrdinalIgnoreCase))
                || m.File.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(limit)
            .Select(m => new { name = m.Name, mapIds = m.Numbers, file = m.File, pieceSize = m.PieceSize })
            .ToArray();

        return McpToolResult.Json(new { totalClientMaps = client.Maps.Count, returned = matches.Length, maps = matches });
    }

    private async Task<McpToolResult> OpenMapAsync(JsonObject args, CancellationToken stop)
    {
        if (GetStr(args, "clientFolder") is { Length: > 0 } folder)
            await target.OpenClientFolderAsync(folder, stop);

        var (client, lib, _, _) = await target.GetClientContextAsync(stop);
        if (client is null)
            return McpToolResult.Fail("No Conquer client folder is open. Pass clientFolder (the folder with Conquer.exe).");

        NewMap? createNew = null;
        if (args["createNew"] is JsonObject cn)
        {
            string newName = GetStr(cn, "name") ?? "custom_map";
            uint mapId = (uint)Math.Max(1, GetInt(cn, "mapId") ?? 9500);
            int w = Math.Clamp(GetInt(cn, "width") ?? 80, 8, 2028);
            int h = Math.Clamp(GetInt(cn, "height") ?? 80, 8, 2028);
            string? groundOfFile = null;
            int pieceSize = 256;
            if (GetStr(cn, "groundOf") is { Length: > 0 } gof)
            {
                var srcItem = HeadlessMcpTarget.ResolveClientMap(client, gof);
                groundOfFile = srcItem.File;
                pieceSize = srcItem.PieceSize;
            }
            int ver = lib?.Facts.NewestVersion ?? 1006;
            createNew = new NewMap(newName, mapId, w, h, pieceSize, groundOfFile, ver);
        }

        var snap = await target.OpenOrCreateMapAsync(
            GetStr(args, "mapNameOrId"),
            GetStr(args, "projectPath"),
            createNew,
            GetBool(args, "discardUnsaved") ?? false,
            stop);

        return McpToolResult.Json(SummarizeMap(snap));
    }

    private async Task<McpToolResult> SearchLibraryAsync(JsonObject args, CancellationToken stop)
    {
        var (client, lib, _, _) = await target.GetClientContextAsync(stop);
        if (client is null || lib is null)
            return McpToolResult.Fail("No Conquer client folder is open.");

        string query = GetStr(args, "query") ?? "";
        LibraryKind? kind = TryEnum<LibraryKind>(GetStr(args, "kind"));
        bool onlyInMap = GetBool(args, "onlyInMap") ?? false;
        int limit = Math.Clamp(GetInt(args, "limit") ?? 40, 1, 150);

        var snap = onlyInMap ? await target.GetMapAsync(stop) : null;
        if (onlyInMap && snap is null)
            return McpToolResult.Fail("onlyInMap=true requires an open map.");

        var files = (GameFiles?)snap?.Files ?? client.Files;
        var found = lib.Find(query, kind, snap?.Project.Editor.State)
            .Where(i => i.Kind != LibraryKind.Exit)
            .Take(limit)
            .Select(i =>
            {
                int? offX = null, offY = null, bw = null, bh = null, actorId = null;
                bool? onGround = null;
                if (i.Example is CoverObject c)
                {
                    offX = c.OffsetX; offY = c.OffsetY;
                    bw = c.BaseWidth; bh = c.BaseHeight;
                    onGround = c.OnGround;
                }
                else if (i.Example is ServerSpawn sp)
                {
                    actorId = sp.TypeOrLook;
                }
                return new
                {
                    kind = i.Kind.ToString(),
                    name = i.Name,
                    table = string.IsNullOrEmpty(i.Table) ? null : i.Table,
                    actorId,
                    uses = i.Uses,
                    offsetX = offX,
                    offsetY = offY,
                    baseWidth = bw,
                    baseHeight = bh,
                    onGround,
                };
            })
            .ToArray();

        _ = files;
        return McpToolResult.Json(new { count = found.Length, items = found });
    }

    private async Task<McpToolResult> SearchTexturesAsync(JsonObject args, CancellationToken stop)
    {
        var (client, _, textures, _) = await target.GetClientContextAsync(stop);
        if (client is null || textures is null)
            return McpToolResult.Fail("No Conquer client folder is open.");

        string query = GetStr(args, "query") ?? "";
        int limit = Math.Clamp(GetInt(args, "limit") ?? 30, 1, 100);
        var words = Library.Words(query).ToArray();

        var matches = textures.Items
            .Where(t => words.Length == 0 || words.All(w =>
                t.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || t.Group.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .Take(limit)
            .Select(t => new { name = t.Name, group = t.Group, variants = t.Paths.Length, firstPath = t.Paths.FirstOrDefault() })
            .ToArray();

        return McpToolResult.Json(new { count = matches.Length, textures = matches });
    }

    private async Task<McpToolResult> RenderPreviewAsync(JsonObject args, CancellationToken stop)
    {
        var snap = await target.GetMapAsync(stop);
        if (snap is null)
            return McpToolResult.Fail("No map is open. Call open_map first.");

        int width = Math.Clamp(GetInt(args, "width") ?? 1024, 256, 2048);
        int height = Math.Clamp(GetInt(args, "height") ?? 640, 256, 2048);

        bool hideMarkers = GetBool(args, "hideMarkers") ?? false;
        MapLayers layers = hideMarkers
            ? (MapLayers.Pictures | MapLayers.Water)
            : (MapLayers.Pictures | MapLayers.Water | MapLayers.Exits);
        if (args["overlays"] is JsonArray ovArr)
            foreach (var node in ovArr)
                if (node?.GetValue<string>() is { } ovName && Enum.TryParse<MapLayers>(ovName, ignoreCase: true, out var parsed))
                    layers |= parsed;

        (double X, double Y, double Zoom)? view = null;
        if (GetInt(args, "centerX") is { } cx && GetInt(args, "centerY") is { } cy)
        {
            var (wx, wy) = snap.Project.Editor.State.Places.CellMiddle(cx, cy);
            double zoom = Math.Clamp(GetDouble(args, "zoom") ?? 0.85, 0.15, 4.0);
            view = (wx, wy, zoom);
        }

        (int StartX, int StartY)? jumpOrigin = null;
        if (GetInt(args, "jumpStartX") is { } jx && GetInt(args, "jumpStartY") is { } jy)
            jumpOrigin = (jx, jy);

        long timeMs = Math.Clamp(GetInt(args, "timeMs") ?? 1200, 0, 600_000);
        byte[] png = await target.RenderPreviewPngAsync(width, height, view, layers, jumpOrigin, timeMs, stop);
        return McpToolResult.Json(new
        {
            map = snap.Project.Info.Name,
            imageSize = $"{width}x{height}",
            centeredOnCell = view is null ? "whole_map" : $"{GetInt(args, "centerX")},{GetInt(args, "centerY")}",
            bytes = png.Length,
        }, png);
    }

    private async Task<McpToolResult> InspectAreaAsync(JsonObject args, CancellationToken stop)
    {
        var snap = await target.GetMapAsync(stop);
        if (snap is null)
            return McpToolResult.Fail("No map is open. Call open_map first.");

        var state = snap.Project.Editor.State;
        int l = Math.Clamp(GetInt(args, "left") ?? 0, 0, state.Cells.Width - 1);
        int t = Math.Clamp(GetInt(args, "top") ?? 0, 0, state.Cells.Height - 1);
        int r = Math.Clamp(GetInt(args, "right") ?? l, l, Math.Min(state.Cells.Width - 1, l + 63));
        int b = Math.Clamp(GetInt(args, "bottom") ?? t, t, Math.Min(state.Cells.Height - 1, t + 63));

        int blockedCount = 0, waterBlocked = 0;
        short minH = short.MaxValue, maxH = short.MinValue;
        var ascii = new StringBuilder();
        for (int y = t; y <= b; y++)
        {
            if (y - t < 32)
            {
                for (int x = l; x <= r; x++)
                {
                    var seen = SceneGrid.Seen(state.Cells, snap.Scene.SceneCells, x, y);
                    bool cellBlocked = seen.Cell.Blocked != 0;
                    bool wet = state.Flooded?[x, y].IsBlocked == true;
                    if (cellBlocked) blockedCount++;
                    if (wet) waterBlocked++;
                    short cellH = (short)Math.Clamp((int)seen.Cell.Height, short.MinValue, short.MaxValue);
                    if (cellH < minH) minH = cellH;
                    if (cellH > maxH) maxH = cellH;
                    if (x - l < 48)
                        ascii.Append(wet ? '~' : seen.FromScene ? (cellBlocked ? '#' : '=') : cellBlocked ? '#' : '.');
                }
                ascii.Append('\n');
            }
        }

        bool InArea(MapThing thing)
        {
            var (cx, cy) = CellOfThing(state.Places, thing);
            return cx >= l && cx <= r && cy >= t && cy <= b;
        }

        var objs = state.Lying.Concat(state.Objects)
            .Where(p => InArea(p.Thing))
            .Take(200)
            .Select(p => DescribePlaced(state, p))
            .ToArray();

        var exits = state.Exits
            .Where(p => InArea(p.Thing))
            .Select(p => DescribePlaced(state, p))
            .ToArray();

        var placedSpawns = state.PlacedSpawns
            .Where(p => InArea(p.Thing))
            .Select(p => DescribePlaced(state, p))
            .ToArray();

        var (_, _, texLib, _) = await target.GetClientContextAsync(stop);
        var sampledGround = new List<object>();
        if (snap.Scene.Pixels is { } gpx)
        {
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int stepX = Math.Max(1, (r - l + 1) / 6), stepY = Math.Max(1, (b - t + 1) / 6);
            var place = gpx.Base.Place;
            for (int cy = t; cy <= b && sampledGround.Count < 12; cy += stepY)
                for (int cx = l; cx <= r && sampledGround.Count < 12; cx += stepX)
                {
                    var (wx, wy) = state.Places.CellMiddle(cx, cy);
                    double gx = wx - place.Left, gy = wy - place.Top;
                    string? rawPath = gpx.At(state.Paint, gx, gy) is { Kind: PaintKind.Texture, Paths: [var p0, ..] }
                        ? p0
                        : gpx.PieceTextureAt((int)gx, (int)gy);
                    if (rawPath is null || !seenPaths.Add(GameText.PathKey(rawPath)))
                        continue;
                    var fam = texLib?.Of(rawPath);
                    sampledGround.Add(new
                    {
                        cell = new { x = cx, y = cy },
                        textureName = fam is not null ? $"{fam.Group}/{fam.Name}" : null,
                        ddsPath = rawPath,
                    });
                }
        }

        return McpToolResult.Json(new
        {
            rect = new { left = l, top = t, right = r, bottom = b },
            blockedCells = blockedCount,
            waterCells = waterBlocked,
            heightRange = minH <= maxH ? new { min = minH, max = maxH } : null,
            legend = "'.'=walkable, '#'=blocked, '~'=water, '='=walkable scene deck",
            gridMask = ascii.ToString().TrimEnd('\n'),
            groundTextures = sampledGround,
            objects = objs,
            exits,
            spawns = placedSpawns,
        });
    }

    private async Task<McpToolResult> FocusViewAsync(JsonObject args, CancellationToken stop)
    {
        int cx = GetInt(args, "cellX") ?? 0;
        int cy = GetInt(args, "cellY") ?? 0;
        double? zoom = GetDouble(args, "zoom");
        ImmutableArray<int>? ids = args["selectIds"] is JsonArray arr
            ? [.. arr.Select(n => n?.GetValue<int>() ?? -1).Where(i => i >= 0)]
            : null;
        bool moved = await target.FocusViewAsync(cx, cy, zoom, ids, stop);
        return McpToolResult.Json(new { focused = moved, mode = target.Mode, cellX = cx, cellY = cy });
    }

    private async Task<McpToolResult> EditCellsAsync(JsonObject args, CancellationToken stop)
    {
        var field = TryEnum<CellField>(GetStr(args, "field")) ?? throw new ArgumentException("Invalid field; expected Blocked, Height, or GroundType.");
        var mode = TryEnum<HeightMode>(GetStr(args, "mode")) ?? HeightMode.Set;
        int val = GetInt(args, "value") ?? 0;
        var sym = ParseSymmetry(args);

        var snap = await target.GetMapAsync(stop) ?? throw new InvalidOperationException("No map is open. Call open_map first.");
        var places = snap.Project.Editor.State.Places;
        var rawCells = CollectTargetCells(args, places);
        if (rawCells.Count == 0)
            return McpToolResult.Fail("Provide rect, circle, or cells inside the map bounds.");

        var mirrored = new HashSet<(int X, int Y)>();
        foreach (var (cx, cy) in rawCells)
            foreach (var m in Symmetry.Cells(sym, places, cx, cy, clampInside: true))
                if (places.Contains(m.X, m.Y))
                    mirrored.Add(m);

        ImmutableArray<(int X, int Y)> finalCells = [.. mirrored];
        CellChange change = field == CellField.Height && mode != HeightMode.Set
            ? new(CellField.Height, mode == HeightMode.Lower ? -Math.Abs(val) : Math.Abs(val), Add: true)
            : new(field, val);

        await target.ApplyEditAsync($"Edit {finalCells.Length} {field.ToString().ToLowerInvariant()} cells",
            s => CellEdits.Set(s.Project.Editor.State, finalCells, change), null, null, stop);

        return McpToolResult.Json(new { editedCells = finalCells.Length, field = field.ToString(), mode = mode.ToString(), value = val });
    }

    private async Task<McpToolResult> PaintGroundAsync(JsonObject args, CancellationToken stop)
    {
        var (_, lib, textures, _) = await target.GetClientContextAsync(stop);
        var snap = await target.GetMapAsync(stop);
        var files = (GameFiles?)snap?.Files;
        if (files is null)
        {
            var (client, _, _, _) = await target.GetClientContextAsync(stop);
            files = client?.Files;
        }
        bool erase = GetBool(args, "erase") ?? false;
        bool useSpline = GetBool(args, "spline") ?? false;
        bool closedSpline = GetBool(args, "closedSpline") ?? false;
        var bankPool = ResolveBankPropPool(lib, snap, GetStr(args, "bankPropSeed"));
        int bankSpacing = Math.Clamp(GetInt(args, "bankSpacing") ?? 4, 2, 24);
        string texName = GetStr(args, "textureName") ?? "";
        PaintSource? source = null;

        if (!erase)
        {
            if (texName.Equals("Hole", StringComparison.OrdinalIgnoreCase) || texName.Equals("Empty", StringComparison.OrdinalIgnoreCase))
            {
                source = PaintSource.Hole;
            }
            else
            {
                (source, texName) = ResolveTextureSource(textures, files, texName);
            }
        }

        PaintSource? edgeSource = null;
        string? edgeName = null;
        if (!erase && GetStr(args, "edgeTexture") is { Length: > 0 } rawEdge)
            (edgeSource, edgeName) = ResolveTextureSource(textures, files, rawEdge);

        int size = Math.Clamp(GetInt(args, "size") ?? 5, 1, 50);
        int soft = Math.Clamp(GetInt(args, "soft") ?? 55, 0, 100);
        int strength = Math.Clamp(GetInt(args, "strength") ?? 100, 1, 100);
        bool squares = GetBool(args, "squares") ?? false;
        bool fine = GetBool(args, "fine") ?? true;
        int edgeSize = Math.Clamp(GetInt(args, "edgeSize") ?? 2, 1, PaintTool.MaxEdgeSize);
        bool hardEdge = GetBool(args, "hardEdge") ?? (edgeSource is not null);
        bool organicEdge = GetBool(args, "organicEdge") ?? (edgeSource is not null);
        var cliffStyle = TryEnum<CliffStyle>(GetStr(args, "cliffStyle")) ?? CliffStyle.Rocky;
        var sym = ParseSymmetry(args);
        var pathCells = CollectStrokePoints(args);
        if (pathCells.Count == 0)
            return McpToolResult.Fail("Provide points (array of {x,y} cells) or rect ({left,top,right,bottom}) to paint.");

        await target.RunToolEditAsync(erase ? "Erase ground" : $"Paint {texName}", (editor, _, scene) =>
        {
            if (scene.Pixels is null)
                throw new InvalidOperationException("This map has no paintable ground.");
            var tool = new PaintTool(editor)
            {
                Pixels = scene.Pixels,
                Behind = WaterBehind.Of(editor.State, scene.Pixels, scene.PieceSize),
                Shape = PaintShape.Brush,
                Source = source,
                SourceName = erase ? "Original" : texName,
                EdgeSource = edgeSource,
                EdgeName = edgeName ?? "",
                EdgeSize = edgeSize,
                EdgeHard = hardEdge,
                EdgeOrganic = organicEdge,
                CliffStyle = cliffStyle,
                Size = size,
                Soft = !erase && edgeSource is null && hardEdge ? 0 : soft,
                Strength = strength,
                Squares = squares,
                Fine = fine,
                Erase = erase,
                Symmetry = sym,
                SplineProps = bankPool.Length > 0,
                SplinePropSpacing = bankSpacing,
                SplinePropPool = () => bankPool,
            };
            StrokeCellsWithPaintTool(tool, editor.State.Places, pathCells, useSpline, closedSpline);
        }, stop);

        return McpToolResult.Json(new
        {
            painted = !erase,
            erased = erase,
            spline = useSpline,
            texture = erase ? null : texName,
            edgeTexture = edgeName,
            edgeSize = edgeSource is not null ? edgeSize : (int?)null,
            cliffStyle = cliffStyle.ToString(),
            hardEdge,
            waypoints = pathCells.Count,
        });
    }

    private async Task<McpToolResult> PaintWaterAsync(JsonObject args, CancellationToken stop)
    {
        var (client, lib, textures, _) = await target.GetClientContextAsync(stop);
        var snap = await target.GetMapAsync(stop);
        var files = (GameFiles?)snap?.Files ?? client?.Files;
        bool erase = GetBool(args, "erase") ?? false;
        bool useSpline = GetBool(args, "spline") ?? false;
        bool closedSpline = GetBool(args, "closedSpline") ?? false;
        var bankPool = ResolveBankPropPool(lib, snap, GetStr(args, "bankPropSeed"));
        int bankSpacing = Math.Clamp(GetInt(args, "bankSpacing") ?? 4, 2, 24);
        int size = Math.Clamp(GetInt(args, "size") ?? 5, 1, 50);
        int soft = Math.Clamp(GetInt(args, "soft") ?? 65, 0, 100);
        int strength = Math.Clamp(GetInt(args, "strength") ?? 100, 1, 100);
        bool blocks = GetBool(args, "blocks") ?? true;
        var sym = ParseSymmetry(args);
        var pathCells = CollectStrokePoints(args);
        if (pathCells.Count == 0)
            return McpToolResult.Fail("Provide points (array of {x,y} cells) or rect ({left,top,right,bottom}) to paint water.");

        PaintSource? edgeSource = null;
        string? edgeName = null;
        if (!erase && GetStr(args, "edgeTexture") is { Length: > 0 } rawEdge)
            (edgeSource, edgeName) = ResolveTextureSource(textures, files, rawEdge);
        int edgeSize = Math.Clamp(GetInt(args, "edgeSize") ?? 2, 1, PaintTool.MaxEdgeSize);
        bool hardEdge = GetBool(args, "hardEdge") ?? (edgeSource is not null);
        bool organicEdge = GetBool(args, "organicEdge") ?? (edgeSource is not null);
        var cliffStyle = TryEnum<CliffStyle>(GetStr(args, "cliffStyle")) ?? CliffStyle.Rocky;
        uint customTint = ParseWaterHexColour(GetStr(args, "colourHex"));

        await target.RunToolEditAsync(erase ? "Erase water" : "Paint water", (editor, _, scene) =>
        {
            if (scene.Pixels is null)
                throw new InvalidOperationException("This map has no paintable ground.");

            var waterLook = WaterEdits.LooksOn(editor.State.Paint).FirstOrDefault()
                ?? scene.Pixels.Water?.Look
                ?? WaterBehind.Of(editor.State, scene.Pixels, scene.PieceSize)?.Look
                ?? (textures?.Waters is [var firstWater, ..] ? new PaintSource(PaintKind.Water, [firstWater]) : WaterEdits.Flat);
            if (customTint != 0)
                waterLook = waterLook with { Tint = customTint };

            var tool = new PaintTool(editor)
            {
                Pixels = scene.Pixels,
                Behind = WaterBehind.Of(editor.State, scene.Pixels, scene.PieceSize),
                Shape = PaintShape.Brush,
                Source = waterLook,
                SourceName = "Water",
                EdgeSource = edgeSource,
                EdgeName = edgeName ?? "",
                EdgeSize = edgeSize,
                EdgeHard = hardEdge,
                EdgeOrganic = organicEdge,
                CliffStyle = cliffStyle,
                Size = size,
                Soft = !erase && edgeSource is null && hardEdge ? 0 : soft,
                Strength = strength,
                Blocks = blocks,
                Erase = erase,
                Symmetry = sym,
                SplineProps = bankPool.Length > 0,
                SplinePropSpacing = bankSpacing,
                SplinePropPool = () => bankPool,
            };
            StrokeCellsWithPaintTool(tool, editor.State.Places, pathCells, useSpline, closedSpline);
        }, stop);

        return McpToolResult.Json(new
        {
            action = erase ? "erased_water" : "painted_water",
            spline = useSpline,
            shoreTexture = edgeName,
            shoreSize = edgeSource is not null ? edgeSize : (int?)null,
            cliffStyle = cliffStyle.ToString(),
            hardEdge,
            waypoints = pathCells.Count,
            blocksCells = blocks,
        });
    }

    private static (PaintSource Source, string Name) ResolveTextureSource(TextureLibrary? textures, GameFiles? files, string texName)
    {
        var match = textures?.Items.FirstOrDefault(t =>
                t.Paths.Any(p => GameText.PathKey(p) == GameText.PathKey(texName))
                || $"{t.Group}/{t.Name}".Equals(texName, StringComparison.OrdinalIgnoreCase))
            ?? textures?.Items.FirstOrDefault(t => t.Name.Equals(texName, StringComparison.OrdinalIgnoreCase))
            ?? textures?.Items.FirstOrDefault(t => t.Name.Contains(texName, StringComparison.OrdinalIgnoreCase)
                || $"{t.Group}/{t.Name}".Contains(texName, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
            return (new PaintSource(PaintKind.Texture, match.Paths), $"{match.Group}/{match.Name}");

        if (files?.FindPicture(texName) is not null)
        {
            string key = GameText.PathKey(texName);
            return (new PaintSource(PaintKind.Texture, [key]), Path.GetFileNameWithoutExtension(key));
        }

        throw new GameFileException($"No ground texture matching '{texName}'. Call search_textures or inspect_area first.");
    }

    private async Task<McpToolResult> PlaceObjectsAsync(JsonObject args, CancellationToken stop)
    {
        if (args["items"] is not JsonArray arr || arr.Count == 0)
            return McpToolResult.Fail("items must be a non-empty array.");
        if (arr.Count > 1000)
            return McpToolResult.Fail("Place at most 1,000 items per call.");

        var (client, lib, _, _) = await target.GetClientContextAsync(stop);
        var snap = await target.GetMapAsync(stop);
        if (snap is null)
            return McpToolResult.Fail("No map is open. Call open_map first.");

        var state = snap.Project.Editor.State;
        var places = state.Places;
        var sym = ParseSymmetry(args);
        var thingsToAdd = new List<MapThing>();
        var cellsToBlock = new HashSet<(int X, int Y)>();

        foreach (var node in arr)
        {
            if (node is not JsonObject item)
                continue;
            string kindStr = GetStr(item, "kind") ?? "Picture";
            int x = GetInt(item, "x") ?? 0;
            int y = GetInt(item, "y") ?? 0;
            bool worldPx = GetBool(item, "worldPixels") ?? false;
            bool blockCell = GetBool(item, "blockCell") ?? false;
            string rawName = GetStr(item, "name") ?? "";

            if (kindStr.Equals("Exit", StringComparison.OrdinalIgnoreCase))
            {
                int nextNum = GetInt(item, "exitNumber") ?? ObjectEdits.FreeNumber(state, 0);
                foreach (var (mx, my) in Symmetry.Cells(sym, places, x, y, clampInside: false))
                    thingsToAdd.Add(new Exit(mx, my, nextNum++));
                continue;
            }

            if (kindStr.Equals("Npc", StringComparison.OrdinalIgnoreCase) || kindStr.Equals("Monster", StringComparison.OrdinalIgnoreCase))
            {
                bool isMon = kindStr.Equals("Monster", StringComparison.OrdinalIgnoreCase);
                var libKind = isMon ? LibraryKind.Monster : LibraryKind.Npc;
                var actorMatch = lib?.Find(rawName, libKind)
                    .FirstOrDefault(i => i.Name.Equals(rawName, StringComparison.OrdinalIgnoreCase))
                    ?? lib?.Find(rawName, libKind).FirstOrDefault();

                ServerSpawn baseSpawn;
                if (actorMatch?.Example is ServerSpawn matchedSp)
                    baseSpawn = matchedSp;
                else if (int.TryParse(rawName, NumberStyles.Integer, CultureInfo.InvariantCulture, out int numId))
                    baseSpawn = new ServerSpawn
                    {
                        Kind = isMon ? ServerSpawnKind.Generator : ServerSpawnKind.Npc,
                        Name = isMon ? $"Monster {numId}" : $"NPC {numId}",
                        TypeOrLook = numId,
                        SubTypeOrCount = isMon ? 10 : 2,
                        DirectionOrRest = isMon ? 30 : 1,
                        Width = isMon ? 6 : 1,
                        Height = isMon ? 6 : 1,
                    };
                else
                    return McpToolResult.Fail($"{kindStr} '{rawName}' was not found in the client library. Call search_library with kind='{kindStr}' first.");

                string customLabel = GetStr(item, "label") ?? baseSpawn.Name;
                if (isMon)
                {
                    baseSpawn = baseSpawn with
                    {
                        Name = customLabel,
                        Width = Math.Clamp(GetInt(item, "width") ?? baseSpawn.Width, 1, places.Width),
                        Height = Math.Clamp(GetInt(item, "height") ?? baseSpawn.Height, 1, places.Height),
                        SubTypeOrCount = Math.Max(1, GetInt(item, "maxCount") ?? baseSpawn.SubTypeOrCount),
                        DirectionOrRest = Math.Max(1, GetInt(item, "restSeconds") ?? baseSpawn.DirectionOrRest),
                    };
                }
                else
                {
                    baseSpawn = baseSpawn with
                    {
                        Name = customLabel,
                        DirectionOrRest = Math.Clamp(GetInt(item, "facing") ?? baseSpawn.DirectionOrRest, 0, 7),
                        SubTypeOrCount = Math.Max(0, GetInt(item, "npcType") ?? baseSpawn.SubTypeOrCount),
                    };
                }

                foreach (var (mx, my) in Symmetry.Cells(sym, places, x, y, clampInside: true))
                {
                    thingsToAdd.Add(baseSpawn with { X = mx, Y = my });
                    if (blockCell && places.Contains(mx, my)) cellsToBlock.Add((mx, my));
                }
                continue;
            }

            if (kindStr.Equals("Effect", StringComparison.OrdinalIgnoreCase))
            {
                var (wx, wy) = worldPx ? ((double)x, (double)y) : places.CellMiddle(x, y);
                foreach (var m in Symmetry.WorldPixels(sym, places, wx, wy))
                    thingsToAdd.Add(new EffectObject { Name = new(64, rawName), X = (int)Math.Round(m.X), Y = (int)Math.Round(m.Y) }.FitTo(state.Version));
                continue;
            }

            if (kindStr.Equals("Sound", StringComparison.OrdinalIgnoreCase))
            {
                string soundPath = rawName;
                if (lib is not null && !soundPath.Contains('/') && !soundPath.Contains('\\'))
                    if (lib.Find(rawName, LibraryKind.Sound).FirstOrDefault() is { Example: SoundObject libSnd })
                        soundPath = libSnd.File.Value;
                var (wx, wy) = worldPx ? ((double)x, (double)y) : places.CellMiddle(x, y);
                int range = Math.Clamp(GetInt(item, "range") ?? 1200, 32, 10000);
                int vol = Math.Clamp(GetInt(item, "volume") ?? 85, 1, 100);
                foreach (var m in Symmetry.WorldPixels(sym, places, wx, wy))
                    thingsToAdd.Add(new SoundObject { File = new(260, soundPath), X = (int)Math.Round(m.X), Y = (int)Math.Round(m.Y), Range = range, Volume = vol });
                continue;
            }

            if (kindStr.Equals("Scene", StringComparison.OrdinalIgnoreCase))
            {
                string scenePath = rawName;
                if (lib is not null && !scenePath.EndsWith(".scene", StringComparison.OrdinalIgnoreCase))
                    if (lib.Find(rawName, LibraryKind.Scene).FirstOrDefault() is { Example: SceneObject libScn })
                        scenePath = libScn.File.Value;
                foreach (var (mx, my) in Symmetry.Cells(sym, places, x, y, clampInside: false))
                {
                    thingsToAdd.Add(new SceneObject { File = new(260, scenePath), X = mx, Y = my });
                    if (blockCell && places.Contains(mx, my)) cellsToBlock.Add((mx, my));
                }
                continue;
            }

            // Default: Picture (CoverObject)
            CoverObject template;
            string? explicitAni = GetStr(item, "ani");
            var libMatch = lib?.Find(rawName, LibraryKind.Picture)
                .FirstOrDefault(i => i.Name.Equals(rawName, StringComparison.OrdinalIgnoreCase)
                    && (explicitAni is null || GameText.PathKey(i.Table) == GameText.PathKey(explicitAni)))
                ?? lib?.Find(rawName, LibraryKind.Picture).FirstOrDefault();

            if (libMatch?.Example is CoverObject foundCover)
            {
                template = foundCover;
            }
            else if (!string.IsNullOrWhiteSpace(explicitAni))
            {
                template = new CoverObject { Ani = new(260, explicitAni), Key = new(128, rawName), BaseWidth = 1, BaseHeight = 1 };
            }
            else
            {
                return McpToolResult.Fail($"Picture '{rawName}' was not found in the client library. Call search_library first or supply 'ani'.");
            }

            bool onGround = state.Version >= 1006 && (GetBool(item, "onGround") ?? template.OnGround);
            template = template with
            {
                OnGround = onGround,
                OffsetX = GetInt(item, "offsetX") ?? template.OffsetX,
                OffsetY = GetInt(item, "offsetY") ?? template.OffsetY,
            };

            foreach (var (mx, my) in Symmetry.Cells(sym, places, x, y, clampInside: false))
            {
                thingsToAdd.Add(template with { X = mx, Y = my });
                if (blockCell && places.Contains(mx, my)) cellsToBlock.Add((mx, my));
            }
        }

        _ = client;
        ImmutableArray<int> createdIds = [];
        await target.ApplyEditAsync($"Place {thingsToAdd.Count} {(thingsToAdd.Count == 1 ? "object" : "objects")}", s =>
        {
            var next = ObjectEdits.Add(s.Project.Editor.State, [.. thingsToAdd], out createdIds);
            if (cellsToBlock.Count > 0)
                next = CellEdits.Set(next, [.. cellsToBlock], new(CellField.Blocked, 1));
            return next;
        }, null, createdIds, stop);

        return McpToolResult.Json(new { placedCount = createdIds.Length, ids = createdIds });
    }

    private async Task<McpToolResult> ModifyObjectsAsync(JsonObject args, CancellationToken stop)
    {
        string action = GetStr(args, "action") ?? "";
        var snap = await target.GetMapAsync(stop);
        if (snap is null)
            return McpToolResult.Fail("No map is open. Call open_map first.");

        var state = snap.Project.Editor.State;
        if (action.Equals("SetAmbientLight", StringComparison.OrdinalIgnoreCase))
        {
            string rawHex = GetStr(args, "tintHex") ?? "#FFFFFF";
            if (!PropertyPanel.TryParseColorHex(rawHex, allowAlpha: true, out uint parsedAmbient))
                return McpToolResult.Fail("Invalid tintHex for SetAmbientLight; expected '#RRGGBB' (e.g. '#5872A8' or '#FFFFFF').");
            uint ambient = 0xFF000000u | (parsedAmbient & 0xFFFFFFu);
            await target.ApplyEditAsync("Ambient light",
                s => s.Project.Editor.State with { AmbientLight = ambient }, null, null, stop);
            return McpToolResult.Json(new { ambientLight = $"#{ambient & 0xFFFFFFu:X6}" });
        }

        var targetIds = ResolveTargetObjectIds(args, state);
        if (targetIds.IsEmpty)
            return McpToolResult.Fail("No matching objects found for the given 'ids' or 'inRect'.");

        if (action.Equals("SetTint", StringComparison.OrdinalIgnoreCase))
        {
            string rawHex = GetStr(args, "tintHex") ?? "#FFFFFFFF";
            if (!PropertyPanel.TryParseColorHex(rawHex, allowAlpha: true, out uint tintArgb))
                return McpToolResult.Fail("Invalid tintHex for SetTint; expected '#AARRGGBB' or '#RRGGBB' (e.g. '#B4FFFFFF').");
            await target.ApplyEditAsync($"Tint {targetIds.Count} pictures",
                s => PictureLooks.SetPictureTint(s.Project.Editor.State, targetIds, tintArgb), null, [.. targetIds], stop);
            return McpToolResult.Json(new { tinted = targetIds.Count, tintHex = $"#{tintArgb:X8}" });
        }

        if (action.Equals("Delete", StringComparison.OrdinalIgnoreCase))
        {
            await target.ApplyEditAsync($"Delete {targetIds.Count} objects",
                s => ObjectEdits.Delete(s.Project.Editor.State, targetIds), null, ImmutableArray<int>.Empty, stop);
            return McpToolResult.Json(new { deleted = targetIds.Count });
        }

        if (action.Equals("Move", StringComparison.OrdinalIgnoreCase))
        {
            int dx = GetInt(args, "deltaX") ?? 0;
            int dy = GetInt(args, "deltaY") ?? 0;
            await target.ApplyEditAsync($"Move {targetIds.Count} objects ({dx},{dy})",
                s => MovePlacedByCells(s.Project.Editor.State, targetIds, dx, dy), null, [.. targetIds], stop);
            return McpToolResult.Json(new { moved = targetIds.Count, deltaX = dx, deltaY = dy });
        }

        if (action.Equals("Transform", StringComparison.OrdinalIgnoreCase))
        {
            var opts = new TransformOptions(
                FlipHorizontal: GetBool(args, "flipHorizontal") ?? false,
                FlipVertical: GetBool(args, "flipVertical") ?? false,
                RotateDegrees: Math.Clamp(GetDouble(args, "rotateDegrees") ?? 0.0, -180.0, 180.0),
                Scale: Math.Clamp(GetDouble(args, "scale") ?? 1.0, 0.25, 3.0),
                ScaleFootprint: true);
            if (opts.IsIdentity)
                return McpToolResult.Fail("Specify flipHorizontal, flipVertical, rotateDegrees, or scale != 1.0.");

            var transformed = TransformEdits.Apply(state, targetIds, snap.Files, opts, stop);
            await target.ApplyEditAsync($"Transform {transformed.TransformedCount} objects",
                _ => transformed.State, transformed.Files, [.. targetIds], stop);
            return McpToolResult.Json(new { transformed = transformed.TransformedCount, bakedFiles = transformed.Files.Count });
        }

        if (action.Equals("MakeScene", StringComparison.OrdinalIgnoreCase))
        {
            var selected = state.Objects.Where(p => targetIds.Contains(p.Id) && p.Thing is CoverObject or SceneObject).ToArray();
            if (selected.Length == 0)
                return McpToolResult.Fail("MakeScene requires at least one standing Picture or Scene object.");

            var (built, anchor) = SceneBuilder.Build(state, selected, path =>
            {
                try { return snap.Files.ReadScene(path); } catch { return null; }
            }, includeArea: true);
            var (sceneObj, ownPath, ownBytes) = SceneBuilder.PackageAsOwn(built, anchor.X, anchor.Y);
            var ownDict = ImmutableDictionary<string, byte[]>.Empty.Add(ownPath, ownBytes);
            var removeSet = selected.Select(p => p.Id).ToHashSet();
            ImmutableArray<int> sceneId = [];

            await target.ApplyEditAsync("Compile walkable .scene", s =>
            {
                var next = ObjectEdits.Delete(s.Project.Editor.State, removeSet);
                return ObjectEdits.Add(next, [sceneObj], out sceneId);
            }, ownDict, sceneId, stop);

            return McpToolResult.Json(new
            {
                scenePath = ownPath,
                parts = built.Parts.Count,
                anchorX = anchor.X,
                anchorY = anchor.Y,
                id = sceneId.FirstOrDefault(),
            });
        }

        return McpToolResult.Fail($"Unknown action '{action}'. Expected Delete, Move, Transform, MakeScene, SetTint, or SetAmbientLight.");
    }

    private async Task<McpToolResult> BuildAutotileAsync(JsonObject args, CancellationToken stop)
    {
        var (client, lib, _, presets) = await target.GetClientContextAsync(stop);
        var snap = await target.GetMapAsync(stop);
        if (snap is null || client is null)
            return McpToolResult.Fail("Open a client and map first.");

        string query = GetStr(args, "seedOrPreset") ?? "";
        var shape = TryEnum<KitShape>(GetStr(args, "shape")) ?? KitShape.Room;
        bool blocks = GetBool(args, "blocks") ?? true;
        bool closed = GetBool(args, "closed") ?? false;
        bool flipBend = GetBool(args, "flipBend") ?? false;
        var sym = ParseSymmetry(args);

        Preset? kit = presets.FirstOrDefault(p => p.Kind == PresetKind.Kit && p.Name.Equals(query, StringComparison.OrdinalIgnoreCase));
        if (kit is null)
        {
            var seed = lib?.Find(query, LibraryKind.Picture)
                .FirstOrDefault(i => i.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
                ?? lib?.Find(query, LibraryKind.Picture).FirstOrDefault()
                ?? throw new GameFileException($"No preset or library picture matching '{query}'.");
            kit = AutoKitFinder.BuildForItem(seed, client.Files, snap.Files, lib, snap.Project.Editor.State);
        }
        kit = AutoKitFinder.EnrichPreset(kit, snap.Files);

        var places = snap.Project.Editor.State.Places;
        var plans = new List<PresetPlan>();

        if (shape == KitShape.Room)
        {
            var rect = ParseRect(args["rect"]) ?? throw new ArgumentException("build_autotile with shape='Room' requires 'rect' {left,top,right,bottom}.");
            foreach (var r in Symmetry.Areas(sym, places, rect))
                plans.Add(KitBuilder.BuildRoom(kit, places, r, blocks));
        }
        else if (shape == KitShape.Line)
        {
            var pts = ParsePoints(args["points"]);
            if (pts.Count < 2 && ParseRect(args["rect"]) is { } r)
                pts = [(r.Left, r.Top), (r.Right, r.Bottom)];
            if (pts.Count < 2)
                throw new ArgumentException("build_autotile with shape='Line' requires 2 points in 'points' or 'rect'.");
            foreach (var seg in Symmetry.Lines(sym, places, pts[0], pts[^1]))
                plans.Add(KitBuilder.BuildLine(kit, places, seg.From, seg.To, flipBend, blocks));
        }
        else
        {
            var pts = ParsePoints(args["points"]);
            if (pts.Count < 2)
                throw new ArgumentException("build_autotile with shape='Path' requires at least 2 points in 'points'.");
            foreach (var p in Symmetry.Paths(sym, places, pts))
                plans.Add(KitBuilder.BuildPath(kit, places, p, closed, blocks));
        }

        var things = plans.SelectMany(p => p.Things).Distinct().ToImmutableArray();
        var blocked = plans.SelectMany(p => p.BlockedCells).Distinct().ToImmutableArray();
        if (things.IsEmpty && blocked.IsEmpty)
            return McpToolResult.Fail("Autotile kit produced no objects for those coordinates.");

        ImmutableArray<int> createdIds = [];
        await target.ApplyEditAsync($"Build {kit.Name} ({shape})", s =>
        {
            var st = s.Project.Editor.State;
            var adapted = st.Version >= 1006 ? things
                : [.. things.Select(t => t is CoverObject { OnGround: true } c ? (MapThing)(c with { OnGround = false }) : t)];
            if (!adapted.IsEmpty)
                st = ObjectEdits.Add(st, adapted, out createdIds);
            if (blocks && !blocked.IsEmpty)
                st = CellEdits.Set(st, blocked, new(CellField.Blocked, 1));
            return st;
        }, null, createdIds, stop);

        return McpToolResult.Json(new
        {
            kitName = kit.Name,
            kitSummary = AutoKitFinder.DescribeKit(kit),
            placedPieces = createdIds.Length,
            blockedCells = blocks ? blocked.Length : 0,
            ids = createdIds,
        });
    }

    private async Task<McpToolResult> ScatterFoliageAsync(JsonObject args, CancellationToken stop)
    {
        var (client, lib, _, _) = await target.GetClientContextAsync(stop);
        var snap = await target.GetMapAsync(stop);
        if (snap is null || client is null || lib is null)
            return McpToolResult.Fail("Open a client and map first.");

        string seedName = GetStr(args, "seedName") ?? "";
        var seed = lib.Find(seedName)
            .FirstOrDefault(i => i.Name.Equals(seedName, StringComparison.OrdinalIgnoreCase))
            ?? lib.Find(seedName).FirstOrDefault()
            ?? throw new GameFileException($"No library item matching '{seedName}'.");

        var family = AutoKitFinder.FindScatterFamily(seed, lib, snap.Project.Editor.State, snap.Files).ToList();
        if (args["extraNames"] is JsonArray extras)
            foreach (var exNode in extras)
                if (exNode?.GetValue<string>() is { Length: > 0 } exName)
                    if (lib.Find(exName).FirstOrDefault() is { } exSeed)
                        family.AddRange(AutoKitFinder.FindScatterFamily(exSeed, lib, snap.Project.Editor.State, snap.Files));

        var pool = family.Select(i => i.Example).OfType<MapObject>().Distinct().ToArray();
        if (pool.Length == 0)
            return McpToolResult.Fail($"Item '{seedName}' cannot be scattered.");

        var strokeCells = CollectStrokePoints(args, stepForRect: 3);
        if (strokeCells.Count == 0)
            return McpToolResult.Fail("Provide 'points' or 'rect' to scatter across.");

        int brushSize = Math.Clamp(GetInt(args, "brushSize") ?? 6, 1, 30);
        int spacing = Math.Clamp(GetInt(args, "spacing") ?? 4, 1, 20);
        bool blocks = GetBool(args, "blocks") ?? false;
        int? rngSeed = GetInt(args, "randomSeed");
        var sym = ParseSymmetry(args);

        int beforeCount = snap.Project.Editor.State.Objects.Length;
        ImmutableArray<int> scatteredIds = [];

        await target.RunToolEditAsync($"Scatter {seed.Title} family", (editor, _, _) =>
        {
            var tool = new PlaceTool(editor)
            {
                ScatterSize = brushSize,
                ScatterSpacing = spacing,
                Blocks = blocks,
                Symmetry = sym,
                Rng = rngSeed is { } rs ? new Random(rs) : Random.Shared,
            };
            tool.LoadScatterPool(pool, replace: true);

            var places = editor.State.Places;
            var p0 = places.CellMiddle(strokeCells[0].X, strokeCells[0].Y);
            tool.Down(new(p0.X, p0.Y, false, false, false, false));
            for (int i = 1; i < strokeCells.Count; i++)
            {
                var pt = places.CellMiddle(strokeCells[i].X, strokeCells[i].Y);
                tool.Move(new(pt.X, pt.Y, false, false, false, false));
            }
            var pEnd = places.CellMiddle(strokeCells[^1].X, strokeCells[^1].Y);
            tool.Up(new(pEnd.X, pEnd.Y, false, false, false, false));
            scatteredIds = [.. editor.Selection];
        }, stop);

        var afterSnap = await target.GetMapAsync(stop);
        int placedDelta = Math.Max(0, (afterSnap?.Project.Editor.State.Objects.Length ?? beforeCount) - beforeCount);

        return McpToolResult.Json(new
        {
            familyVariants = family.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            scatteredCount = placedDelta,
            ids = scatteredIds,
        });
    }

    private async Task<McpToolResult> AuditMapAsync(JsonObject args, CancellationToken stop)
    {
        var (_, lib, _, _) = await target.GetClientContextAsync(stop);
        var snap = await target.GetMapAsync(stop);
        if (snap is null)
            return McpToolResult.Fail("No map is open. Call open_map first.");

        var state = snap.Project.Editor.State;
        var findings = await Task.Run(() =>
            MapChecks.Run(state, snap.Project.Original, snap.Files, lib, stop, snap.Project.Info), stop);

        int jx = Math.Clamp(GetInt(args, "jumpStartX") ?? state.Cells.Width / 2, 0, state.Cells.Width - 1);
        int jy = Math.Clamp(GetInt(args, "jumpStartY") ?? state.Cells.Height / 2, 0, state.Cells.Height - 1);
        var jump = JumpChecker.Analyze(state, snap.Scene.SceneCells, jx, jy);

        return McpToolResult.Json(new
        {
            checkFindingsCount = findings.Count,
            newFindings = findings.Where(f => !f.WasThere).Take(50).Select(f => new
            {
                severity = f.Severity.ToString(),
                text = f.Text,
                cell = f.Cell is var (cx, cy) ? new { x = cx, y = cy } : null,
                id = f.Id,
            }).ToArray(),
            jumpAudit = new
            {
                startCell = new { x = jump.Start.X, y = jump.Start.Y },
                summary = jump.Summary,
                walkedCells = jump.WalkedCells.Length,
                jumpOnlyCells = jump.JumpOnlyCells.Length,
                reachesVoidRim = jump.ReachesVoidRim,
                leaks = jump.Leaks.Take(25).Select(l => new
                {
                    from = new { x = l.From.X, y = l.From.Y },
                    to = new { x = l.To.X, y = l.To.Y },
                }).ToArray(),
            },
        });
    }

    private async Task<McpToolResult> ManageServerSpawnsAsync(JsonObject args, CancellationToken stop)
    {
        var (client, _, _, _) = await target.GetClientContextAsync(stop);
        var snap = await target.GetMapAsync(stop);
        if (snap is null)
            return McpToolResult.Fail("No map is open. Call open_map first.");

        string action = GetStr(args, "action") ?? "List";
        var fmt = TryEnum<ServerExportFormat>(GetStr(args, "format")) ?? ServerExportFormat.Sql;
        var current = snap.Project.Editor.State.Spawns.ToList();

        uint mapId = client is not null ? MinimapPlan.MapIdsFor(snap.Project, client.Files).FirstOrDefault() : 0;
        if (mapId == 0)
            mapId = snap.Project.Info.Number ?? 1000;

        if (action.Equals("PortalGraph", StringComparison.OrdinalIgnoreCase))
        {
            var builtIn = client is not null ? ClientPortals.Read(client.Files) : ClientPortals.Data.Empty;
            var worldLinks = builtIn.Portals.ToList();
            if (GetStr(args, "importText") is { Length: > 0 } rawPortalSql)
            {
                foreach (var imp in ServerImporter.ParsePortals(rawPortalSql, mapId))
                {
                    worldLinks.RemoveAll(l => l.SourceMapId == imp.SourceMapId && l.ExitNumber == imp.ExitNumber);
                    worldLinks.Add(imp);
                }
            }
            foreach (var sp in current.Where(s => s.Kind == ServerSpawnKind.Passway))
            {
                worldLinks.RemoveAll(l => l.SourceMapId == mapId && l.ExitNumber == sp.TypeOrLook);
                worldLinks.Add(new(mapId, sp.TypeOrLook, sp.TargetMapId, sp.TargetX, sp.TargetY, sp.Name));
            }
            var mapLookup = new Dictionary<uint, string>();
            if (client is not null)
                foreach (var m in client.Maps)
                    foreach (uint n in m.Numbers)
                        mapLookup.TryAdd(n, builtIn.DisplayNames.GetValueOrDefault(n) ?? m.Name);
            foreach (var (n, disp) in builtIn.DisplayNames)
                mapLookup.TryAdd(n, disp);
            var mapExits = snap.Project.Editor.State.Exits.Select(p => p.Thing).OfType<Exit>()
                .Select(e => new
                {
                    number = e.Number,
                    x = e.X,
                    y = e.Y,
                    linked = worldLinks.FirstOrDefault(l => l.SourceMapId == mapId && l.ExitNumber == e.Number) is { } lk
                        ? new { targetMapId = lk.TargetMapId, targetMapName = mapLookup.GetValueOrDefault(lk.TargetMapId), targetX = lk.TargetX, targetY = lk.TargetY }
                        : null,
                }).ToArray();
            return McpToolResult.Json(new
            {
                mapId,
                mapName = snap.Project.Info.Name,
                exitsOnMap = mapExits,
                portalLinksCount = worldLinks.Count,
                portalLinks = worldLinks.Take(250).Select(l => new
                {
                    sourceMapId = l.SourceMapId,
                    sourceMapName = mapLookup.GetValueOrDefault(l.SourceMapId),
                    exitNumber = l.ExitNumber,
                    targetMapId = l.TargetMapId,
                    targetMapName = mapLookup.GetValueOrDefault(l.TargetMapId),
                    targetX = l.TargetX,
                    targetY = l.TargetY,
                }).ToArray(),
            });
        }

        if (action.Equals("Import", StringComparison.OrdinalIgnoreCase))
        {
            string rawText = GetStr(args, "importText") ?? "";
            var imported = ServerImporter.ParseSpawnsForMap(rawText, mapId);
            if (!imported.IsEmpty)
            {
                var exitCoords = snap.Project.Editor.State.Exits.Select(p => p.Thing).OfType<Exit>()
                    .GroupBy(e => e.Number).ToDictionary(g => g.Key, g => (g.First().X, g.First().Y));
                foreach (var sp in imported)
                {
                    var adj = sp.Kind == ServerSpawnKind.Passway && exitCoords.TryGetValue(sp.TypeOrLook, out var pos)
                        ? sp with { X = pos.X, Y = pos.Y }
                        : sp;
                    if (adj.Kind == ServerSpawnKind.Passway)
                        current.RemoveAll(existing => existing.Kind == ServerSpawnKind.Passway && existing.TypeOrLook == adj.TypeOrLook);
                    current.Add(adj);
                }
                ImmutableArray<ServerSpawn> updated = [.. current];
                await target.ApplyEditAsync($"Import {imported.Length} server spawns",
                    s => s.Project.Editor.State with { Spawns = updated }, null, null, stop);
            }
        }
        else if (action.Equals("Clear", StringComparison.OrdinalIgnoreCase))
        {
            current.Clear();
            await target.ApplyEditAsync("Clear server spawns", s => s.Project.Editor.State with { Spawns = [] }, null, null, stop);
        }
        else if (action.Equals("Remove", StringComparison.OrdinalIgnoreCase))
        {
            string rm = GetStr(args, "removeName") ?? "";
            int removed = current.RemoveAll(sp => sp.Name.Equals(rm, StringComparison.OrdinalIgnoreCase));
            if (removed > 0)
            {
                ImmutableArray<ServerSpawn> updated = [.. current];
                await target.ApplyEditAsync($"Remove server spawn {rm}", s => s.Project.Editor.State with { Spawns = updated }, null, null, stop);
            }
        }
        else if (action.Equals("Add", StringComparison.OrdinalIgnoreCase) && args["spawns"] is JsonArray spArr)
        {
            foreach (var node in spArr)
            {
                if (node is not JsonObject sp) continue;
                var kind = TryEnum<ServerSpawnKind>(GetStr(sp, "kind")) ?? ServerSpawnKind.Npc;
                current.Add(new ServerSpawn
                {
                    Kind = kind,
                    Name = GetStr(sp, "name") ?? kind.ToString(),
                    EntityId = GetInt(sp, "entityId") ?? 0,
                    X = GetInt(sp, "x") ?? 0,
                    Y = GetInt(sp, "y") ?? 0,
                    Width = GetInt(sp, "width") ?? (kind == ServerSpawnKind.Generator ? 8 : 1),
                    Height = GetInt(sp, "height") ?? (kind == ServerSpawnKind.Generator ? 8 : 1),
                    TypeOrLook = GetInt(sp, "typeOrLook") ?? 1000,
                    SubTypeOrCount = GetInt(sp, "subTypeOrCount") ?? 2,
                    DirectionOrRest = GetInt(sp, "directionOrRest") ?? (kind == ServerSpawnKind.Generator ? 60 : 2),
                    TargetMapId = (uint)Math.Max(0, GetInt(sp, "targetMapId") ?? 1002),
                    TargetX = GetInt(sp, "targetX") ?? 430,
                    TargetY = GetInt(sp, "targetY") ?? 380,
                }.Sanitize());
            }
            ImmutableArray<ServerSpawn> updated = [.. current];
            await target.ApplyEditAsync($"Add server spawns ({updated.Length} total)",
                s => s.Project.Editor.State with { Spawns = updated }, null, null, stop);
        }

        string exported = ServerExporter.Format(current, mapId, snap.Project.Info.Name, fmt, snap.Project.Editor.State.AmbientLight);
        return McpToolResult.Json(new
        {
            mapId,
            spawnCount = current.Count,
            spawns = current,
            format = fmt.ToString(),
            exportText = exported,
        });
    }

    private async Task<McpToolResult> SaveOrExportAsync(JsonObject args, CancellationToken stop)
    {
        var (client, _, _, _) = await target.GetClientContextAsync(stop);
        var snap = await target.GetMapAsync(stop);
        if (snap is null)
            return McpToolResult.Fail("No map is open. Call open_map first.");

        var written = new List<string>();
        var state = snap.Project.Editor.State;

        if (GetStr(args, "projectPath") is { Length: > 0 } projPath)
        {
            await target.SaveProjectAsync(projPath, stop);
            written.Add(Path.GetFullPath(projPath));
        }

        if (GetStr(args, "serverDMapPath") is { Length: > 0 } dmapPath)
        {
            Exporter.ToServer(snap.Project, state, dmapPath);
            written.Add(Path.GetFullPath(dmapPath));
        }

        if (GetStr(args, "sqlPath") is { Length: > 0 } sqlPath)
        {
            uint mapId = client is not null ? MinimapPlan.MapIdsFor(snap.Project, client.Files).FirstOrDefault() : 0;
            if (mapId == 0) mapId = snap.Project.Info.Number ?? 1000;
            string sql = ServerExporter.Format(state.Spawns, mapId, snap.Project.Info.Name, ServerExportFormat.Sql, state.AmbientLight);
            UserFiles.SaveAtomic(sqlPath, Encoding.UTF8.GetBytes(sql));
            written.Add(Path.GetFullPath(sqlPath));
        }

        if (GetStr(args, "minimapDdsPath") is { Length: > 0 } ddsPath)
        {
            byte[] dds = MinimapMaker.MakeDds(snap.Scene, state.Paint, snap.Files, maxSide: 256);
            UserFiles.SaveAtomic(ddsPath, dds);
            written.Add(Path.GetFullPath(ddsPath));
        }

        if (GetStr(args, "pngPath") is { Length: > 0 } pngPath)
        {
            byte[] png = await target.RenderPreviewPngAsync(1600, 1000, null, MapLayers.Pictures | MapLayers.Water, null, 1200, stop);
            UserFiles.SaveAtomic(pngPath, png);
            written.Add(Path.GetFullPath(pngPath));
        }

        if (written.Count == 0)
            return McpToolResult.Fail("Provide at least one output path (projectPath, serverDMapPath, sqlPath, minimapDdsPath, or pngPath).");

        return McpToolResult.Json(new { savedFiles = written });
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static object SummarizeMap(McpMapSnapshot snap)
    {
        var st = snap.Project.Editor.State;
        return new
        {
            name = snap.Project.Info.Name,
            mapId = snap.Project.Info.Number,
            projectPath = snap.Project.Path,
            width = st.Cells.Width,
            height = st.Cells.Height,
            version = st.Version,
            pieceSize = snap.Project.Info.PieceSize,
            standingObjects = st.Objects.Length,
            lyingObjects = st.Lying.Length,
            exits = st.Exits.Length,
            serverSpawns = st.Spawns.Length,
            hasPaintedGround = st.Paint is not null,
            hasPaintedWater = st.Paint?.Water is not null,
            ambientLight = $"#{st.AmbientLight & 0xFFFFFFu:X6}",
            unsaved = snap.Project.Editor.Unsaved,
            undoStep = snap.Project.Editor.UndoName,
        };
    }

    private static (int X, int Y) CellOfThing(MapGeometry places, MapThing thing) => thing switch
    {
        CoverObject c => (c.X, c.Y),
        SceneObject s => (s.X, s.Y),
        Exit e => (e.X, e.Y),
        ServerSpawn sp => (sp.X, sp.Y),
        EffectObject ef => places.CellAt(ef.X, ef.Y),
        SoundObject sn => places.CellAt(sn.X, sn.Y),
        _ => (0, 0),
    };

    private static object DescribePlaced(MapState state, Placed p)
    {
        var places = state.Places;
        switch (p.Thing)
        {
            case CoverObject c:
                uint tint = state.Looks?.TintOf(p.Id, c.OnGround) ?? 0xFFFFFFFFu;
                return new
                {
                    id = p.Id,
                    kind = c.OnGround ? "LyingPicture" : "Picture",
                    ani = c.Ani.Value,
                    key = c.Key.Value,
                    x = c.X,
                    y = c.Y,
                    baseW = c.BaseWidth,
                    baseH = c.BaseHeight,
                    tint = tint == 0xFFFFFFFFu ? null : $"#{tint:X8}",
                };
            case SceneObject s:
                return new { id = p.Id, kind = "Scene", file = s.File.Value, x = s.X, y = s.Y };
            case EffectObject e:
                var (ex, ey) = places.CellAt(e.X, e.Y);
                return new { id = p.Id, kind = "Effect", name = e.Name.Value, cell = new { x = ex, y = ey }, worldX = e.X, worldY = e.Y };
            case SoundObject s:
                var (sx, sy) = places.CellAt(s.X, s.Y);
                return new { id = p.Id, kind = "Sound", file = s.File.Value, cell = new { x = sx, y = sy }, worldX = s.X, worldY = s.Y, range = s.Range, volume = s.Volume };
            case Exit exi:
                return new { id = p.Id, kind = "Exit", number = exi.Number, x = exi.X, y = exi.Y };
            case ServerSpawn sp:
                return new
                {
                    id = p.Id,
                    kind = sp.Kind == ServerSpawnKind.Generator ? "Monster" : sp.Kind.ToString(),
                    name = sp.Name,
                    actorId = sp.TypeOrLook,
                    x = sp.X,
                    y = sp.Y,
                    facingOrRest = sp.DirectionOrRest,
                    typeOrCount = sp.SubTypeOrCount,
                    width = sp.Width,
                    height = sp.Height,
                };
            default:
                return new { id = p.Id, kind = p.Thing.GetType().Name };
        }
    }

    private static ImmutableHashSet<int> ResolveTargetObjectIds(JsonObject args, MapState state)
    {
        var allPlaceables = state.Lying.Concat(state.Objects).Concat(state.Exits).Concat(state.PlacedSpawns).ToArray();
        var byId = allPlaceables.ToDictionary(p => p.Id);

        string? nameFilter = GetStr(args, "nameFilter");
        string? kindFilter = GetStr(args, "kindFilter");
        bool hasExplicitSelector = args["ids"] is JsonArray { Count: > 0 } || ParseRect(args["inRect"]) is not null;

        var candidates = new HashSet<int>();
        if (args["ids"] is JsonArray idArr)
            foreach (var n in idArr)
                if (n?.GetValue<int>() is { } id && byId.ContainsKey(id))
                    candidates.Add(id);

        if (ParseRect(args["inRect"]) is { } rect)
        {
            foreach (var p in allPlaceables)
            {
                var (cx, cy) = CellOfThing(state.Places, p.Thing);
                if (cx >= rect.Left && cx <= rect.Right && cy >= rect.Top && cy <= rect.Bottom)
                    candidates.Add(p.Id);
            }
        }

        if (!hasExplicitSelector && (!string.IsNullOrWhiteSpace(nameFilter) || !string.IsNullOrWhiteSpace(kindFilter)))
            foreach (var p in allPlaceables)
                candidates.Add(p.Id);

        var matched = ImmutableHashSet.CreateBuilder<int>();
        foreach (int id in candidates)
        {
            var p = byId[id];
            if (!string.IsNullOrWhiteSpace(kindFilter) && !ThingKindName(p.Thing).Equals(kindFilter, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.IsNullOrWhiteSpace(nameFilter) && !ThingLabel(p.Thing).Contains(nameFilter, StringComparison.OrdinalIgnoreCase))
                continue;
            matched.Add(id);
        }
        return matched.ToImmutable();
    }

    private static string ThingKindName(MapThing thing) => thing switch
    {
        CoverObject { OnGround: true } => "LyingPicture",
        CoverObject => "Picture",
        SceneObject => "Scene",
        EffectObject => "Effect",
        SoundObject => "Sound",
        Exit => "Exit",
        ServerSpawn { Kind: ServerSpawnKind.Generator } => "Monster",
        ServerSpawn => "Npc",
        _ => thing.GetType().Name,
    };

    private static string ThingLabel(MapThing thing) => thing switch
    {
        CoverObject c => $"{c.Ani.Value}:{c.Key.Value}",
        SceneObject s => s.File.Value,
        EffectObject e => e.Name.Value,
        SoundObject s => s.File.Value,
        Exit ex => ex.Number.ToString(CultureInfo.InvariantCulture),
        ServerSpawn sp => $"{sp.Name}:{sp.TypeOrLook}",
        _ => "",
    };

    private static MapState MovePlacedByCells(MapState state, ImmutableHashSet<int> ids, int dx, int dy)
    {
        var places = state.Places;
        MapThing Shift(MapThing t)
        {
            switch (t)
            {
                case CoverObject c:
                    return c with { X = c.X + dx, Y = c.Y + dy };
                case SceneObject s:
                    return s with { X = s.X + dx, Y = s.Y + dy };
                case Exit e:
                    return e with { X = e.X + dx, Y = e.Y + dy };
                case ServerSpawn sp:
                    return sp with { X = Math.Max(0, sp.X + dx), Y = Math.Max(0, sp.Y + dy) };
                case EffectObject ef:
                    var c0 = places.CellMiddle(0, 0);
                    var cd = places.CellMiddle(dx, dy);
                    return ef with { X = ef.X + (int)Math.Round((double)(cd.X - c0.X)), Y = ef.Y + (int)Math.Round((double)(cd.Y - c0.Y)) };
                case SoundObject sn:
                    var s0 = places.CellMiddle(0, 0);
                    var sd = places.CellMiddle(dx, dy);
                    return sn with { X = sn.X + (int)Math.Round((double)(sd.X - s0.X)), Y = sn.Y + (int)Math.Round((double)(sd.Y - s0.Y)) };
                default:
                    return t;
            }
        }

        return state with
        {
            Objects = [.. state.Objects.Select(p => ids.Contains(p.Id) ? p with { Thing = Shift(p.Thing) } : p)],
            Lying = [.. state.Lying.Select(p => ids.Contains(p.Id) ? p with { Thing = Shift(p.Thing) } : p)],
            Exits = [.. state.Exits.Select(p => ids.Contains(p.Id) ? p with { Thing = Shift(p.Thing) } : p)],
            PlacedSpawns = [.. state.PlacedSpawns.Select(p => ids.Contains(p.Id) ? p with { Thing = Shift(p.Thing) } : p)],
        };
    }

    private static MapObject[] ResolveBankPropPool(Library? lib, McpMapSnapshot? snap, string? seedName)
    {
        if (lib is null || snap is null || string.IsNullOrWhiteSpace(seedName))
            return [];
        var seed = lib.Find(seedName)
            .FirstOrDefault(i => i.Name.Equals(seedName, StringComparison.OrdinalIgnoreCase))
            ?? lib.Find(seedName).FirstOrDefault();
        if (seed is null)
            return [];
        var family = AutoKitFinder.FindScatterFamily(seed, lib, snap.Project.Editor.State, snap.Files);
        return [.. family.Select(i => i.Example).OfType<MapObject>().Distinct()];
    }

    private static void StrokeCellsWithPaintTool(PaintTool tool, MapGeometry places, List<(int X, int Y)> cells,
        bool spline = false, bool closedSpline = false)
    {
        if (spline && cells.Count >= 2)
        {
            tool.Shape = PaintShape.Spline;
            foreach (var (cx, cy) in cells)
            {
                var pt = places.CellMiddle(cx, cy);
                var tp = new ToolPoint(pt.X, pt.Y, false, false, false, false);
                tool.Down(tp);
                tool.Up(tp);
            }
            tool.CommitSpline(closed: closedSpline);
            return;
        }
        var p0 = places.CellMiddle(cells[0].X, cells[0].Y);
        tool.Down(new(p0.X, p0.Y, false, false, false, false));
        for (int i = 1; i < cells.Count; i++)
        {
            var pt = places.CellMiddle(cells[i].X, cells[i].Y);
            tool.Move(new(pt.X, pt.Y, false, false, false, false));
        }
        var pEnd = places.CellMiddle(cells[^1].X, cells[^1].Y);
        tool.Up(new(pEnd.X, pEnd.Y, false, false, false, false));
    }

    private static List<(int X, int Y)> CollectTargetCells(JsonObject args, MapGeometry places)
    {
        var list = new List<(int X, int Y)>();
        if (ParseRect(args["rect"]) is { } r)
        {
            int l = Math.Max(0, r.Left), t = Math.Max(0, r.Top);
            int right = Math.Min(places.Width - 1, r.Right), bot = Math.Min(places.Height - 1, r.Bottom);
            for (int y = t; y <= bot; y++)
                for (int x = l; x <= right; x++)
                    list.Add((x, y));
        }
        if (args["circle"] is JsonObject circ)
        {
            int cx = GetInt(circ, "centerX") ?? 0, cy = GetInt(circ, "centerY") ?? 0;
            int rad = Math.Clamp(GetInt(circ, "radius") ?? 1, 0, 500);
            int r2 = rad * rad;
            for (int y = Math.Max(0, cy - rad); y <= Math.Min(places.Height - 1, cy + rad); y++)
                for (int x = Math.Max(0, cx - rad); x <= Math.Min(places.Width - 1, cx + rad); x++)
                    if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= r2)
                        list.Add((x, y));
        }
        foreach (var pt in ParsePoints(args["points"] ?? args["cells"]))
            if (places.Contains(pt.X, pt.Y))
                list.Add(pt);
        return list;
    }

    private static List<(int X, int Y)> CollectStrokePoints(JsonObject args, int stepForRect = 2)
    {
        var pts = ParsePoints(args["points"]);
        if (pts.Count > 0)
            return pts;
        if (ParseRect(args["rect"]) is { } r)
        {
            int step = Math.Max(1, stepForRect);
            bool forward = true;
            for (int y = r.Top; y <= r.Bottom; y += step)
            {
                if (forward)
                    for (int x = r.Left; x <= r.Right; x += step) pts.Add((x, y));
                else
                    for (int x = r.Right; x >= r.Left; x -= step) pts.Add((x, y));
                forward = !forward;
            }
            if (pts.Count == 0)
                pts.Add((r.Left, r.Top));
        }
        return pts;
    }

    private static CellRect? ParseRect(JsonNode? node)
    {
        if (node is not JsonObject o)
            return null;
        int l = GetInt(o, "left") ?? 0, t = GetInt(o, "top") ?? 0;
        int r = GetInt(o, "right") ?? l, b = GetInt(o, "bottom") ?? t;
        return new(Math.Min(l, r), Math.Min(t, b), Math.Max(l, r), Math.Max(t, b));
    }

    private static List<(int X, int Y)> ParsePoints(JsonNode? node)
    {
        var res = new List<(int X, int Y)>();
        if (node is not JsonArray arr)
            return res;
        foreach (var item in arr)
            if (item is JsonObject p && GetInt(p, "x") is { } x && GetInt(p, "y") is { } y)
                res.Add((x, y));
        return res;
    }

    private static SymmetryMode ParseSymmetry(JsonObject args) =>
        TryEnum<SymmetryMode>(GetStr(args, "symmetry")) ?? SymmetryMode.Off;

    private static uint ParseWaterHexColour(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return 0;
        string s = raw.Trim().TrimStart('#');
        if (s.Length == 6 && uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
            return 0xC8000000u | rgb;
        if (s.Length == 8 && uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint argb))
            return argb;
        return 0;
    }

    private static string? GetStr(JsonObject o, string key) =>
        o.TryGetPropertyValue(key, out var n) && n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static int? GetInt(JsonObject o, string key)
    {
        if (!o.TryGetPropertyValue(key, out var n) || n is not JsonValue v)
            return null;
        if (v.TryGetValue<int>(out int i)) return i;
        if (v.TryGetValue<long>(out long l)) return (int)Math.Clamp(l, int.MinValue, int.MaxValue);
        if (v.TryGetValue<double>(out double d)) return (int)Math.Round(d);
        if (v.TryGetValue<string>(out string? s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)) return parsed;
        return null;
    }

    private static double? GetDouble(JsonObject o, string key)
    {
        if (!o.TryGetPropertyValue(key, out var n) || n is not JsonValue v)
            return null;
        if (v.TryGetValue<double>(out double d)) return d;
        if (v.TryGetValue<int>(out int i)) return i;
        if (v.TryGetValue<string>(out string? s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)) return parsed;
        return null;
    }

    private static bool? GetBool(JsonObject o, string key)
    {
        if (!o.TryGetPropertyValue(key, out var n) || n is not JsonValue v)
            return null;
        if (v.TryGetValue<bool>(out bool b)) return b;
        if (v.TryGetValue<string>(out string? s) && bool.TryParse(s, out bool parsed)) return parsed;
        return null;
    }

    private static TEnum? TryEnum<TEnum>(string? text) where TEnum : struct, Enum =>
        !string.IsNullOrWhiteSpace(text) && Enum.TryParse<TEnum>(text.Trim(), ignoreCase: true, out var val) ? val : null;
}
