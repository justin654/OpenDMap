using System.Collections.Immutable;
using System.Text;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>Paint, imported things and files of ours in a project.</summary>
public class PaintedProjectTests : PaintedProjectTestBase
{
    /// <summary>The same paint, with its sources counted one lower.</summary>
    private static void AssertWithoutFirstSource(GroundPaint paint, GroundPaint now)
    {
        for (int row = 0; row < paint.Rows; row++)
            for (int column = 0; column < paint.Columns; column++)
                Assert.Equal(paint.Tile(column, row)?.Parts.Select(p => (p.Source - 1, Convert.ToHexString(p.Weight.Packed))),
                    now.Tile(column, row)?.Parts.Select(p => (p.Source, Convert.ToHexString(p.Weight.Packed))));
        for (int y = 0; y < paint.CornerRows; y++)
            for (int x = 0; x < paint.CornerColumns; x++)
                Assert.Equal(paint.Corner(x, y) is > 1 and var n ? n - 1 : paint.Corner(x, y), now.Corner(x, y));
    }

    [Theory, InlineData("plain", 256), InlineData("mud", 128), InlineData("blend", 256)]
    public void Paint_and_imported_things_come_back(string map, int pieceSize)
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var before = tiny.Files();
        var client = tiny.Open();
        var project = Open(client, map, pieceSize);
        var files = project.FilesOver(client);
        var ours = new OwnFileSet();
        string snow = ours.Picture("snow"), sand = ours.Picture("sand"), fire = ours.Object("fire", snow, sand, snow),
            sky = ours.Pieces(ours.Table(sand)), unused = ours.Picture("unused");
        files.Add(ours.Files);
        var paint = None(project, files);
        bool blended = paint.Under.Blended;
        Assert.Equal(map == "blend", blended);
        PaintSource[] sources =
        [
            new(PaintKind.Picture, [unused], 1, 2, 3, 4), PaintFixture.Grass, PaintSource.Hole,
            new(PaintKind.Texture, [@"Data\Snow.dds", snow]),
            new(PaintKind.Picture, [sand], -5, 7, 300, 200), new(PaintKind.Ground, ["map/puzzle/plain.pul"], -640, 64, 256),
        ];
        paint = (paint with { Sources = [.. sources] })
            .WithTiles([(0, 0, Tile((1, PaintPlane.Full))), (2, 0, Tile((3, Soft), (4, Rest))), (1, 1, Tile((5, Soft))),
            (2, 1, Tile((2, PaintFixture.Plane((x, y) => (x ^ y) & 127)), (1, PaintFixture.Plane((x, y) => 128 - ((x ^ y) & 127)))))]);
        if (blended)
            paint = paint.WithCorners([(0, 0, 3), (1, 0, 3), (12, 0, 1), (0, 1, 5), (5, 7, 3), (12, 12, 5)]);
        ImmutableArray<OwnThing> own =
        [
            new(OwnKind.Object, "fire", [snow, sand, snow], fire, 80, 12, -3), new(OwnKind.Texture, "雪", [snow]),
            new(OwnKind.Picture, "sand", [sand]), new(OwnKind.Background, "sky", [sky]),
        ];
        Set(project, s => s with { Paint = paint, Own = own });

        project.Save(PathOf("a.odmap"));
        Assert.Equal(new[] { "project.json", "map.dmap", "original.dmap", "paint/paint.json", "paint/tiles.bin" }.Concat(blended
            ? ["paint/corners.bin"] : [])
            .Concat(ours.Files.Keys.Where(f => f != unused).Select(f => "files/" + f)).Order(), Entries(PathOf("a.odmap")).Order());
        var again = Opened(PathOf("a.odmap"), No);
        var (state, now) = (again.Editor.State, again.Editor.State.Paint!);
        Assert.Equal(sources[1..], now.Sources); // the unused one is gone
        Assert.Equal(paint.Under, now.Under);
        Assert.Same(PaintPlane.Full, now.Tile(0, 0)!.Parts[0].Weight);
        Assert.Equal([0], now.Tile(0, 0)!.Parts.Select(p => p.Source));
        AssertWithoutFirstSource(paint, now);
        Assert.Equal(own.Select(o => o with { Files = [] }), state.Own.Select(o => o with { Files = [] }));
        Assert.Equal(own.Select(o => string.Join(",", o.Files)), state.Own.Select(o => string.Join(",", o.Files)));
        Assert.Empty(state.Files);
        var (needed, missing) = OwnFiles.Needed(state, again.FilesOver(client));
        Assert.Empty(missing);
        TinyClient.AssertSame(ours.Files.Where(f => f.Key != unused).ToDictionary(), needed.ToDictionary());
        Assert.Equal((null, false), (again.Original!.Paint, again.Editor.Unsaved));
        Assert.True(again.Original!.Own.IsEmpty);
        TinyClient.AssertSame(before, tiny.Files());
        // and the same bytes again
        again.Save(PathOf("b.odmap"));
        Assert.Equal(File.ReadAllBytes(PathOf("b.odmap")).Length, File.ReadAllBytes(PathOf("a.odmap")).Length);
    }

    private static MapState With(MapState s, params OwnThing[] things) => s with { Own = [.. things] };
    private static IEnumerable<string> Saved(string path) => Entries(path).Where(e => e.StartsWith("files/")).Select(e => e[6..])
        .Order(StringComparer.Ordinal);

    [Fact]
    public void A_retouched_picture_can_be_saved_and_opened()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        var client = tiny.Open();
        string path = OwnFiles.Picture([1]);
        tiny.Write(path, [2, 2]); // not what its name says
        Set(project, s => With(s, new OwnThing(OwnKind.Texture, "snow", [path])));
        project.FilesOver(client);
        project.Save(PathOf("a.odmap"));
        var again = Opened(PathOf("a.odmap"), No);
        again.Save(PathOf("b.odmap"));
        Assert.Equal([2, 2], Opened(PathOf("b.odmap"), No).FilesOver(tiny.Open()).Read(path)!);
    }

    /// <summary>Opened and saved before any client is there, as a test or a later command does it.</summary>
    [Fact]
    public void Files_from_a_project_wait_for_a_client()
    {
        using TinyClient tiny = new(TinyKind.Json), other = new(TinyKind.Ani);
        var client = tiny.Open();
        var project = MapProject.Create(client, new("meadow", 10000, 20, 16, 256, null, 1004), No);
        var ours = new OwnFileSet();
        string sky = ours.Pieces(ours.Table(ours.Picture("sky")));
        project.FilesOver(client).Add(ours.Files);
        Set(project, s => With(s, new OwnThing(OwnKind.Background, "sky", [sky])));
        project.Save(PathOf("a.odmap"));

        var again = Opened(PathOf("a.odmap"), No);
        Assert.Null(again.Files);
        Assert.Equal(["map/puzzle/meadow.pul"], again.Editor.State.Files.Keys); // nothing of ours in the state
        again.Save(PathOf("b.odmap"));
        Assert.Null(again.Files);
        Assert.Equal(ours.Files.Keys.Append("map/puzzle/meadow.pul").Order(StringComparer.Ordinal), Saved(PathOf("b.odmap")));
        var elsewhere = other.Open();
        var copy = MapProject.CopyOf(elsewhere, again, "twin", 10001);
        copy.Save(PathOf("c.odmap"));
        Assert.Equal(ours.Files.Keys.Append("map/puzzle/twin.pul").Order(StringComparer.Ordinal), Saved(PathOf("c.odmap")));
        Assert.True(again.FilesOver(elsewhere).Has(sky) && again.FilesOver(client).Has(sky));
    }

    /// <summary>A copy of a painted map: with a new name for the ground that only the project has, also where the paint names it.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public void A_copy_takes_paint_and_things_along(bool fresh)
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var client = tiny.Open();
        var project = fresh ? MapProject.Create(client, new("meadow", 10000, 20, 16, 256, null, 1004), No)
            : MapProject.FromClient(client, "map/map/plain.DMap", 1002, 256, No);
        string ground = project.Editor.State.Ground.Value, wanted = fresh ? "map/puzzle/twin.pul" : ground;
        var files = project.FilesOver(client);
        var ours = new OwnFileSet();
        string snow = ours.Picture("snow"), sand = ours.Picture("sand");
        files.Add(ours.Files);
        files.Add(new Dictionary<string, byte[]> { [OwnFiles.Picture([9])] = [9] }); // a stamp nobody put down
        var paint = None(project, files) with { Sources = [new(PaintKind.Ground, [ground.ToUpperInvariant()], 64, 0, 256),
            new(PaintKind.Ground, ["map/puzzle/other.pul"], 64, 0, 256), new(PaintKind.Texture, [snow])] };
        paint = paint.WithTiles([(0, 0, Tile((0, Soft), (2, Rest))), (1, 1, Tile((1, Soft)))]);
        Set(project, s => With(s, new OwnThing(OwnKind.Texture, "sand", [sand])) with { Paint = paint });

        var copy = MapProject.CopyOf(client, project, "twin", 10001);
        Assert.Equal(!fresh, ReferenceEquals(paint, copy.Editor.State.Paint));
        Assert.Equal((null, true), (copy.Original!.Paint, copy.Original!.Own.IsEmpty));
        copy.Save(PathOf("a.odmap"));
        Assert.Equal(new[] { snow, sand }.Concat(fresh ? [wanted] : []).Order(StringComparer.Ordinal), Saved(PathOf("a.odmap")));
        var state = Opened(PathOf("a.odmap"), No).Editor.State;
        Assert.Equal((wanted, wanted), (state.Ground.Value, state.Paint!.Under.Path));
        Assert.Equal([fresh ? wanted : ground.ToUpperInvariant(), "map/puzzle/other.pul", snow],
            state.Paint.Sources.Select(s => s.Paths[0]));
        Assert.Equal(ground, project.Editor.State.Paint!.Under.Path);
        Assert.NotNull(copy.FilesOver(client).ReadGround(wanted));
    }

    /// <summary>A painted map that was installed before: its ground and pictures are ours, and lie only in the client.</summary>
    [Theory, InlineData(TinyKind.Json), InlineData(TinyKind.Ani)]
    public void A_project_on_an_installed_painted_ground_is_complete_without_the_client(TinyKind kind)
    {
        using var tiny = new TinyClient(kind);
        var ours = new OwnFileSet();
        string picture = ours.Picture("a"), table = ours.Table(picture), pul = ours.Pieces(table);
        foreach (var (path, data) in ours.Files)
            if (path != table || kind == TinyKind.Json)
                tiny.Write(path, data);
            else
                tiny.Write(Path.ChangeExtension(path, ".ani"), AniTable.Write([("Puzzle0", [picture])], TableForm.Ani));
        // the only maps of pieces before "plain" stand on ours, and an install of ours says so
        tiny.WriteMap("cave", OnGround(pul), twin: false);
        tiny.WriteMap("a", OnGround(pul), twin: false);
        var client = tiny.Open();
        var project = MapProject.FromClient(client, "map/map/cave.DMap", 1003, 256, No);
        var fresh = MapProject.Create(client, new("fresh", 10000, 0, 0, 0, "map/map/cave.DMap", 1004), No);
        foreach (var one in (MapProject[])[project, fresh])
        {
            Assert.Equal(OwnFiles.InMaps(pul), one.Editor.State.Ground.Value); // by its path, no copy under another name
            Assert.Empty(one.Editor.State.Files);
            one.FilesOver(client);
            one.Save(PathOf(one.Info.Name + ".odmap"));
        }
        var copy = MapProject.CopyOf(client, project, "twin", 10001);
        Assert.Equal(OwnFiles.InMaps(pul), copy.Editor.State.Ground.Value);
        copy.FilesOver(client);
        copy.Save(PathOf("twin.odmap"));
        client.Dispose();
        foreach (string file in ours.Files.Keys.Append(Path.ChangeExtension(table, ".ani")))
            File.Delete(tiny.PathOf(file)); // Put back
        project.Save(PathOf("cave.odmap")); // still complete
        foreach (string name in (string[])["cave", "fresh", "twin"])
        {
            Assert.Equal(ours.Files.Keys.Order(StringComparer.Ordinal), Saved(PathOf(name + ".odmap")));
            var again = Opened(PathOf(name + ".odmap"), No);
            var files = again.FilesOver(tiny.Open());
            Assert.Equal([picture], files.Frames(OwnFiles.InMaps(table), "Puzzle0")!);
            Assert.NotNull(files.ReadGround(again.Editor.State.Ground.Value));
        }
    }

    /// <summary>A table of ours goes with its install, so an empty ground must not name it.</summary>
    [Fact]
    public void An_empty_ground_names_a_table_of_the_client()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var ours = new OwnFileSet();
        string pul = ours.Pieces(ours.Table(ours.Picture("a")));
        foreach (var (path, data) in ours.Files)
            tiny.Write(path, data);
        tiny.WriteMap("plain", OnGround(pul), twin: false); // the first in the list
        var client = tiny.Open();
        var state = MapProject.Create(client, new("fresh", 10000, 20, 16, 256, null, 1004), No).Editor.State;
        Assert.Equal("ani/test.ani", ((PieceGround)GroundFile.Read(state.Files.Values.Single())).Ani.Value);
        tiny.WriteMap("cave", OnGround(pul), twin: false);
        client.Refresh();
        Assert.Throws<GameFileException>(() => MapProject.Create(client, new("fresh", 10000, 20, 16, 256, null, 1004), No));
    }

    [Fact]
    public void Imported_undone_painted_with_saved_and_opened()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        var client = tiny.Open();
        var files = project.FilesOver(client);
        var ours = new OwnFileSet();
        string snow = ours.Picture("snow");
        files.Add(ours.Files);
        Set(project, s => With(s, new OwnThing(OwnKind.Texture, "snow", [snow])));
        project.Editor.Undo();
        Assert.True(project.Editor.State.Own.IsEmpty);
        // it is still in the hand
        var paint = None(project, files) with { Sources = [new(PaintKind.Texture, [snow])] };
        Set(project, s => s with { Paint = paint.WithTiles([(0, 0, Tile((0, Soft)))]) });
        project.Save(PathOf("a.odmap"));
        var again = Opened(PathOf("a.odmap"), No);
        Assert.Equal("snow"u8.ToArray(), again.FilesOver(tiny.Open()).Read(snow)!);
        Assert.Equal([snow], again.Editor.State.Paint!.Sources[0].Paths);
        // rubbed out again: neither paint nor picture
        project.Editor.Undo();
        project.Save(PathOf("a.odmap"));
        Assert.DoesNotContain(Entries(PathOf("a.odmap")), e => e.StartsWith("files/") || e.StartsWith("paint/"));
    }

    [Fact]
    public void Of_two_things_with_one_picture_one_can_go()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        var ours = new OwnFileSet();
        string snow = ours.Picture("snow"), sand = ours.Picture("sand"), one = ours.Object("one", snow),
            two = ours.Object("two", snow, sand);
        project.FilesOver(tiny.Open()).Add(ours.Files);
        OwnThing first = new(OwnKind.Object, "one", [snow], one), second = new(OwnKind.Object, "two", [snow, sand], two);
        Set(project, s => With(s, first, second));
        Set(project, s => With(s, first));
        project.Save(PathOf("a.odmap"));
        Assert.Equal(new[] { one, snow }.Order(StringComparer.Ordinal), Saved(PathOf("a.odmap")));
        project.Editor.Undo();
        project.Save(PathOf("a.odmap"));
        Assert.Equal(ours.Files.Keys.Order(StringComparer.Ordinal), Saved(PathOf("a.odmap")));
    }

    /// <summary>As much as the largest painted ground of a client can have. Pictures are stored as they are.</summary>
    [Fact]
    public void Tens_of_thousands_of_pictures()
    {
        const int count = 47_775;
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        var client = tiny.Open();
        var ours = new OwnFileSet();
        string[] pictures = [.. Enumerable.Range(0, count).Select(i => ours.Picture($"picture {i}"))];
        string pul = ours.Pieces(ours.Table(pictures));
        project.FilesOver(client).Add(ours.Files);
        Set(project, s => With(s, new OwnThing(OwnKind.Background, "sky", [pul])));
        project.Save(PathOf("a.odmap"));
        var again = Opened(PathOf("a.odmap"), No);
        Assert.Equal(count + 2, again.FilesOver(client).Added.Count);
        Assert.Equal("picture 47774", Encoding.ASCII.GetString(again.Files!.Read(pictures[^1])!));
    }

    [Fact]
    public void Too_large_is_said_before_anything_is_written()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        project.Save(PathOf("a.odmap"));
        byte[] old = File.ReadAllBytes(PathOf("a.odmap")), much = new byte[250 << 20]; // one array under many names
        string[] paths = [.. Enumerable.Range(0, 5).Select(i => OwnFiles.Picture([(byte)i]))];
        project.FilesOver(tiny.Open()).Add(paths.ToDictionary(p => p, _ => much));
        Set(project, s => With(s, [.. paths.Select(p => new OwnThing(OwnKind.Picture, "a", [p]))]));
        Assert.Equal("The project is too large: 1250 MB of pictures.",
            Assert.Throws<GameFileException>(() => project.Save(PathOf("a.odmap"))).Message);
        Assert.Equal(old, File.ReadAllBytes(PathOf("a.odmap")));
        Assert.True(project.Editor.Unsaved);
        using var autosave = new Autosave(PathOf("autosave")) { Every = Timeout.InfiniteTimeSpan };
        autosave.Watch(project);
        autosave.SaveDue(0);
        autosave.SaveDue(5000);
        Assert.Equal("The project is too large: 1250 MB of pictures", autosave.Problem);
        autosave.Forget(project);
    }

    [Fact]
    public void Too_many_textures_in_one_place_are_told_and_not_a_crash()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        var paint = None(project, project.FilesOver(tiny.Open()))
            with { Sources = [.. Enumerable.Range(0, 256).Select(i => new PaintSource(PaintKind.Texture, [$"data/{i}.dds"]))] };
        Set(project,
            s => s with { Paint = paint.WithTiles([(0, 0,
            Tile([.. Enumerable.Range(0, 256).Select(i => (i, PaintFixture.Plane((x, _) => x == i ? 9 : 0)))]))]) });
        Assert.Equal("a.odmap could not be saved: there are too many textures in one place.",
            Assert.Throws<GameFileException>(() => project.Save(PathOf("a.odmap"))).Message);
        Assert.False(File.Exists(PathOf("a.odmap")));
    }

    [Fact]
    public void Paint_that_leaves_nothing_is_not_saved()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var project = Plain(tiny);
        Set(project, s => s with { Paint = None(project, project.FilesOver(tiny.Open())) with { Sources = [PaintFixture.Grass] } });
        project.Save(PathOf("a.odmap"));
        Assert.DoesNotContain(Entries(PathOf("a.odmap")), e => e.StartsWith("paint/"));
        Assert.Null(Opened(PathOf("a.odmap"), No).Editor.State.Paint);
    }

    [Fact]
    public async Task A_ground_is_baked_once_for_the_same_paint()
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var client = tiny.Open();
        var project = Open(client, "mud", 128);
        var files = project.FilesOver(client);
        PaintBase ground = PaintBase.Of(project.Editor.State, files, 128)!, again = PaintBase.Of(project.Editor.State, files, 128)!,
            other = PaintBase.Of(project.Editor.State, files, 256)!;
        GroundPaint paint = GroundPaint.None(ground.Stamp) with { Sources = [PaintFixture.Grass] },
            painted = paint.WithTiles([(0, 0, Tile((0, Soft)))]);
        int baked = 0;
        BakedGround Bake()
        {
            Thread.Sleep(20);
            return new($"{Interlocked.Increment(ref baked)}", []);
        }
        var all = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => project.Baked(ground, paint, Bake), Stop)));
        Assert.Equal((1, 1), (baked, all.Distinct().Count()));
        Assert.Equal("1", project.Baked(again, paint, Bake).Path); // the same ground read again
        Assert.Equal("2", project.Baked(ground, painted, Bake).Path);
        Assert.Equal("3", project.Baked(ground, paint, Bake).Path); // only the last one is kept
        Assert.Equal("4", project.Baked(other, paint, Bake).Path);
        // stopped halfway: nothing is kept, and the next one bakes
        Assert.Throws<OperationCanceledException>(() => project.Baked(ground, painted, () => throw new OperationCanceledException()));
        Assert.Equal("5", project.Baked(ground, painted, Bake).Path);
        Assert.Equal("5", project.Baked(ground, painted, Bake).Path);
    }
}
