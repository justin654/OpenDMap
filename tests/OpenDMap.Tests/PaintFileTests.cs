using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>Paint in a project file: how it is written, and what is refused.</summary>
public sealed class PaintFileTests : PaintedProjectTestBase
{
    /// <summary>Other programs and later versions read this.</summary>
    [Fact]
    public void The_texts_and_numbers_in_the_file()
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var client = tiny.Open();
        var project = Open(client, "blend", 256);
        var paint = None(project, project.FilesOver(client))
            with { Sources = [PaintFixture.Grass, PaintSource.Hole, new(PaintKind.Picture, ["data/a.dds"], 1, -2, 3, 4)] };
        Set(project, s => s with
        {
            Paint = paint.WithTiles([(1, 2, Tile((2, Soft))), (0, 0, Tile((1, PaintPlane.Full))), (2, 0, Tile((2, Soft)))])
                .WithCorners([(1, 0, 2), (2, 0, 2), (12, 12, 1)]),
            Own = [new(OwnKind.Texture, "snow", [OwnFiles.Picture([1])])],
        });
        string path = Changed(project, (entries, json) =>
        {
            Assert.Equal(2, (int)json["format"]!);
            Assert.Equal($$"""[{"kind":"texture","name":"snow","files":["{{OwnFiles.Picture([1])}}"]"""
                + ""","table":null,"frameTime":100,"footX":0,"footY":0}]""", json["own"]!.ToJsonString());
            var start = JsonNode.Parse(entries["paint/paint.json"])!;
            string hash = OwnFiles.Hash(tiny.Read("map/puzzlesave/blend.pux"));
            Assert.Equal("""{"path":"map/puzzlesave/blend.pux","blended":true,"columns":3,"rows":3,"pieceSize":256"""
                + $$""","hash":"{{hash}}"}""", start["ground"]!.ToJsonString());
            Assert.Equal("""[{"kind":"texture","paths":["data/map/puzzle/grass/grass000.tga"],"x":0,"y":0,"width":0,"height":0},"""
                + """{"kind":"empty","paths":[],"x":0,"y":0,"width":0,"height":0},"""
                + """{"kind":"picture","paths":["data/a.dds"],"x":1,"y":-2,"width":3,"height":4}]""", start["sources"]!.ToJsonString());
            Assert.Equal(["ground", "sources"], start.AsObject().Select(p => p.Key));
            Assert.Equal(Numbers(w =>
            {
                w.I32(2);
                w.I32(0); // full
                w.I32(Soft.Packed.Length);
                w.Bytes(Soft.Packed);
                w.I32(3);
                foreach (var (column, row, source, plane) in ((int, int, int, int)[])[(0, 0, 1, 0), (2, 0, 2, 1), (1, 2, 2, 1)])
                {
                    w.I32(column);
                    w.I32(row);
                    w.U8(1);
                    w.I32(source);
                    w.I32(plane);
                }
            }), entries["paint/tiles.bin"]);
            Assert.Equal(Runs((1, 0), (2, 2), (165, 0), (1, 1)), entries["paint/corners.bin"]);
        });
        Assert.Equal(1, Opened(path, No).Editor.State.Paint!.Corner(12, 12));
    }

    private static byte[] Numbers(Action<ByteWriter> write)
    {
        var w = new ByteWriter();
        write(w);
        return w.ToArray();
    }

    private static byte[] Runs(params (int Count, int Number)[] runs) => Numbers(w =>
    {
        foreach (var (count, number) in runs)
        {
            w.I32(count);
            w.U16((ushort)number);
        }
    });

    /// <summary>Two planes, soft and its rest; tile 0, 0 has both, tile 1, 0 the first.</summary>
    private static byte[] Tiles(byte[][]? planes = null, (int Column, int Row, (int Source, int Plane)[] Parts)[]? tiles = null,
        int morePlanes = 0, int moreTiles = 0, params byte[] behind) => Numbers(w =>
    {
        planes ??= [Soft.Packed, Rest.Packed];
        tiles ??= [(0, 0, [(0, 0), (1, 1)]), (1, 0, [(0, 0)])];
        w.I32(planes.Length + morePlanes);
        foreach (byte[] plane in planes)
        {
            w.I32(plane.Length);
            w.Bytes(plane);
        }
        w.I32(tiles.Length + moreTiles);
        foreach (var (column, row, parts) in tiles)
        {
            w.I32(column);
            w.I32(row);
            w.U8((byte)parts.Length);
            foreach (var (source, plane) in parts)
            {
                w.I32(source);
                w.I32(plane);
            }
        }
        w.Bytes(behind);
    });

    private static byte[] Pack(int length, byte value = 7)
    {
        var packed = new MemoryStream();
        using (var deflate = new DeflateStream(packed, CompressionLevel.Fastest))
            deflate.Write(Enumerable.Repeat(value, length).ToArray());
        return packed.ToArray();
    }

    /// <summary>A painted project on the blended ground of 3 x 3 blocks, with sources grass and hole.</summary>
    private MapProject Painted(TinyClient tiny)
    {
        var client = tiny.Open();
        var project = Open(client, "blend", 256);
        var paint = None(project, project.FilesOver(client)) with { Sources = [PaintFixture.Grass, PaintSource.Hole] };
        Set(project, s => s with { Paint = paint.WithTiles([(0, 0, Tile((0, Soft), (1, Rest)))]).WithCorners([(1, 1, 2)]),
            Own = [new(OwnKind.Texture, "snow", [OwnFiles.Picture([1])])] });
        return project;
    }

    /// <summary>The parts of a project file about its paint, to be changed.</summary>
    private sealed record Parts(Dictionary<string, byte[]> Entries, JsonObject Json)
    {
        public byte[] Tiles
        {
            get => Entries["paint/tiles.bin"];
            set => Entries["paint/tiles.bin"] = value;
        }
        public byte[] Corners
        {
            get => Entries["paint/corners.bin"];
            set => Entries["paint/corners.bin"] = value;
        }
        public string Paint
        {
            get => Encoding.UTF8.GetString(Entries["paint/paint.json"]);
            set => Entries["paint/paint.json"] = Encoding.UTF8.GetBytes(value);
        }
        public string Own
        {
            set => Json["own"] = new JsonArray(JsonNode.Parse(value));
        }

        public void Remove(params string[] names) => names.ToList().ForEach(n => Assert.True(Entries.Remove("paint/" + n)));
    }

    private static byte[] OneTile(int column, int row, int source = 0, int plane = 0) =>
        Tiles(tiles: [(column, row, [(source, plane)])]);

    private static readonly Dictionary<string, Action<Parts>> Odd = new()
    {
        ["nothing"] = _ => { },
        ["a plane of zeros"] = p => p.Tiles = Tiles([Soft.Packed, Pack(65536, 0)]),
        ["a plane of 255"] = p => p.Tiles = Tiles([Pack(65536, 255), Rest.Packed], [(1, 0, [(0, 0)])]),
        ["a plane nobody uses"] = p => p.Tiles = Tiles([Soft.Packed, Rest.Packed, Pack(65536)]),
        ["a tile without parts"] = p => p.Tiles = Tiles(tiles: [(0, 0, []), (1, 0, [(0, 0)])]),
        ["no things"] = p => p.Json["own"] = null,
        ["a fire"] = p => p.Own = Things,
        ["no tiles"] = p => p.Tiles = Tiles([], []),
        ["runs that could be one"] = p => p.Corners = Runs((5, 0), (9, 0), (155, 1)),
    };
    public static TheoryData<string> Harmless => [.. Odd.Keys];

    [Theory, MemberData(nameof(Harmless))]
    public void What_is_odd_but_right_is_read(string what)
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var again = Opened(Changed(Painted(tiny), (entries, json) => Odd[what](new(entries, json))), No).Editor.State;
        Assert.NotNull(again.Paint);
        Assert.Equal((what is "no things" ? 0 : 1, what is "a fire" ? "fire" : "snow"),
            (again.Own.Length, again.Own.FirstOrDefault()?.Name ?? "snow"));
        if (what == "a plane of zeros")
            Assert.Single(again.Paint.Tile(0, 0)!.Parts);
        if (what == "a plane of 255")
            Assert.Same(PaintPlane.Full, again.Paint.Tile(1, 0)!.Parts[0].Weight);
        if (what == "a tile without parts")
            Assert.Null(again.Paint.Tile(0, 0));
    }

    private static readonly Dictionary<string, Action<Parts>> Damage = new()
    {
        ["no tiles.bin"] = p => p.Remove("tiles.bin"),
        ["no corners.bin"] = p => p.Remove("corners.bin"),
        ["no paint.json"] = p => p.Remove("paint.json"),
        ["only tiles.bin"] = p => p.Remove("paint.json", "corners.bin"),
        ["empty tiles.bin"] = p => p.Tiles = [],
        ["short tiles.bin"] = p => p.Tiles = p.Tiles[..^1],
        ["tiles.bin goes on"] = p => p.Tiles = [.. p.Tiles, 0],
        ["more planes than there are"] = p => p.Tiles = Tiles(morePlanes: 1),
        ["more tiles than there are"] = p => p.Tiles = Tiles(moreTiles: int.MaxValue - 5),
        ["a plane that is no plane"] = p => p.Tiles = Tiles([[1, 2, 3], Rest.Packed]),
        ["a plane too short"] = p => p.Tiles = Tiles([Pack(65535), Rest.Packed]),
        ["a plane too long"] = p => p.Tiles = Tiles([Pack(65537), Rest.Packed]),
        ["a plane of negative length"] = p => p.Tiles = Numbers(w => { w.I32(1); w.I32(-1); w.I32(0); }),
        ["column outside"] = p => p.Tiles = OneTile(3, 0),
        ["row outside"] = p => p.Tiles = OneTile(0, 3),
        ["negative column"] = p => p.Tiles = OneTile(-1, 1),
        ["tiles the wrong way round"] = p => p.Tiles = Tiles(tiles: [(0, 1, [(0, 0)]), (2, 0, [(0, 0)])]),
        ["a tile twice"] = p => p.Tiles = Tiles(tiles: [(1, 1, [(0, 0)]), (1, 1, [(0, 0)])]),
        ["a source that is not there"] = p => p.Tiles = OneTile(0, 0, source: 2),
        ["a plane that is not there"] = p => p.Tiles = OneTile(0, 0, plane: 2),
        ["weights over 255"] = p => p.Tiles = Tiles([Soft.Packed,
            PaintFixture.Plane((x, y) => (x, y) == (200, 255) ? 56 : 255 - x).Packed]),
        ["far too much to add up"] = TooMuchToAddUp,
        ["corners too few"] = p => p.Corners = Runs((168, 0)),
        ["corners too many"] = p => p.Corners = Runs((170, 0)),
        ["a corner of no source"] = p => p.Corners = Runs((168, 0), (1, 4)),
        ["a corner of a hole source"] = p => p.Corners = Runs((168, 0), (1, 3)), // a hole has a number of its own
        ["an empty run"] = p => p.Corners = Runs((0, 0), (169, 0)),
        ["a negative run"] = p => p.Corners = Runs((-1, 0), (170, 0)),
        ["short corners.bin"] = p => p.Corners = p.Corners[..^1],
        ["paint.json is no json"] = p => p.Paint = "{",
        ["paint.json is null"] = p => p.Paint = "null",
    };

    /// <summary>No pixel has more than 254, but to know that takes 1,270,000 planes; the file is small.</summary>
    private static void TooMuchToAddUp(Parts p)
    {
        p.Paint = p.Paint.Replace("\"columns\": 3,", "\"columns\": 1000,").Replace("\"rows\": 3,", "\"rows\": 1000,");
        p.Corners = Runs((4001 * 4001, 0));
        p.Tiles = Tiles([PaintFixture.Plane((x, _) => x % 2 * 2).Packed, PaintFixture.Plane((x, _) => 2 - x % 2 * 2).Packed],
            [.. Enumerable.Range(0, 5000).Select(i => (i % 1000, i / 1000, Enumerable.Range(0, 254).Select(n => (0, n % 2)).ToArray()))]);
    }

    /// <param name="change">Where the value is and what it becomes, like "sources.0.x=5".</param>
    private static void SetField(Parts p, string change)
    {
        var start = JsonNode.Parse(p.Paint)!;
        var (keys, at) = (change.Split('=')[0].Split('.'), start);
        foreach (string key in keys[..^1])
            at = int.TryParse(key, out int n) ? at[n]! : at[key]!;
        at[keys[^1]] = JsonNode.Parse(change[(change.IndexOf('=') + 1)..]);
        p.Paint = start.ToJsonString();
    }

    public static TheoryData<string, string> Wrong
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (string what in Damage.Keys)
                data.Add(what, "");
            foreach (string change in (string[])["ground=null", "sources=null", "sources=[null]", "sources=5", "ground.path=null",
                "ground.path=\"\"", "ground.path=\"map/puzzle/other.pul\"", "ground.columns=0", "ground.columns=4", "ground.rows=-1",
                "ground.rows=100000", "ground.rows=1025", "ground.pieceSize=128", "ground.blended=false", "ground.hash=null",
                "sources.0.kind=\"other\"", "sources.0.kind=0", "sources.0.kind=\"picture\"", "sources.0.kind=\"empty\"",
                "sources.0.kind=\"ground\"",
                "sources.0.paths=null", "sources.0.paths=[]", "sources.0.paths=[null]", "sources.0.paths=[\"\"]",
                "sources.0.paths=[\"a\\r\\n[b]\"]", "sources.0.x=2147483647", "sources.0.y=-2147483648", "sources.0.width=-1",
                "sources.0.height=2000000"])
                data.Add("paint.json", change);
            foreach (string thing in (string[])["null", "5", "{}", Things.Replace("object", "other"), Things.Replace("\"fire\"", "null"),
                Things.Replace("\"fire\"", "\" \""), Things.Replace("fire", new string('x', 128)), Things.Replace(Snow, "data/snow.dds"),
                Things.Replace(Snow, $"ani/odm-{Hash}.json"), Things.Replace($"[\"{Snow}\"]", "[]"),
                Things.Replace($"[\"{Snow}\"]", "[null]"), Things.Replace($"[\"{Snow}\"]", "null"),
                Things.Replace($"ani/odm-{Hash}", "ani/test"), Things.Replace($"\"ani/odm-{Hash}.json\"", "null"),
                Things.Replace("object", "texture"), Things.Replace("object", "background"), Things.Replace("}", ",\"frameTime\":-1}")])
                data.Add("own", thing);
            return data;
        }
    }

    [Theory, MemberData(nameof(Wrong))]
    public void What_is_wrong_is_damaged(string what, string field)
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        string path = Changed(Painted(tiny), (entries, json) =>
        {
            var parts = new Parts(entries, json);
            if (what == "paint.json")
                SetField(parts, field);
            else if (what == "own")
                parts.Own = field;
            else
                Damage[what](parts);
        });
        string message = Assert.Throws<GameFileException>(() => Opened(path, No)).Message;
        Assert.Equal(field == "ground.path=\"map/puzzle/other.pul\"" ? "changed.odmap can't be opened: its paint belongs to another ground."
            : "changed.odmap can't be opened: the file is damaged.", message);
    }

    /// <summary>Damage that the check numbers of the ZIP don't show, since somebody packed it so.</summary>
    [Fact]
    public void Random_damage_is_refused_or_gives_paint_that_can_be_used()
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var good = PaintFile.Of(Painted(tiny).Editor.State.Paint!);
        var random = new Random(4711);
        int read = 0;
        for (int i = 0; i < 3000; i++)
        {
            byte[][] parts = [[.. good.Head], [.. good.Tiles], [.. good.Corners!]];
            byte[] one = parts[random.Next(3)];
            for (int n = random.Next(1, 4); n > 0; n--)
                one[random.Next(one.Length)] = (byte)random.Next(256);
            try
            {
                var paint = new PaintFile(parts[0], parts[1], parts[2]).Read(Stop);
                read++;
                // it can be saved again
                Assert.True(PaintFile.Same(paint, PaintFile.Of(paint) is var again
                    ? again.Read(Stop) : null));
            }
            catch (Exception e) when (e is InvalidDataException or System.Text.Json.JsonException or ArgumentException)
            {
                // what Unpack makes "damaged" of
            }
        }
        Assert.InRange(read, 1, 2999);
    }

    /// <summary>A project that takes long to read can be given up.</summary>
    [Fact]
    public void Opening_can_be_stopped()
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        string path = Changed(Painted(tiny), (_, _) => { });
        Assert.ThrowsAny<OperationCanceledException>(() => MapProject.Open(path, No, new(true)));
        Assert.ThrowsAny<OperationCanceledException>(() => PaintFile.Of(Painted(tiny).Editor.State.Paint!).Read(new(true)));
        Assert.NotNull(Opened(path, No).Editor.State.Paint);
    }

    [Fact]
    public void A_project_of_the_first_format_opens_and_is_saved_in_the_second()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        string path = Changed(Plain(tiny), (_, json) => json["format"] = 1);
        var project = Opened(path, NotAsked);
        Assert.Null(project.Editor.State.Paint);
        Assert.True(project.Editor.State.Own.IsEmpty);
        Block(project, 1, 1);
        project.Save(PathOf("b.odmap"));
        using var zip = ZipFile.OpenRead(PathOf("b.odmap"));
        Assert.Equal(2, (int)JsonNode.Parse(zip.GetEntry("project.json")!.Open())!["format"]!);
    }

    [Theory, InlineData(Snow, true), InlineData($"ani/odm-{Hash}.json", true), InlineData($"map/puzzle/odm-{Hash}.pul", true),
        InlineData($"map/puzzlesave/odm-{Hash}.pux", true), InlineData("map/puzzle/plain.pul", true)]
    [InlineData("data/map/puzzle/odm/snow.dds", false), InlineData($"data/map/puzzle/odm/{Hash}.exe", false),
        InlineData($"data/{Hash}.dds", false), InlineData("ani/test.json", false), InlineData($"map/puzzle/odm-{Hash}.pul/a", false)]
    public void Only_files_of_ours_and_the_ground_of_the_map_are_let_in(string name, bool allowed)
    {
        using var tiny = new TinyClient(TinyKind.Json);
        string path = Changed(Plain(tiny), (entries, _) => entries["files/" + name] = [1]);
        if (allowed)
            Assert.Equal([1], Opened(path, NotAsked).FilesOver(tiny.Open()).Read(name)!);
        else
            Assert.Contains("doesn't belong", Assert.Throws<GameFileException>(() => Opened(path, NotAsked)).Message);
    }
}
