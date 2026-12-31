using System.Collections.Immutable;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>Multi-piece prefabs, smart kit grabbing from map selections, and autotiling lines, paths, and rooms.</summary>
public sealed class PresetTests : ToolTestBase
{
    private static Preset SampleWallKit(int step = 2) => new()
    {
        Name = "City Wall",
        Kind = PresetKind.Kit,
        AlongX = PresetUnit.OfSingle(TinyClient.Picture("WallX", 0, 0)),
        StepX = step,
        AlongY = PresetUnit.OfSingle(TinyClient.Picture("WallY", 0, 0)),
        StepY = step,
        CornerTop = PresetUnit.OfSingle(TinyClient.Picture("CornerTop", 0, 0)),
        CornerRight = PresetUnit.OfSingle(TinyClient.Picture("CornerRight", 0, 0)),
        CornerBottom = PresetUnit.OfSingle(TinyClient.Picture("CornerBottom", 0, 0)),
        CornerLeft = PresetUnit.OfSingle(TinyClient.Picture("CornerLeft", 0, 0)),
        Floors = [PresetUnit.OfSingle(TinyClient.Picture("FloorA", 0, 0) with { OnGround = true }),
            PresetUnit.OfSingle(TinyClient.Picture("FloorB", 0, 0) with { OnGround = true })],
        FloorStepX = 2,
        FloorStepY = 2,
        Blocks = true,
    };

    [Fact]
    public void Smart_grabber_merges_stacked_slices_and_detects_strides_corners_and_floors()
    {
        var state = MapState.From(TinyClient.Map(1006, 30, 30));
        // Stacked 2-slice wall along X (step 3) and along Y (step 2), plus top corner and lying floor tiles
        Placed[] placed =
        [
            new(1, TinyClient.Picture("CornerN", 4, 4)),
            // Along X at y=4: x=7 and x=10 (step 3), each stacked with a roof!
            new(2, TinyClient.Picture("WallBaseX", 7, 4)),
            new(3, TinyClient.Picture("WallRoofX", 7, 4)),
            new(4, TinyClient.Picture("WallBaseX", 10, 4)),
            new(5, TinyClient.Picture("WallRoofX", 10, 4)),
            // Along Y at x=4: y=6 and y=8 (step 2)
            new(6, TinyClient.Picture("FenceY", 4, 6)),
            new(7, TinyClient.Picture("FenceY", 4, 8)),
            // Floor tiles inside
            new(8, TinyClient.Picture("Tile", 6, 6) with { OnGround = true }),
            new(9, TinyClient.Picture("Tile", 8, 6) with { OnGround = true }),
        ];

        var kit = PresetGrabber.GuessKit(state, placed, "Castle");
        Assert.Equal((3, 2), (kit.StepX, kit.StepY));
        Assert.Equal(2, kit.AlongX!.Pieces.Length); // stacked base + roof kept together!
        Assert.Single(kit.AlongY!.Pieces);
        Assert.Equal("CornerN", ((CoverObject)kit.CornerTop!.Pieces[0].Thing).Key.Value);
        Assert.Single(kit.Floors);
        Assert.Equal(2, kit.FloorStepX);

        // JSON round-trip preserves everything
        byte[] bytes = PresetStore.WriteBytes([kit]);
        var again = Assert.Single(PresetStore.ReadBytes(bytes));
        Assert.Equal((kit.Name, kit.StepX, kit.StepY, 2), (again.Name, again.StepX, again.StepY, again.AlongX!.Pieces.Length));
    }

    [Fact]
    public void Place_tool_autotiles_lines_paths_and_rooms_with_blocked_cells()
    {
        var editor = Editor(1006);
        var tool = new PlaceTool(editor) { Preset = SampleWallKit(step: 2), Shape = KitShape.Line, Blocks = true };

        // 1. L-bend Line drag from (4, 4) to (8, 8): places CornerRight at bend (8, 4), AlongX along y=4, AlongY along x=8, and blocks cells
        Drag(tool, At(4, 4), At(8, 8));
        Assert.Equal("Build City Wall", editor.UndoName);
        Assert.Contains(editor.State.Objects, o => o.Thing is CoverObject { Key.Value: "CornerRight", X: 8, Y: 4 });
        Assert.Contains(editor.State.Objects, o => o.Thing is CoverObject { Key.Value: "WallX", Y: 4 });
        Assert.Contains(editor.State.Objects, o => o.Thing is CoverObject { Key.Value: "WallY", X: 8 });
        Assert.True(editor.State.Cells[6, 4].IsBlocked && editor.State.Cells[8, 6].IsBlocked);
        editor.Undo();

        // 2. Click-to-click Path mode: (2, 2) -> (6, 2) -> (6, 6), finished with Right-click
        tool.Shape = KitShape.Path;
        tool.Down(At(2, 2));
        tool.Up(At(2, 2));
        tool.Down(At(6, 2));
        tool.Up(At(6, 2));
        tool.Down(At(6, 6));
        tool.Up(At(6, 6));
        Assert.True(tool.HasPathInProgress);
        tool.Down(At(6, 6, rightButton: true)); // finishes path without dropping preset
        Assert.False(tool.HasPathInProgress);
        Assert.NotNull(tool.Preset);
        Assert.Contains(editor.State.Objects, o => o.Thing is CoverObject { Key.Value: "CornerRight", X: 6, Y: 2 });
        editor.Undo();

        // 3. Room mode: drag (4, 4) to (8, 8) builds all 4 corners, 4 walls, checkerboard lying floor, and blocked perimeter
        tool.Shape = KitShape.Room;
        Drag(tool, At(4, 4), At(8, 8));
        string[] keys = [.. editor.State.Objects.Select(o => o.Thing).OfType<CoverObject>().Select(c => c.Key.Value)];
        Assert.Contains("CornerTop", keys);
        Assert.Contains("CornerRight", keys);
        Assert.Contains("CornerBottom", keys);
        Assert.Contains("CornerLeft", keys);
        string[] floorKeys = [.. editor.State.Lying.Select(o => o.Thing).OfType<CoverObject>().Select(c => c.Key.Value)];
        Assert.Contains("FloorA", floorKeys);
        Assert.Contains("FloorB", floorKeys);
        Assert.True(editor.State.Cells[4, 4].IsBlocked && editor.State.Cells[8, 8].IsBlocked);
        Assert.False(editor.State.Cells[6, 6].IsBlocked); // interior floor remains walkable!
    }

    [Fact]
    public Task Visual_kit_builder_dialog_creates_kit_and_builds_room_in_window() => Headless.Run(async () =>
    {
        using var client = TinyClient.WithGrounds(TinyKind.Json);
        using var b = new WindowFixture(client.Folder, realDialogs: true);
        await b.Open("mud");
        await Until(() => b.Get<LibraryPanel>("Things").Library is not null, "library loaded");

        // Select two objects on the map and press Ctrl+Shift+K to open PresetDialog
        b.Key(Key.V);
        b.Editor.Selection = [b.State.Objects[0].Id, b.State.Objects[1].Id];
        b.Key(Key.K, Ctrl | Shift);
        var dialog = await b.Dialog<PresetDialog>();
        dialog.UpdateLayout();

        // Switch to Autotile kit, assign a piece from the inline picker into Floor 1 too, and save
        Click(dialog, dialog.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "KitChoice"));
        Type(dialog, Named<TextBox>(dialog, "PresetNameBox"), "Garden Fence");
        Click(dialog, Named<Border>(dialog, "SlotFloor1"));
        var picker = Named<ListBox>(dialog, "PickerList");
        await Until(() => picker.GetVisualDescendants().OfType<ListBoxItem>().Any(), "picker items");
        Click(dialog, picker.GetVisualDescendants().OfType<ListBoxItem>().First());
        dialog.UpdateLayout();
        Headless.Shoot(dialog, "preset-dialog");
        await Click(dialog, "Save preset");
        await Until(() => !dialog.IsVisible, "dialog closed");
        await b.Ready();

        // Now Place tool holds Garden Fence in Kit mode! Switch to Room (key 3) and drag an enclosure on the map
        Assert.Equal("Garden Fence", b.Map.Tools.Place.Preset?.Name);
        b.Key(Key.D3); // Room mode
        Assert.Equal(KitShape.Room, b.Map.Tools.Place.Shape);
        int before = b.State.Objects.Length;
        b.Drag(b.At(5, 10), b.At(9, 14));
        await b.Settled();
        b.Picture("preset-room");
        Assert.Equal("Build Garden Fence", b.Editor.UndoName);
        Assert.True(b.State.Objects.Length > before + 4);
        Assert.True(b.State.Cells[5, 10].IsBlocked);
    });

    /// <summary>Synthesizes realistic isometric /, \, and ∨ corner wall TGA sprites (64 px = 2-cell stride).</summary>
    private static byte[] IsoSpriteTga(int width, int height, uint argb, Func<int, (int Top, int Bot)?> columnSpan)
    {
        var w = new ByteWriter();
        // Uncompressed 32-bit top-down TGA header (matching TinyClient.Tga)
        w.U8(0); w.U8(0); w.U8(2);
        for (int i = 0; i < 9; i++) w.U8(0);
        w.U16((ushort)width); w.U16((ushort)height);
        w.U8(32); w.U8(0x28);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                w.U32(columnSpan(x) is var (top, bot) && y >= top && y <= bot ? argb : 0u);
        return w.ToArray();
    }

    private static void WriteFenceFamilies(TinyClient tiny)
    {
        // '/' wall (64px wide = 2 cells along Y): bottom rises from y=82 at x=0 to y=50 at x=63 (slope = -0.5)
        static byte[] SlashWall(uint col, int wallH = 36) => IsoSpriteTga(64, 96, col, x =>
        {
            int bot = 82 - x / 2;
            return (bot - wallH, bot);
        });
        // '\' wall (64px wide = 2 cells along X): bottom descends from y=50 at x=0 to y=82 at x=63 (slope = +0.5)
        static byte[] BackslashWall(uint col, int wallH = 36) => IsoSpriteTga(64, 96, col, x =>
        {
            int bot = 50 + x / 2;
            return (bot - wallH, bot);
        });
        // '∨' bottom corner: descends left->mid, ascends mid->right
        static byte[] VCorner(uint col, int wallH = 36) => IsoSpriteTga(64, 96, col, x =>
        {
            int bot = x <= 32 ? 66 + x / 2 : 82 - (x - 32) / 2;
            return (bot - wallH, bot);
        });

        // 1) o-f01-wall01/02 (brown wood) vs o-f01-wall11/12 (green iron bars) in same prefix!
        tiny.Write("data/of_wood_y.tga", SlashWall(0xFF8B5A2B));
        tiny.Write("data/of_wood_x.tga", BackslashWall(0xFF8B5A2B));
        tiny.Write("data/of_iron_y.tga", SlashWall(0xFF2E6B4E));
        tiny.Write("data/of_iron_x.tga", BackslashWall(0xFF2E6B4E));

        // 2) Multi-slice roofed wall: wall11a+wall11b ('/'), wall18a+wall18b ('\'), wall12a+wall12b ('∨' corner)
        tiny.Write("data/wall11a.tga", SlashWall(0xFF556666, 38));
        tiny.Write("data/wall11b.tga", SlashWall(0xFF3366AA, 16));
        tiny.Write("data/wall18a.tga", BackslashWall(0xFF556666, 38));
        tiny.Write("data/wall18b.tga", BackslashWall(0xFF3366AA, 16));
        tiny.Write("data/wall12a.tga", VCorner(0xFF556666, 38));
        tiny.Write("data/wall12b.tga", VCorner(0xFF3366AA, 16));

        // 3) Organic rock blob (nin-rock54) — must NOT be mistaken for a wall kit!
        tiny.Write("data/rock54.tga", IsoSpriteTga(64, 64, 0xFF777766, x =>
            x is >= 8 and <= 56 ? (16, 52) : null));

        // Append entries into ani/test.ani (TinyKind.Ani)
        string extraAni =
            "[o-f01-wall01]\r\nFrameAmount=1\r\nFrame0=data/of_wood_y.tga\r\n\r\n" +
            "[o-f01-wall02]\r\nFrameAmount=1\r\nFrame0=data/of_wood_x.tga\r\n\r\n" +
            "[o-f01-wall11]\r\nFrameAmount=1\r\nFrame0=data/of_iron_y.tga\r\n\r\n" +
            "[o-f01-wall12]\r\nFrameAmount=1\r\nFrame0=data/of_iron_x.tga\r\n\r\n" +
            "[wall11a]\r\nFrameAmount=1\r\nFrame0=data/wall11a.tga\r\n\r\n" +
            "[wall11b]\r\nFrameAmount=1\r\nFrame0=data/wall11b.tga\r\n\r\n" +
            "[wall18a]\r\nFrameAmount=1\r\nFrame0=data/wall18a.tga\r\n\r\n" +
            "[wall18b]\r\nFrameAmount=1\r\nFrame0=data/wall18b.tga\r\n\r\n" +
            "[wall12a]\r\nFrameAmount=1\r\nFrame0=data/wall12a.tga\r\n\r\n" +
            "[wall12b]\r\nFrameAmount=1\r\nFrame0=data/wall12b.tga\r\n\r\n" +
            "[nin-rock54]\r\nFrameAmount=1\r\nFrame0=data/rock54.tga\r\n\r\n";
        byte[] existing = tiny.Read("ani/test.ani");
        tiny.Write("ani/test.ani", [.. existing, .. Encoding.ASCII.GetBytes(extraAni)]);
    }

    [Fact]
    public void Auto_kit_finder_groups_naming_families_splits_styles_pairs_roofs_and_ignores_rocks()
    {
        using var tiny = new TinyClient(TinyKind.Ani);
        WriteFenceFamilies(tiny);
        using var client = tiny.Open();
        var library = Library.Gather(client, null, TestContext.Current.CancellationToken);

        var found = AutoKitFinder.FindAll(client, client, library, stop: TestContext.Current.CancellationToken);

        // Should discover the two separate o-f01-wall sub-styles (wood 01+02 and iron 11+12) + the roofed wall (11a/b + 18a/b + 12a/b)
        Assert.DoesNotContain(found, k => k.Kit.Name.Contains("rock", StringComparison.OrdinalIgnoreCase));

        var wood = Assert.Single(found, k => HasPiece(k.Kit.AlongY, "o-f01-wall01"));
        Assert.True(HasPiece(wood.Kit.AlongX, "o-f01-wall02"));
        Assert.Equal((2, 2), (wood.Kit.StepY, wood.Kit.StepX));

        var iron = Assert.Single(found, k => HasPiece(k.Kit.AlongY, "o-f01-wall11"));
        Assert.True(HasPiece(iron.Kit.AlongX, "o-f01-wall12"));

        var roofed = Assert.Single(found, k => HasPiece(k.Kit.AlongY, "wall11a"));
        Assert.Equal(2, roofed.Kit.AlongY!.Pieces.Length); // wall11a + wall11b paired automatically!
        Assert.True(HasPiece(roofed.Kit.AlongY, "wall11b"));
        Assert.True(HasPiece(roofed.Kit.AlongX, "wall18a") && HasPiece(roofed.Kit.AlongX, "wall18b"));
        Assert.True(HasPiece(roofed.Kit.CornerBottom, "wall12a") && HasPiece(roofed.Kit.CornerBottom, "wall12b"));

        // BuildForItem from a single piece ("o-f01-wall12") finds its '/' partner ("o-f01-wall11") automatically
        var seedItem = library.Find("o-f01-wall12", LibraryKind.Picture).Single();
        var built = AutoKitFinder.BuildForItem(seedItem, client, client, library);
        Assert.True(HasPiece(built.AlongY, "o-f01-wall11") && HasPiece(built.AlongX, "o-f01-wall12"));

        static bool HasPiece(PresetUnit? unit, string key) =>
            unit is not null && unit.Pieces.Any(p => p.Thing is CoverObject c
                && c.Key.Value.Equals(key, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public Task Auto_find_kits_dialog_discovers_client_fences_and_adds_them_ready_to_draw() => Headless.Run(async () =>
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        WriteFenceFamilies(tiny);
        using var b = new WindowFixture(tiny.Folder, realDialogs: true);
        await b.Open("mud");
        await Until(() => b.Get<LibraryPanel>("Things").Library is not null, "library loaded");

        // Press Ctrl+Alt+K to open AutoKitDialog
        b.Key(Key.K, Ctrl | Alt);
        var dialog = await b.Dialog<AutoKitDialog>();
        var list = Named<ListBox>(dialog, "AutoKitList");
        await Until(() => list.ItemCount >= 3, "kits discovered");
        dialog.UpdateLayout();
        Headless.Shoot(dialog, "auto-kit-dialog");

        // Click the primary accent button ("Add 3 kits")
        var addBtn = dialog.GetVisualDescendants().OfType<Button>().Single(btn => btn.IsDefault);
        Assert.True(addBtn.IsEnabled);
        Click(dialog, addBtn);
        await Until(() => !dialog.IsVisible, "dialog closed");
        await b.Ready();

        Assert.True(b.Window.Presets.All.Count >= 3);
        Assert.NotNull(b.Map.Tools.Place.Preset);
        Assert.Equal(PresetKind.Kit, b.Map.Tools.Place.Preset!.Kind);
    });

    [Fact]
    public void Sub_cell_tga_walls_strip_extensions_reject_cut_posts_and_stitch_all_four_room_walls_seamlessly()
    {
        var ct = TestContext.Current.CancellationToken;
        using var tiny = new TinyClient(TinyKind.Ani);

        // 68px-wide '/' wall (ct057.tga) and 69px-wide '\' wall (ct055.tga) inside 128x128 canvases (non-multiple of 32px!)
        tiny.Write("data/ct057.tga", IsoSpriteTga(128, 128, 0xFFD0D4D8, x => x <= 67 ? (80 - x / 2, 118 - x / 2) : null));
        tiny.Write("data/ct055.tga", IsoSpriteTga(128, 128, 0xFFD0D4D8, x => x <= 68 ? (46 + x / 2, 84 + x / 2) : null));
        // Razor-cut border fragment (ct023.tga: flush against x=0..27 and y=127) — must NOT be picked as Post!
        tiny.Write("data/ct023.tga", IsoSpriteTga(128, 128, 0xFFD0D4D8, x => x <= 27 ? (40, 127) : null));

        string extraAni =
            "[ct057.tga]\r\nFrameAmount=1\r\nFrame0=data/ct057.tga\r\n\r\n" +
            "[ct055.tga]\r\nFrameAmount=1\r\nFrame0=data/ct055.tga\r\n\r\n" +
            "[ct023.tga]\r\nFrameAmount=1\r\nFrame0=data/ct023.tga\r\n\r\n";
        tiny.Write("ani/test.ani", [.. tiny.Read("ani/test.ani"), .. Encoding.ASCII.GetBytes(extraAni)]);

        // Place a repeating run of ct055.tga (69px stride) and ct057.tga (68px stride) + 1 accidental single-cell overlap on (10, 6)
        var places = new MapGeometry(30, 30);
        var mapObjects = new List<MapObject>();
        for (int k = 0; k < 4; k++)
        {
            int tlX = places.CellMiddle(8, 6).X + k * 69;
            int tlY = places.CellMiddle(8, 6).Y - 90 + k * 34;
            int cx = 8 + k * 2;
            var mid = places.CellMiddle(cx, 6);
            mapObjects.Add(new CoverObject
            {
                Ani = new(260, "ani/test.ani"), Key = new(128, "ct055.tga"),
                X = cx, Y = 6, BaseWidth = 3, BaseHeight = 1, OffsetX = mid.X - tlX, OffsetY = mid.Y - tlY,
            });
        }
        // Accidental 1-off co-located piece on (10, 6) — must NOT turn ct055.tga into "ct055 +1"!
        mapObjects.Add(new CoverObject { Ani = new(260, "ani/test.ani"), Key = new(128, "ct023.tga"), X = 10, Y = 6 });

        for (int k = 0; k < 4; k++)
        {
            int tlX = places.CellMiddle(8, 8).X - k * 68;
            int tlY = places.CellMiddle(8, 8).Y - 90 + k * 34;
            int cy = 8 + k * 2;
            var mid = places.CellMiddle(8, cy);
            mapObjects.Add(new CoverObject
            {
                Ani = new(260, "ani/test.ani"), Key = new(128, "ct057.tga"),
                X = 8, Y = cy, BaseWidth = 1, BaseHeight = 4, OffsetX = mid.X - tlX, OffsetY = mid.Y - tlY,
            });
        }
        var dmap = new DMapFile(DMapFile.NewHead(1006), new(260), 30, 30, [.. new MapCell[900]], [], [], [.. mapObjects], []);
        tiny.Write("map/map/cttest.DMap", dmap.Write());

        using var client = tiny.Open();
        var lib = Library.Gather(client, null, ct);
        var seed = lib.Find("ct057", LibraryKind.Picture).Single();
        var kit = AutoKitFinder.BuildForItem(seed, client, client, lib);

        // Paired ct057.tga + ct055.tga cleanly, no "+1" stack pollution, no ct023 cut-fragment Post, and measured 68/69px joints!
        Assert.NotNull(kit.AlongY);
        Assert.NotNull(kit.AlongX);
        Assert.Single(kit.AlongY!.Pieces);
        Assert.Single(kit.AlongX!.Pieces);
        Assert.Null(kit.Post);
        Assert.Equal(68, kit.AlongY.Joints?.EffectiveStridePx);
        Assert.Equal(69, kit.AlongX.Joints?.EffectiveStridePx);

        // BuildRoom places BOTH / and \ walls across all 4 sides (no missing / wall even though original BaseHeight was 4!)
        var room = KitBuilder.BuildRoom(kit, places, new CellRect(6, 6, 12, 12), blockCells: true);
        int slashCount = room.Things.OfType<CoverObject>().Count(c => c.Key.Value == "ct057.tga");
        int backCount = room.Things.OfType<CoverObject>().Count(c => c.Key.Value == "ct055.tga");
        Assert.True(slashCount >= 4, $"Expected >= 4 slash walls, got {slashCount}");
        Assert.True(backCount >= 4, $"Expected >= 4 backslash walls, got {backCount}");
        Assert.NotEmpty(room.BlockedCells);

        // JSON round-trip preserves WallJoints
        var roundTripped = Assert.Single(PresetStore.ReadBytes(PresetStore.WriteBytes([kit])));
        Assert.Equal(kit.AlongY.Joints, roundTripped.AlongY?.Joints);
        Assert.Equal(kit.AlongX.Joints, roundTripped.AlongX?.Joints);
    }
}
