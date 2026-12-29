using System.Collections.Immutable;
using System.Text;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using SharpCompress.Common;
using SharpCompress.Writers;
using SharpCompress.Writers.SevenZip;

namespace OpenDMap.Tests;

/// <summary>
/// The kinds of client we know. Json: a .json list that names .DMap files, and .json tables (5017). Twins: a .dat list that
/// names .7z files, most of them with a .dmap beside (5517). Packed: a .dat list and only .7z files (7878). NoList: only .DMap
/// files (5016). Ani: like Json, but with .ani tables, as all the others have.
/// </summary>
public enum TinyKind { Json, Twins, Packed, NoList, Ani }

/// <summary>All kinds but Ani, which only the painted ground tells from Json.</summary>
public sealed class AllKinds() : TheoryData<TinyKind>(TinyClient.Kinds);

/// <summary>Ends the work like a pulled plug: nothing in the installer catches it, and only the lock is let go.</summary>
internal sealed class Crash : Exception;

/// <summary>
/// A small made-up client in a temporary folder, gone after Dispose. It has two listed maps, "plain" (numbers 1002 and 1036)
/// and "cave" (1003), and "old", which no list names. All are 20 x 16 cells on the same ground of 5 x 2 pieces. In Json, Ani and
/// Packed the cave has version 1006 with lying pictures, in Twins 1005 as in 5517; everything else is 1004.
/// </summary>
public sealed class TinyClient : IDisposable
{
    public static readonly TinyKind[] Kinds = [TinyKind.Json, TinyKind.Twins, TinyKind.Packed, TinyKind.NoList];
    /// <summary>What the library would say about a client of this kind.</summary>
    internal static ClientFacts Facts(TinyKind kind) => new(NewestVersion(kind), kind == TinyKind.Json);

    /// <summary>A tree is taken by its middle, so many pixels above its foot.</summary>
    public const int TreeMiddle = 48;

    private readonly List<GameClient> opened = [];

    public string Folder { get; } = Directory.CreateTempSubdirectory("opendmap-tiny").FullName;
    public TinyKind Kind { get; }

    /// <summary>Painted only once; there are hundreds of these clients.</summary>
    private static readonly (string Path, byte[] Data)[] Pictures =
    [
        ("data/red.tga", Tga(256, 256, 0xFFFF0000)),
        ("data/green.tga", Tga(256, 256, 0xFF00FF00)),
        ("data/tree.tga", Tga(64, 96, 0xFF006000, clear: 8)),
        ("data/bush.tga", Tga(32, 32, 0xFF80FF80)),
        ("data/leaf.tga", Tga(64, 32, 0xFFC0A000)),
        ("data/house.tga", Tga(128, 96, 0xFF808080)),
    ];

    private TinyClient(TinyClient of)
    {
        Kind = of.Kind;
        foreach (string file in Directory.EnumerateFiles(of.Folder, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetFileName(f) != "lock"))
            Write(Path.GetRelativePath(of.Folder, file), File.ReadAllBytes(file));
    }

    /// <summary>Another one with the files as they are now: what is left if the power goes at this moment.</summary>
    public TinyClient AsItIsNow() => new(this);

    public TinyClient(TinyKind kind) : this(kind, false) { }

    private TinyClient(TinyKind kind, bool grounds)
    {
        Kind = kind;
        Directory.CreateDirectory(Path.Combine(Folder, "ini"));
        WriteTable("test", ("Puzzle0", ["data/red.tga"]), ("Puzzle1", ["data/green.tga"]), ("Tree", ["data/tree.tga"]),
            ("Bush", ["data/bush.tga"]), ("Leaf", ["data/leaf.tga"]), ("House", ["data/house.tga"]),
            ("Water", ["data/leaf.tga", "data/bush.tga"]), ("Gone", ["data/gone.tga"]));
        foreach (var (path, data) in Pictures)
            Write(path, data);
        Write("map/puzzle/plain.pul", Ground("ani/test.ani", 5, 2, i => (ushort)(i % 2)));
        Write("map/scene/house.scene", Scene("ani/test.ani", "House", 3, 2, new(1, 5, 40)));
        Write("sound/water.wav", "RIFF"u8.ToArray());
        WriteMap("plain", Map(1004), twin: true);
        WriteMap("cave", Map(NewestVersion(kind)), twin: false);
        WriteMap("old", Map(1004), twin: true);
        List<MapEntry> list = [new(1002, FileOf("plain"), 256), new(1003, FileOf("cave"), 256), new(1036, FileOf("plain"), 256)];
        if (grounds)
        {
            WriteGrounds();
            list.AddRange([new(1010, FileOf("mud"), 128), new(1011, FileOf("blend"), 256)]);
        }
        if (kind is TinyKind.Json or TinyKind.Ani)
            Write("ini/GameMap.json", Encoding.ASCII.GetBytes("[" + string.Join(",", list.Select(m =>
                $"\r\n  {{\r\n    \"DocumentId\": {m.Id},\r\n    \"FileName\": \"{m.File}\",\r\n    \"PuzzleGridSize\": "
                    + $"{m.PieceSize}\r\n  }}")) + "\r\n]"));
        else if (kind != TinyKind.NoList)
            Write("ini/GameMap.dat", TinyClient.MapDat(list));
    }

    /// <summary>The list of maps of the older clients.</summary>
    public static byte[] MapDat(IEnumerable<MapEntry> maps) => maps.Aggregate(new byte[4], (list, map) => MapList.Add(list, false, map));

    /// <summary>The same, and where the cave has version 1006 it has an .OtherData too.</summary>
    public static TinyClient WithLooks(TinyKind kind)
    {
        var tiny = new TinyClient(kind);
        if (NewestVersion(kind) == 1006)
            tiny.Write("map/map/cave.OtherData", Encoding.ASCII.GetBytes(LooksText()));
        return tiny;
    }

    /// <summary>
    /// The same with grounds to paint on and textures to paint with. Two more maps, 16 x 24 and 12 x 24 cells, which their grounds
    /// cover exactly: "mud" (1010), 8 x 6 pieces of 128 pixels from a family of four that fit each other on all sides, with a moving
    /// sky behind it and a hole of one piece at 2, 3 to see it through; "blend" (1011), a .pux of 3 x 3 blocks with grass
    /// everywhere, a round of earth in the middle and a road over the top left corner. The tables ty and zf have these three,
    /// a copy of the grass under another name and one whose picture isn't there.
    /// </summary>
    public static TinyClient WithGrounds(TinyKind kind) => new(kind, true);

    private void WriteGrounds()
    {
        foreach (var (path, data) in Textures.Value)
            Write(path, data);
        WriteTable("ty", ("Puzzle0", ["data/map/puzzle/grass/grass000.tga"]), ("Puzzle1", ["data/map/puzzle/earth/earth000.tga"]),
            ("Puzzle2", ["data/map/puzzle/grass/copy.tga"]), ("Puzzle3", ["data/map/puzzle/grass/gone.tga"]));
        WriteTable("zf", ("Puzzle0", ["data/map/puzzle/road/road000.tga"]));
        WriteTable("mud", [.. Enumerable.Range(0, 4).Select(i => ($"Puzzle{i}", (string[])[$"data/map/puzzle/mud/mud{i:000}.tga"]))]);
        WriteTable("sky", ("Puzzle0", ["data/map/puzzle/sky/sky000.tga"]));
        Write("map/puzzle/mud.pul", Ground("ani/mud.ani", 8, 6, i => i == 3 * 8 + 2 ? PieceGround.Empty : (ushort)((i + i / 8) % 4)));
        Write("map/puzzle/sky.pul", Ground("ani/sky.ani", 20, 14, _ => 0, (20, -10)));
        Write("map/puzzlesave/blend.pux", Blended(3, 3, [("ani/ty.ani", "Puzzle0"), ("ani/ty.ani", "Puzzle1"), ("ani/zf.ani", "Puzzle0")],
            (x, y, texture) => texture switch
        {
            0 => true,
            1 => (x - 6) * (x - 6) + (y - 6) * (y - 6) <= 5,
            _ => x + y <= 4,
        }));
        var sky = new BackgroundObject { File = new(260, "map/puzzle/sky.pul") };
        WriteMap("mud", On("map/puzzle/mud.pul", 16, 24, new MapLayer(0, 4, 30, 30, [], [sky])), twin: true);
        WriteMap("blend", On("map/puzzlesave/blend.pux", 12, 24), twin: true);

        static DMapFile On(string ground, int width, int height, params ImmutableArray<MapLayer> layers) =>
            new(DMapFile.NewHead(1004), new(260, ground), width, height, [.. new MapCell[width * height]], [new(3, 3, 1)], [],
                [Picture("Tree", 5, 5), Picture("Tree", 8, 6)], layers);
    }

    /// <summary>Made when the first client needs them.</summary>
    private static readonly Lazy<(string Path, byte[] Data)[]> Textures = new(() =>
    [
        .. Enumerable.Range(0, 4).Select(i => ($"data/map/puzzle/mud/mud{i:000}.tga", Texture(128, (60, 90, 120), i))),
        ("data/map/puzzle/grass/grass000.tga", Texture(256, (40, 140, 70), 0)),
        ("data/map/puzzle/grass/copy.tga", Texture(256, (40, 140, 70), 0)),
        ("data/map/puzzle/earth/earth000.tga", Texture(256, (50, 80, 110), 1)),
        ("data/map/puzzle/road/road000.tga", Texture(256, (150, 150, 150), 2)),
        ("data/map/puzzle/sky/sky000.tga", Texture(128, (220, 160, 90), 3)),
    ]);

    /// <summary>
    /// Opaque fine waves that run on when the picture is repeated. Members of one size are the same at the rim and different
    /// inside, so any of them fits beside any other.
    /// </summary>
    private static byte[] Texture(int size, (int B, int G, int R) colour, int member)
    {
        var w = new ByteWriter();
        TgaHead(w, size, size);
        double Wave(int x, int y, int across, int down) => Math.Sin(2 * Math.PI * (across * x + down * y) / size);
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                double inside = Math.Pow(Math.Sin(Math.PI * x / size) * Math.Sin(Math.PI * y / size), 2);
                int more = (int)Math.Round(5 * Wave(x, y, 9, 7) + 5 * Wave(x, y, 11, -8)
                    + 6 * inside * Wave(x, y, 10 + member, 13 - 2 * member));
                w.U32(0xFF000000 | (uint)(colour.R + more) << 16 | (uint)(colour.G + more) << 8 | (uint)(colour.B + more));
            }
        return w.ToArray();
    }

    /// <summary>The path a map has in the list of this kind of client, or in its folder if there is no list.</summary>
    public string FileOf(string name) => FileOf(Kind, name);
    public static string FileOf(TinyKind kind, string name) => $"map/map/{name}.{(HasPlainMaps(kind) ? "DMap" : "7z")}";
    private static bool HasPlainMaps(TinyKind kind) => kind is TinyKind.Json or TinyKind.NoList or TinyKind.Ani;

    /// <summary>The highest version among the maps of this kind of client.</summary>
    public static int NewestVersion(TinyKind kind) =>
        kind switch { TinyKind.Json or TinyKind.Ani or TinyKind.Packed => 1006, TinyKind.Twins => 1005, _ => 1004 };

    /// <summary>The path a table has in this kind of client; maps and grounds always name it as .ani.</summary>
    public string TableFile(string name) => $"ani/{name}.{(Kind == TinyKind.Json ? "json" : "ani")}";

    private void WriteTable(string name, params (string Key, string[] Frames)[] rows)
    {
        Write(TableFile(name), Encoding.ASCII.GetBytes(Kind == TinyKind.Json
            ? $"{{\r\n{string.Join(",\r\n", rows.Select(Json))}\r\n}}\r\n" : string.Concat(rows.Select(Ani))));

        string Json((string Key, string[] Frames) row) => $"  \"{row.Key}\": [ {string.Join(", ", row.Frames.Select(f => $"\"{f}\""))} ]";
        string Ani((string Key, string[] Frames) row) =>
            $"[{row.Key}]\r\nFrameAmount={row.Frames.Length}\r\n{string.Concat(row.Frames.Select((f, i) => $"Frame{i}={f}\r\n"))}\r\n";
    }

    /// <summary>Opens the folder; Dispose closes what is still open.</summary>
    public GameClient Open()
    {
        var client = GameClient.Open(Folder);
        opened.Add(client);
        return client;
    }

    public string PathOf(string path) => Path.Combine(Folder, path);
    public bool Has(string path) => File.Exists(PathOf(path));
    public byte[] Read(string path) => File.ReadAllBytes(PathOf(path));

    public void Write(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(path))!);
        File.WriteAllBytes(PathOf(path), data);
    }

    /// <summary>
    /// Writes a map into map/map in the forms this kind of client has. <paramref name="twin"/>: in Twins a .dmap beside the .7z.
    /// </summary>
    public void WriteMap(string name, DMapFile map, bool twin)
    {
        byte[] data = map.Write();
        if (HasPlainMaps(Kind))
            Write($"map/map/{name}.DMap", data);
        else
            Write($"map/map/{name}.7z", SevenZip(data, $"{name}.DMap"));
        if (Kind == TinyKind.Twins && twin)
            Write($"map/map/{name}.dmap", data);
    }

    /// <summary>Every file of the client by its path, to see what something changed.</summary>
    public Dictionary<string, byte[]> Files() => Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(Folder, f).Replace('\\', '/'), File.ReadAllBytes);

    /// <summary>The game's files; not our own folder with the backups.</summary>
    public Dictionary<string, byte[]> Game() => Files().Where(f => !f.Key.StartsWith("OpenDMap/")).ToDictionary();

    public static void AssertSame(Dictionary<string, byte[]> wanted, Dictionary<string, byte[]> now, string when = "")
    {
        var other = wanted.Keys.Except(now.Keys).Select(f => "-" + f).Concat(now.Keys.Except(wanted.Keys).Select(f => "+" + f));
        Assert.True(wanted.Keys.Order().SequenceEqual(now.Keys.Order()), $"{when}: {string.Join(", ", other)}");
        Assert.All(wanted, f => Assert.True(f.Value.AsSpan().SequenceEqual(now[f.Key]), $"{when}: {f.Key} is different"));
    }

    public void Dispose()
    {
        foreach (var client in opened)
            client.Dispose();
        SafeFiles.Retry(() => Directory.Delete(Folder, true)); // a window that was closed just now may still be reading
    }

    /// <summary>
    /// A map with free cells, an exit at 3, 3, two trees, a house (a scene of 3 x 2 cells) and an effect; below 1005 also a
    /// sound, from 1006 also two lying leaves.
    /// </summary>
    public static DMapFile Map(int version = 1004, int width = 20, int height = 16)
    {
        List<MapObject> objects =
        [
            Picture("Tree", 5, 5), Picture("Tree", 8, 6), new SceneObject { File = new(260, "map/scene/house.scene"), X = 12, Y = 9 },
            new EffectObject { Name = new(64, "fire"), X = 640, Y = 256 }.FitTo(version),
        ];
        if (version < 1005)
            objects.Add(new SoundObject { File = new(260, "sound/water.wav"), X = 600, Y = 200, Range = 800, Volume = 80 });
        ImmutableArray<MapObject> lying = version >= 1006
            ? [Picture("Leaf", 4, 7) with { OnGround = true }, Picture("Leaf", 5, 7) with { OnGround = true }] : [];
        // new maps are never 1005
        var head = version == 1005 ? DMapFile.NewHead(1006) with { Version = 1005, Head = [0xED, 3, 0, 0, 0, 0, 0, 0], Tail = [] }
            : DMapFile.NewHead(version);
        return new(head, new(260, "map/puzzle/plain.pul"), width, height, [.. new MapCell[width * height]], [new(3, 3, 1)], lying,
            [.. objects], []);
    }

    /// <summary>
    /// An .OtherData for a map of version 1006, with two lying leaves and two trees: a colour for the second leaf and the first
    /// tree, and all sizes.
    /// </summary>
    public static string LooksText(bool interfaces = true, string leaf = "1", string tree = "0", params int[] trees)
    {
        string Sizes(string name, int width, int height, params int[] at) => $"[{name}LayerPicSize0]\nMapObjAmount={at.Length}\n"
            + string.Concat(at.Select((p,
            i) => $"MapObjIndex{i}={p}\nWidth{i}={width}\nHeight{i}={height}\n{(interfaces ? $"ZFInterface{i}=0\n" : "")}")) + "\n";
        string Colour(string name, string at) =>
            $"[{name}Layer0]\nAlpha=255\nPuzzleRed=9\nMapObjAmount=1\nMapObjIndex0={at}\nAlpha0=200\nRed0=17\n\n";
        return ("[Header]\nSenceLayerAmount=1\nTerrainLayerAmount=1\n\n[SceneLayer1]\nAlpha=255\nLight=150\n\n" + Colour("Terrain", leaf)
            + Colour("Interactive", tree)
            + Sizes("Terrain", 64, 32, 1, 0) + Sizes("Interactive", 64, 96, trees is [] ? [0, 1] : trees)).Replace("\n", "\r\n");
    }

    public static CoverObject Leaf(int x, int y) => Picture("Leaf", x, y) with { OnGround = true };
    public static SceneObject House(int x, int y) => new() { File = new(260, "map/scene/house.scene"), X = x, Y = y };

    /// <summary>A picture of ani/test.ani whose bottom middle is on the middle of the cell.</summary>
    public static CoverObject Picture(string name, int x, int y)
    {
        var (width, height) = name switch { "Tree" => (64, 96), "Bush" => (32, 32), "House" => (128, 96), _ => (64, 32) };
        return new() { Ani = new(260, "ani/test.ani"), Key = new(128, name), X = x, Y = y, OffsetX = width / 2, OffsetY = height };
    }

    /// <summary>
    /// A plain picture of one colour (alpha, red, green, blue) with a see-through edge of <paramref name="clear"/> pixels.
    /// </summary>
    public static byte[] Tga(int width, int height, uint colour, int clear = 0)
    {
        var w = new ByteWriter();
        TgaHead(w, width, height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                w.U32(x < clear || y < clear || x >= width - clear || y >= height - clear ? 0 : colour);
        return w.ToArray();
    }

    private static void TgaHead(ByteWriter w, int width, int height)
    {
        w.Bytes([0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        w.U16((ushort)width);
        w.U16((ushort)height);
        w.Bytes([32, 0x28]); // 32 bits, from the top
    }

    /// <summary>A .pul; with <paramref name="roll"/> the kind that can move.</summary>
    public static byte[] Ground(string table, int columns, int rows, Func<int, ushort> piece, (int Across, int Down)? roll = null)
    {
        var w = new ByteWriter();
        w.Bytes(roll is null ? "PUZZLE\0\0"u8 : "PUZZLE2\0"u8);
        w.Text(new(256, table), 256);
        w.I32(columns);
        w.I32(rows);
        for (int i = 0; i < columns * rows; i++)
            w.U16(piece(i));
        if (roll is var (across, down))
        {
            w.I32(across);
            w.I32(down);
        }
        return w.ToArray();
    }

    /// <summary>
    /// A .pux. <paramref name="painted"/> says whether a texture is at a corner of the whole ground, 4 of them to a block, so blocks
    /// beside each other always agree. A texture without a corner is no part of the block.
    /// </summary>
    public static byte[] Blended(int columns, int rows, (string Table, string Key)[] textures, Func<int, int, int, bool> painted)
    {
        var w = new ByteWriter();
        w.Bytes("TqTerrain\0\0\0\0\0\0\0"u8);
        w.I32(1000);
        w.I32(columns);
        w.I32(rows);
        w.I32(1000);
        w.U16((ushort)textures.Length);
        foreach (var (table, key) in textures)
        {
            foreach (string text in (string[])["tex", table, key])
            {
                w.U16((ushort)text.Length);
                w.Bytes(Encoding.ASCII.GetBytes(text));
            }
            foreach (int setting in (int[])[5, 6, 4, 1, -1])
                w.I32(setting);
        }
        w.I32(1000);
        w.U16(0);
        w.I32(columns * rows);
        for (int block = 0; block < columns * rows; block++)
        {
            var parts = Enumerable.Range(0, textures.Length).Select(texture => (Texture: texture, Corners: Enumerable.Range(0, 25)
                .Where(i => painted(block % columns * 4 + i % 5, block / columns * 4 + i / 5, texture))
                .Aggregate(0u, (bits, i) => bits | 1u << i))).Where(p => p.Corners != 0).ToList();
            w.U8((byte)parts.Count);
            foreach (var (texture, corners) in parts)
            {
                w.U16((ushort)texture);
                w.U32(corners);
            }
        }
        w.I32(0);
        return w.ToArray();
    }

    /// <summary>A scene of one picture, whose bottom middle is on its own cell, over cells that are all the same.</summary>
    public static byte[] Scene(string table, string name, int width, int height, SceneCell cell)
    {
        var w = new ByteWriter();
        w.I32(1);
        w.Text(new(256, table), 256);
        w.Text(new(64, name), 64);
        foreach (int value in (int[])[-64, -96, 100, width, height, 0, 0, 0, 0])
            w.I32(value);
        for (int i = 0; i < width * height; i++)
        {
            w.I32(cell.Blocked);
            w.I32(cell.GroundType);
            w.I32(cell.Height);
        }
        return w.ToArray();
    }

    /// <summary>
    /// An archive like the clients' own. Made here rather than with our PackedMap.Pack, so that one can be tested against it.
    /// </summary>
    public static byte[] SevenZip(byte[] data, string entryName)
    {
        var stream = new MemoryStream();
        using (var writer = WriterFactory.OpenWriter(stream, ArchiveType.SevenZip,
            new SevenZipWriterOptions(CompressionType.LZMA) { CompressHeader = false }))
            writer.Write(entryName, new MemoryStream(data), new DateTime(2020, 1, 1));
        return stream.ToArray();
    }
}
