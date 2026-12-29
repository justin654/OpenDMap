using System.Collections.Immutable;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>What the checks say about paint, imported pictures and how backgrounds fit.</summary>
public sealed class PaintCheckTests : IDisposable
{
    private readonly TinyClient tiny = TinyClient.WithGrounds(TinyKind.Json);
    private readonly GameClient client;

    public PaintCheckTests() => client = tiny.Open();
    public void Dispose() => tiny.Dispose();

    private static readonly PaintSource Grass = new(PaintKind.Texture, ["data/map/puzzle/grass/grass000.tga"]);

    private MapState Map(string name) => MapState.From(client.ReadMap($"map/map/{name}.DMap")!);
    private ProjectInfo Info(string name) =>
        MapProject.FromClient(client, $"map/map/{name}.DMap", null, name == "mud" ? 128 : 256, () => false).Info;
    private PaintBase Under(string name, out MapState state) => PaintBase.Of(state = Map(name), client, Info(name).PieceSize)!;
    private string[] Run(string name, MapState state, MapState? original = null, GameFiles? files = null, Library? library = null) =>
        [.. Find(name, state, original, files, library).Select(f => f.Text)];
    private IReadOnlyList<Finding> Find(string name, MapState state, MapState? original = null, GameFiles? files = null,
        Library? library = null) => MapChecks.Run(state, original, files ?? client, library, Stop, Info(name));

    /// <summary>The map with all of these tiles painted with one source.</summary>
    private MapState Painted(string name, PaintSource source, PaintPlane? weight = null, params (int Column, int Row)[] tiles)
    {
        var paint = GroundPaint.None(Under(name, out var state).Stamp) with { Sources = [source] };
        return state
            with { Paint = paint.WithTiles([.. tiles.DefaultIfEmpty((0, 0))
            .Select(t => (t.Item1, t.Item2, (PaintTile?)new PaintTile([new(0, weight ?? PaintPlane.Full)])))]) };
    }

    private void Table(string name, params (string Key, IReadOnlyList<string> Frames)[] rows) =>
        tiny.Write($"ani/{name}.json", AniTable.Write(rows, TableForm.Json));

    private static MapState WithLayer(MapState state, int index, int speed, string file) =>
        state with { Layers = [new(new(index, 4, speed, speed, [], []),
            [new Placed(Placed.NewId(), new BackgroundObject { File = new(260, file) })])] };

    [Theory, InlineData("plain"), InlineData("mud"), InlineData("blend")]
    public void A_good_map_has_nothing_to_report(string name) => Assert.Empty(Run(name, Map(name), Map(name)));

    [Fact]
    public void A_painted_ground_that_is_gone()
    {
        var state = Painted("mud", Grass);
        File.Delete(tiny.PathOf("map/puzzle/mud.pul"));
        client.Refresh();
        Assert.Equal(["This map's ground is missing."], Run("mud", state));
        Assert.Equal(["The ground map/puzzle/mud.pul is missing."], Run("mud", state with { Paint = null }));
    }

    [Fact]
    public void A_painted_ground_that_is_damaged_or_held_by_another_program()
    {
        var state = Painted("mud", Grass);
        var info = Info("mud");
        using (new FileStream(tiny.PathOf("map/puzzle/mud.pul"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Contains("can't be read", Assert.Single(MapChecks.Run(state, null, client, null, Stop, info)).Text);
        tiny.Write("map/puzzle/mud.pul", "PUZZLE"u8.ToArray());
        client.Refresh();
        Assert.Contains("can't be read", Assert.Single(MapChecks.Run(state, null, client, null, Stop, info)).Text);
    }

    [Fact]
    public void A_ground_of_another_size()
    {
        var state = Painted("mud", Grass);
        foreach (var other in (GroundStamp[])[state.Paint!.Under with { Columns = 9 }, state.Paint.Under with { Rows = 5 },
            state.Paint.Under with { PieceSize = 256 }, state.Paint.Under with { Blended = true }])
        {
            var found = Assert.Single(Find("mud", state with { Paint = state.Paint with { Under = other } }, Map("mud")));
            Assert.Equal((Severity.Problem, "The painted ground has another size than this client's.", false),
                (found.Severity, found.Text, found.WasThere));
        }
    }

    [Fact]
    public void A_ground_that_was_changed_since()
    {
        var state = Painted("mud", Grass);
        Assert.Empty(Run("mud", state, Map("mud")));
        Assert.Empty(Run("mud",
            state with { Paint = state.Paint! with { Under = state.Paint.Under with { Path = @"Map\Puzzle\MUD.pul" } } }, Map("mud")));
        var found =
            Assert.Single(Find("mud",
            state with { Paint = state.Paint! with { Under = state.Paint.Under with { Hash = "0123456789abcdef" } } }, Map("mud")));
        Assert.Equal((Severity.Hint, "This client's ground is not quite the one that was painted."), (found.Severity, found.Text));
    }

    /// <summary>Another program holds the tables: whatever can't be told is left out, and the rest is there.</summary>
    [Fact]
    public void Tables_that_are_in_use()
    {
        var state = Painted("mud", PaintSource.Hole, PaintFixture.Plane((x, _) => x > 9 ? 255 : 0),
            (1, 1)) with { Exits = [new(Placed.NewId(), new Exit(50, 3, 1))] };
        var (info, original) = (Info("mud"), Map("mud"));
        client.Refresh();
        using (new FileStream(tiny.PathOf("ani/mud.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        using (new FileStream(tiny.PathOf("ani/sky.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal("This exit is outside the map.",
                Assert.Single(MapChecks.Run(WithLayer(state, 0, 30, "map/puzzle/sky.pul"), original, client, null, Stop, info)).Text);
    }

    /// <summary>The pictures of the client are named by their files, ours by the name the user gave them, and each is told once.</summary>
    [Fact]
    public void Pictures_that_are_missing()
    {
        var files = new LayeredFiles(client, ImmutableDictionary<string, byte[]>.Empty);
        string snow = OwnFiles.Picture([1]), fire = OwnFiles.Picture([2]), smoke = OwnFiles.Picture([3]), loose = OwnFiles.Picture([4]);
        byte[] table = AniTable.Write([("fire", [fire, smoke])], TableForm.Json);
        files.Add(new Dictionary<string, byte[]> { [OwnFiles.Table(table)] = table, [fire] = [2] });
        var state = Painted("mud", Grass);
        state = state with
        {
            // not of this ground's size, so nobody composes it
            Paint = state.Paint! with
            {
                Under = state.Paint.Under with { Columns = 9 },
                Sources = [new(PaintKind.Texture, ["data/no/gone.dds", "data/map/puzzle/grass/grass000.tga"]),
                    new(PaintKind.Picture, [snow], 0, 0, 9, 9), new(PaintKind.Picture, [loose], 0, 0, 9, 9),
                    new(PaintKind.Ground, ["map/puzzle/no.pul"], 0, 0, 256), new(PaintKind.Texture, ["data/unused.dds"])],
                Tiles = state.Paint.WithTiles([(1, 1,
                    new([.. Enumerable.Range(0, 4)
                        .Select(i => new PaintPart(i, PaintFixture.Plane((x, _) => x / 64 == i ? 255 : 0)))]))]).Tiles,
            },
            Own = [new(OwnKind.Picture, "snow", [snow]), new(OwnKind.Object, "fire", [fire, smoke], OwnFiles.Table(table))],
        };
        string[] expected =
        [
            "The painted ground has another size than this client's.", "The picture gone.dds is missing.",
            "The ground map/puzzle/no.pul is missing.", "The picture snow is missing.",
            $"The picture {Path.GetFileName(loose)} is missing.", // ours, but its thing is no longer there
        ];
        Assert.Equal(expected.Order(StringComparer.Ordinal), Run("mud", state, Map("mud"), files).Order(StringComparer.Ordinal));

        // the object also stands on the map: told there, with its place, and not again
        var placed =
            new Placed(Placed.NewId(), TinyClient.Picture("fire", 4, 5) with { Ani = new(260, OwnFiles.InMaps(OwnFiles.Table(table))) });
        var found = Find("mud", Map("mud") with { Own = [state.Own[1]], Objects = [placed] }, Map("mud"), files);
        Assert.Equal(("The picture fire is missing.", placed.Id, (4, 5)), Assert.Single(found) is var f
            ? (f.Text, f.Id!.Value, f.Cell!.Value) : default);
        // its table too
        found = Find("mud", Map("mud") with { Own = [state.Own[1]], Objects = [placed] }, Map("mud"));
        Assert.Equal("The picture fire is missing.", Assert.Single(found).Text);
    }

    [Fact]
    public void A_picture_that_is_damaged()
    {
        tiny.Write("data/broken.dds", [1, 2, 3]);
        client.Refresh();
        Assert.Equal(["The picture broken.dds can't be read."],
            Run("mud", Painted("mud", new(PaintKind.Texture, ["data/broken.dds"]), PaintFixture.Plane((x, _) => x < 9 ? 255 : 0)),
                Map("mud")));
    }

    [Fact]
    public void Of_thousands_missing_only_a_few_are_named()
    {
        byte[] table = AniTable.Write(Enumerable.Range(0, 3000)
            .Select(i => ($"Puzzle{i}", (IReadOnlyList<string>)[OwnFiles.Picture(BitConverter.GetBytes(i))])), TableForm.Json),
            pul = TinyClient.Ground(OwnFiles.InMaps(OwnFiles.Table(table)), 60, 50, i => (ushort)i);
        var files = new LayeredFiles(client, ImmutableDictionary<string, byte[]>.Empty);
        files.Add(new Dictionary<string, byte[]> { [OwnFiles.Table(table)] = table, [OwnFiles.Ground(pul)] = pul });
        var found = Run("plain", Map("plain") with { Ground = new(260, OwnFiles.InMaps(OwnFiles.Ground(pul))) }, files: files);
        Assert.Equal(6, found.Length);
        Assert.Contains("2995 more pictures are missing.", found);
        // an own background by its name, once
        found = Run("mud",
            WithLayer(Map("mud"), 0, 0, OwnFiles.InMaps(OwnFiles.Ground(pul)))
            with { Own = [new(OwnKind.Background, "sky", [OwnFiles.Ground(pul)])] }, Map("mud"), files);
        Assert.Equal(["The picture sky is missing."], found);
    }

    [Fact]
    public void What_the_baker_can_not_write()
    {
        // more different pieces than numbers. Nothing is free, so no tile has to be composed
        var project = MapProject.Create(client, new("large", 10000, 1500, 1500, 128, null, 1004), () => false);
        var files = project.FilesOver(client);
        var state = project.Editor.State;
        var cells = state.Cells.Edit();
        for (int y = 0; y < 1500; y++)
            for (int x = 0; x < 1500; x++)
                cells[x, y] = new(1, 0, 0);
        var paint = GroundPaint.None(PaintBase.Of(state, files, 128)!.Stamp)
            with { Sources = [new(PaintKind.Picture, ["data/map/puzzle/grass/grass000.tga"], 0, 0, 96000, 48000)] };
        var tile = new PaintTile([new(0, PaintPlane.Full)]);
        paint = paint.WithTiles([.. Enumerable.Range(0, paint.Columns * paint.Rows)
            .Select(i => (i % paint.Columns, i / paint.Columns, (PaintTile?)tile))]);
        var found = Assert.Single(MapChecks.Run(state with { Cells = cells.Done(), Paint = paint }, project.Original, files, null,
            Stop, project.Info));
        Assert.Equal((Severity.Problem, GroundBaker.WhyNot(PaintBase.Of(state, files, 128)!, paint)), (found.Severity, found.Text));
    }

    /// <summary>With 128-pixel pieces each quarter of a tile counts by itself.</summary>
    [Fact]
    public void Moving_ground_that_was_painted_over()
    {
        Table("mud", ("Puzzle0", ["data/map/puzzle/mud/mud000.tga"]),
            ("Puzzle1", ["data/map/puzzle/mud/mud001.tga", "data/map/puzzle/mud/mud002.tga"]),
            ("Puzzle2", ["data/map/puzzle/mud/mud002.tga"]), ("Puzzle3", ["data/map/puzzle/mud/mud003.tga"]));
        client.Refresh();
        // piece x, y is (x + y * 8 + y) % 4: of tile 0, 0 the pieces 1, 0 and 0, 1 move
        Assert.Empty(Run("mud", Painted("mud", Grass, PaintFixture.Plane((x, y) => x < 128 == y < 128 ? 255 : 0)), Map("mud")));
        var state = Painted("mud", Grass, PaintFixture.Plane((x, y) => x < 128 && y >= 128 ? 255 : 0));
        var found = Assert.Single(Find("mud", state, Map("mud")));
        Assert.Equal((Severity.Hint, "Moving ground was painted over. It stands still now."), (found.Severity, found.Text));
        var place = Under("mud", out _).Place;
        Assert.Equal(state.Places.CellAt(place.Left + 64, place.Top + 192), found.Cell);
    }

    [Fact]
    public void A_ground_that_other_maps_stand_on()
    {
        const string text = "The ground is used by other maps too. They keep the old one.";
        Assert.DoesNotContain(text, Run("mud", Painted("mud", Grass), library: Library.Gather(client, null, Stop)));
        tiny.WriteMap("cave", Map("mud").ToFile(), twin: false);
        client.Refresh();
        var library = Library.Gather(client, null, Stop);
        Assert.Contains(text, Run("mud", Painted("mud", Grass), library: library));
        Assert.DoesNotContain(text, Run("mud", Map("mud"), library: library));
        Assert.DoesNotContain(text, Run("mud", Painted("mud", Grass)));
    }

    private static MapState Cells(MapState state, Func<int, int, MapCell, MapCell> change)
    {
        var cells = state.Cells.Edit();
        for (int y = 0; y < state.Places.Height; y++)
            for (int x = 0; x < state.Places.Width; x++)
                cells[x, y] = change(x, y, state.Cells[x, y]);
        return state with { Cells = cells.Done() };
    }

    /// <summary>All cells but these are blocked.</summary>
    private static MapState OnlyFree(MapState state, params (int X, int Y)[] free) =>
        Cells(state with { Exits = [] }, (x, y, _) => new(free.Contains((x, y)) ? (ushort)0 : (ushort)1, 0, 0));

    [Fact]
    public void Free_cells_without_ground()
    {
        var under = Under("mud", out var original);
        // the piece 2, 3 is a hole; what the map had is not the project's
        var hole = original.Places.CellAt(under.Place.Left + 2.5 * 128, under.Place.Top + 3.5 * 128);
        var beside = original.Places.CellAt(under.Place.Left + 4.5 * 128, under.Place.Top + 3.5 * 128);
        Assert.Empty(Run("mud", original, original));
        var blocked = OnlyFree(original);
        Assert.Empty(Run("mud", OnlyFree(original, beside), blocked));
        var found = Assert.Single(Find("mud", OnlyFree(original, beside, hole), blocked));
        Assert.Equal((Severity.Hint, "1 free cell has no ground.", hole, false),
            (found.Severity, found.Text, found.Cell!.Value, found.WasThere));
        Assert.Contains("free cells have no ground.", Assert.Single(Run("mud", original))); // a new map: all of it is the project's
        // a scene over it is a bridge
        var bridge = new SceneObject { File = new(260, "map/scene/house.scene"), X = hole.X, Y = hole.Y };
        Assert.Contains(client.ReadScene("map/scene/house.scene")!.Parts, p => p.Cells.Length > 0);
        Assert.DoesNotContain(Run("mud", OnlyFree(original, hole) with { Objects = [new(Placed.NewId(), bridge)] }, blocked),
            t => t.Contains("no ground"));
    }

    [Fact]
    public void Free_cells_that_paint_took_the_ground_from_or_gave_one()
    {
        var under = Under("mud", out var original);
        (int X, int Y) At(double x, double y) => original.Places.CellAt(under.Place.Left + x * 128, under.Place.Top + y * 128);
        // a hole over the tile 2, 1, which is the pieces 4 and 5 across, 2 and 3 down
        var found = Assert.Single(Find("mud", Painted("mud", PaintSource.Hole, null, (2, 1)), original));
        var (x, y) = found.Cell!.Value;
        var middle = original.Places.CellMiddle(x, y);
        Assert.InRange(middle.X - under.Place.Left, 512, 767);
        Assert.InRange(middle.Y - under.Place.Top, 256, 511);
        Assert.Contains("free cells have no ground.", found.Text);
        // only the cell in it is told, and a hole where there was none before is no news
        var free = OnlyFree(original, At(4.5, 3.5), At(2.5, 3.5));
        Assert.Equal(["1 free cell has no ground."],
            Run("mud", free with { Paint = Painted("mud", PaintSource.Hole, null, (1, 1), (2, 1)).Paint }, free));
        // paint fills the hole of the map
        Assert.Equal(["1 free cell has no ground."], Run("mud", free, OnlyFree(original)));
        Assert.Equal(["The background map/puzzle/sky.pul is hidden by the ground."],
            Run("mud", free with { Paint = Painted("mud", Grass, null, (1, 1)).Paint }, OnlyFree(original)));
    }

    [Fact]
    public void Free_cells_on_a_hole_corner_of_a_blended_ground()
    {
        var under = Under("blend", out var original);
        var paint = GroundPaint.None(under.Stamp);
        paint = paint.WithCorners([.. Enumerable.Range(0, 25).Select(i => (4 + i % 5, 4 + i / 5, GroundPaint.HoleCorner))]);
        var cell = original.Places.CellAt(under.Place.Left + 288, under.Place.Top + 400);
        var found = Find("blend", OnlyFree(original, cell) with { Paint = paint }, OnlyFree(original, cell));
        Assert.Equal(("1 free cell has no ground.", cell), Assert.Single(found) is var f ? (f.Text, f.Cell!.Value) : default);
    }

    [Theory]
    [InlineData(0, 30, 20, 14, true)] // 1024 * 30 % + 1920 = 2227 wide, 768 * 30 % + 1080 = 1310 high; it has 2560 x 1792
    [InlineData(0, 30, 18, 11, true)] // 2304 x 1408
    [InlineData(0, 30, 17, 14, false)] // 2176 wide
    [InlineData(0, 30, 20, 10, false)] // 1280 high
    [InlineData(0, 100, 20, 14, false)] // 2944 wide
    [InlineData(1, 100, 4, 4, true)] // over the ground
    public void A_background_that_ends_before_the_map_does(int index, int speed, int columns, int rows, bool fits)
    {
        tiny.Write("map/puzzle/small.pul", TinyClient.Ground("ani/sky.ani", columns, rows, _ => 0));
        tiny.Write("map/puzzle/rolls.pul", TinyClient.Ground("ani/sky.ani", columns, rows, _ => 0, (1, 0)));
        client.Refresh();
        var state = WithLayer(Map("mud"), index, speed, "map/puzzle/small.pul");
        var found = Find("mud", state, Map("mud"));
        if (fits)
            Assert.Empty(found);
        else
            Assert.Equal((Severity.Hint, "The background map/puzzle/small.pul ends before the map does.", state.Layers[0].Items[0].Id),
                Assert.Single(found) is var f ? (f.Severity, f.Text, f.Id!.Value) : default);
        Assert.All(Find("mud", state, WithLayer(Map("mud"), index, speed, "map/puzzle/small.pul")), f => Assert.True(f.WasThere));
        Assert.Empty(Run("mud", WithLayer(Map("mud"), index, speed, "map/puzzle/rolls.pul"), Map("mud")));
    }

    [Fact]
    public void A_background_with_pieces_of_another_size()
    {
        Table("wide", ("Puzzle0", ["data/map/puzzle/grass/grass000.tga"]));
        byte[] pul = TinyClient.Ground("ani/wide.ani", 20, 20, i => i == 0 ? PieceGround.Empty : (ushort)0);
        tiny.Write(OwnFiles.Ground(pul), pul);
        client.Refresh();
        var state = WithLayer(Map("mud"), 0, 30, OwnFiles.InMaps(OwnFiles.Ground(pul)));
        var found = Assert.Single(Find("mud", state with { Own = [new(OwnKind.Background, "sky", [OwnFiles.Ground(pul)])] }, Map("mud")));
        Assert.Equal((Severity.Problem, "The background sky has pieces of another size."), (found.Severity, found.Text));
        // with another movement it is another file, but still the same background; without an own one its table tells what it was
        var (path, file) = LayerEdits.WithRoll((PieceGround)GroundFile.Read(pul, "wide"), 5, 0);
        tiny.Write(path, file);
        client.Refresh();
        state = LayerEdits.Change(state, state.Layers[0].Items[0].Id, path);
        Assert.Equal(["The background sky has pieces of another size."],
            Run("mud", state with { Own = [new(OwnKind.Background, "sky", [OwnFiles.Ground(pul)])] }, Map("mud")));
        Assert.Equal(["The background wide has pieces of another size."], Run("mud", state, Map("mud")));
    }

    [Fact]
    public void A_background_that_nothing_can_be_seen_of()
    {
        const string text = "The background map/puzzle/sky.pul is hidden by the ground.";
        var original = WithLayer(Map("mud"), 0, 30, "map/puzzle/sky.pul");
        Assert.Empty(Run("mud", original, original)); // through the hole
        var filled = Painted("mud", Grass, null, (1, 1)) with { Layers = original.Layers };
        Assert.Contains(text, Run("mud", filled, original));
        // it lies over the ground
        Assert.DoesNotContain(text, Run("mud", filled with { Layers = WithLayer(original, 1, 30, "map/puzzle/sky.pul").Layers }, original));
        var pin = (filled.Paint! with { Sources = [Grass, PaintSource.Hole] })
            .WithTiles([(3, 0, new([new(1, PaintFixture.Plane((x, y) => (x, y) == (255, 255) ? 255 : 0))]))]);
        Assert.DoesNotContain(text, Run("mud", filled with { Paint = pin }, original)); // one clear pixel is enough
        // the plain ground has no hole
        Assert.Contains(text, Run("plain", WithLayer(Map("plain"), 0, 30, "map/puzzle/sky.pul"), Map("plain")));
    }

    [Fact]
    public void It_can_be_stopped() =>
        Assert.ThrowsAny<OperationCanceledException>(() => MapChecks.Run(Painted("mud", Grass), null, client, null,
            new CancellationToken(true), Info("mud")));
}
