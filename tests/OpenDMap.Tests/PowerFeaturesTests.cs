using System.Collections.Immutable;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>
/// End-to-end verification for the six power-mapper features:
/// 1. In-game minimap radar (.dds + ani/MiniMap.ani/.json) generation and install/revert
/// 2. Conquer 16-cell jump & walk reachability / wall-leak checker
/// 3. Multi-prop foliage & prop scatter brush
/// 4. Multi-slice prefab auto-discovery & walkable .scene builder
/// 5. Live 2-way / 4-way / 180° rotational symmetry
/// 6. Server NPC / Monster Generator / Portal / Revive planner & SQL/JSON/CSV exporter
/// </summary>
public sealed class PowerFeaturesTests : ToolTestBase
{
    private static MapEditor SizedEditor(int w, int h, int version = 1006) =>
        new(MapState.From(TinyClient.Map(version, w, h)));

    private static ToolPoint AtOn(MapGeometry places, int x, int y)
    {
        var (mx, my) = places.CellMiddle(x, y);
        return new(mx, my, false, false, false, false);
    }

    private static void TapTool(Tool tool, ToolPoint pt)
    {
        tool.Down(pt);
        tool.Up(pt);
    }

    [Theory]
    [InlineData(TinyKind.Ani)]
    [InlineData(TinyKind.Json)]
    public void Minimap_maker_and_plan_write_valid_dxt1_dds_and_minimap_table_with_clean_revert(TinyKind kind)
    {
        using var tiny = TinyClient.WithGrounds(kind);
        // Seed an existing entry in ani/MiniMap so we verify preservation of pre-existing minimaps!
        if (kind == TinyKind.Json)
            tiny.Write("ani/MiniMap.json", Encoding.UTF8.GetBytes("{\"1002\":[\"data/minimap/1002.dds\"]}"));
        else
            tiny.Write("ani/MiniMap.ani", Encoding.ASCII.GetBytes("[1002]\r\nFrameAmount=1\r\nFrame0=data/minimap/1002.dds\r\n"));

        var before = tiny.Game();
        using var client = tiny.Open();
        var project = MapProject.Create(client, new("arena", 9500, 24, 24, 256, GroundOf: null, 1006), () => false);
        var files = project.FilesOver(client);
        var scene = MapScene.Build(project.Editor.State, files, 256);

        byte[] dds = MinimapMaker.MakeDds(scene, paint: null, files, maxSide: 256);
        Assert.NotEmpty(dds);
        var decoded = PictureReader.ReadDds(dds);
        Assert.True(decoded.Width >= 64 && decoded.Height >= 64);
        Assert.Equal(0, decoded.Width % 4);
        Assert.Equal(0, decoded.Height % 4);

        var ct = TestContext.Current.CancellationToken;
        var installer = new Installer(client);
        var basePlan = Planner.ForInstall(project, project.Editor.State, client, new(1006, true), installer.History(), stop: ct);
        Assert.Empty(basePlan.Blockers);
        var fullPlan = MinimapPlan.AddToPlan(basePlan, project, client, dds, intoClient: true);
        Assert.Empty(fullPlan.Blockers);
        Assert.Contains(fullPlan.Files, f => f.Path.Equals("data/minimap/9500.dds", StringComparison.OrdinalIgnoreCase));

        string expectedTable = kind == TinyKind.Json ? "ani/MiniMap.json" : "ani/MiniMap.ani";
        Assert.Contains(fullPlan.Files, f => f.Path.Equals(expectedTable, StringComparison.OrdinalIgnoreCase));

        var record = InstallHelpers.Install(installer, fullPlan);
        Assert.Equal(InstallState.Done, record.State);

        // Verify installed MiniMap table preserved 1002 and added 9500!
        byte[] tableBytes = tiny.Read(expectedTable);
        var table = kind == TinyKind.Json ? AniTable.ReadJson(tableBytes) : AniTable.ReadAni(tableBytes);
        Assert.Equal(["data/minimap/1002.dds"], table.Entries["1002"]);
        Assert.Equal(["data/minimap/9500.dds"], table.Entries["9500"]);
        Assert.Equal(dds, tiny.Read("data/minimap/9500.dds"));

        // Put back restores the client byte-for-byte
        InstallHelpers.Revert(installer, record);
        TinyClient.AssertSame(before, tiny.Game());
    }

    [Fact]
    public void Jump_checker_exposes_16_cell_wall_leaks_and_clears_thick_barriers_and_tall_cliffs()
    {
        var editor = SizedEditor(48, 48);

        // Build a 1-cell-thick blocked ring around (18..28, 18..28) — players CAN jump a 1-cell fence in Conquer (<= 16 cells)!
        editor.Apply("Fence ring", s =>
        {
            var c = s.Cells.Edit();
            for (int x = 18; x <= 28; x++)
            {
                c[x, 18] = new(1, 0, 0);
                c[x, 28] = new(1, 0, 0);
            }
            for (int y = 18; y <= 28; y++)
            {
                c[18, y] = new(1, 0, 0);
                c[28, y] = new(1, 0, 0);
            }
            return s with { Cells = c.Done() };
        });

        var leaky = JumpChecker.Analyze(editor.State, scenes: null, startX: 23, startY: 23);
        Assert.Equal(81, leaky.WalkedCells.Length); // 9x9 interior (19..27, 19..27)
        Assert.NotEmpty(leaky.JumpOnlyCells);
        Assert.NotEmpty(leaky.Leaks);
        Assert.True(leaky.ReachesVoidRim);

        // Raise outside cells above Conquer's 210 height climb limit -> jump blocked by elevation!
        editor.Apply("Raise cliff", s =>
        {
            var c = s.Cells.Edit();
            for (int y = 0; y < 48; y++)
                for (int x = 0; x < 48; x++)
                    if (x < 18 || x > 28 || y < 18 || y > 28)
                        c[x, y] = new(0, 0, 250);
            return s with { Cells = c.Done() };
        });

        var cliffProof = JumpChecker.Analyze(editor.State, scenes: null, startX: 23, startY: 23);
        Assert.Equal(81, cliffProof.WalkedCells.Length);
        Assert.Empty(cliffProof.JumpOnlyCells);
        Assert.Empty(cliffProof.Leaks);
        Assert.False(cliffProof.ReachesVoidRim);

        // Undo cliff, and instead thicken barrier to > 16 cells so no Euclidean <= 16 jump can clear it
        editor.Undo();
        editor.Apply("Thick boundary", s =>
        {
            var c = s.Cells.Edit();
            for (int y = 0; y < 48; y++)
                for (int x = 0; x < 48; x++)
                    if (x < 21 || x > 25 || y < 21 || y > 25)
                        c[x, y] = new(1, 0, 0);
            return s with { Cells = c.Done() };
        });

        var sealedArena = JumpChecker.Analyze(editor.State, scenes: null, startX: 23, startY: 23);
        Assert.Equal(25, sealedArena.WalkedCells.Length); // 5x5 interior (21..25, 21..25)
        Assert.Empty(sealedArena.JumpOnlyCells);
        Assert.Empty(sealedArena.Leaks);
    }

    [Fact]
    public void Scatter_brush_places_mixed_foliage_with_organic_spacing_skipping_blocked_cells_in_one_undo()
    {
        var editor = SizedEditor(32, 32);
        var places = editor.State.Places;
        // Block the top half (y < 14) to verify scatter skips blocked ground
        editor.Apply("Block north", s =>
        {
            var c = s.Cells.Edit();
            for (int y = 0; y < 14; y++)
                for (int x = 0; x < 32; x++)
                    c[x, y] = new(1, 0, 0);
            return s with { Cells = c.Done() };
        });

        var treeA = TinyClient.Picture("treeA", 0, 0);
        var bushB = TinyClient.Picture("bushB", 0, 0);
        var tool = new PlaceTool(editor)
        {
            Thing = treeA,
            Scatter = true,
            ScatterSize = 7,
            ScatterSpacing = 3,
            Rng = new Random(42),
        };
        tool.AddToScatterPool(treeA);
        tool.AddToScatterPool(bushB);

        int beforeCount = editor.State.Objects.Length;
        Drag(tool, AtOn(places, 8, 15), AtOn(places, 16, 17), AtOn(places, 24, 18));

        Assert.StartsWith("Scatter ", editor.UndoName);
        var covers = editor.State.Objects.Select(o => o.Thing).OfType<CoverObject>()
            .Where(c => c.Key.Value is "treeA" or "bushB").ToArray();
        Assert.True(covers.Length >= 4);

        // Both pool items were mixed in, none landed on blocked cells (y < 14), and all respect minimum spacing >= 3
        Assert.Contains(covers, c => c.Key.Value == "treeA");
        Assert.Contains(covers, c => c.Key.Value == "bushB");
        Assert.All(covers, c => Assert.True(c.Y >= 14));
        for (int i = 0; i < covers.Length; i++)
            for (int j = i + 1; j < covers.Length; j++)
            {
                int dx = covers[i].X - covers[j].X;
                int dy = covers[i].Y - covers[j].Y;
                Assert.True(dx * dx + dy * dy >= 9, $"Props at ({covers[i].X},{covers[i].Y}) and ({covers[j].X},{covers[j].Y}) violated spacing 3");
            }

        // Single undo removes the entire scatter stroke!
        editor.Undo();
        Assert.Equal(beforeCount, editor.State.Objects.Length);
    }

    [Fact]
    public void Auto_kit_finder_discovers_multi_slice_structure_prefabs_and_scene_builder_compiles_walkable_bridges()
    {
        using var tiny = new TinyClient(TinyKind.Ani);
        // Add 4 distinct altar slices placed together on "plain.DMap" -> should be mined as a Multi-slice Prefab!
        for (int i = 1; i <= 4; i++)
            tiny.Write($"data/altar0{i}.tga", PresetTests_IsoSprite(48, 64, 0xFFCCBB99));
        string extraAni =
            "[altar01]\r\nFrameAmount=1\r\nFrame0=data/altar01.tga\r\n\r\n" +
            "[altar02]\r\nFrameAmount=1\r\nFrame0=data/altar02.tga\r\n\r\n" +
            "[altar03]\r\nFrameAmount=1\r\nFrame0=data/altar03.tga\r\n\r\n" +
            "[altar04]\r\nFrameAmount=1\r\nFrame0=data/altar04.tga\r\n\r\n";
        tiny.Write("ani/test.ani", [.. tiny.Read("ani/test.ani"), .. Encoding.ASCII.GetBytes(extraAni)]);

        var ct = TestContext.Current.CancellationToken;
        var plainState = MapState.From(DMapFile.Read(tiny.Read("map/map/plain.DMap")));
        plainState = ObjectEdits.Add(plainState, [
            new CoverObject { Ani = new(260, "ani/test.ani"), Key = new(128, "altar01"), X = 5, Y = 5, BaseWidth = 2, BaseHeight = 2 },
            new CoverObject { Ani = new(260, "ani/test.ani"), Key = new(128, "altar02"), X = 7, Y = 5, BaseWidth = 2, BaseHeight = 2 },
            new CoverObject { Ani = new(260, "ani/test.ani"), Key = new(128, "altar03"), X = 5, Y = 7, BaseWidth = 2, BaseHeight = 2 },
            new CoverObject { Ani = new(260, "ani/test.ani"), Key = new(128, "altar04"), X = 7, Y = 7, BaseWidth = 2, BaseHeight = 2 },
        ], out _);
        tiny.Write("map/map/plain.DMap", plainState.ToFile().Write());

        using var client = tiny.Open();
        var library = Library.Gather(client, null, ct);
        var found = AutoKitFinder.FindAll(client, client, library, stop: ct);
        var altarPrefab = Assert.Single(found, f => f.Kit.Kind == PresetKind.Prefab && f.Kit.Prefab.Pieces.Length == 4);
        Assert.Contains("Altar", altarPrefab.Kit.Name, StringComparison.OrdinalIgnoreCase);

        // Now test SceneBuilder compiling a 2-piece walkable bridge deck with Height = 85, Blocked = 0
        var tempDir = Path.Combine(Path.GetTempPath(), "odm-scene-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var project = MapProject.Create(client, new("bridge", 9600, 20, 20, 256, GroundOf: null, 1006), () => false);
            var files = project.FilesOver(client);
            var ed = project.Editor;
            ed.Apply("Add bridge slices & deck", s =>
            {
                var c = s.Cells.Edit();
                for (int y = 7; y <= 8; y++)
                    for (int x = 7; x <= 10; x++)
                        c[x, y] = new(0, 3, 85);
                s = s with { Cells = c.Done() };
                return ObjectEdits.Add(s, [
                    new CoverObject { Ani = new(260, "ani/test.ani"), Key = new(128, "altar01"), X = 8, Y = 8, BaseWidth = 2, BaseHeight = 2 },
                    new CoverObject { Ani = new(260, "ani/test.ani"), Key = new(128, "altar02"), X = 10, Y = 8, BaseWidth = 2, BaseHeight = 2 },
                ], out _);
            });

            var selected = ed.State.Objects.ToArray();
            var (builtScene, anchor) = SceneBuilder.Build(ed.State, selected, includeArea: true);
            Assert.Equal((10, 8), anchor);
            Assert.Equal(2, builtScene.Parts.Count);

            var (sceneObj, ownPath, ownBytes) = SceneBuilder.PackageAsOwn(builtScene, anchor.X, anchor.Y);
            Assert.StartsWith("map/scene/odm-", ownPath, StringComparison.OrdinalIgnoreCase);
            files.Add(ImmutableDictionary<string, byte[]>.Empty.Add(ownPath, ownBytes));

            ed.Apply("Make bridge scene & water underneath", s =>
            {
                s = ObjectEdits.Delete(s, selected.Select(p => p.Id).ToHashSet());
                s = ObjectEdits.Add(s, [sceneObj], out _);
                var c = s.Cells.Edit();
                c[8, 8] = new(1, 0, -20); // blocked water underneath!
                return s with { Cells = c.Done() };
            });

            string odmapPath = Path.Combine(tempDir, "bridge.odmap");
            project.Save(odmapPath);

            var reopened = MapProject.Open(odmapPath, () => false, ct);
            var reFiles = reopened.FilesOver(client);
            var reScene = MapScene.Build(reopened.Editor.State, reFiles, 256);
            var seen = SceneGrid.Seen(reopened.Editor.State.Cells, reScene.SceneCells, 8, 8);
            Assert.True(seen.FromScene);
            Assert.Equal((ushort)0, seen.Cell.Blocked);
            Assert.Equal((short)85, seen.Cell.Height);

            // And Planner.ForInstall includes our custom odm-*.scene file automatically!
            var installer = new Installer(client);
            var plan = Planner.ForInstall(reopened, reopened.Editor.State, client, new(1006, true), installer.History(), stop: ct);
            Assert.Empty(plan.Blockers);
            Assert.Contains(plan.Files, f => f.Path.Equals(ownPath, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private static byte[] PresetTests_IsoSprite(int w, int h, uint argb)
    {
        byte[] header = new byte[18];
        header[2] = 2; // uncompressed true-color TGA
        header[12] = (byte)(w & 0xFF);
        header[13] = (byte)(w >> 8);
        header[14] = (byte)(h & 0xFF);
        header[15] = (byte)(h >> 8);
        header[16] = 32;
        header[17] = 0x28; // top-left origin, 8-bit alpha
        byte[] pixels = new byte[w * h * 4];
        for (int y = 8; y < h - 8; y++)
            for (int x = 4; x < w - 4; x++)
            {
                int idx = (y * w + x) * 4;
                pixels[idx] = (byte)(argb & 0xFF);
                pixels[idx + 1] = (byte)((argb >> 8) & 0xFF);
                pixels[idx + 2] = (byte)((argb >> 16) & 0xFF);
                pixels[idx + 3] = (byte)(argb >> 24);
            }
        return [.. header, .. pixels];
    }

    [Fact]
    public void Four_way_and_mirror_symmetry_mirror_cells_objects_exits_and_autotile_kits()
    {
        // 20x20 map: cell (3, 4) mirrors across 4-way to (16, 4), (3, 15), and (16, 15)
        var editor = SizedEditor(20, 20);
        var places = editor.State.Places;
        var cellTool = new CellTool(editor) { Field = CellField.Blocked, Symmetry = SymmetryMode.FourWay };
        TapTool(cellTool, AtOn(places, 3, 4));

        Assert.True(editor.State.Cells[3, 4].IsBlocked);
        Assert.True(editor.State.Cells[16, 4].IsBlocked);
        Assert.True(editor.State.Cells[3, 15].IsBlocked);
        Assert.True(editor.State.Cells[16, 15].IsBlocked);
        editor.Undo();

        // PlaceTool in FourWay places 4 distinct objects at all 4 quadrants in one undo step
        int beforeObjs = editor.State.Objects.Length;
        var placeTool = new PlaceTool(editor)
        {
            Thing = TinyClient.Picture("pillar", 0, 0),
            Symmetry = SymmetryMode.FourWay,
        };
        TapTool(placeTool, AtOn(places, 2, 5));
        var addedPillars = editor.State.Objects.Select(o => o.Thing).OfType<CoverObject>()
            .Where(c => c.Key.Value == "pillar").ToArray();
        Assert.Equal(4, addedPillars.Length);
        var coords = addedPillars.Select(c => (c.X, c.Y)).ToHashSet();
        Assert.Equal([(2, 5), (17, 5), (2, 14), (17, 14)], coords);
        editor.Undo();

        // Exits placed with MirrorX get unique sequential portal numbers across both sides
        int beforeExits = editor.State.Exits.Length;
        placeTool.Symmetry = SymmetryMode.MirrorX;
        placeTool.Thing = new Exit(0, 0, 0);
        TapTool(placeTool, AtOn(places, 2, 10));
        var exits = editor.State.Exits.Skip(beforeExits).Select(o => (Exit)o.Thing).OrderBy(e => e.X).ToArray();
        Assert.Equal(2, exits.Length);
        Assert.Equal([(2, 10), (17, 10)], exits.Select(e => (e.X, e.Y)).ToArray());
        Assert.Equal(2, exits.Select(e => e.Number).Distinct().Count());
    }

    [Fact]
    public void Server_spawns_persist_in_odmap_with_undo_redo_and_export_mysql_json_and_csv()
    {
        using var tiny = new TinyClient(TinyKind.Ani);
        using var client = tiny.Open();
        var tempDir = Path.Combine(Path.GetTempPath(), "odm-spawns-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var project = MapProject.Create(client, new("guildwar", 9700, 32, 32, 256, GroundOf: null, 1006), () => false);
            ImmutableArray<ServerSpawn> spawns =
            [
                new() { Kind = ServerSpawnKind.Npc, Name = "Guild Conductor", EntityId = 4001, TypeOrLook = 250, SubTypeOrCount = 2, DirectionOrRest = 4, X = 10, Y = 12 },
                new() { Kind = ServerSpawnKind.Generator, Name = "Pheasant Field", TypeOrLook = 1, SubTypeOrCount = 15, DirectionOrRest = 30, X = 14, Y = 14, Width = 8, Height = 8 },
                new() { Kind = ServerSpawnKind.Passway, Name = "Exit to Twin City", TypeOrLook = 1, X = 4, Y = 4, TargetMapId = 1002, TargetX = 430, TargetY = 380 },
                new() { Kind = ServerSpawnKind.Revive, Name = "Respawn Point", X = 16, Y = 16, TargetMapId = 1002, TargetX = 430, TargetY = 380 },
            ];

            project.Editor.Apply("Update server spawns", s => s with { Spawns = spawns });
            Assert.Equal(4, project.Editor.State.Spawns.Length);

            // Undo & Redo work cleanly
            project.Editor.Undo();
            Assert.Empty(project.Editor.State.Spawns);
            project.Editor.Redo();
            Assert.Equal(4, project.Editor.State.Spawns.Length);

            // Save to .odmap and reopen
            string path = Path.Combine(tempDir, "guildwar.odmap");
            project.Save(path);
            var reopened = MapProject.Open(path, () => false, TestContext.Current.CancellationToken);
            Assert.Equal(4, reopened.Editor.State.Spawns.Length);
            Assert.Equal("Guild Conductor", reopened.Editor.State.Spawns[0].Name);
            Assert.Equal((8, 8), (reopened.Editor.State.Spawns[1].Width, reopened.Editor.State.Spawns[1].Height));

            // SQL, JSON, and CSV exports contain all entities cleanly
            string sql = ServerExporter.ToSql(reopened.Editor.State.Spawns, 9700, "guildwar");
            Assert.Contains("INSERT INTO `cq_npc`", sql);
            Assert.Contains("Guild Conductor", sql);
            Assert.Contains("INSERT INTO `cq_generator`", sql);
            Assert.Contains("INSERT INTO `cq_passway`", sql);

            string json = ServerExporter.ToJson(reopened.Editor.State.Spawns, 9700, "guildwar");
            Assert.Contains("\"mapId\": 9700", json);
            Assert.Contains("Pheasant Field", json);

            string csv = ServerExporter.ToCsv(reopened.Editor.State.Spawns, 9700);
            Assert.Contains("9700,Npc,4001,\"Guild Conductor\"", csv);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public Task Window_overlays_and_dialogs_work_for_jump_symmetry_scatter_scenes_and_server_spawns() => Headless.Run(async () =>
    {
        var ct = TestContext.Current.CancellationToken;
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        using var b = new WindowFixture(tiny.Folder, realDialogs: true);
        await b.Open("mud");

        // 1. Toggle Symmetry (Ctrl+Shift+Y) -> MirrorX -> FourWay -> Off
        b.Key(Key.Y, Ctrl | Shift);
        Assert.Equal(SymmetryMode.MirrorX, b.Window.Extras.Symmetry);
        Assert.Equal(true, b.Get<ToggleButton>("SymmetryButton").IsChecked);
        b.Window.Extras.Symmetry = SymmetryMode.FourWay;

        // 2. Toggle Jump Reachability overlay (Ctrl+J)
        b.Key(Key.J, Ctrl);
        Assert.NotNull(b.Map.JumpReach);
        Headless.Shoot(b.Window, "power-overlays-jump-symmetry");
        b.Key(Key.J, Ctrl); // toggle off
        Assert.Null(b.Map.JumpReach);
        b.Window.Extras.Symmetry = SymmetryMode.Off;

        // 3. Pick a picture for Place tool and toggle Scatter brush (Key.D4)
        b.Window.ToolChoice.Place(TinyClient.Picture("A", 0, 0));
        b.Key(Key.D4);
        Assert.True(b.Map.Tools.Place.Scatter);
        b.Key(Key.D4);
        Assert.False(b.Map.Tools.Place.Scatter);

        // 4. Open Server Spawns dialog (Ctrl+Shift+M), add an NPC, and save to project
        b.Key(Key.M, Ctrl | Shift);
        var serverDlg = await b.Dialog<ServerDialog>();
        var addNpcBtn = serverDlg.GetVisualDescendants().OfType<Button>()
            .Single(btn => btn.Content as string == "+ NPC");
        Click(serverDlg, addNpcBtn);
        serverDlg.UpdateLayout();
        Headless.Shoot(serverDlg, "server-spawns-dialog");
        var saveSpawnsBtn = serverDlg.GetVisualDescendants().OfType<Button>().Single(btn => btn.IsDefault);
        Click(serverDlg, saveSpawnsBtn);
        await Until(() => !serverDlg.IsVisible, "server dialog closed");
        await b.Ready();
        Assert.Single(b.Map.Editor.State.Spawns);

        // 5. Place a picture, select it, and open Make Scene dialog (Ctrl+Shift+L)
        b.Map.Editor.Apply("Add picture", s => ObjectEdits.Add(s, [TinyClient.Picture("A", 4, 4)], out _));
        b.Map.Editor.Selection = [.. b.Map.Editor.State.Objects.Select(o => o.Id)];
        b.Window.UpdateActs();
        b.Key(Key.L, Ctrl | Shift);
        var sceneDlg = await b.Dialog<SceneDialog>();
        sceneDlg.UpdateLayout();
        Headless.Shoot(sceneDlg, "make-scene-dialog");
        var makeSceneBtn = sceneDlg.GetVisualDescendants().OfType<Button>().Single(btn => btn.IsDefault);
        Click(sceneDlg, makeSceneBtn);
        await Until(() => !sceneDlg.IsVisible, "scene dialog closed");
        await b.Ready();
        Assert.Contains(b.Map.Editor.State.Objects, o => o.Thing is SceneObject);
    });

    [Fact]
    public void Edge_cases_for_atomic_saves_oversized_presets_and_corrupt_server_spawns_are_handled_cleanly()
    {
        var ct = TestContext.Current.CancellationToken;
        var tempDir = Path.Combine(Path.GetTempPath(), "odm-edge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            // 1. UserFiles.SaveAtomic writes atomically and translates locked target files into GameFileException without leaving .tmp
            string atomicPath = Path.Combine(tempDir, "nested", "spawns.sql");
            byte[] payload = "INSERT INTO cq_npc VALUES (1);"u8.ToArray();
            UserFiles.SaveAtomic(atomicPath, payload);
            Assert.Equal(payload, File.ReadAllBytes(atomicPath));

            using (var lockStream = new FileStream(atomicPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var ex = Assert.Throws<GameFileException>(() => UserFiles.SaveAtomic(atomicPath, "changed"u8));
                Assert.Contains("could not be saved", ex.Message, StringComparison.OrdinalIgnoreCase);
            }
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(atomicPath)!, "*.tmp"));
            Assert.Equal(payload, File.ReadAllBytes(atomicPath));

            // 2. PresetStore.ImportFile refuses oversized (>16 MB) files before reading into memory, and ExportFile handles locked target
            string hugePath = Path.Combine(tempDir, "huge.json");
            using (var huge = new FileStream(hugePath, FileMode.Create, FileAccess.Write))
                huge.SetLength(PresetStore.MaxImportBytes + 1);
            var hugeEx = Assert.Throws<GameFileException>(() => PresetStore.ImportFile(hugePath));
            Assert.Contains("too large", hugeEx.Message, StringComparison.OrdinalIgnoreCase);

            string lockedExport = Path.Combine(tempDir, "locked_presets.json");
            using (var lockExport = new FileStream(lockedExport, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Throws<GameFileException>(() => PresetStore.ExportFile(lockedExport, []));
            }

            // 3. Hand-edited / damaged server.json inside an .odmap archive sanitizes nulls, out-of-range coordinates, negative sizes, and bad enums
            using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
            using var client = tiny.Open();
            var project = MapProject.Create(client, new("edge_spawns", 9601, 20, 20, 256, GroundOf: null, 1006), () => false);
            string odmapPath = Path.Combine(tempDir, "edge_spawns.odmap");
            project.Save(odmapPath);

            using (var zip = System.IO.Compression.ZipFile.Open(odmapPath, System.IO.Compression.ZipArchiveMode.Update))
            {
                zip.GetEntry("server.json")?.Delete();
                var entry = zip.CreateEntry("server.json");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("""
                    [
                      null,
                      {
                        "kind": 999,
                        "name": "   ",
                        "entityId": -42,
                        "x": -99,
                        "y": 999999,
                        "width": -50,
                        "height": 0,
                        "typeOrLook": -7,
                        "subTypeOrCount": -10,
                        "directionOrRest": -3,
                        "targetX": -5,
                        "targetY": 50000
                      }
                    ]
                    """);
            }

            var reopened = MapProject.Open(odmapPath, () => false, ct);
            var sanitized = Assert.Single(reopened.Editor.State.Spawns);
            Assert.Equal(ServerSpawnKind.Npc, sanitized.Kind);
            Assert.Equal("Spawn", sanitized.Name);
            Assert.Equal(0, sanitized.EntityId);
            Assert.Equal(0, sanitized.X);
            Assert.Equal(4096, sanitized.Y);
            Assert.Equal(1, sanitized.Width);
            Assert.Equal(1, sanitized.Height);
            Assert.Equal(0, sanitized.TypeOrLook);
            Assert.Equal(0, sanitized.SubTypeOrCount);
            Assert.Equal(0, sanitized.DirectionOrRest);
            Assert.Equal(0, sanitized.TargetX);
            Assert.Equal(4096, sanitized.TargetY);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Flip_scale_and_rotate_bake_own_sprites_and_transform_multi_object_groups_and_effects()
    {
        var ct = TestContext.Current.CancellationToken;
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        tiny.Write("data/asym_wall.tga", PresetTests_IsoSprite(64, 96, 0xFFCC9955));
        tiny.Write("ani/asym.ani", "[wall01]\r\nFrameAmount=1\r\nFrame0=data/asym_wall.tga\r\n"u8.ToArray());

        using var client = tiny.Open();
        var project = MapProject.Create(client, new("transform_test", 9602, 30, 30, 256, GroundOf: null, 1006), () => false);
        var files = project.FilesOver(client);
        var ed = project.Editor;

        ImmutableArray<int> ids = [];
        ed.Apply("Add wall and effect", s => ObjectEdits.Add(s, [
            new CoverObject { Ani = new(260, "ani/asym.ani"), Key = new(128, "wall01"), X = 12, Y = 16, BaseWidth = 1, BaseHeight = 4, OffsetX = 18, OffsetY = 80 },
            new EffectObject { Name = new(64, "spark"), X = 900, Y = 450, Turned = true, Turn = EffectTurn.None },
        ], out ids));

        // 1. Horizontal Flip on single CoverObject: swaps BaseWidth (1) <-> BaseHeight (4) and bakes Own .dds + .ani
        var wallOnly = ImmutableHashSet.Create(ids[0]);
        var flipped = TransformEdits.FlipHorizontal(ed.State, wallOnly, files, ct);
        Assert.Equal(1, flipped.TransformedCount);
        Assert.NotEmpty(flipped.Files);
        files.Add(flipped.Files);

        var flippedWall = Assert.IsType<CoverObject>(flipped.State.Objects.Single(p => p.Id == ids[0]).Thing);
        Assert.Equal((12, 16), (flippedWall.X, flippedWall.Y)); // single item flips in place!
        Assert.Equal((4, 1), (flippedWall.BaseWidth, flippedWall.BaseHeight));
        Assert.True(OwnFiles.IsOurs(flippedWall.Ani.Value));

        // 2. Scale (150%) & Rotate (+45°) on both CoverObject and 3D EffectObject
        var both = ids.ToImmutableHashSet();
        var scaledRotated = TransformEdits.Apply(flipped.State, both, files,
            new TransformOptions(Scale: 1.5, RotateDegrees: 45.0, ScaleFootprint: true), ct);
        Assert.Equal(2, scaledRotated.TransformedCount);
        files.Add(scaledRotated.Files);

        var scaledWall = Assert.IsType<CoverObject>(scaledRotated.State.Objects.Single(p => p.Id == ids[0]).Thing);
        Assert.Equal(6, scaledWall.BaseWidth); // 4 * 1.5 = 6
        var turnedFx = Assert.IsType<EffectObject>(scaledRotated.State.Objects.Single(p => p.Id == ids[1]).Thing);
        Assert.NotNull(turnedFx.Turn);
        Assert.Equal(1.5f, turnedFx.Turn!.ScaleX, 2);
        Assert.True(turnedFx.Turn.RotateZ > 0.7f);

        // 3. Rotate90 clockwise on a 2-object group rotates relative cell positions 90° around group center
        ImmutableArray<int> pairIds = [];
        var pairState = ObjectEdits.Add(ed.State, [
            TinyClient.Picture("A", 10, 10),
            TinyClient.Picture("A", 14, 10),
        ], out pairIds);
        // Center is (12, 10); (10,10) -> dx=-2, dy=0 -> (12 - 0, 10 + (-2)) = (12, 8); (14,10) -> dx=+2, dy=0 -> (12, 12)
        var rotatedGroup = TransformEdits.Rotate90(pairState, pairIds.ToImmutableHashSet(), files, clockwise: true, ct);
        var p0 = Assert.IsType<CoverObject>(rotatedGroup.State.Objects.Single(p => p.Id == pairIds[0]).Thing);
        var p1 = Assert.IsType<CoverObject>(rotatedGroup.State.Objects.Single(p => p.Id == pairIds[1]).Thing);
        Assert.Equal((12, 8), (p0.X, p0.Y));
        Assert.Equal((12, 12), (p1.X, p1.Y));
    }

    [Fact]
    public Task Transform_shortcuts_and_dialog_work_in_Select_tool() => Headless.Run(async () =>
    {
        var ct = TestContext.Current.CancellationToken;
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        using var b = new WindowFixture(tiny.Folder, realDialogs: true);
        await b.Open("mud");

        b.Map.Editor.Apply("Add picture", s => ObjectEdits.Add(s, [
            TinyClient.Picture("A", 6, 8) with { BaseWidth = 1, BaseHeight = 3 },
        ], out _));
        int id = b.Map.Editor.State.Objects[0].Id;
        b.Key(Key.V);
        b.Map.Editor.Selection = [id];
        b.Window.UpdateActs();

        // 1. Ctrl+Shift+H flips horizontally and swaps BaseWidth (1) <-> BaseHeight (3)
        b.Key(Key.H, Ctrl | Shift);
        await Until(() => b.Map.Editor.UndoName == "Flip horizontally", "horizontal flip");
        var afterFlip = Assert.IsType<CoverObject>(b.Map.Editor.State.Objects.Single(p => p.Id == id).Thing);
        Assert.Equal((3, 1), (afterFlip.BaseWidth, afterFlip.BaseHeight));

        // 2. Ctrl+T opens TransformDialog with live preview; set 150% scale and apply
        b.Key(Key.T, Ctrl);
        var dlg = await b.Dialog<TransformDialog>();
        dlg.UpdateLayout();
        Headless.Shoot(dlg, "transform-dialog");
        var pill150 = dlg.GetVisualDescendants().OfType<Button>().Single(btn => btn.Content as string == "150%");
        Click(dlg, pill150);
        var applyBtn = dlg.GetVisualDescendants().OfType<Button>().Single(btn => btn.IsDefault);
        Click(dlg, applyBtn);
        await Until(() => !dlg.IsVisible, "transform dialog closed");
        await Until(() => b.Map.Editor.UndoName == "Transform", "transform applied");
        var afterScale = Assert.IsType<CoverObject>(b.Map.Editor.State.Objects.Single(p => p.Id == id).Thing);
        Assert.InRange(afterScale.BaseWidth, 4, 5);
    });

    [Fact]
    public async Task Scatter_family_loader_gathers_clean_sibling_variants_and_skips_razor_slices_shadows_and_distant_species()
    {
        var ct = TestContext.Current.CancellationToken;
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);

        // Build an .ani table mimicking Conquer's MapScene rocks & flowers:
        // - rock54, rock55, rock58: clean organic tan boulders (should all be included!)
        // - rock15: razor-cut left border cliff slice (must be filtered out!)
        // - rock52: pure dark shadow overlay (must be filtered out!)
        // - rock54b: upper canopy/top slice suffix 'b' (must be filtered out!)
        // - rock01: distant icy blue boulder outside the numbered cluster (must be filtered out!)
        tiny.Write("data/rock54.tga", OrganicSprite(56, 48, 0xFFC4A46C));
        tiny.Write("data/rock55.tga", OrganicSprite(62, 52, 0xFFBEA068));
        tiny.Write("data/rock58.tga", OrganicSprite(50, 44, 0xFFCBB074));
        tiny.Write("data/rock15.tga", RazorCutLeftSprite(56, 48, 0xFFC4A46C));
        tiny.Write("data/rock52.tga", OrganicSprite(54, 46, 0xFF060606));
        tiny.Write("data/rock54b.tga", OrganicSprite(56, 48, 0xFFC4A46C));
        tiny.Write("data/rock01.tga", OrganicSprite(56, 48, 0xFF2070F0));

        byte[] existingAni = tiny.Read("ani/test.ani");
        string extraRocks = string.Join("\r\n",
        [
            "",
            "[rock54]", "FrameAmount=1", "Frame0=data/rock54.tga",
            "[rock55]", "FrameAmount=1", "Frame0=data/rock55.tga",
            "[rock58]", "FrameAmount=1", "Frame0=data/rock58.tga",
            "[rock15]", "FrameAmount=1", "Frame0=data/rock15.tga",
            "[rock52]", "FrameAmount=1", "Frame0=data/rock52.tga",
            "[rock54b]", "FrameAmount=1", "Frame0=data/rock54b.tga",
            "[rock01]", "FrameAmount=1", "Frame0=data/rock01.tga",
            "",
        ]);
        tiny.Write("ani/test.ani", [.. existingAni, .. Encoding.ASCII.GetBytes(extraRocks)]);

        using var client = tiny.Open();
        var library = await Task.Run(() => Library.Gather(client, null, ct), ct);
        var project = MapProject.Create(client, new("scatter_fam", 9603, 24, 24, 256, GroundOf: null, 1006), () => false);
        var files = project.FilesOver(client);

        var seed = library.Find("rock54", LibraryKind.Picture).Single(i => i.Name == "rock54");
        var family = AutoKitFinder.FindScatterFamily(seed, library, project.Editor.State, files);
        var names = family.Select(i => i.Name).ToArray();

        Assert.Equal(["rock54", "rock55", "rock58"], names);

        // Verify PlaceTool.LoadScatterPool replace vs append modes
        var place = new PlaceTool(project.Editor);
        var rockObjs = family.Select(i => i.Example).OfType<MapObject>().ToArray();
        int loaded = place.LoadScatterPool(rockObjs, replace: true);
        Assert.Equal(3, loaded);
        Assert.True(place.IsScattering);
        Assert.Equal(3, place.EffectiveScatterPool.Length);

        var extraProp = TinyClient.Picture("A", 0, 0);
        int appended = place.LoadScatterPool([extraProp], replace: false);
        Assert.Equal(1, appended);
        Assert.Equal(4, place.EffectiveScatterPool.Length);

        // Replacing resets back to only the chosen family
        place.LoadScatterPool(rockObjs, replace: true);
        Assert.Equal(3, place.EffectiveScatterPool.Length);
    }

    [Fact]
    public Task Scatter_family_button_and_window_loader_populate_mix_in_UI() => Headless.Run(async () =>
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        tiny.Write("data/flower39.tga", OrganicSprite(40, 40, 0xFFE06888));
        tiny.Write("data/flower40.tga", OrganicSprite(42, 38, 0xFFE88870));
        tiny.Write("data/flower41.tga", OrganicSprite(38, 42, 0xFFD87098));
        byte[] existingFlora = tiny.Read("ani/test.ani");
        string extraFlora = string.Join("\r\n",
        [
            "",
            "[flower39]", "FrameAmount=1", "Frame0=data/flower39.tga",
            "[flower40]", "FrameAmount=1", "Frame0=data/flower40.tga",
            "[flower41]", "FrameAmount=1", "Frame0=data/flower41.tga",
            "",
        ]);
        tiny.Write("ani/test.ani", [.. existingFlora, .. Encoding.ASCII.GetBytes(extraFlora)]);

        using var b = new WindowFixture(tiny.Folder);
        await b.Open("mud");
        var libPanel = b.Get<LibraryPanel>("Things");
        await Until(() => libPanel.Library is not null, "library ready");

        var seed = libPanel.Library!.Find("flower39", LibraryKind.Picture).Single();

        // 1. Hold flower39 alone, toggle Scatter (key 4), then click "+ Family" on PlaceStrip
        b.Window.ToolChoice.PlaceItem(seed);
        b.Key(Key.D4);
        Assert.True(b.Map.Tools.Place.IsScattering);
        Assert.Single(b.Map.Tools.Place.EffectiveScatterPool);

        var placeStrip = b.Get<PlaceStrip>("PlaceOptions");
        var addFamBtn = placeStrip.AddFamilyButton;
        Assert.True(addFamBtn.IsVisible);
        Click(b.Window, addFamBtn);
        await Until(() => b.Map.Tools.Place.EffectiveScatterPool.Length == 3, "family added via + Family button");
        Assert.Equal("Scatter mix: 3 objects", b.Hint);

        // 2. LoadScatterFamily(replace: true) resets to just the requested family even after adding an extra item
        b.Map.Tools.Place.AddToScatterPool(TinyClient.Picture("A", 0, 0));
        Assert.Equal(4, b.Map.Tools.Place.EffectiveScatterPool.Length);
        await b.Window.LoadScatterFamily(seed, replace: true);
        Assert.Equal(3, b.Map.Tools.Place.EffectiveScatterPool.Length);

        // 3. MixButton appears when mixCount > 1 and RemoveFromScatterPool removes individual items (including primary promotion)
        var mixBtn = placeStrip.MixButton;
        Assert.True(mixBtn.IsVisible);
        Assert.Equal("3 in mix ▾", mixBtn.Content);
        var primary = Assert.IsAssignableFrom<MapObject>(b.Map.Tools.Place.Thing);
        Assert.True(b.Map.Tools.Place.RemoveFromScatterPool(primary));
        Assert.Equal(2, b.Map.Tools.Place.EffectiveScatterPool.Length);

        // 4. Preset Duplicate and ClearAll QoL
        var samplePreset = SampleTestPreset("Garden Hedge");
        b.Window.Presets.Upsert(samplePreset);
        b.Window.Presets.Duplicate(samplePreset);
        Assert.Equal(2, b.Window.Presets.All.Count);
        Assert.Contains(b.Window.Presets.All, p => p.Name == "Garden Hedge copy");

        b.Answers.Choice = 0; // confirm "Delete all"
        await b.Window.Presets.ClearAll();
        Assert.Empty(b.Window.Presets.All);
    });

    private static Preset SampleTestPreset(string name) => new()
    {
        Name = name,
        Kind = PresetKind.Kit,
        AlongX = PresetUnit.OfSingle(TinyClient.Picture("A", 0, 0)),
    };

    private static byte[] OrganicSprite(int w, int h, uint argb)
    {
        byte[] header = new byte[18];
        header[2] = 2;
        header[12] = (byte)(w & 0xFF);
        header[13] = (byte)(w >> 8);
        header[14] = (byte)(h & 0xFF);
        header[15] = (byte)(h >> 8);
        header[16] = 32;
        header[17] = 0x28;
        byte[] pixels = new byte[w * h * 4];
        double cx = (w - 1) * 0.5, cy = (h - 1) * 0.5;
        double rx = Math.Max(4, w * 0.38), ry = Math.Max(4, h * 0.38);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double nx = (x - cx) / rx, ny = (y - cy) / ry;
                if (nx * nx + ny * ny > 1.0)
                    continue;
                int idx = (y * w + x) * 4;
                pixels[idx] = (byte)(argb & 0xFF);
                pixels[idx + 1] = (byte)((argb >> 8) & 0xFF);
                pixels[idx + 2] = (byte)((argb >> 16) & 0xFF);
                pixels[idx + 3] = (byte)(argb >> 24);
            }
        return [.. header, .. pixels];
    }

    private static byte[] RazorCutLeftSprite(int w, int h, uint argb)
    {
        byte[] header = new byte[18];
        header[2] = 2;
        header[12] = (byte)(w & 0xFF);
        header[13] = (byte)(w >> 8);
        header[14] = (byte)(h & 0xFF);
        header[15] = (byte)(h >> 8);
        header[16] = 32;
        header[17] = 0x28;
        byte[] pixels = new byte[w * h * 4];
        for (int y = 4; y < h - 4; y++)
            for (int x = 0; x < w - 10; x++)
            {
                int idx = (y * w + x) * 4;
                pixels[idx] = (byte)(argb & 0xFF);
                pixels[idx + 1] = (byte)((argb >> 8) & 0xFF);
                pixels[idx + 2] = (byte)((argb >> 16) & 0xFF);
                pixels[idx + 3] = (byte)(argb >> 24);
            }
        return [.. header, .. pixels];
    }
}
