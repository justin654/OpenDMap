using OpenDMap.Editing;
using OpenDMap.Rendering;
using D = System.ComponentModel.DescriptionAttribute;

namespace OpenDMap.App;

// Tool arguments: McpSchema turns each record's constructor into the tool's JSON Schema, and calls deserialize into it.

internal sealed record NoArgs;
internal sealed record CellPoint([D("Cell X")] int X, [D("Cell Y")] int Y);
internal sealed record CellCircle([D("Center X")] int CenterX = 0, [D("Center Y")] int CenterY = 0, [D("Radius in cells")] int Radius = 1);
internal sealed record CellBox([D("Left cell X")] int Left, [D("Top cell Y")] int Top, [D("Right cell X")] int Right, [D("Bottom cell Y")] int Bottom)
{
    public CellRect Sorted => new(Math.Min(Left, Right), Math.Min(Top, Bottom), Math.Max(Left, Right), Math.Max(Top, Bottom));
}

internal sealed record ListMapsArgs(
    [D("Optional Conquer client folder path (containing Conquer.exe) to open first.")] string? ClientFolder = null,
    [D("Optional substring or numeric MapId filter (e.g. '1002', 'arena', 'twin').")] string Query = "",
    [D("Maximum results to return (1..200, default 50).")] int Limit = 50);

internal sealed record NewMapArgs(
    [D("New map file stem (e.g. 'jade_arena').")] string Name = "custom_map", [D("New numeric MapId (e.g. 9500).")] int MapId = 9500,
    [D("Width in isometric cells (8..2028, e.g. 80).")] int Width = 80, [D("Height in isometric cells (8..2028, e.g. 80).")] int Height = 80,
    [D("Optional existing map name/MapId whose ground (and dimensions) to start from; omit for a blank custom width × height canvas.")] string? GroundOf = null);

internal sealed record OpenMapArgs(
    [D("Optional Conquer client folder path to open if none is open yet.")] string? ClientFolder = null,
    [D("Existing client map name or numeric MapId (e.g. '1002' or 'arena').")] string? MapNameOrId = null,
    [D("Path to an existing .odmap project file to open.")] string? ProjectPath = null,
    [D("Create a new map instead of opening an existing one.")] NewMapArgs? CreateNew = null,
    [D("Discard unsaved edits on the currently open map if true (default false).")] bool DiscardUnsaved = false);

internal sealed record SearchLibraryArgs(
    [D("Search keywords (e.g. 'tree', 'wall', 'storekeeper', 'pharmacist', 'pheasant', 'guard'). Empty lists top used assets.")] string Query = "",
    [D("Optional asset kind filter.")] LibraryKind? Kind = null,
    [D("If true, restrict to assets already placed on the open map.")] bool OnlyInMap = false,
    [D("Maximum items to return (1..150, default 40).")] int Limit = 40);

internal sealed record SearchTexturesArgs(
    [D("Search keywords (e.g. 'grass', 'stone', 'sand', 'tile').")] string Query = "",
    [D("Maximum textures to return (1..100, default 30).")] int Limit = 30);

internal sealed record RenderArgs(
    [D("Optional cell X to center the camera on (omit for whole-map overview).")] int? CenterX = null,
    [D("Optional cell Y to center the camera on (omit for whole-map overview).")] int? CenterY = null,
    [D("Camera zoom when centerX/centerY are set (0.15..4.0, default 0.85).")] double Zoom = 0.85,
    [D("Output PNG width in pixels (256..2048, default 1024).")] int Width = 1024,
    [D("Output PNG height in pixels (256..2048, default 640).")] int Height = 640,
    [D("Optional diagnostic overlays: Blocked, Heights, GroundTypes, Exits, Effects, Sounds, Grid.")] MapLayers[]? Overlays = null,
    [D("If true, hides Exit and Server Spawn marker labels for a cleaner map render.")] bool HideMarkers = false,
    [D("Optional animation timestamp in milliseconds for 3D .c3 effects and animated sprites (default 1200).")] int TimeMs = 1200,
    [D("Optional cell X from which to compute and draw the Conquer 16-cell walk/jump reachability overlay.")] int? JumpStartX = null,
    [D("Optional cell Y for the 16-cell jump reachability overlay.")] int? JumpStartY = null);

internal sealed record InspectArgs(
    [D("Left cell X (inclusive).")] int Left, [D("Top cell Y (inclusive).")] int Top,
    [D("Right cell X (inclusive).")] int Right, [D("Bottom cell Y (inclusive).")] int Bottom);

internal sealed record FocusArgs(
    [D("Target cell X.")] int CellX, [D("Target cell Y.")] int CellY, [D("Optional zoom level (0.1..4.0).")] double? Zoom = null,
    [D("Optional placed object IDs to select.")] int[]? SelectIds = null);

internal sealed record EditCellsArgs(
    [D("Cell property to edit.")] CellField Field,
    [D("Value to set or delta to raise/lower (e.g. 1 to block, 0 to unblock).")] int Value,
    [D("How to apply value ('Set' for all fields, or 'Raise'/'Lower' for Height).")] HeightMode Mode = HeightMode.Set,
    [D("Optional cell rectangle { left, top, right, bottom }.")] CellBox? Rect = null,
    [D("Optional circular cell region { centerX, centerY, radius }.")] CellCircle? Circle = null,
    [D("Optional explicit array of { x, y } cells.")] CellPoint[]? Cells = null,
    [D("Optional live symmetry mirror mode.")] SymmetryMode Symmetry = SymmetryMode.Off);

/// <summary>What paint_ground and paint_water share.</summary>
internal interface IStrokeArgs
{
    CellPoint[]? Points { get; }
    CellBox? Rect { get; }
    int Size { get; }
    int Soft { get; }
    int Strength { get; }
    string? EdgeTexture { get; }
    int EdgeSize { get; }
    CliffStyle CliffStyle { get; }
    bool? HardEdge { get; }
    bool? OrganicEdge { get; }
    bool Spline { get; }
    bool ClosedSpline { get; }
    string? BankPropSeed { get; }
    int BankSpacing { get; }
    bool Stochastic { get; }
    bool Erase { get; }
    SymmetryMode Symmetry { get; }
}

internal sealed record PaintGroundArgs(
    [D("Texture name from search_textures (or 'Hole' to cut empty sky reveal; ignored when erase=true).")] string TextureName = "",
    [D("Polyline of { x, y } cell coordinates to stroke along.")] CellPoint[]? Points = null,
    [D("Alternative cell rectangle { left, top, right, bottom } to paint across.")] CellBox? Rect = null,
    [D("Brush diameter in cells (1..50, default 5).")] int Size = 5,
    [D("Soft edge feathering percent (0..100, default 55). When edgeTexture is set, blends inner material into the rim.")] int Soft = 55,
    [D("Opacity/strength percent (1..100, default 100).")] int Strength = 100,
    [D("Snap to crisp 16px ground squares without feathering (default false).")] bool Squares = false,
    [D("On blended .pux grounds, paint pixels so soft and strength apply, instead of whole cell corners (default true).")] bool Fine = true,
    [D("Optional outer border/rim texture name or sampled .dds path (e.g. 'canyon/canyon 01', 'desert/sand 10000') so islands/paths have a solid material rim instead of fading out.")] string? EdgeTexture = null,
    [D("Outer border/rim thickness in cells around the brush (1..15, default 2).")] int EdgeSize = 2,
    [D("2.5D vertical world-cliff silhouette and rock relief shader over empty sky (default 'Rocky').")] CliffStyle CliffStyle = CliffStyle.Rocky,
    [D("Crisp non-faded outer cliff against empty sky while blending naturally into existing land (default true when edgeTexture is set).")] bool? HardEdge = null,
    [D("World-space rocky/natural coastline irregularity so edges don't look like geometric ovals (default true when edgeTexture is set).")] bool? OrganicEdge = null,
    [D("If true, fits a smooth centripetal Catmull-Rom curve through 'points' for natural winding roads or mountain trails (default false).")] bool Spline = false,
    [D("If true with spline=true, closes the curve into a smooth continuous loop (default false).")] bool ClosedSpline = false,
    [D("Optional library prop seed name (e.g. 'tree12', 'flower39', 'nin-rock54') to scatter along both left and right road shoulders.")] string? BankPropSeed = null,
    [D("Cell spacing between roadside props when bankPropSeed is set (2..24, default 4).")] int BankSpacing = 4,
    [D("If true, synthesizes a 1024×1024 histogram-preserving stochastic super-tile (Heitz & Neyret) to eliminate repeating 256px grid patterns (default false).")] bool Stochastic = false,
    [D("If true, soft-erases painted ground back to the original ground.")] bool Erase = false,
    [D("Optional live symmetry mirror mode.")] SymmetryMode Symmetry = SymmetryMode.Off) : IStrokeArgs;

internal sealed record PaintWaterArgs(
    [D("Polyline of { x, y } cell coordinates to stroke water along.")] CellPoint[]? Points = null,
    [D("Alternative cell rectangle { left, top, right, bottom } to fill with water.")] CellBox? Rect = null,
    [D("Brush diameter in cells (1..50, default 5).")] int Size = 5,
    [D("Shoreline softness percent (0..100, default 65; tightened automatically when edgeTexture + hardEdge are active).")] int Soft = 65,
    [D("Water strength percent (1..100, default 100).")] int Strength = 100,
    [D("Automatically block cells under deep water (default true).")] bool Blocks = true,
    [D("Optional custom water tint hex '#RRGGBB' or '#AARRGGBB'.")] string? ColourHex = null,
    [D("Optional shoreline bank/riverbed texture name or sampled .dds path (e.g. 'island/lake 00', 'desert/sand 10000') painted around and under shallow water.")] string? EdgeTexture = null,
    [D("Shoreline bank thickness in cells outside the water (1..15, default 2).")] int EdgeSize = 2,
    [D("2.5D vertical world-cliff silhouette if water bank meets empty sky (default 'Rocky').")] CliffStyle CliffStyle = CliffStyle.Rocky,
    [D("Crisp outer bank against empty sky while blending softly into surrounding land (default true when edgeTexture is set).")] bool? HardEdge = null,
    [D("Natural coastline coves/ripples instead of a geometric oval (default true when edgeTexture is set).")] bool? OrganicEdge = null,
    [D("If true, fits a smooth centripetal Catmull-Rom curve through 'points' for natural winding rivers or creeks (default false).")] bool Spline = false,
    [D("If true with spline=true, closes the curve into a smooth continuous moat or ring lake (default false).")] bool ClosedSpline = false,
    [D("Optional library prop seed name (e.g. 'tree12', 'flower39', 'nin-rock54') to scatter along both riverbanks.")] string? BankPropSeed = null,
    [D("Cell spacing between riverbank props when bankPropSeed is set (2..24, default 4).")] int BankSpacing = 4,
    [D("If true, synthesizes a 1024×1024 histogram-preserving stochastic super-tile for water and shoreline bank textures (default false).")] bool Stochastic = false,
    [D("If true, soft-erases painted water back to dry land.")] bool Erase = false,
    [D("Optional live symmetry mirror mode.")] SymmetryMode Symmetry = SymmetryMode.Off) : IStrokeArgs;

internal enum PlaceKind { Picture, Scene, Effect, Sound, Exit, Npc, Monster }

internal sealed record PlaceItem(
    [D("Asset kind.")] PlaceKind Kind,
    [D("Cell X (or optional world pixel X if worldPixels=true for Effect/Sound).")] int X,
    [D("Cell Y (or optional world pixel Y if worldPixels=true for Effect/Sound).")] int Y,
    [D("Key/name or numeric NPC/Monster ID (e.g. 'tree12', 'Storekeeper', 'Pharmacist', 'Pheasant', 'Guard').")] string Name = "",
    [D("Optional custom in-game display name for Npc/Monster (e.g. 'Market Alchemist' while using 'Pharmacist' mesh).")] string? Label = null,
    [D("Optional .ani/.json table for Picture (auto-resolved from library if omitted).")] string? Ani = null,
    [D("If true for Effect/Sound, x and y are world pixels instead of cell coordinates.")] bool WorldPixels = false,
    [D("For Picture on format 1006+: place flat on Lying layer below players.")] bool? OnGround = null,
    [D("Optional custom sprite OffsetX in pixels (uses library/sprite default if omitted).")] int? OffsetX = null,
    [D("Optional custom sprite OffsetY in pixels (uses library/sprite default if omitted).")] int? OffsetY = null,
    [D("For Npc: 8-way Conquer compass facing direction 0..7 (default 1).")] int? Facing = null,
    [D("For Npc: cq_npc type column (default 2 = Shopkeeper/Talker).")] int? NpcType = null,
    [D("For Monster: cq_generator spawn box width CX in cells (default 6).")] int? Width = null,
    [D("For Monster: cq_generator spawn box height CY in cells (default 6).")] int? Height = null,
    [D("For Monster: max_per_gen count (default 10).")] int? MaxCount = null, [D("For Monster: respawn rest_secs (default 30).")] int? RestSeconds = null,
    [D("For Sound: audible hearing radius in world pixels (default 1200).")] int Range = 1200, [D("For Sound: volume 1..100 (default 85).")] int Volume = 85,
    [D("For Exit: portal passway index.")] int? ExitNumber = null,
    [D("If true, also marks the anchor cell (x, y) as blocked.")] bool BlockCell = false);

internal sealed record PlaceArgs(
    [D("Objects to place (max 1000 per call).")] PlaceItem[]? Items,
    [D("Optional live symmetry mirror mode.")] SymmetryMode Symmetry = SymmetryMode.Off);

internal enum ObjectAction { Delete, Move, Transform, MakeScene, SetTint, SetAmbientLight, SetGroundTint, SetLayerTint }
internal enum ThingKind { Picture, LyingPicture, Scene, Effect, Sound, Exit, Npc, Monster }

internal sealed record ModifyArgs(
    [D("Operation to perform.")] ObjectAction Action,
    [D("Explicit placed object IDs (from inspect_area or place_objects). Note: IDs renumber when reopening a .odmap/.DMap file.")] int[]? Ids = null,
    [D("Alternative cell rectangle selecting matching objects inside { left, top, right, bottom }.")] CellBox? InRect = null,
    [D("Optional case-insensitive substring filter on object key/file/effect/NPC name (e.g. 'Storekeeper', 'c-city20', 'tree'). Can be used alone or combined with ids/inRect.")] string? NameFilter = null,
    [D("Optional object kind filter (can be used alone or combined with ids/inRect).")] ThingKind? KindFilter = null,
    [D("Cell X offset for Move.")] int DeltaX = 0, [D("Cell Y offset for Move.")] int DeltaY = 0,
    [D("For Transform: mirror horizontally (bakes deduplicated odm-* client sprite).")] bool FlipHorizontal = false,
    [D("For Transform: mirror vertically.")] bool FlipVertical = false,
    [D("For Transform: rotation angle in degrees (-180..180).")] double RotateDegrees = 0,
    [D("For Transform: scale factor (0.25..3.0, default 1.0).")] double Scale = 1,
    [D("For SetTint / SetGroundTint / SetLayerTint ('#AARRGGBB' or '#RRGGBB') or SetAmbientLight ('#RRGGBB').")] string? TintHex = null,
    [D("Optional .OtherData Light value (0..255; 128 = 1.0x normal, 255 = 2.0x overbright) for SetTint / SetGroundTint / SetLayerTint.")] int? Light = null,
    [D("For SetLayerTint: >= 0 targets parallax [SceneLayer{N}], -1 (default) targets standing [InteractiveLayer0], -2 targets lying [TerrainLayer0].")] int? LayerIndex = null);

internal sealed record AutotileArgs(
    [D("Saved preset name or any library Picture key (e.g. 'ct057', 'altar04', 'wall11a').")] string SeedOrPreset,
    [D("Autotile construction shape.")] KitShape Shape,
    [D("For Room (or Line from top-left to bottom-right): { left, top, right, bottom }.")] CellBox? Rect = null,
    [D("For Line (2 points) or Path (2+ corner points): array of { x, y } cells.")] CellPoint[]? Points = null,
    [D("For Path: connect last point back to first point (default false).")] bool Closed = false,
    [D("For Line L-corners: flip which way the corner bends.")] bool FlipBend = false,
    [D("Automatically block wall perimeter cells (default true).")] bool Blocks = true,
    [D("Optional live symmetry mirror mode.")] SymmetryMode Symmetry = SymmetryMode.Off);

internal sealed record ScatterArgs(
    [D("Seed library item name (e.g. 'tree12', 'flower39', 'nin-rock54').")] string SeedName,
    [D("Optional extra library item names to mix into the scatter pool (e.g. mixing bushes with flowers).")] string[]? ExtraNames = null,
    [D("Polyline of { x, y } cells to brush along.")] CellPoint[]? Points = null,
    [D("Alternative cell rectangle { left, top, right, bottom } to scatter across.")] CellBox? Rect = null,
    [D("Scatter brush diameter in cells (1..30, default 6).")] int BrushSize = 6,
    [D("Minimum Euclidean cell spacing between props (1..20, default 4).")] int Spacing = 4,
    [D("Block anchor cells under scattered trunks/rocks (default false).")] bool Blocks = false,
    [D("Optional deterministic integer RNG seed.")] int? RandomSeed = null,
    [D("Optional live symmetry mirror mode.")] SymmetryMode Symmetry = SymmetryMode.Off);

internal sealed record AuditArgs(
    [D("Optional walkable start cell X for 16-cell jump reachability & leak analysis (defaults to map center).")] int? JumpStartX = null,
    [D("Optional walkable start cell Y for 16-cell jump analysis.")] int? JumpStartY = null);

internal enum SpawnAction { List, Add, Remove, Clear, Import, PortalGraph, Regions }

internal sealed record SpawnItem(
    [D("Spawn kind.")] ServerSpawnKind Kind, [D("Descriptive label (e.g. 'Arena Guard', 'Bandit Zone').")] string? Name,
    [D("Cell X.")] int X, [D("Cell Y.")] int Y, [D("Optional explicit database row ID (0 = auto).")] int EntityId = 0,
    [D("For Generator: spawn rectangle width CX in cells (default 8).")] int? Width = null,
    [D("For Generator: spawn rectangle height CY in cells (default 8).")] int? Height = null,
    [D("NPC lookface, Monster cq_monstertype ID, or Exit portal index.")] int TypeOrLook = 1000,
    [D("NPC type (e.g. 2) or max monsters in zone.")] int SubTypeOrCount = 2,
    [D("NPC facing (0..7) or generator respawn seconds.")] int? DirectionOrRest = null,
    [D("For Passway/Revive: destination MapId.")] int TargetMapId = 1002,
    [D("For Passway/Revive: destination cell X.")] int TargetX = 430, [D("For Passway/Revive: destination cell Y.")] int TargetY = 380);

internal sealed record SpawnArgs(
    [D("Operation to run ('List' and 'PortalGraph' are read-only; Add/Remove/Clear/Import require edit permission).")] SpawnAction Action,
    [D("Export output text format to include in the response.")] ServerExportFormat Format = ServerExportFormat.Sql,
    [D("For Remove: spawn name to remove.")] string RemoveName = "",
    [D("For Import or PortalGraph: raw MySQL INSERT INTO cq_passway / cq_npc / cq_generator SQL, CSV, or JSON text.")] string ImportText = "",
    [D("For Add: server spawns to add.")] SpawnItem[]? Spawns = null);

internal sealed record SaveArgs(
    [D("Optional destination path to save the .odmap project file.")] string? ProjectPath = null,
    [D("Optional destination path to write the standalone server .DMap file.")] string? ServerDMapPath = null,
    [D("Optional destination path to write MySQL server spawns (.sql).")] string? SqlPath = null,
    [D("Optional destination path to write the DXT1 .dds minimap radar texture.")] string? MinimapDdsPath = null,
    [D("Optional destination path to write a rendered whole-map PNG overview.")] string? PngPath = null);
