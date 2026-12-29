using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.Tests;

public class PaintModelTests
{
    private static byte[] Raw(Func<int, byte> strength) => [.. Enumerable.Range(0, PaintPlane.Count).Select(strength)];
    private static PaintTile Tile(int source) => new([new(source, PaintPlane.Full)]);

    [Fact]
    public void Strengths_come_back()
    {
        Assert.Null(PaintPlane.Of(Raw(_ => 0)));
        Assert.Same(PaintPlane.Full, PaintPlane.Of(Raw(_ => 255)));
        Assert.Equal(0, PaintPlane.Full.Bytes);
        Assert.Equal(Raw(_ => 255), PaintFixture.Raw(PaintPlane.Full));
        foreach (byte[] raw in (byte[][])[Raw(i => (byte)(i * 7 / 5)), Raw(i => (byte)(i == 0 ? 1 : 0)),
            Raw(i => (byte)(i == PaintPlane.Count - 1 ? 254 : 255))])
        {
            var plane = PaintPlane.Of(raw)!;
            Assert.Equal(raw, PaintFixture.Raw(plane));
            Assert.InRange(plane.Bytes, 1, PaintPlane.Count);
            Assert.Equal(raw, PaintFixture.Raw(PaintPlane.FromPacked(plane.Packed, out _)!));
        }
        Assert.Same(PaintPlane.Full, PaintPlane.FromPacked([], out _));
        Assert.Throws<ArgumentException>(() => PaintPlane.Of(new byte[5]));
        Assert.Throws<ArgumentException>(() => PaintPlane.Full.Read(new byte[PaintPlane.Count + 1]));
    }

    [Fact]
    public void Damaged_strengths_are_refused()
    {
        byte[] Packed(int count, byte strength = 0)
        {
            var packed = new MemoryStream();
            using (var deflate = new System.IO.Compression.DeflateStream(packed, System.IO.Compression.CompressionLevel.Fastest))
                deflate.Write(Enumerable.Repeat(strength, count).ToArray());
            return packed.ToArray();
        }
        // we never write these two, but another program may
        Assert.Null(PaintPlane.FromPacked(Packed(PaintPlane.Count), out _));
        Assert.Same(PaintPlane.Full, PaintPlane.FromPacked(Packed(PaintPlane.Count, 255), out _));
        foreach (byte[] packed in (byte[][])[Packed(PaintPlane.Count - 1), Packed(PaintPlane.Count + 1), [0xFF, 0xFF, 0xFF],
            PaintPlane.Of(Raw(i => (byte)(i * 7 / 5)))!.Packed[..100]])
            Assert.Throws<InvalidDataException>(() => PaintPlane.FromPacked(packed, out _));
    }

    [Fact]
    public void Sources_are_equal_however_their_paths_are_spelled()
    {
        var one = new PaintSource(PaintKind.Texture, ["data/a.dds", "data/b.dds"], 1, 2, 3, 4);
        var same = one with { Paths = [@"Data\A.dds", "/data/b.DDS"] };
        Assert.Equal(one, same);
        Assert.Equal(one.GetHashCode(), same.GetHashCode());
        Assert.All((PaintSource[])[one with { Paths = ["data/b.dds", "data/a.dds"] }, one with { Paths = ["data/a.dds"] },
            one with { Kind = PaintKind.Picture }, one with { X = 0 }, one with { Height = 0 }, PaintSource.Hole],
            other => Assert.NotEqual(one, other));
        Assert.Equal(PaintSource.Hole, new(PaintKind.Empty, []));
    }

    [Theory, InlineData(false, 5, 2, 128, 3, 1), InlineData(false, 4, 3, 256, 4, 3), InlineData(true, 3, 2, 256, 3, 2)]
    public void Paint_is_as_large_as_its_ground(bool blended, int columns, int rows, int size, int tileColumns, int tileRows)
    {
        var paint = GroundPaint.None(new("x", blended, columns, rows, size, ""));
        Assert.True(paint.IsEmpty);
        Assert.Equal((tileColumns, tileRows), (paint.Columns, paint.Rows));
        Assert.Equal((tileColumns, tileRows), (paint.Tiles[0].Length, paint.Tiles.Length));
        Assert.Equal(blended ? (13, 9) : (0, 0), (paint.CornerColumns, paint.CornerRows));
        Assert.Equal(paint.CornerRows, paint.Corners.Length);
        foreach (var (x, y) in ((int, int)[])[(0, 0), (-1, 0), (0, -1), (tileColumns, 0), (0, tileRows), (99, 99)])
        {
            Assert.Null(paint.Tile(x, y));
            Assert.Equal(GroundPaint.NotPainted, paint.Corner(x, y));
        }
        Assert.False(paint.WithTiles([(tileColumns - 1, tileRows - 1, Tile(0))]).IsEmpty);
        if (blended)
            Assert.False(paint.WithCorners([(12, 8, GroundPaint.HoleCorner)]).IsEmpty);
    }

    [Fact]
    public void Only_touched_rows_are_new()
    {
        var none = GroundPaint.None(new("x", true, 4, 3, 256, ""));
        PaintTile one = Tile(0), two = Tile(1);
        var paint = none.WithTiles([(1, 0, one), (3, 0, two), (2, 2, one)]);
        Assert.Equal((one, two, one), (paint.Tile(1, 0), paint.Tile(3, 0), paint.Tile(2, 2)));
        Assert.Equal(3, paint.Tiles.Sum(r => r.Count(t => t is not null)));
        Assert.True(paint.Tiles[1] == none.Tiles[1]);
        Assert.True(paint.Corners == none.Corners);
        var next = paint.WithTiles([(0, 2, two)]);
        Assert.True(next.Tiles[0] == paint.Tiles[0] && next.Tiles[1] == paint.Tiles[1]);
        Assert.False(next.Tiles[2] == paint.Tiles[2]);
        Assert.Null(paint.Tile(0, 2)); // the old one is as it was
        // no real change
        Assert.Same(paint, paint.WithTiles([]));
        Assert.Same(paint, paint.WithTiles([(1, 0, one), (0, 1, null)]));
        Assert.Same(paint, paint.WithCorners([(5, 5, GroundPaint.NotPainted)]));
        Assert.True(paint.WithTiles([(1, 0, null), (3, 0, null), (2, 2, null)]).IsEmpty);

        var corners = paint.WithCorners([(16, 12, GroundPaint.FirstSource), (0, 12, GroundPaint.HoleCorner), (3, 4, 7)]);
        Assert.Equal((GroundPaint.FirstSource, GroundPaint.HoleCorner, 7, 0),
            (corners.Corner(16, 12), corners.Corner(0, 12), corners.Corner(3, 4), corners.Corner(4, 4)));
        Assert.True(corners.Tiles == paint.Tiles && corners.Corners[11] == paint.Corners[11]);
    }

    [Fact]
    public void The_original_ground_is_read_once()
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        var client = tiny.Open();
        MapState State(string name) => MapState.From(client.ReadMap(tiny.FileOf(name))!);
        var mud = PaintBase.Of(State("mud"), client, 128)!;
        Assert.Equal(new GroundStamp("map/puzzle/mud.pul", false, 8, 6, 128, OwnFiles.Hash(tiny.Read("map/puzzle/mud.pul"))), mud.Stamp);
        Assert.Equal(new PixelRect(0, 0, 1024, 768), mud.Place);
        var blend = PaintBase.Of(State("blend"), client, 128)!; // a blended ground has blocks of 256, whatever the list says
        Assert.Equal((true, 3, 3, 256), (blend.Stamp.Blended, blend.Stamp.Columns, blend.Stamp.Rows, blend.Stamp.PieceSize));
        Assert.Equal(new PixelRect(0, 0, 768, 768), blend.Place);
        Assert.Null(PaintBase.Of(State("mud") with { Ground = new(260, "map/puzzle/none.pul") }, client, 128));
        tiny.Write("map/puzzle/broken.pul", [1, 2, 3]);
        Assert.Null(PaintBase.Of(State("mud") with { Ground = new(260, "map/puzzle/broken.pul") }, client, 128));
        using (File.Open(tiny.PathOf("map/puzzle/mud.pul"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => PaintBase.Of(State("mud"), client, 128));
    }

    /// <summary>The map opens all the same, as one whose ground is missing.</summary>
    [Fact]
    public void A_ground_in_a_damaged_package_is_no_ground()
    {
        using var tiny = new TinyClient(TinyKind.Packed);
        byte[] ground = tiny.Read("map/puzzle/plain.pul"), name = "map/puzzle/plain.pul"u8.ToArray();
        File.Delete(tiny.PathOf("map/puzzle/plain.pul"));
        var list = new ByteWriter();
        list.Bytes("NetDragonDatPkg"u8);
        list.Bytes(new byte[0x20 - "NetDragonDatPkg"u8.Length]);
        list.I32(0x28);
        list.I32(1);
        list.U8((byte)name.Length);
        list.Bytes(name);
        list.U16(1);
        foreach (int number in (int[])[ground.Length, 0, ground.Length, ground.Length, 0])
            list.I32(number);
        tiny.Write("data.tpi", list.ToArray());
        foreach (int cut in (int[])[0, 5])
        {
            tiny.Write("data.tpd", ground[..^cut]);
            using var client = GameClient.Open(tiny.Folder);
            var there = PaintBase.Of(MapState.From(client.ReadMap(tiny.FileOf("plain"))!), client, 256);
            Assert.Equal(cut == 0 ? OwnFiles.Hash(ground) : null, there?.Stamp.Hash);
        }
    }

    [Theory, InlineData(0, 20_000_000), InlineData(0, 0), InlineData(5, 0), InlineData(int.MaxValue, 0), InlineData(1, 2049)]
    public void A_ground_of_no_possible_size_is_no_ground(int columns, int rows)
    {
        using var tiny = new TinyClient(TinyKind.Json);
        byte[] ground = PieceGround.Create(1, 5000, "a").Write();
        BitConverter.TryWriteBytes(ground.AsSpan(264), columns);
        BitConverter.TryWriteBytes(ground.AsSpan(268), rows);
        tiny.Write("map/puzzle/plain.pul", ground);
        Assert.Null(PaintBase.Of(MapState.From(TinyClient.Map()), tiny.Open(), 128));
    }

    [Theory, InlineData(TinyKind.Json), InlineData(TinyKind.Packed), InlineData(TinyKind.Ani)]
    public void The_tiny_grounds_are_whole(TinyKind kind)
    {
        using var tiny = TinyClient.WithGrounds(kind);
        var client = tiny.Open();
        Assert.Empty(client.Problems);
        Assert.Equal([(1002u, 256), (1003u, 256), (1036u, 256), (1010u, 128), (1011u, 256)], client.Maps.Select(m => (m.Id, m.PieceSize)));
        foreach (string name in (string[])["mud", "blend"])
        {
            var scene = MapScene.Build(MapState.From(client.ReadMap(tiny.FileOf(name))!), client, name == "mud" ? 128 : 256);
            Assert.Empty(scene.Missing);
            Assert.Equal((0, 0, scene.State.Places.PixelWidth, scene.State.Places.PixelHeight),
                (scene.GroundPlace.Left, scene.GroundPlace.Top, scene.GroundPlace.Right, scene.GroundPlace.Bottom));
            Assert.Equal(name == "mud" ? 1 : 0, scene.Backgrounds.Length);
        }
        var blend = Assert.IsType<PaintedGround>(GroundFile.Read(tiny.Read("map/puzzlesave/blend.pux")));
        Assert.Equal(blend.Write(), tiny.Read("map/puzzlesave/blend.pux"));
        Assert.Equal([2, 3, 1, 3, 2, 2, 1, 2, 1], blend.Blocks.Select(b => b.Length));
        Assert.Equal(["ani/ty.ani", "ani/ty.ani", "ani/zf.ani"], blend.Textures.Select(t => t.Ani));
        Assert.Equal((20, -10), GroundFile.Read(tiny.Read("map/puzzle/sky.pul")) is PieceGround sky ? (sky.RollX, sky.RollY) : default);
        Assert.Equal(kind == TinyKind.Json, tiny.Has("ani/ty.json"));
        Assert.NotEqual(kind == TinyKind.Json, tiny.Has("ani/ty.ani"));
    }

    /// <summary>The scene must say the same as before the rule moved.</summary>
    [Theory, InlineData(20, 16, 5, 2, 256, 0, 0), InlineData(20, 15, 5, 2, 256, 0, 0), InlineData(7, 9, 1, 1, 128, 160, 96)]
    public void The_ground_lies_in_the_middle(int width, int height, int columns, int rows, int size, int left, int top)
    {
        var place = new MapGeometry(width, height).GroundPlace(columns, rows, size);
        Assert.Equal(new PixelRect(left, top, left + columns * size, top + rows * size), place);
    }
}
