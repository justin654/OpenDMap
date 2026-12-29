using System.Collections.Immutable;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using SkiaSharp;

namespace OpenDMap.Tests;

public sealed class OverlayTests : LiveMap
{
    /// <summary>The house's cells are at 40, the map's at 0.</summary>
    [Fact]
    public void A_scene_above_the_map_has_colours_of_its_own_and_they_dont_jump()
    {
        var state = State();
        var scene = MapScene.Build(state, client, 256);
        using var pictures = new PictureStore(client) { Wait = true };
        using var painter = new MapPainter(pictures);
        var before = Draw(painter, Still(scene), MapLayers.Heights);
        SKColor low = At(before, 1, 1), high = At(before, 12, 9);
        Assert.True(low.Blue > low.Red && high.Red > high.Blue, $"{low} {high}");
        // within the range, even up to the next step of 16, nothing else changes its colour
        state = SetCell(state, 7, 2, new(0, 0, 47));
        var after = Draw(painter, Still(scene, state), MapLayers.Heights);
        Assert.Equal((low, high), (At(after, 1, 1), At(after, 12, 9)));
        Assert.NotEqual(low, At(after, 7, 2));
        // beyond it the range widens, and stays so
        var wide = Draw(painter, Still(scene, SetCell(state, 7, 2, new(0, 0, 400))), MapLayers.Heights);
        Assert.NotEqual(high, At(wide, 12, 9));
        Assert.Equal(At(wide, 12, 9), At(Draw(painter, Still(scene, state), MapLayers.Heights), 12, 9));
    }

    [Fact]
    public void A_flat_map_has_no_height_colours() =>
        Assert.All(Draw(Still(MapScene.Build(Objects(State()), client, 256)), MapLayers.Heights), c => Assert.Equal(SKColors.Black, c));

    [Fact]
    public void Heights_that_no_real_file_has_do_no_harm()
    {
        tiny.Write("map/scene/wild.scene", TinyClient.Scene("ani/test.ani", "House", 3, 2, new(int.MinValue, int.MinValue, int.MaxValue)));
        client.Refresh();
        var scene =
            MapScene.Build(Objects(State(), new SceneObject { File = new(260, "map/scene/wild.scene"), X = 5, Y = 5 }), client, 256);
        Assert.NotEqual(SKColors.Black, At(Draw(Still(scene), MapLayers.Heights), 5, 5));
        Assert.NotEqual(SKColors.Black, At(Draw(Still(scene), MapLayers.GroundTypes), 5, 5));
    }

    /// <summary>Cells on both sides of the borders between images and between chunks, and at the far corner of an uneven map.</summary>
    [Fact]
    public void Each_cell_is_drawn_in_its_place_on_a_large_map()
    {
        var map = MapState.From(TinyClient.Map(1004, 600, 530));
        (int X, int Y)[] blocked = [(0, 0), (63, 64), (255, 255), (256, 255), (255, 256), (256, 256), (512, 511), (599, 529)];
        foreach (var (x, y) in blocked)
            map = SetCell(map, x, y, new(1, 3, 0));
        var scene = MapScene.Build(map, client, 256);
        using var pictures = new PictureStore(client) { Wait = true };
        using var painter = new MapPainter(pictures);
        foreach (var kind in new[] { MapLayers.Blocked, MapLayers.GroundTypes })
            foreach (var (x, y) in blocked)
            {
                var (atX, atY) = map.Places.CellMiddle(x, y);
                var picture = Draw(painter, Still(scene), kind, MapWindow.Around(atX, atY, 1, 200, 100));
                Assert.NotEqual(SKColors.Black, picture[50 * 200 + 100]);
                Assert.Equal(1024,
                    picture.Count(c => c != SKColors.Black) / (blocked.Count(b => Math.Abs(b.X - x) <= 1 && Math.Abs(b.Y - y) <= 1)), 32.0);
            }
    }

    [Fact]
    public void A_whole_large_map_is_drawn_in_parts()
    {
        var map = MapState.From(TinyClient.Map(1004, 1600, 1600)); // 49 images
        map = SetCell(map, 1599, 1599, new(1, 0, 0));
        var scene = MapScene.Build(map, client, 256);
        using var pictures = new PictureStore(client);
        using var painter = new MapPainter(pictures);
        using var surface = SKSurface.Create(new SKImageInfo(1024, 512, SKColorType.Bgra8888, SKAlphaType.Premul));
        var window = new MapWindow(0, 0, 0.01, 1024, 512);
        Assert.True(painter.Draw(surface.Canvas, window, Still(scene), MapLayers.Blocked, 0));
        Assert.False(painter.Draw(surface.Canvas, window, Still(scene), MapLayers.Blocked, 0));
        // one stroke of the brush needs no second picture
        Assert.False(painter.Draw(surface.Canvas, window, Still(scene, SetCell(map, 5, 5, new(1, 0, 0))), MapLayers.Blocked, 0));
        // where all are old, the old ones stay until it's their turn
        var raised = SetCell(map, 5, 5, new(0, 0, 90));
        Assert.True(painter.Draw(surface.Canvas, window, Still(scene, raised), MapLayers.Heights, 0));
        Assert.False(painter.Draw(surface.Canvas, window, Still(scene, raised), MapLayers.Heights, 0));
        Assert.True(painter.Draw(surface.Canvas, window, Still(scene, SetCell(map, 5, 5, new(0, 0, 900))), MapLayers.Heights, 0));
        using var image = surface.Snapshot();
        using var bitmap = SKBitmap.FromImage(image);
        Assert.NotEqual(SKColors.Black, bitmap.GetPixel(512, 500));
    }

    [Fact]
    public void A_new_empty_map_is_not_all_black()
    {
        var ground = PieceGround.Create(5, 2, "ani/test.ani");
        var map = new DMapFile(DMapFile.NewHead(1004), new(260, "map/puzzle/new.pul"), 20, 16, [.. new MapCell[320]], [], [], [], []);
        var files = new LayeredFiles(client, ImmutableDictionary<string, byte[]>.Empty.Add("map/puzzle/new.pul", ground.Write()));
        var scene = MapScene.Build(MapState.From(map), files, 256);
        Assert.Empty(scene.Missing);
        Assert.All(Draw(Still(scene), MapLayers.Pictures), c => Assert.Equal(SKColors.Black, c));
        var seen = Draw(Still(scene), MapLayers.Pictures | MapLayers.Edge);
        Assert.NotEqual(SKColors.Black, AtPixel(seen, 640 + 100, 50)); // on the line down to the right
        Assert.NotEqual(SKColors.Black, AtPixel(seen, 640 - 100, 50));
        Assert.Equal(SKColors.Black, AtPixel(seen, 640, 100));
    }
}
