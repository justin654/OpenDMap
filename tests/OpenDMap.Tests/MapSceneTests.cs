using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using SkiaSharp;

namespace OpenDMap.Tests;

/// <summary>Uses a tiny client folder made on the spot: one red ground piece of 256 pixels on a map of 4 x 4 cells.</summary>
public sealed class MapSceneTests : IDisposable
{
    private readonly TestFolder folder = new();
    private readonly GameClient client;

    public MapSceneTests()
    {
        foreach (string dir in new[] { "map/map", "map/puzzle", "ani", "data", "ini" })
            Directory.CreateDirectory(folder.In(dir));
        File.WriteAllText(folder.In("ani/test.ani"), "[Puzzle0]\r\nFrameAmount=1\r\nFrame0=data/red.tga\r\n");
        byte[] tga = new byte[18 + 256 * 256 * 4];
        (tga[2], tga[13], tga[15], tga[16], tga[17]) = (2, 1, 1, 32, 0x28); // plain colours, 256 x 256, from the top
        for (int i = 18; i < tga.Length; i += 4)
            (tga[i + 2], tga[i + 3]) = (255, 255);
        File.WriteAllBytes(folder.In("data/red.tga"), tga);
        var ground = new ByteWriter();
        ground.Bytes("PUZZLE\0\0"u8);
        ground.Bytes([.. "ani\\test.ani"u8, .. new byte[244]]);
        ground.I32(1);
        ground.I32(1);
        ground.Bytes([0, 0]);
        File.WriteAllBytes(folder.In("map/puzzle/test.pul"), ground.ToArray());
        File.WriteAllBytes(folder.In("map/map/test.dmap"), Map().Write());
        client = GameClient.Open(folder.Path);
    }

    public void Dispose()
    {
        client.Dispose();
        folder.Dispose();
    }

    private static DMapFile Map()
    {
        var file = new ByteWriter();
        file.I32(1004);
        file.I32(0);
        file.Bytes([.. "map\\puzzle\\test.pul"u8, .. new byte[241]]);
        file.I32(4);
        file.I32(4);
        for (int y = 0; y < 4; y++)
            file.Bytes(new byte[4 * 6 + 4]);
        file.I32(0); // exits
        file.I32(0); // objects
        file.I32(0); // layers
        return DMapFile.Read(file.ToArray());
    }

    private MapScene Scene(int pieceSize) => MapScene.Build(MapState.From(Map()), client, pieceSize);

    [Fact]
    public void Every_cell_is_found_at_its_own_middle()
    {
        var places = new MapGeometry(4, 4);
        for (int y = 0; y < 4; y++)
            for (int x = 0; x < 4; x++)
            {
                var (atX, atY) = places.CellMiddle(x, y);
                Assert.Equal((x, y), places.CellAt(atX, atY));
                Assert.Equal((x, y), places.CellAt(atX + 25, atY + 2));
                Assert.NotEqual((x, y), places.CellAt(atX + 25, atY + 10));
            }
    }

    [Theory, InlineData(1), InlineData(0.5), InlineData(2)]
    public void The_ground_is_drawn_in_its_place(double zoom)
    {
        using var pictures = new PictureStore(client) { Wait = true };
        var scene = Scene(256);
        Assert.Empty(scene.Missing);
        using var painter = new MapPainter(pictures);
        using var bitmap = new SKBitmap(new SKImageInfo(800, 800, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        var window = MapWindow.Around(scene.GroundPlace.MidX, scene.GroundPlace.MidY, zoom, 800, 800);
        painter.Draw(canvas, window, new(scene, scene.State.Cells, scene.State.Exits, null, [], ToolPreview.None, []),
            MapLayers.Pictures, 0);
        int half = (int)(128 * zoom);
        Assert.Equal(SKColors.Red, bitmap.GetPixel(400 - half, 400 - half));
        Assert.Equal(SKColors.Red, bitmap.GetPixel(400 + half - 1, 400 + half - 1));
        Assert.Equal(SKColors.Black, bitmap.GetPixel(400 - half - 1, 400));
        Assert.Equal(SKColors.Black, bitmap.GetPixel(400, 400 + half));
    }

    /// <summary>A broken scene file is named with what is wrong with it every time, not only the first.</summary>
    [Fact]
    public void A_broken_scene_is_counted_as_often_as_it_is_used()
    {
        Directory.CreateDirectory(folder.In("map/scene"));
        File.WriteAllBytes(folder.In("map/scene/broken.scene"), [9, 0, 0, 0]);
        client.Refresh();
        MapObject broken = new SceneObject { File = new(260, "map/scene/broken.scene") },
            gone = new SceneObject { File = new(260, "map/scene/gone.scene") };
        var map = Map();
        var scene =
            MapScene.Build(MapState.From(new(map.Head, map.Ground, 4, 4, map.Cells, [], [], [broken, gone, broken, gone, broken], [])),
            client, 256);
        Assert.Equal(["The scene map/scene/gone.scene: 2", "broken.scene: 9 parts don't fit in the 0 bytes left.: 3"],
            scene.Missing.Select(m => $"{m.Key}: {m.Value}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Without_a_list_the_piece_size_is_guessed_from_the_ground()
    {
        // one piece of 128 pixels covers all of the 128 pixels these cells are high
        Assert.Equal(128, Scene(0).PieceSize);
    }
}
