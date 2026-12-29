using System.Collections.Immutable;
using System.Text;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Editing.OwnFiles;

namespace OpenDMap.Tests;

/// <summary>Files of ours: their names, which of them a map needs, and how a project holds them.</summary>
public sealed class OwnFileTests
{
    private const string Digits = "0123456789abcdef";

    private static MapState Empty() =>
        MapState.From(new DMapFile(DMapFile.NewHead(1006), new(260, "map/puzzle/plain.pul"), 4, 4, [.. new MapCell[16]], [], [], [], []));
    private static Placed Thing(string table) =>
        new(Placed.NewId(), new CoverObject { Ani = new(260, InMaps(table)), Key = new(128, "Puzzle0") });

    private static void AssertNeeds(MapState state, GameFiles files, IEnumerable<string> wanted, IEnumerable<string>? missing = null)
    {
        var (found, gone) = OwnFiles.Needed(state, files);
        Assert.Equal(wanted.Order(StringComparer.Ordinal), found.Keys.Order(StringComparer.Ordinal));
        Assert.Equal((missing ?? []).Order(StringComparer.Ordinal), gone.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Names_come_from_the_content()
    {
        Assert.Equal("ba7816bf8f01cfea", OwnFiles.Hash("abc"u8));
        Assert.Equal("data/map/puzzle/odm/ba7816bf8f01cfea.dds", OwnFiles.Picture("abc"u8.ToArray()));
        Assert.Equal("ani/odm-ba7816bf8f01cfea.json", OwnFiles.Table("abc"u8.ToArray()));
        byte[] pul = PieceGround.Create(1, 1, "a").Write(), pux = TinyClient.Blended(1, 1, [("a", "b")], (_, _, _) => true);
        Assert.Equal($"map/puzzle/odm-{OwnFiles.Hash(pul)}.pul", OwnFiles.Ground(pul));
        Assert.Equal($"map/puzzlesave/odm-{OwnFiles.Hash(pux)}.pux", OwnFiles.Ground(pux));
        foreach (string path in (string[])[OwnFiles.Picture(pul), OwnFiles.Table(pul), OwnFiles.Ground(pul), OwnFiles.Ground(pux)])
            Assert.True(OwnFiles.IsOurs(path));
        Assert.Equal(@"ani\odm-ba7816bf8f01cfea.ani", OwnFiles.InMaps(OwnFiles.Table("abc"u8.ToArray())));
        Assert.Equal($@"map\puzzle\odm-{OwnFiles.Hash(pul)}.pul", OwnFiles.InMaps(OwnFiles.Ground(pul)));
    }

    [Theory]
    [InlineData($"data/map/puzzle/odm/{Digits}.dds", FileRole.Picture), InlineData($@"Data\Map\Puzzle\ODM\{Digits}.DDS", FileRole.Picture)]
    [InlineData($"ani/odm-{Digits}.json", FileRole.Table), InlineData($@"ani\odm-{Digits}.ani", FileRole.Table)]
    [InlineData($"map/puzzle/odm-{Digits}.pul", FileRole.Ground), InlineData($"/map/puzzlesave/odm-{Digits}.pux", FileRole.Ground)]
    public void Our_paths(string path, FileRole role)
    {
        Assert.True(OwnFiles.IsOurs(path));
        Assert.Equal(role, OwnFiles.RoleOf(path));
    }

    [Theory]
    [InlineData(""), InlineData("odm"), InlineData("ani/test.ani"), InlineData("data/map/puzzle/odm/snow.dds"), InlineData("ani/odm-.json")]
    [InlineData($"data/map/puzzle/odm/{Digits}0.dds"), InlineData("data/map/puzzle/odm/0123456789abcde.dds"),
        InlineData("data/map/puzzle/odm/0123456789abcdeg.dds")]
    [InlineData($"data/map/puzzle/odm/{Digits}.tga"), InlineData($"data/map/puzzle/odm-{Digits}.dds"),
        InlineData($"data/map/puzzle/odm/a/{Digits}.dds")]
    [InlineData($"map/puzzle/odm/{Digits}.dds"), InlineData($"x/data/map/puzzle/odm/{Digits}.dds"),
        InlineData($"../data/map/puzzle/odm/{Digits}.dds")]
    [InlineData($"ani/odm-{Digits}.txt"), InlineData($"ani/odm{Digits}.json"), InlineData($"ani/odm-{Digits}.json.json"),
        InlineData($"ini/odm-{Digits}.json")]
    [InlineData($"map/puzzle/odm-{Digits}.pux"), InlineData($"map/puzzlesave/odm-{Digits}.pul"), InlineData($"map/map/odm-{Digits}.dmap"),
        InlineData("ani/odm-../../../../a.ani")]
    public void Paths_that_are_not_ours(string path) => Assert.False(OwnFiles.IsOurs(path));

    [Fact]
    public void Roles_come_in_the_order_of_installing()
    {
        Assert.Equal(["Picture", "Table", "Ground", "Map", "OtherData", "List"], Enum.GetValues<FileRole>().Order()
            .Select(r => r.ToString()));
        Assert.Equal(FileRole.Ground, OwnFiles.RoleOf("map/puzzle/meadow.pul"));
        Assert.Throws<ArgumentException>(() => OwnFiles.RoleOf("ini/GameMap.dat"));
    }

    [Fact]
    public void A_map_without_anything_of_ours_needs_nothing()
    {
        var files = new OwnFileSet();
        AssertNeeds(MapState.From(TinyClient.Map(1006)), files, []);
        Assert.Empty(files.Asked);
    }

    /// <summary>Each way in which a map can name files of ours, by itself, among names that aren't ours.</summary>
    [Fact]
    public void Every_way_is_found()
    {
        var files = new OwnFileSet();
        string snow = files.Picture("snow"), sand = files.Picture("sand"), theirs = "data/map/puzzle/mud/mud000.dds";
        string table = files.Table(snow, theirs, sand), one = files.Table(snow), pul = files.Pieces(table), oneGround = files.Pieces(one),
            mixed = files.Pieces("ani/ty.ani");
        byte[] blended = TinyClient.Blended(1, 1, [(InMaps(table), "Puzzle0"), (InMaps(table), "Puzzle1"), (@"ani\ty.ani", "Puzzle0")],
            (_, _, _) => true);
        string pux = OwnFiles.Ground(blended);
        files.Files[pux] = blended;
        files.Picture("nobody's");

        var state = Empty();
        AssertNeeds(state with { Ground = new(260, pul.Replace('/', '\\').ToUpperInvariant()) }, files, [pul, table, snow, sand]);
        AssertNeeds(state with { Ground = new(260, pux) }, files, [pux, table, snow, sand]);
        AssertNeeds(state with { Ground = new(260, mixed) }, files, [mixed]);

        var paint = GroundPaint.None(new("map/puzzle/plain.pul", false, 1, 1, 256, ""));
        AssertNeeds(state
            with { Paint = paint with { Sources = [PaintSource.Hole, new(PaintKind.Texture, [theirs, snow]),
            new(PaintKind.Picture, [sand])] } }, files, [snow, sand]);
        AssertNeeds(state
            with { Paint = paint with { Sources = [new(PaintKind.Ground, [oneGround]), new(PaintKind.Ground, ["map/puzzle/plain.pul"])] } },
            files, [oneGround, one, snow]);

        AssertNeeds(state with { Lying = [Thing(one)] }, files, [one, snow]);
        AssertNeeds(state with { Objects = [Thing("ani/test.ani"), Thing(table), Thing(one)] }, files, [table, one, snow, sand]);
        var info = new MapLayer(1, 4, 30, 30, [160, 5, 6], []);
        AssertNeeds(state
            with { Layers = [new(info,
            [new(Placed.NewId(), new BackgroundObject { File = new(260, oneGround) }),
            new(Placed.NewId(), new BackgroundObject { File = new(260, "map/puzzle/sky.pul") })])] },
            files, [oneGround, one, snow]);

        AssertNeeds(state with { Own = [new(OwnKind.Object, "fire", [snow, sand, snow], table)] }, files, [table, snow, sand]);
        AssertNeeds(state with { Own = [new(OwnKind.Texture, "sand", [sand]), new(OwnKind.Background, "sky", [oneGround])] }, files,
            [sand, oneGround, one, snow]);
        Assert.All(files.Asked, path => Assert.True(OwnFiles.IsOurs(path), path));
    }

    [Fact]
    public void What_is_missing_is_told_and_the_rest_still_found()
    {
        var files = new OwnFileSet();
        string snow = files.Picture("snow"), sand = files.Picture("sand"), table = files.Table(snow, sand), pul = files.Pieces(table),
            none = $"map/puzzle/odm-{Digits}.pul";
        var state = Empty() with { Ground = new(260, pul),
            Own = [new(OwnKind.Texture, "a", [snow, snow]), new(OwnKind.Background, "b", [none])] };
        files.Files.Remove(snow);
        AssertNeeds(state, files, [pul, table, sand], [snow, none]);
        files.Fail = path => path == sand ? new IOException("in use") : null;
        AssertNeeds(state, files, [pul, table], [snow, sand, none]);
        files.Fail = path => path.StartsWith("ani/") ? new UnauthorizedAccessException() : null;
        AssertNeeds(state, files, [pul], [table, snow, none]);
        files.Fail = _ => null;
        // damaged ones are not lost
        foreach (byte[] damaged in (byte[][])["{\"Puzzle0\":["u8.ToArray(), "{\"Puzzle0\":[1]}"u8.ToArray(),
            "{\"Puzzle0\":\"x\"}"u8.ToArray(), "{\"Puzzle0\":[]}"u8.ToArray(), "[]"u8.ToArray(), "null"u8.ToArray(), []])
        {
            files.Files[table] = damaged;
            AssertNeeds(state, files, [pul, table], [table, snow, none]);
        }
        // and what can still be read of one is found
        files.Files[table] = Encoding.ASCII.GetBytes($"{{\"Puzzle0\":\"x\",\"Puzzle1\":[\"{sand}\"]}}");
        AssertNeeds(state, files, [pul, table, sand], [table, snow, none]);
        files.Files[pul] = [1, 2, 3];
        AssertNeeds(state, files, [pul], [pul, snow, none]);
    }

    /// <summary>Anything can be read as an .ani, so an empty table must not come out of a damaged one.</summary>
    [Fact]
    public void A_damaged_ani_is_missing()
    {
        var files = new OwnFileSet();
        string snow = files.Picture("snow"), table = files.Table(snow), ani = Path.ChangeExtension(table, ".ani");
        files.Files.Remove(table);
        var state = Empty() with { Objects = [Thing(table)] };
        foreach (byte[] damaged in (byte[][])[[], [1, 2, 3, 0xFF, 0x81], "{\"Puzzle0\":[\"x\"]}"u8.ToArray(),
            "[Puzzle0]\r\nFrameAmount=1\r\n"u8.ToArray()])
        {
            files.Files[ani] = damaged;
            AssertNeeds(state, files, [], [table]);
        }
        files.Files[ani] = Encoding.ASCII.GetBytes($"; mine\n[Puzzle0]\nFrame0={snow}\n"); // retouched by somebody
        AssertNeeds(state, files, [table, snow]);
        // a ground that is one hole has a table without rows
        string empty = files.Table();
        files.Files.Remove(empty);
        files.Files[Path.ChangeExtension(empty, ".ani")] = AniTable.Write([], TableForm.Ani);
        AssertNeeds(Empty() with { Ground = new(260, files.Pieces(empty)) }, files, [files.Pieces(empty), empty]);
    }

    /// <summary>OpenDMap writes no such tables, but a file may have been edited.</summary>
    [Fact]
    public void Files_that_name_each_other_in_odd_ways_are_all_found_once()
    {
        var files = new OwnFileSet();
        string snow = files.Picture("snow"), inner = files.Table(snow), outer = files.Table(inner);
        OwnThing One(string table) => new(OwnKind.Object, "a", [], table);
        AssertNeeds(Empty() with { Own = [One(outer), One(inner)] }, files, [outer, inner, snow]);
        AssertNeeds(Empty() with { Own = [new(OwnKind.Texture, "a", [inner])] }, files, [inner, snow]);
        string round = $"ani/odm-{Digits}.json", pul = files.Pieces(round);
        files.Files[round] =
            AniTable.Write([("a", [pul, round, Path.ChangeExtension(round, ".ani"), snow.ToUpperInvariant()])], TableForm.Json);
        AssertNeeds(Empty() with { Ground = new(260, pul) }, files, [pul, round, snow]);
    }

    /// <summary>It lies in the project under the map's own name, but the pieces it names may be ours.</summary>
    [Fact]
    public void The_ground_of_a_new_map_can_stand_on_our_table()
    {
        var files = new OwnFileSet();
        string snow = files.Picture("snow"), table = files.Table(snow);
        var state = Empty() with { Ground = new(260, @"map\puzzle\meadow.pul"),
            Files = ImmutableDictionary<string, byte[]>.Empty.Add("map/puzzle/meadow.pul", files.Files[files.Pieces(table)]) };
        AssertNeeds(state, files, [table, snow]);
        AssertNeeds(state with { Ground = new(260, "map/puzzle/plain.pul") }, files, []); // another one is written in its place
    }

    [Fact]
    public void An_own_object_goes_onto_the_map()
    {
        var files = new OwnFileSet();
        string snow = files.Picture("snow"), table = files.Table(snow);
        var thing = new OwnThing(OwnKind.Object, "statue", [snow], table, 80, 30, 90);
        var placed = thing.OnMap();
        Assert.Equal((InMaps(table), "statue", 80, 30, 90, false, 1, 1),
            (placed.Ani.Value, placed.Key.Value, placed.FrameInterval, placed.OffsetX, placed.OffsetY, placed.OnGround, placed.BaseWidth,
            placed.BaseHeight));
        Assert.True(thing.OnMap(lying: true).OnGround);
        AssertNeeds(Empty() with { Objects = [new(Placed.NewId(), placed)] }, files, [table, snow]);
        // the foot is on the middle of the cell
        var places = new MapGeometry(20, 16);
        var (x, y) = places.CellMiddle(4, 5);
        Assert.Equal(new PixelRect(x - 30, y - 90, x + 34, y + 6), places.Place(placed with { X = 4, Y = 5 }, (64, 96)));
        Assert.Throws<InvalidOperationException>(() => new OwnThing(OwnKind.Texture, "snow", [snow]).OnMap());
    }

    [Fact]
    public void A_table_that_lies_as_ani_comes_as_json()
    {
        var files = new OwnFileSet();
        string snow = files.Picture("snow"), table = files.Table(snow), ani = Path.ChangeExtension(table, ".ani");
        byte[] json = files.Files[table];
        files.Files.Remove(table);
        files.Files[ani] = AniTable.Write([("Puzzle0", [snow])], TableForm.Ani);
        var (found, missing) = OwnFiles.Needed(Empty() with { Objects = [Thing(table)] }, files);
        Assert.Empty(missing);
        Assert.Equal([table, snow], found.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(json, found[table]);
    }

    /// <summary>The tiny clients' tables were written by hand after the real ones.</summary>
    [Theory, InlineData(TinyKind.Ani, TableForm.Ani), InlineData(TinyKind.Json, TableForm.Json)]
    public void Tables_look_like_the_clients_own(TinyKind kind, TableForm form)
    {
        using var tiny = new TinyClient(kind);
        byte[] theirs = tiny.Read(tiny.TableFile("test"));
        var table = form == TableForm.Json ? AniTable.ReadJson(theirs) : AniTable.ReadAni(theirs);
        Assert.Equal(8, table.Entries.Count);
        Assert.Equal(theirs, AniTable.Write(table.Entries.Select(e => (e.Key, (IReadOnlyList<string>)e.Value)), form));
        // other letters, as the game has them, and none that it can't have
        var odd = AniTable.Write([("雪 \"1\"", ["data/雪.dds"])], form);
        Assert.Equal(["data/雪.dds"], (form == TableForm.Json ? AniTable.ReadJson(odd) : AniTable.ReadAni(odd)).Find("雪 \"1\"")!);
        if (form == TableForm.Ani)
            Assert.Throws<ArgumentException>(() => AniTable.Write([("a", ["\U0001F600"])], form));
    }

    private static Dictionary<string, byte[]> Few(params (string Path, string Content)[] files) =>
        files.ToDictionary(f => f.Path, f => Encoding.UTF8.GetBytes(f.Content));

    [Fact]
    public void A_layer_grows_and_never_forgets()
    {
        using var tiny = new TinyClient(TinyKind.Ani);
        var files = new LayeredFiles(tiny.Open(), ImmutableDictionary<string, byte[]>.Empty);
        Assert.Null(files.Frames("ani/odm.ani", "A"));
        files.Add(Few((@"Ani\odm.json", "{\"A\":[\"one\"]}")));
        Assert.Equal(["one"], files.Frames("ani/odm.ani", "A")!); // though it was asked for before
        files.Add(Few(("ani/odm.json", "{\"A\":[\"two\"]}"), ("data/new.dds", "new")));
        Assert.Equal(["one"], files.Frames("ani/odm.ani", "A")!);
        Assert.Equal("new", Encoding.UTF8.GetString(files.Read(@"DATA\new.dds")!));
        Assert.Equal(["ani/odm.json", "data/new.dds"], files.Added.Keys.Order());
        Assert.Equal(["data/tree.tga"], files.Frames("ani/test.ani", "Tree")!); // the client's are still there
    }

    [Fact]
    public void Many_can_add_to_a_layer_at_once()
    {
        using var tiny = new TinyClient(TinyKind.Ani);
        var files = new LayeredFiles(tiny.Open(), ImmutableDictionary<string, byte[]>.Empty);
        Parallel.For(0, 400, new() { MaxDegreeOfParallelism = 16 }, i =>
        {
            files.Add(Few(($"data/{i}", $"{i}"), ($"ani/{i % 50}.json", $"{{\"A\":[\"{i % 50}\"]}}"), ("data/shared", $"{i}")));
            Assert.Equal($"{i}", Encoding.UTF8.GetString(files.Read($"data/{i}")!));
            Assert.Equal([$"{i % 50}"], files.Frames($"ani/{i % 50}.ani", "A")!);
        });
        Assert.Equal(451, files.Added.Count);
    }

    [Fact]
    public void A_project_has_one_layer_for_the_open_client()
    {
        using TinyClient one = new(TinyKind.Json), two = new(TinyKind.Ani);
        GameClient open = one.Open(), other = two.Open();
        var project = MapProject.Create(open, new("meadow", 10000, 20, 16, 256, null, 1004), () => false);
        Assert.Null(project.Files);
        var files = project.FilesOver(open);
        Assert.Same(files, project.FilesOver(open));
        Assert.Same(files, project.Files);
        Assert.True(files.Has("map/puzzle/meadow.pul") && files.Has("data/tree.tga"));
        files.Add(Few(("data/new.dds", "new")));
        var elsewhere = project.FilesOver(other);
        Assert.NotSame(files, elsewhere);
        Assert.Same(files, project.Files);
        Assert.True(elsewhere.Has("data/new.dds") && elsewhere.Has("map/puzzle/meadow.pul"));
    }

    [Fact]
    public void A_project_brings_what_lies_only_in_the_client()
    {
        using var tiny = new TinyClient(TinyKind.Ani);
        var made = new OwnFileSet();
        string snow = made.Picture("snow"), sand = made.Picture("sand"), table = made.Table(snow), pul = made.Pieces(table);
        tiny.Write(snow, made.Files[snow]);
        tiny.Write(sand, made.Files[sand]);
        tiny.Write(pul, made.Files[pul]);
        tiny.Write(Path.ChangeExtension(table, ".ani"), AniTable.Write([("Puzzle0", [snow])], TableForm.Ani));
        tiny.WriteMap("cave", new(DMapFile.NewHead(1006), new(260, pul), 8, 8, [.. new MapCell[64]], [], [], [], []), twin: false);
        var client = tiny.Open();
        var project = MapProject.FromClient(client, tiny.FileOf("cave"), 1003, 256, () => false);
        project.BringFiles(project.Editor.State); // no client yet: nothing happens
        Assert.Null(project.Files);
        var files = project.FilesOver(client);
        project.BringFiles(project.Editor.State);
        client.Dispose();
        foreach (string path in (string[])[snow, sand, pul, Path.ChangeExtension(table, ".ani")])
            File.Delete(tiny.PathOf(path));
        AssertNeeds(project.Editor.State, files, [pul, table, snow]);
        Assert.Equal([snow], files.Frames(InMaps(table), "Puzzle0")!);
        Assert.DoesNotContain(sand, files.Added.Keys); // nobody names it
        project.BringFiles(project.Editor.State); // again, with nothing left in the client
    }

    /// <summary>The layer never changes a file it has, so a damaged one must not get into it.</summary>
    [Theory, InlineData(TinyKind.Ani), InlineData(TinyKind.Json)]
    public void A_damaged_table_is_not_brought(TinyKind kind)
    {
        using var tiny = new TinyClient(kind);
        var made = new OwnFileSet();
        string snow = made.Picture("snow"), table = made.Table(snow), pul = made.Pieces(table);
        string there = kind == TinyKind.Ani ? Path.ChangeExtension(table, ".ani") : table;
        tiny.Write(snow, made.Files[snow]);
        tiny.Write(pul, made.Files[pul]);
        tiny.Write(there, [1, 2, 3]);
        tiny.WriteMap("cave", new(DMapFile.NewHead(1006), new(260, pul), 8, 8, [.. new MapCell[64]], [], [], [], []), twin: false);
        var client = tiny.Open();
        var project = MapProject.FromClient(client, tiny.FileOf("cave"), 1003, 256, () => false);
        var files = project.FilesOver(client);
        project.BringFiles(project.Editor.State);
        Assert.Equal([pul], files.Added.Keys);
        Assert.Equal([table], OwnFiles.Needed(project.Editor.State, files).Missing);
        // whole again
        tiny.Write(there, AniTable.Write([("Puzzle0", [snow])], kind == TinyKind.Ani ? TableForm.Ani : TableForm.Json));
        client.Refresh();
        Assert.Equal([snow], files.Frames(InMaps(table), "Puzzle0")!);
        project.BringFiles(project.Editor.State);
        Assert.Equal(new[] { snow, table, pul }.Order(StringComparer.Ordinal), files.Added.Keys.Order(StringComparer.Ordinal));
    }

    /// <summary>A new map may stand on a ground that an install brought, and that install can be put back.</summary>
    [Fact]
    public void Putting_back_brings_what_the_open_project_needs_first()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var made = new OwnFileSet();
        string snow = made.Picture("snow"), table = made.Table(snow), pul = made.Pieces(table);
        foreach (string path in (string[])[snow, table, pul])
            tiny.Write(path, made.Files[path]);
        var client = tiny.Open();
        MapProject From(string name) => MapProject.FromClient(client, tiny.FileOf(name), null, 256, () => false);
        var other = From("plain");
        other.Editor.Apply("Brush", s => CellEdits.Set(s, [(2, 2)], new(CellField.Height, 7)));
        var record = new Installer(client)
            .Install(Planner.ForInstall(other, other.Editor.State, client, new(1006, false), [],
            stop: Stop));

        var open = From("cave");
        open.Editor.Apply("a", s => s with { Own = [new(OwnKind.Background, "sky", [pul])] });
        var files = open.FilesOver(client);
        bool first = false;
        var installer = new Installer(client, open) { AfterStep = _ => first |= files.Added.Count == 3 };
        var plan = installer.PlanRevert(record);
        Assert.Empty(files.Added); // looking takes nothing
        installer.Revert(plan, new HashSet<string>());
        Assert.True(first && files.Added.Count == 3);
        Assert.Equal(InstallState.Reverted, installer.History()[0].State);
    }
}
