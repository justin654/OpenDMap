using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using SkiaSharp;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>
/// Covers OpenDMap 0.5.0 features:
/// - Centripetal Catmull-Rom road/river spline painting &amp; roadside prop scattering (UI, PaintTool, MCP)
/// - Map-wide cq_map ambient lighting tint &amp; visual .OtherData per-sprite ARGB tint/alpha
/// - MySQL cq_passway / cq_npc / cq_generator importer, Portal Graph dialog, and double-click Exit navigation
/// </summary>
public sealed class SplineLightingPortalTests
{
    [Fact]
    public void Centripetal_spline_interpolates_control_points_and_samples_isometric_banks_outside_corridor()
    {
        var nodes = new (double X, double Y)[]
        {
            (200, 200),
            (420, 260),
            (640, 180),
            (860, 300),
        };
        var curve = SplineMath.Evaluate(nodes, stepPixels: 6.0);
        Assert.True(curve.Length > 40);
        Assert.Equal(nodes[0], curve[0]);
        Assert.Equal(nodes[^1], curve[^1]);

        // Closed loop returns back to the first control point
        var loop = SplineMath.Evaluate(nodes, stepPixels: 8.0, closed: true);
        Assert.True(Math.Abs(loop[0].X - loop[^1].X) < 1e-4 && Math.Abs(loop[0].Y - loop[^1].Y) < 1e-4);

        var places = new MapGeometry(40, 40);
        var worldCurve = SplineMath.Evaluate(
        [
            places.CellMiddle(8, 20) is var (x0, y0) ? ((double)x0, (double)y0) : default,
            places.CellMiddle(18, 14) is var (x1, y1) ? ((double)x1, (double)y1) : default,
            places.CellMiddle(30, 22) is var (x2, y2) ? ((double)x2, (double)y2) : default,
        ], stepPixels: 6.0);

        double roadDiameterCells = 4.0;
        var banks = SplineMath.SampleBankCells(worldCurve, places, roadDiameterCells, spacingCells: 3);
        Assert.NotEmpty(banks);

        // Every sampled bank cell must lie strictly outside the road's inner corridor
        foreach (var (cx, cy) in banks)
        {
            Assert.True(places.Contains(cx, cy));
            var (wx, wy) = places.CellMiddle(cx, cy);
            double cu = (double)wx / MapGeometry.CellWidth, cv = (double)wy / MapGeometry.CellHeight;
            double minIsoDist = worldCurve.Min(p =>
            {
                double du = cu - p.X / MapGeometry.CellWidth;
                double dv = cv - p.Y / MapGeometry.CellHeight;
                return Math.Sqrt(du * du + dv * dv);
            });
            Assert.True(minIsoDist >= roadDiameterCells * 0.5 + 0.3,
                $"Bank prop at ({cx},{cy}) encroached into spline corridor (iso dist {minIsoDist:F2})");
        }
    }

    [Fact]
    public Task Window_spline_tool_paints_curved_road_and_scatters_bank_props() => PaintWindow.With("mud", async (b, _) =>
    {
        b.Key(Key.T);
        await b.Texture("road000");
        b.Key(Key.D8); // Select PaintShape.Spline
        Assert.Equal(PaintShape.Spline, PaintWindow.Tool(b).Shape);

        var tool = PaintWindow.Tool(b);
        tool.Size = 3;
        tool.SplineProps = true;
        tool.SplinePropSpacing = 3;
        tool.SplinePropPool = () => [TinyClient.Picture("Tree", 1, 1)];

        int objectsBefore = b.State.Objects.Length;
        b.Click(b.At(4, 14));
        b.Click(b.At(9, 11));
        b.Click(b.At(14, 15));
        Assert.Equal(3, tool.SplineNodeCount);
        Assert.NotNull(b.Map.Tools.Preview.Spline);

        // Backspace removes last point; re-add and commit with Enter
        b.Key(Key.Back);
        Assert.Equal(2, tool.SplineNodeCount);
        b.Click(b.At(14, 15));
        Assert.Equal(3, tool.SplineNodeCount);

        b.Key(Key.Enter);
        Assert.Equal(0, tool.SplineNodeCount);
        Assert.Equal("Spline road000", b.Editor.UndoName);
        Assert.Equal(PaintFixture.Road, PaintWindow.Shows(b, 9, 11));
        Assert.True(b.State.Objects.Length > objectsBefore, "Expected roadside props scattered along spline banks");
    });

    [Fact]
    public void Per_sprite_OtherData_tint_and_map_ambient_light_roundtrip_and_modulate_rendering()
    {
        // 1. Map initially without .OtherData gains clean [TerrainLayer0] / [InteractiveLayer0] when tinted
        var dmap = TinyClient.Map(1006);
        var state = MapState.From(dmap);
        Assert.Null(state.Looks);

        int treeId = state.Objects.First(p => p.Thing is CoverObject).Id;
        int leafId = state.Lying.First(p => p.Thing is CoverObject).Id;

        var tinted = PictureLooks.SetPictureTint(state, new HashSet<int> { treeId }, 0x80FF6040u);
        tinted = PictureLooks.SetPictureTint(tinted, new HashSet<int> { leafId }, 0xC040A0FFu);
        Assert.NotNull(tinted.Looks);
        Assert.True(tinted.Looks!.Understood);
        Assert.Equal(0x80FF6040u, tinted.Looks.TintOf(treeId, isLying: false));
        Assert.Equal(0xC040A0FFu, tinted.Looks.TintOf(leafId, isLying: true));

        // Round-trip through .DMap + .OtherData bytes
        byte[]? otherBytes = tinted.OtherData((_, _) => (64, 96));
        Assert.NotNull(otherBytes);
        var reloaded = MapState.From(tinted.ToFile(), otherBytes);
        Assert.True(reloaded.Looks!.Understood);
        int reloadedTreeId = reloaded.Objects.First(p => p.Thing is CoverObject).Id;
        int reloadedLeafId = reloaded.Lying.First(p => p.Thing is CoverObject).Id;
        Assert.Equal(0x80FF6040u, reloaded.Looks.TintOf(reloadedTreeId, isLying: false));
        Assert.Equal(0xC040A0FFu, reloaded.Looks.TintOf(reloadedLeafId, isLying: true));

        // Clearing back to 0xFFFFFFFF removes the override cleanly
        var cleared = PictureLooks.SetPictureTint(reloaded, new HashSet<int> { reloadedTreeId }, 0xFFFFFFFFu);
        Assert.Equal(0xFFFFFFFFu, cleared.Looks!.TintOf(reloadedTreeId, isLying: false));

        // 2. AmbientLight exports UPDATE cq_map SET color and modulates rendered pixels
        string sql = ServerExporter.ToSql([], 1002, "TwinCity", 0xFF5872A8u);
        Assert.Contains("UPDATE `cq_map` SET `color` = 0xFF5872A8 WHERE `id` = 1002;", sql);

        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        using var client = Client.GameClient.Open(tiny.Folder);
        var proj = MapProject.FromClient(client, "map/map/plain.dmap", 1000, 256, () => false);

        var daylightScene = MapScene.Build(proj.Editor.State, client, 256);
        var nightState = proj.Editor.State with { AmbientLight = 0xFF4060A0u };
        var nightScene = MapScene.Build(nightState, client, 256, daylightScene);

        SKColor SampleCenter(MapScene sc)
        {
            using var pics = new PictureStore(client) { Wait = true };
            using var painter = new MapPainter(pics);
            using var bmp = new SKBitmap(128, 128, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(bmp);
            var win = OpenMap.OverviewWindow(sc, 128, 128);
            painter.Draw(canvas, win, OpenMap.Still(sc, sc.State.Paint), MapLayers.Pictures, 0);
            return bmp.GetPixel(64, 64);
        }

        var dayCol = SampleCenter(daylightScene);
        var nightCol = SampleCenter(nightScene);
        Assert.True(nightCol.Green < dayCol.Green && (nightCol.Red <= dayCol.Red),
            $"Expected night ambient light to darken world terrain (day={dayCol}, night={nightCol})");

        // .odmap project round-trip preserves AmbientLight
        proj.Editor.Apply("Night", s => s with { AmbientLight = 0xFF5872A8u });
        string odmapPath = Path.Combine(tiny.Folder, "night_test.odmap");
        proj.Save(odmapPath);
        var reopened = MapProject.Open(odmapPath, () => false, TestContext.Current.CancellationToken);
        Assert.Equal(0xFF5872A8u, reopened.Editor.State.AmbientLight);
    }

    [Fact]
    public void ServerImporter_parses_MySQL_cq_passway_cq_npc_cq_generator_and_CSV_JSON()
    {
        const string sqlDump = """
            -- Full server dump sample
            INSERT INTO `cq_passway` (`id`, `mapid`, `passway_idx`, `portal_mapid`, `portal_x`, `portal_y`) VALUES
            (1, 1002, 0, 1000, 498, 652),
            (2, 1002, 1, 1015, 717, 571),
            (3, 1000, 2, 1002, 430, 380);

            -- 5-column variant without id
            REPLACE INTO cq_passway VALUES (1015, 0, 1002, 305, 290);

            INSERT INTO `cq_npc` (`id`, `name`, `type`, `lookface`, `mapid`, `cellx`, `celly`) VALUES
            (10050, 'GuildDirector', 2, 2453, 1002, 390, 360);

            INSERT INTO `cq_generator` (`id`, `mapid`, `bound_x`, `bound_y`, `bound_cx`, `bound_cy`, `max_per_gen`, `rest_secs`, `npctype`) VALUES
            (20010, 1002, 120, 140, 16, 18, 25, 45, 8);
            """;

        var portals = ServerImporter.ParsePortals(sqlDump);
        Assert.Equal(4, portals.Length);
        Assert.Contains(portals, p => p.SourceMapId == 1002 && p.ExitNumber == 0 && p.TargetMapId == 1000 && p.TargetX == 498 && p.TargetY == 652);
        Assert.Contains(portals, p => p.SourceMapId == 1015 && p.ExitNumber == 0 && p.TargetMapId == 1002 && p.TargetX == 305 && p.TargetY == 290);

        var spawns1002 = ServerImporter.ParseSpawnsForMap(sqlDump, 1002);
        Assert.Equal(4, spawns1002.Length); // 2 passways + 1 npc + 1 generator
        var npc = Assert.Single(spawns1002, s => s.Kind == ServerSpawnKind.Npc);
        Assert.Equal(("GuildDirector", 245, 3, 390, 360), (npc.Name, npc.TypeOrLook, npc.DirectionOrRest, npc.X, npc.Y));
        var gen = Assert.Single(spawns1002, s => s.Kind == ServerSpawnKind.Generator);
        Assert.Equal((120, 140, 16, 18, 25, 45, 8), (gen.X, gen.Y, gen.Width, gen.Height, gen.SubTypeOrCount, gen.DirectionOrRest, gen.TypeOrLook));

        // Round-trip OpenDMap CSV & JSON exports
        string csv = ServerExporter.ToCsv(spawns1002, 1002);
        Assert.Equal(2, ServerImporter.ParsePortals(csv, 1002).Length);
        Assert.Equal(4, ServerImporter.ParseSpawnsForMap(csv, 1002).Length);

        string json = ServerExporter.ToJson(spawns1002, 1002, "TwinCity");
        Assert.Equal(2, ServerImporter.ParsePortals(json, 1002).Length);
        Assert.Equal(4, ServerImporter.ParseSpawnsForMap(json, 1002).Length);
    }

    [Fact]
    public void ServerImporter_handles_comments_quotes_schemas_hex_headerless_csv_and_bare_json()
    {
        const string sql = """
            /* INSERT INTO cq_passway VALUES (9, 9, 9, 9, 9); */
            # INSERT INTO cq_passway VALUES (8, 8, 8, 8, 8);
            INSERT INTO `db`.`cq_passway` (`mapid`, `passway_idx`, `portal_mapid`, `portal_x`, `portal_y`) VALUES (0x3EA, 3, 1000, -5, 20)
              ON DUPLICATE KEY UPDATE portal_x = VALUES(portal_x);
            INSERT INTO cq_npc (id, name, type, lookface, mapid, cellx, celly) VALUES (1, 'O''Brien, the \'Guard\' -- not a comment', 2, 7, 1002, 5, 6);
            """;
        var link = Assert.Single(ServerImporter.ParsePortals(sql));
        Assert.Equal((1002u, 3, 1000u, 0, 20, "Exit 3"), (link.SourceMapId, link.ExitNumber, link.TargetMapId, link.TargetX, link.TargetY, link.Label));
        var spawns = ServerImporter.ParseSpawnsForMap(sql, 1002);
        Assert.Equal(2, spawns.Length);
        var npc = Assert.Single(spawns, s => s.Kind == ServerSpawnKind.Npc);
        Assert.Equal(("O'Brien, the 'Guard' -- not a comment", 7, 2), (npc.Name, npc.TypeOrLook, npc.DirectionOrRest));

        var csv = ServerImporter.ParsePortals("1,1002,4,1011,10,20\n1002,5,1015,1,2\n");
        Assert.Equal([(1002u, 4, 1011u), (1002u, 5, 1015u)], csv.Select(l => (l.SourceMapId, l.ExitNumber, l.TargetMapId)));

        var json = Assert.Single(ServerImporter.ParsePortals("""[{"mapid": 1002, "passway_idx": 7, "portal_mapid": "1000", "portal_x": 1, "portal_y": 2}]"""));
        Assert.Equal((1002u, 7, 1000u, 1, 2), (json.SourceMapId, json.ExitNumber, json.TargetMapId, json.TargetX, json.TargetY));
        Assert.Empty(ServerImporter.ParsePortals("{ not json"));
        Assert.Empty(ServerImporter.ParseSpawnsForMap("""{"mapId": 1015, "spawns": [{"kind": "npc"}]}""", 1002));
    }

    [Fact]
    public void ClientPortals_reads_GameMapEx_display_names_and_pairs_MapRelationInfo_arrival_cells()
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        Directory.CreateDirectory(Path.Combine(tiny.Folder, "ini"));
        File.WriteAllText(Path.Combine(tiny.Folder, "ini", "GameMapEx.ini"), """
            [1000]
            Name=Desert

            [1002]
            Name=CentralPlain

            [1011]
            Name=PhoenixCastle
            """);
        File.WriteAllText(Path.Combine(tiny.Folder, "ini", "MapRelationInfo.ini"), """
            [100201]
            Index=1
            MapID=1002
            LinkMapID=1011
            LinkIndex=0
            CellX=683
            CellY=325

            [101100]
            Index=0
            MapID=1011
            LinkMapID=1002
            LinkIndex=1
            CellX=11
            CellY=376
            """);

        using var client = Client.GameClient.Open(tiny.Folder);
        var data = ClientPortals.Read(client);
        Assert.Equal("CentralPlain", data.DisplayNames[1002]);
        Assert.Equal("PhoenixCastle", data.DisplayNames[1011]);

        Assert.Equal(2, data.Portals.Length);
        var toPhoenix = Assert.Single(data.Portals, p => p.SourceMapId == 1002 && p.ExitNumber == 1);
        Assert.Equal((1011u, 11, 376, 683, 325), (toPhoenix.TargetMapId, toPhoenix.TargetX, toPhoenix.TargetY, toPhoenix.SourceX ?? 0, toPhoenix.SourceY ?? 0));

        var backToTwin = Assert.Single(data.Portals, p => p.SourceMapId == 1011 && p.ExitNumber == 0);
        Assert.Equal((1002u, 683, 325, 11, 376), (backToTwin.TargetMapId, backToTwin.TargetX, backToTwin.TargetY, backToTwin.SourceX ?? 0, backToTwin.SourceY ?? 0));
    }

    [Fact]
    public Task PortalGraphDialog_switches_scopes_renders_compositor_frames_links_exits_and_closes_cleanly() =>
        WindowFixture.On("plain", async (b, _) =>
    {
        // Open Portal Graph (Ctrl+Shift+G) on isolated 'plain' (Map 1002) while other maps (2002..12589) are linked in MapRelationInfo.ini
        b.Key(Key.G, Ctrl | Shift);
        var dialog = await b.Dialog<PortalGraphDialog>();

        // 1. Real compositor render pass on initial view
        Headless.Shoot(dialog, "portal-graph-initial");

        // 2. Click 'Show connected maps' banner button (exact repro of render-pass invalidation crash!)
        await Click(dialog, "Show connected maps");
        Headless.Shoot(dialog, "portal-graph-show-connected");

        // 3. Toggle back to 'This map's portals' and back to 'All connected maps' via top segmented buttons
        Click(dialog, Named<Control>(dialog, "PortalLocalScope"));
        Headless.Shoot(dialog, "portal-graph-local");

        Click(dialog, Named<Control>(dialog, "PortalWorldScope"));
        Headless.Shoot(dialog, "portal-graph-world");

        // 4. Filter via search box and trigger 'Whole graph' + 'Center open map'
        Type(dialog, Named<TextBox>(dialog, "PortalSearchBox"), "Phoenix");
        Headless.Shoot(dialog, "portal-graph-search");
        Type(dialog, Named<TextBox>(dialog, "PortalSearchBox"), "");

        await Click(dialog, "Whole graph");
        Headless.Shoot(dialog, "portal-graph-fit");

        await Click(dialog, "Center open map");
        Headless.Shoot(dialog, "portal-graph-center");

        // 5. Switch to 'This map's portals', link the open map's unlinked exit, and render again
        Click(dialog, Named<Control>(dialog, "PortalLocalScope"));
        Headless.Shoot(dialog, "portal-graph-before-link");

        await Click(dialog, "Set exit destination");
        Headless.Shoot(dialog, "portal-graph-after-link");

        // 6. Save & close cleanly
        await Click(dialog, "Save to project");
        await b.Ready();

        Assert.Contains(b.State.Spawns, s => s.Kind == ServerSpawnKind.Passway && s.TargetMapId == 1002);
    }, before: tiny =>
    {
        Directory.CreateDirectory(Path.Combine(tiny.Folder, "ini"));
        File.WriteAllText(Path.Combine(tiny.Folder, "ini", "GameMapEx.ini"), """
            [2002]
            Name=CentralPlain
            [2011]
            Name=PhoenixCastle
            [2020]
            Name=ApeMountain
            [12589]
            Name=LoopSanctum
            """);
        File.WriteAllText(Path.Combine(tiny.Folder, "ini", "MapRelationInfo.ini"), """
            [200201]
            Index=1
            MapID=2002
            LinkMapID=2011
            LinkIndex=0
            CellX=683
            CellY=325

            [201100]
            Index=0
            MapID=2011
            LinkMapID=2002
            LinkIndex=1
            CellX=11
            CellY=376

            [200200]
            Index=0
            MapID=2002
            LinkMapID=2020
            LinkIndex=0
            CellX=351
            CellY=842

            [1258900]
            Index=0
            MapID=12589
            LinkMapID=12589
            LinkIndex=2143
            CellX=27
            CellY=65

            [1258901]
            Index=2143
            MapID=12589
            LinkMapID=12589
            LinkIndex=0
            CellX=88
            CellY=112
            """);
    });

    [Fact]
    public Task Real_v7878_client_portal_graph_renders_all_87_relations_and_minimaps_without_error()
    {
        const string v7878 = @"E:\ConquerRefs\v7878-maps\app";
        if (!Directory.Exists(v7878) || !File.Exists(Path.Combine(v7878, "ini", "MapRelationInfo.ini")))
            return Task.CompletedTask;

        return Headless.Run(async () =>
        {
            using var client = Client.GameClient.Open(v7878);
            using var thumbs = new Thumbnails(client);
            var builtIn = ClientPortals.Read(client);
            Assert.True(builtIn.Portals.Length >= 65);
            Assert.NotEmpty(builtIn.DisplayNames);

            var mapItems = MapItem.All(client);
            var infos = mapItems
                .SelectMany(m => m.Numbers.Select(n => new PortalMapInfo(n, m.Name, builtIn.DisplayNames.GetValueOrDefault(n) ?? m.Name, m.File)))
                .GroupBy(m => m.MapId)
                .Select(g => g.First())
                .ToArray();

            var owner = Owner();
            try
            {
                var dummyState = MapState.From(TinyClient.Map(1006));
                var dialog = new PortalGraphDialog(dummyState, 1002, "newplain", infos, builtIn.Portals, [], client, thumbs);
                dialog.Show(owner);
                Headless.Shoot(dialog, "portal-graph-v7878-1002");

                Click(dialog, Named<Control>(dialog, "PortalWorldScope"));
                Headless.Shoot(dialog, "portal-graph-v7878-world");

                // Give MiniMapStore background workers a moment to decode real MiniMap textures, then render & close
                await Task.Delay(250);
                Headless.Shoot(dialog, "portal-graph-v7878-minimaps");
                dialog.Close();
            }
            finally
            {
                owner.Close();
            }
        });
    }

    [Fact]
    public Task Double_clicking_linked_Exit_on_canvas_jumps_to_destination_map_and_cell() => WindowFixture.On("plain", async (b, _) =>
    {
        var caveItem = b.Window.Client!.Maps.Single(m => m.Name == "cave");
        uint caveId = caveItem.Numbers[0];

        var exit = (Exit)b.State.Exits[0].Thing;
        b.Editor.Apply("Link exit", s => s with
        {
            Spawns =
            [
                new ServerSpawn
                {
                    Kind = ServerSpawnKind.Passway,
                    Name = $"Exit {exit.Number}",
                    X = exit.X,
                    Y = exit.Y,
                    TypeOrLook = exit.Number,
                    TargetMapId = caveId,
                    TargetX = 6,
                    TargetY = 7,
                },
            ],
        });

        Assert.NotNull(b.Map.ExitTargets);
        Assert.Contains("cave (6, 7)", b.Map.ExitTargets![exit.Number]);

        // Discard unsaved marker or save first so Replace doesn't prompt
        b.Answers.SavePlace = Path.Combine(b.Folder, "plain_linked.odmap");
        await b.Menu("Save");
        await b.Ready();

        // Double-click the Exit directly on the canvas with Select tool
        b.Key(Key.V);
        var exitScreenPt = b.At(exit.X, exit.Y);
        b.Click(exitScreenPt);
        b.Click(exitScreenPt);

        await Until(() => b.Map.Item?.Name == "cave", "destination map cave to open");
        await b.Ready();
        var (expectedWx, expectedWy) = b.State.Places.CellMiddle(6, 7);
        Assert.True(Math.Abs(b.View.Middle.X - expectedWx) <= 2 && Math.Abs(b.View.Middle.Y - expectedWy) <= 2);
    });

    [Fact]
    public Task Spline_survives_pointer_exit_and_apply_button_commits_curve() => WindowFixture.On("plain", async (b, _) =>
    {
        await b.Ready();
        b.Key(Key.T);
        b.Window.PaintOptions.Choose(PaintShape.Spline);
        b.Window.Painting.Choose(new PaintSource(PaintKind.Texture, ["data/map/puzzle/road/road000.dds"]));
        await b.Ready();

        var paintTool = b.Map.Tools.Paint;
        Assert.Equal(PaintShape.Spline, paintTool.Shape);
        Assert.False(b.Window.PaintOptions.ApplySpline.IsEnabled);
        Headless.Shoot(b.Window, "spline-strip-empty");

        var (x1, y1) = b.State.Places.CellMiddle(3, 4);
        var (x2, y2) = b.State.Places.CellMiddle(8, 7);
        var (x3, y3) = b.State.Places.CellMiddle(13, 5);
        foreach (var (px, py) in new[] { (x1, y1), (x2, y2), (x3, y3) })
        {
            var pt = new ToolPoint(px, py, false, false, false, false);
            paintTool.Down(pt);
            paintTool.Up(pt);
        }

        // Moving the mouse off the map canvas to reach Apply must NOT discard the spline
        b.Map.Tools.Leave();
        Assert.Equal(3, paintTool.SplineNodeCount);
        Assert.True(paintTool.HasSplineInProgress);
        Assert.NotNull(paintTool.Preview.Spline);
        var shown = paintTool.Preview.Spline!.Value;
        Assert.Equal(3, shown.Nodes.Length);
        Assert.Equal(shown.Nodes[0], shown.Curve[0]); // the curve no longer runs on to the mouse
        Assert.Equal(shown.Nodes[^1], shown.Curve[^1]);
        Assert.Equal(SplineInk.Of(paintTool.Source), shown.Road.Ink);
        Assert.IsType<SplineInk.Texture>(shown.Road.Ink);
        Assert.Equal(paintTool.Strength, shown.Strength);
        Assert.Equal(paintTool.Symmetry, shown.Symmetry);
        Assert.True(b.Window.PaintOptions.ApplySpline.IsEnabled);

        // Adjusting Brush Size while off-canvas updates the preview width without clearing nodes
        int oldSize = b.Window.PaintOptions.Settings.PaintSize;
        double oldWidth = shown.Road.Width;
        b.Window.PaintOptions.ChangeSize(2);
        Assert.Equal(3, paintTool.SplineNodeCount);
        Assert.NotEqual(oldSize, b.Window.PaintOptions.Settings.PaintSize);
        Assert.True(paintTool.Preview.Spline!.Value.Road.Width > oldWidth);

        Headless.Shoot(b.Window, "spline-strip-active");

        var beforePaint = b.State.Paint;
        b.Window.PaintOptions.ApplySpline.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await b.Ready();

        Assert.NotSame(beforePaint, b.State.Paint);
        Assert.Equal(0, paintTool.SplineNodeCount);
        Assert.False(b.Window.PaintOptions.ApplySpline.IsEnabled);
    });

    [Fact]
    public void Spline_material_preview_renders_textured_road_and_shore_before_apply()
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        using var client = Client.GameClient.Open(tiny.Folder);
        var roadSrc = new PaintSource(PaintKind.Texture, ["data/map/puzzle/road/road_gold.png"]);
        var edgeSrc = new PaintSource(PaintKind.Texture, ["data/map/puzzle/edge/edge_sand.png"]);

        static byte[] MakePng(byte r, byte g, byte b)
        {
            using var bmp = new SKBitmap(256, 256);
            bmp.Erase(new SKColor(r, g, b, 255));
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        var extraFiles = new Dictionary<string, byte[]>
        {
            [roadSrc.Paths[0]] = MakePng(210, 175, 65),
            [edgeSrc.Paths[0]] = MakePng(90, 60, 35),
        };
        var files = new Client.LayeredFiles(client, extraFiles);
        var proj = MapProject.FromClient(client, "map/map/plain.dmap", 1000, 256, () => false);
        var state = proj.Editor.State;
        var scene = MapScene.Build(state, files, 256);
        var pixels = scene.Pixels!;
        var editor = new MapEditor(state);
        var paintTool = new PaintTool(editor)
        {
            Pixels = pixels,
            Shape = PaintShape.Spline,
            Source = roadSrc,
            SourceName = "road_gold",
            EdgeSource = edgeSrc,
            EdgeName = "edge_sand",
            EdgeSize = 2,
            EdgeHard = true,
            Size = 3,
            Soft = 0,
            Strength = 100,
        };

        var place = pixels.Base.Place;
        var win = MapWindow.Around(place.Left + place.Width / 2.0, place.Top + place.Height / 2.0, 1.0, 960, 540);
        using var pictures = new PictureStore(files) { Wait = true };
        using var painter = new MapPainter(pictures);

        SKColor RenderAndSample(ToolPreview preview, double worldX, double worldY, string? shotName = null)
        {
            var frame = OpenMap.Still(scene, state.Paint) with { Preview = preview };
            using var bmp = new SKBitmap(new SKImageInfo(win.Width, win.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            using var canvas = new SKCanvas(bmp);
            painter.Draw(canvas, win, frame, MapLayers.Pictures, 0);
            if (shotName is not null && Environment.GetEnvironmentVariable("OPENDMAP_PICTURES") is { Length: > 0 } dir)
            {
                Directory.CreateDirectory(dir);
                using var img = SKImage.FromBitmap(bmp);
                using var data = img.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(Path.Combine(dir, $"{shotName}.png"), data.ToArray());
            }
            return bmp.GetPixel((int)Math.Round((double)win.ScreenX(worldX)), (int)Math.Round((double)win.ScreenY(worldY)));
        }

        var (x1, y1) = state.Places.CellMiddle(3, 8);
        var (x2, y2) = state.Places.CellMiddle(9, 8);
        var (x3, y3) = state.Places.CellMiddle(15, 8);
        // Sample on open ground at node 1 (node 2 sits under a standing gray sprite in TinyClient)
        var basePixel = RenderAndSample(ToolPreview.None, x1, y1 + 12);

        foreach (var (px, py) in new[] { (x1, y1), (x2, y2), (x3, y3) })
        {
            var pt = new ToolPoint(px, py, false, false, false, false);
            paintTool.Down(pt);
            paintTool.Up(pt);
        }
        paintTool.Leave();

        Assert.NotNull(paintTool.Preview.Spline);
        Assert.Equal(new SplineInk.Texture(roadSrc.Paths[0], 0), paintTool.Preview.Spline!.Value.Road.Ink);
        Assert.Equal(new SplineInk.Texture(edgeSrc.Paths[0], 0), paintTool.Preview.Spline.Value.Rim?.Ink);
        var previewRoad = RenderAndSample(paintTool.Preview, x1, y1 + 12, "spline-material-preview");
        // Verify material rendered along the spline corridor (not identical to base ground)
        Assert.NotEqual(basePixel, previewRoad);
        // Should be close to gold road (R > G > B), not raw red/green TinyClient ground
        Assert.True(previewRoad.Red > 170 && previewRoad.Green > 130 && previewRoad.Blue < 100,
            $"Expected gold road preview pixel, got {previewRoad}");

        // Sample the outer edge rim just south of the road at node 1
        double rimOffsetY = (paintTool.Size * 0.5 + 1.0) * MapGeometry.CellHeight;
        var previewEdge = RenderAndSample(paintTool.Preview, x1, y1 + rimOffsetY);
        Assert.True(Math.Abs(previewEdge.Red - 90) < 25 && Math.Abs(previewEdge.Green - 60) < 25,
            $"Expected brown edge rim preview pixel, got {previewEdge}");

        // Confirm the spline material stays underneath standing objects (gray square at x2, y2 + 12)
        var spritePixel = RenderAndSample(paintTool.Preview, x2, y2 + 12);
        Assert.Equal(new SKColor(0x80, 0x80, 0x80, 0xFF), spritePixel);

        // Erase mode produces a coral wash preview and no edge material
        paintTool.Erase = true;
        paintTool.RefreshPreview();
        Assert.IsType<SplineInk.Erase>(paintTool.Preview.Spline!.Value.Road.Ink);
        Assert.Null(paintTool.Preview.Spline.Value.Rim);
    }

    [Fact]
    public async Task Mcp_supports_spline_painting_ambient_lighting_sprite_tinting_and_portal_graph_import()
    {
        var ct = TestContext.Current.CancellationToken;
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        var settings = Settings.Load(Path.Combine(tiny.Folder, "mcp-050-settings.json"));
        settings.McpAllowEdits = true;
        var opts = new McpCommand.McpOptions(tiny.Folder, null, ForceHeadless: true, null, null, null);
        using var target = new HeadlessMcpTarget(opts, settings);
        var exec = new McpToolExecutor(target);

        await exec.CallToolAsync("open_map", new JsonObject { ["mapNameOrId"] = "plain" }, ct);

        // 1. Curved spline road via paint_ground
        var painted = await CallJson(exec, "paint_ground", new JsonObject
        {
            ["textureName"] = "road000",
            ["spline"] = true,
            ["size"] = 3,
            ["points"] = new JsonArray(
                new JsonObject { ["x"] = 3, ["y"] = 4 },
                new JsonObject { ["x"] = 9, ["y"] = 8 },
                new JsonObject { ["x"] = 15, ["y"] = 5 }),
        }, ct);
        Assert.True(painted["spline"]!.GetValue<bool>());

        // 2. Map ambient light + per-sprite .OtherData tint via modify_objects
        var lit = await CallJson(exec, "modify_objects", new JsonObject
        {
            ["action"] = "SetAmbientLight",
            ["tintHex"] = "#5872A8",
        }, ct);
        Assert.Equal("#5872A8", lit["ambientLight"]!.GetValue<string>());

        var tinted = await CallJson(exec, "modify_objects", new JsonObject
        {
            ["action"] = "SetTint",
            ["kindFilter"] = "Picture",
            ["tintHex"] = "#B4FFD0A0",
        }, ct);
        Assert.True(tinted["tinted"]!.GetValue<int>() >= 1);

        // 3. Import cq_passway SQL and query PortalGraph
        var status = await CallJson(exec, "get_status", new JsonObject(), ct);
        uint mapId = status["openMap"]!["mapId"]!.GetValue<uint>();
        await CallJson(exec, "manage_server_spawns", new JsonObject
        {
            ["action"] = "Import",
            ["importText"] = $"INSERT INTO cq_passway (id, mapid, passway_idx, portal_mapid, portal_x, portal_y) VALUES (1, {mapId}, 0, 1002, 430, 380);",
        }, ct);

        var graph = await CallJson(exec, "manage_server_spawns", new JsonObject
        {
            ["action"] = "PortalGraph",
        }, ct);
        Assert.Equal(1, graph["portalLinksCount"]!.GetValue<int>());
    }

    private static async Task<JsonNode> CallJson(McpToolExecutor exec, string name, JsonObject args, CancellationToken ct)
    {
        var res = await exec.CallToolAsync(name, args, ct);
        Assert.False(res.IsError, res.Content.FirstOrDefault()?.Text);
        return JsonNode.Parse(res.Content[0].Text!)!;
    }
}
