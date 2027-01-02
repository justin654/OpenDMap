using System.Collections.Immutable;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.Tests;

public sealed class V7878ParityTests
{
    [Fact]
    public void Walkability_checks_bit_1_only_allowing_jumping_and_exits_on_0x04_surface_flag_cells()
    {
        var cells = new MapCell[6 * 4];
        for (int i = 0; i < cells.Length; i++)
            cells[i] = new(MapCell.SurfaceBit, 0, 0); // 0x04 walkable surface flag everywhere
        cells[1 * 6 + 3] = new(MapCell.BlockedBit | MapCell.SurfaceBit, 0, 0); // 0x05 blocked + flag

        var map = new DMapFile(DMapFile.NewHead(1006), new(260, "map/puzzle/plain.pul"), 6, 4, [.. cells],
            [new Exit(2, 2, 1)], [], [], []);
        var state = MapState.From(map);

        Assert.False(state.Cells[2, 2].IsBlocked);
        Assert.True(state.Cells[2, 2].HasSurfaceFlag);
        Assert.True(state.Cells[3, 1].IsBlocked);
        Assert.True(state.Cells[3, 1].HasSurfaceFlag);

        var reach = JumpChecker.Analyze(state, null, 0, 0);
        Assert.Equal(23, reach.WalkedCells.Length);
        Assert.DoesNotContain((3, 1), reach.WalkedCells);
    }

    [Fact]
    public void Non_new_v1006_dmap_without_cover_extra_falls_back_cleanly_and_new_projects_append_new_suffix()
    {
        // Build a Conquer.exe m_bIsNewMap == 0 stream: version 1006, 1x1 cell, 0 exits, 0 ground objects, 1 cover WITHOUT Extra, 0 layers.
        var w = new ByteWriter();
        w.Bytes(DMapFile.NewHead(1006).Head.AsSpan());
        w.Text(new(260, "map/puzzle/plain.pul"), 260);
        w.I32(1); w.I32(1);
        w.U16(0); w.U16(0); w.U16(0);
        w.U32(2); // row 0 check for (0,0,0) at x=0,y=0: 0*(1) + 2*(1) = 2
        w.I32(0); // exits
        w.I32(0); // ground objects
        w.I32(1); // objects
        w.I32((int)MapObjectType.Cover);
        w.Text(new(260, "ani/test.ani"), 260);
        w.Text(new(128, "Tree"), 128);
        foreach (int v in (ReadOnlySpan<int>)[0, 0, 1, 1, 10, 20, 100])
            w.I32(v);
        w.I32(0); // layers

        byte[] nonNewStream = w.ToArray();
        var read = DMapFile.Read(nonNewStream, "custom_arena.dmap");
        Assert.True(read.Head.OmitNewExtras);
        var cover = Assert.Single(read.Objects.OfType<CoverObject>());
        Assert.Equal("Tree", cover.Key.Value);
        Assert.Equal(0, cover.Extra);
        // Writing back a non-_new v1006 stream must round-trip byte-for-byte without injecting CoverObject.Extra!
        Assert.Equal(nonNewStream, MapState.From(read).ToFile().Write());

        using var tiny = new TinyClient(TinyKind.Packed);
        tiny.Write("map/map/city01_new.7z", PackedMap.Pack(TinyClient.Map(1006, 10, 10).Write(), "city01_new.DMap"));
        tiny.Write("ini/GameMap.dat", MapList.Add(tiny.Read("ini/GameMap.dat"), json: false, new(1099, "map/map/city01_new.7z", 256)));
        using var client = tiny.Open();
        var created = MapProject.Create(client, new("jade_capital", 10050, 16, 16, 256, null, 1006), () => true);
        Assert.Equal("map/map/jade_capital_new.7z", created.Info.File);
    }

    [Fact]
    public void OtherData_parses_and_edits_sprite_light_ground_puzzle_tint_and_scene_layer_tints()
    {
        var cover = new CoverObject { Ani = new(260, "ani/test.ani"), Key = new(128, "Lamp"), X = 2, Y = 2 };
        var layer0 = new MapLayer(0, 4, 30, 30, [160, 5, 6], [new BackgroundObject { File = new(260, "map/puzzle/sky.pul") }]);
        var layer1 = new MapLayer(1, 4, 45, 45, [160, 5, 6], [new BackgroundObject { File = new(260, "map/puzzle/clouds.pul") }]);
        var dmap = new DMapFile(DMapFile.NewHead(1006), new(260, "map/puzzle/plain.pul"), 8, 8, [.. new MapCell[64]],
            [], [], [cover], [layer0, layer1]);

        string otherText = string.Join("\r\n",
            "[Header]", "SenceLayerAmount=1", "TerrainLayerAmount=1", "InteractiveLayerAmount=1", "",
            "[SceneLayer1]", "Alpha=255", "Light=110", "Red=170", "Green=160", "Blue=200",
            "PuzzleAlpha=255", "PuzzleLight=128", "PuzzleRed=255", "PuzzleGreen=255", "PuzzleBlue=255", "",
            "[TerrainLayer0]", "Alpha=255", "Light=128", "Red=255", "Green=255", "Blue=255",
            "PuzzleAlpha=255", "PuzzleLight=145", "PuzzleRed=240", "PuzzleGreen=250", "PuzzleBlue=210", "MapObjAmount=0", "",
            "[InteractiveLayer0]", "Alpha=255", "Light=160", "Red=200", "Green=255", "Blue=255",
            "PuzzleAlpha=255", "PuzzleLight=128", "PuzzleRed=255", "PuzzleGreen=255", "PuzzleBlue=255",
            "MapObjAmount=1", "MapObjIndex0=0", "Alpha0=255", "Light0=192", "Red0=255", "Green0=200", "Blue0=100", "", "");

        var state = MapState.From(dmap, GameText.Encoding.GetBytes(otherText));
        Assert.NotNull(state.Looks);
        Assert.True(state.Looks!.Understood);

        int id = state.Objects[0].Id;
        Assert.Equal(new LookColor(0xFFFFC864u, 192), state.Looks.OwnSpriteLookOf(id, isLying: false));
        Assert.Equal(240, state.Looks.SpriteLookOf(id, isLying: false).Light); // 192 * 160 / 128 = 240 overbright!
        Assert.Equal(new LookColor(0xFFF0FAD2u, 145), state.Looks.GroundLook);
        Assert.Equal(new LookColor(0xFFAAA0C8u, 110), state.Looks.SceneLayerLook(1));

        // Changing tint preserves existing Light=192; moving layer 1 below layer 0 remaps [SceneLayer1] -> [SceneLayer0].
        state = PictureLooks.SetPictureTint(state, ImmutableHashSet.Create(id), 0xFF80C0FFu);
        Assert.Equal(new LookColor(0xFF80C0FFu, 192), state.Looks!.OwnSpriteLookOf(id, isLying: false));

        state = LayerEdits.Move(state, 1, -1);
        Assert.Equal(new LookColor(0xFFAAA0C8u, 110), state.Looks!.SceneLayerLook(0));
    }

    [Fact]
    public void Type_3_parallax_scene_sprites_round_trip_and_parallax_window_shifts_accurately()
    {
        var parallaxSprite = new CoverObject
        {
            OnParallaxLayer = true, Ani = new(260, "ani/sky.ani"), Key = new(128, "Cloud01"),
            X = 5, Y = 6, OffsetX = 32, OffsetY = 16, FrameInterval = 45, Extra = 2,
        };
        Assert.Equal(MapObjectType.SceneSprite, parallaxSprite.Type);
        var layer = new MapLayer(0, 4, 30, 50, [160, 5, 6], [parallaxSprite]);
        var dmap = new DMapFile(DMapFile.NewHead(1006), new(260, "map/puzzle/plain.pul"), 10, 10, [.. new MapCell[100]],
            [], [], [], [layer]);

        var again = DMapFile.Read(dmap.Write(), "sky_test_new.dmap");
        var readSprite = Assert.IsType<CoverObject>(Assert.Single(again.Layers[0].Objects));
        Assert.True(readSprite.OnParallaxLayer);
        Assert.Equal((5, 6, 32, 16, 45, 2),
            (readSprite.X, readSprite.Y, readSprite.OffsetX, readSprite.OffsetY, readSprite.FrameInterval, readSprite.Extra));

        var places = new MapGeometry(100, 100);
        var centered = MapWindow.Around(places.PixelWidth / 2.0, places.PixelHeight / 2.0, 1.0, 800, 600);
        Assert.Equal((0, 0), centered.ParallaxShift(places, 30, 50));

        var panned = centered with { X = centered.X + 1000, Y = centered.Y + 400 };
        Assert.Equal((700, 200), panned.ParallaxShift(places, 30, 50));
    }

    [Fact]
    public void RegionIni_MusicRegionIni_and_GameMapEx_titles_parse_and_round_trip()
    {
        const string regionIni = """
            // Safe & banner zones
            1002 4 250 109 100 110 TwinCity TwinCity 0 0 0 0 none none
            1002 6 381 305 124 129 TwinCity none 0 0 0 0 none none
            1036 8 0 0 1000 1000 Market none 4 999 1 0 none none
            """;

        var table = MapRegionTable.Parse(regionIni);
        Assert.Equal(3, table.Regions.Length);
        var tc = table.ForMap([1002]);
        Assert.Equal(["City Banner", "Safe / PK"], tc.Select(r => r.KindName));

        string replaced = MapRegionTable.ReplaceForMap(regionIni, 1002,
            [new MapRegion(1002, 6, 200, 200, 80, 80, "TwinSafe")]);
        var reparsed = MapRegionTable.Parse(replaced);
        Assert.Single(reparsed.ForMap([1002]));
        Assert.Single(reparsed.ForMap([1036]));

        const string musicIni = "//Twin City Header\r\n[MusicRegion001]\r\nMapid=1002\r\nBound_X=10\r\nBound_Y=20\r\nBound_CX=50\r\nBound_CY=60\r\nTitleMusic=NULL\r\nTitleMusicTime=0\r\nAmount=1\r\nMusic0=sound/tc.mp3\r\nMusicTime0=67\r\nDelayTime=5\r\n\r\n//Other Map Comment\r\n[MusicRegion002]\r\nMapid=1036\r\nBound_X=0\r\nBound_Y=0\r\nBound_CX=999\r\nBound_CY=999\r\nTitleMusic=NULL\r\nTitleMusicTime=0\r\nAmount=1\r\nMusic0=sound/market.mp3\r\nMusicTime0=92\r\nDelayTime=5\r\n";
        // Unchanged replace is 100% byte-for-byte identical
        Assert.Equal(musicIni, MusicRegionTable.ReplaceForMap(musicIni, 1002, MusicRegionTable.Parse(musicIni).ForMap([1002])));
        string updatedMusic = MusicRegionTable.ReplaceForMap(musicIni, 1002,
            [new MusicRegion("MusicRegion001", 1002, 0, 0, 100, 100, "sound/intro.mp3", ["sound/loop.mp3"], 30, [75], 5)]);
        Assert.Contains("Amount=1\r\nMusic0=sound/loop.mp3\r\nMusicTime0=75\r\nDelayTime=5", updatedMusic);
        Assert.Contains("//Other Map Comment\r\n[MusicRegion002]\r\nMapid=1036", updatedMusic);
        Assert.Contains("MusicTime0=92", updatedMusic);
        var m = Assert.Single(MusicRegionTable.Parse(updatedMusic).ForMap([1002]));
        Assert.Equal(("sound/intro.mp3", "sound/loop.mp3"), (m.TitleMusic, m.PrimaryTrack));

        using var tiny = new TinyClient(TinyKind.Json);
        tiny.Write("ini/GameMapEx.ini", GameText.Encoding.GetBytes("[1002]\r\nName=CentralPlain\r\n"));
        using var client = tiny.Open();
        var items = MapItem.All(client);
        Assert.Contains(items, i => i.Title == "CentralPlain" && i.Matches("CentralPlain"));
    }

    [Fact]
    public Task Cell_flag_mode_keeps_blocked_walls_visible_and_RegionsDialog_auto_commits_dirty_edits() => Headless.Run(async () =>
    {
        var shown = new ShownLayers();
        shown.ShowFor(ToolKind.Blocked, water: false, cellFlag: true);
        Assert.True(shown.On.HasFlag(MapLayers.Blocked) && shown.On.HasFlag(MapLayers.CellFlags));
        shown.ShowFor(ToolKind.Blocked, water: false, cellFlag: false);
        Assert.True(shown.On.HasFlag(MapLayers.Blocked) && !shown.On.HasFlag(MapLayers.CellFlags));

        var owner = Hand.Owner();
        var dialog = new RegionsDialog(
            1002, "newplain_new",
            [new MapRegion(1002, 5, 0, 0, 0, 0, "CentralPlain", "WindPlain"), new MapRegion(1002, 15, 10, 20, 30, 40, "CustomArea")],
            [new MusicRegion("Region_1002", 1002, 0, 0, 100, 100, null, ["sound/a.mp3", "sound/b.mp3"], 0, [67, 88], 5)],
            (5, 5), null, (_, _) => { }, ["sound/a.mp3", "sound/explore.mp3"]);

        var task = dialog.ShowDialog<RegionsResult?>(owner);
        await Until(() => dialog.IsVisible, "RegionsDialog to open");

        // Row 0 is Type 5 (0x0 bounds): switch to Audio tab without touching row 0 -> 0x0 bounds must NOT be mutated to 1x1!
        Hand.Click(dialog, Hand.Find(dialog, "Audio zones (MusicRegion.ini)")!);
        Hand.Type(dialog, Hand.Named<Avalonia.Controls.TextBox>(dialog, "PrimaryRegionText"), "sound/explore.mp3");
        await Hand.Click(dialog, "Apply to project");

        var result = await task;
        owner.Close();
        Assert.NotNull(result);
        Assert.Equal((5, 0, 0), (result!.MapRegions[0].RegionType, result.MapRegions[0].Width, result.MapRegions[0].Height));
        Assert.Equal((15, "CustomArea"), (result.MapRegions[1].RegionType, result.MapRegions[1].Title));
        var savedMusic = Assert.Single(result.MusicRegions);
        Assert.Equal(["sound/explore.mp3", "sound/b.mp3"], savedMusic.Tracks);
        Assert.Equal([67, 88], savedMusic.TrackTimes);

        // McpDialog tolerates trailing commas/comments and refuses malformed JSON instead of wiping servers
        string withComment = "// comment\n{ \"mcpServers\": { \"existing\": { \"command\": \"uvx\" }, }, }";
        string merged = McpDialog.MergeClaudeDesktopConfig(withComment, @"C:\OpenDMap.exe", null);
        Assert.Contains("\"existing\"", merged);
        Assert.ThrowsAny<Exception>(() => McpDialog.MergeClaudeDesktopConfig("{ broken json", @"C:\OpenDMap.exe", null));
    });

    [Fact]
    public void Edited_regions_save_in_odmap_and_install_and_revert_atomically_without_direct_client_writes()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        const string origRegionIni = "1002 6 10 10 50 50 TwinSafe none 0 0 0 0 none none\r\n1036 8 0 0 100 100 Market none 0 0 0 0 none none\r\n";
        const string origMusicIni = "//TC\r\n[MusicRegion001]\r\nMapid=1002\r\nBound_X=0\r\nBound_Y=0\r\nBound_CX=100\r\nBound_CY=100\r\nTitleMusic=NULL\r\nTitleMusicTime=0\r\nAmount=1\r\nMusic0=sound/old.mp3\r\nMusicTime0=64\r\nDelayTime=5\r\n\r\n";
        tiny.Write("ini/region.ini", GameText.Encoding.GetBytes(origRegionIni));
        tiny.Write("ini/MusicRegion.ini", GameText.Encoding.GetBytes(origMusicIni));

        using var client = tiny.Open();
        var project = MapProject.FromClient(client, "map/map/plain.dmap", 1002, 256, () => false);
        project.Editor.Apply("Update map regions", s => s with
        {
            Regions = new(1002,
                [new MapRegion(1002, 6, 20, 25, 60, 65, "NewSafe")],
                [new MusicRegion("MusicRegion001", 1002, 0, 0, 100, 100, null, ["sound/new.mp3"], 0, [72], 5)]),
        });

        // Client ini files on disk are completely untouched before Install!
        Assert.Equal(origRegionIni, GameText.Encoding.GetString(tiny.Read("ini/region.ini")));
        Assert.Equal(origMusicIni, GameText.Encoding.GetString(tiny.Read("ini/MusicRegion.ini")));

        // Round-trips through .odmap project file
        var ct = TestContext.Current.CancellationToken;
        using var folder = new TestFolder();
        string odmapPath = Path.Combine(folder.Path, "plain.odmap");
        project.Save(odmapPath);
        var reopened = MapProject.Open(odmapPath, () => false, ct);
        Assert.True(EditedRegions.Same(project.Editor.State.Regions, reopened.Editor.State.Regions));

        // Install writes ini/region.ini & ini/MusicRegion.ini atomically, and Revert puts the exact originals back byte-for-byte!
        var installer = new Installer(client, reopened);
        var plan = Planner.ForInstall(reopened, reopened.Editor.State, client, new(1006, false), installer.History(), stop: ct);
        Assert.Empty(plan.Blockers);
        Assert.Contains(plan.Files, f => f.Path.Equals("ini/region.ini", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.Files, f => f.Path.Equals("ini/MusicRegion.ini", StringComparison.OrdinalIgnoreCase));

        var record = installer.Install(plan);
        Assert.Contains("NewSafe", GameText.Encoding.GetString(tiny.Read("ini/region.ini")));
        Assert.Contains("Market", GameText.Encoding.GetString(tiny.Read("ini/region.ini")));
        Assert.Contains("Music0=sound/new.mp3\r\nMusicTime0=72", GameText.Encoding.GetString(tiny.Read("ini/MusicRegion.ini")));

        var revertPlan = installer.PlanRevert(record);
        Assert.Null(revertPlan.Blocker);
        installer.Revert(revertPlan, new HashSet<string>());
        Assert.Equal(origRegionIni, GameText.Encoding.GetString(tiny.Read("ini/region.ini")));
        Assert.Equal(origMusicIni, GameText.Encoding.GetString(tiny.Read("ini/MusicRegion.ini")));
    }

    [Fact]
    public void Legacy_v4330_13_column_region_ini_and_Classic_JSON_region_tables_parse_and_round_trip()
    {
        // 1. v4330 13-column region.ini (with blank line separator) keeps 13 columns and blank lines intact!
        const string v4330Ini = "1002 4 348 209 160 225 TwinCity TwinCity 0 0 0 0 none\r\n\r\n1010 5 0 0 0 0 ToweringPeak BirthVillage 0 0 0 0 none\r\n";
        Assert.Equal(v4330Ini, MapRegionTable.ReplaceForMap(v4330Ini, 1002, MapRegionTable.Parse(v4330Ini).ForMap([1002])));
        string edited4330 = MapRegionTable.ReplaceForMap(v4330Ini, 1002, [new MapRegion(1002, 4, 300, 200, 150, 200, "TwinCity", "TwinCity")]);
        Assert.Equal(13, edited4330.Split("\r\n")[0].Split(' ').Length);
        Assert.Contains("\r\n\r\n1010 5 0 0 0 0 ToweringPeak BirthVillage 0 0 0 0 none\r\n", edited4330);

        // 2. Classic Conquer ini/region.json + ini/MusicRegion.json parse and round-trip!
        const string regionJson = """
            [
              { "map_id": 1002, "type": "desc", "begin_x": 348, "begin_y": 209, "width": 160, "height": 225, "string0": "TwinCity", "string1": "TwinCity", "data0": 0, "data1": 0, "data2": 0, "data3": 0, "music": "none" },
              { "map_id": 1010, "type": "global_desc", "begin_x": 0, "begin_y": 0, "width": 0, "height": 0, "string0": "ToweringPeak", "string1": "BirthVillage", "data0": 0, "data1": 0, "data2": 0, "data3": 0, "music": "none" }
            ]
            """;
        var parsedRegJson = MapRegionTable.ParseJson(regionJson);
        Assert.Equal((4, "TwinCity"), (parsedRegJson.ForMap([1002])[0].RegionType, parsedRegJson.ForMap([1002])[0].Title));
        Assert.Equal((5, 0, 0), (parsedRegJson.ForMap([1010])[0].RegionType, parsedRegJson.ForMap([1010])[0].Width, parsedRegJson.ForMap([1010])[0].Height));
        string updatedRegJson = MapRegionTable.ReplaceForMapJson(regionJson, 1002, [new MapRegion(1002, 4, 100, 100, 50, 50, "NewTwin", "Twin")]);
        Assert.Equal("NewTwin", MapRegionTable.ParseJson(updatedRegJson).ForMap([1002])[0].Title);
        Assert.Equal("ToweringPeak", MapRegionTable.ParseJson(updatedRegJson).ForMap([1010])[0].Title);

        const string musicJson = """
            [
              { "map_id": 1002, "begin_x": 345, "begin_y": 210, "width": 185, "height": 243, "title": { "path": "sound/music03.mp3", "time": 30 }, "other": [ { "path": "sound/music07.mp3", "time": 67 } ], "interval": 5 },
              { "map_id": 1011, "begin_x": 0, "begin_y": 0, "width": 999, "height": 999, "other": [ { "path": "sound/phoenix.mp3", "time": 80 } ], "interval": 5 }
            ]
            """;
        var parsedMusicJson = MusicRegionTable.ParseJson(musicJson);
        Assert.Equal(("sound/music03.mp3", "sound/music07.mp3", 67),
            (parsedMusicJson.ForMap([1002])[0].TitleMusic, parsedMusicJson.ForMap([1002])[0].PrimaryTrack, parsedMusicJson.ForMap([1002])[0].TrackTimes[0]));
        string updatedMusicJson = MusicRegionTable.ReplaceForMapJson(musicJson, 1002,
            [new MusicRegion("MusicRegion001", 1002, 0, 0, 500, 500, null, ["sound/new_tc.mp3"], 0, [95], 5)]);
        Assert.Equal("sound/new_tc.mp3", MusicRegionTable.ParseJson(updatedMusicJson).ForMap([1002])[0].PrimaryTrack);
        Assert.Equal("sound/phoenix.mp3", MusicRegionTable.ParseJson(updatedMusicJson).ForMap([1011])[0].PrimaryTrack);
    }

    [Theory(SkipTestWithoutData = true), MemberData(nameof(RealClientTests.Clients), MemberType = typeof(RealClientTests))]
    public void Real_client_region_and_music_tables_across_all_eras_parse_and_preserve_untouched_bytes(string folder)
    {
        using var client = OpenDMap.Client.GameClient.Open(folder);
        var mapReg = MapRegionTable.Read(client.Read);
        var musicReg = MusicRegionTable.Read(client.Read);

        if (client.Read("ini/region.ini") is { Length: > 0 } regIniBytes)
        {
            string raw = GameText.Encoding.GetString(regIniBytes);
            Assert.NotEmpty(mapReg.Regions);
            Assert.Equal(raw, MapRegionTable.ReplaceForMap(raw, 1002, mapReg.ForMap([1002])));
        }
        if (client.Read("ini/region.json") is { Length: > 0 })
            Assert.NotEmpty(mapReg.Regions);

        if (client.Read("ini/MusicRegion.ini") is { Length: > 0 } musicIniBytes)
        {
            string raw = GameText.Encoding.GetString(musicIniBytes);
            Assert.NotEmpty(musicReg.Regions);
            Assert.Equal(raw, MusicRegionTable.ReplaceForMap(raw, 1002, musicReg.ForMap([1002])));
        }
        if (client.Read("ini/MusicRegion.json") is { Length: > 0 })
            Assert.NotEmpty(musicReg.Regions);
    }
}
