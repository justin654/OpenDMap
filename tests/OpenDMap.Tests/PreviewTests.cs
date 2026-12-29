using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using SkiaSharp;

namespace OpenDMap.Tests;

public sealed class PreviewTests : LiveMap
{
    private static readonly SKColor Tree = new(0, 0x60, 0);

    [Fact]
    public void Ghosts_are_drawn_and_hidden_things_are_not()
    {
        var state = Objects(State(), TinyClient.Picture("Tree", 5, 5));
        var scene = MapScene.Build(state, client, 256);
        var maker = new FrameMaker(scene);
        Assert.Equal(Tree, At(Draw(maker.Make(state, [], ToolPreview.None), MapLayers.Standing), 5, 5, 40));
        var preview = ToolPreview.None with { Ghosts = [TinyClient.Picture("Tree", 10, 5)], Hidden = [state.Objects[0].Id] };
        var picture = Draw(maker.Make(state, [], preview), MapLayers.Standing);
        Assert.Equal(SKColors.Black, At(picture, 5, 5, 40));
        Assert.NotEqual(SKColors.Black, At(picture, 10, 5, 40));
    }

    /// <summary>Also things without a picture can be seen while they are moved.</summary>
    [Fact]
    public void Ghosts_without_a_picture_have_a_sign()
    {
        var state = Objects(State());
        var maker = new FrameMaker(MapScene.Build(state, client, 256));
        foreach (var thing in new MapThing[] { new Exit(5, 5, 1), new EffectObject { Name = new(64, "fire"), X = 640, Y = 176 },
            new SoundObject { X = 640, Y = 176 }, TinyClient.Picture("Gone", 5, 5),
            new SceneObject { File = new(260, "gone"), X = 5, Y = 5 } })
            Assert.NotEqual(SKColors.Black,
                At(Draw(maker.Make(state, [], ToolPreview.None with { Ghosts = [thing] }), MapLayers.None), 5, 5));
    }

    [Fact]
    public void Selected_things_are_framed_and_signs_ringed()
    {
        var state = State();
        var scene = MapScene.Build(state, client, 256);
        var maker = new FrameMaker(scene);
        foreach (var item in state.Exits.Concat(state.Objects))
        {
            var plain = Draw(maker.Make(state, [], ToolPreview.None), All);
            Assert.False(plain.AsSpan().SequenceEqual(Draw(maker.Make(state, [item.Id], ToolPreview.None), All)), item.ToString());
            Assert.True(plain.AsSpan().SequenceEqual(Draw(maker.Make(state, [item.Id + 1_000_000], ToolPreview.None), All)));
            // what isn't shown has no frame either
            Assert.All(Draw(maker.Make(state, [item.Id], ToolPreview.None), MapLayers.None), c => Assert.Equal(SKColors.Black, c));
        }
    }

    /// <summary>The tree's picture is 64 x 96 with 8 clear pixels on each side.</summary>
    [Fact]
    public void The_frame_leaves_out_clear_edges()
    {
        using var pictures = new PictureStore(client) { Wait = true };
        var place = new SKRectI(100, 200, 164, 296);
        Assert.Equal(place, pictures.Visible("data/tree.tga", place)); // not loaded yet
        pictures.Get("data/tree.tga", 0);
        Assert.Equal(new SKRectI(108, 208, 156, 288), pictures.Visible("data/tree.tga", place));
    }

    [Fact]
    public void Cells_areas_and_boxes_are_shown()
    {
        var state = State();
        var maker = new FrameMaker(MapScene.Build(state, client, 256));
        SKColor[] With(ToolPreview preview) => Draw(maker.Make(state, [], preview), MapLayers.None);
        var cells = With(ToolPreview.None with { Cells = [(4, 4), (5, 4), (4, 5), (9, 9)] });
        foreach (var (x, y) in new[] { (4, 4), (5, 4), (4, 5), (9, 9) })
            Assert.NotEqual(SKColors.Black, At(cells, x, y));
        Assert.Equal(SKColors.Black, At(cells, 5, 5));
        var area = With(ToolPreview.None with { Area = new(2, 3, 6, 4) });
        Assert.NotEqual(SKColors.Black, At(area, 6, 4));
        Assert.Equal(SKColors.Black, At(area, 6, 5));
        var box = With(ToolPreview.None with { Box = (100, 50, 300, 200) });
        Assert.Equal(SKColors.White, AtPixel(box, 100, 100));
        Assert.Equal(SKColors.Black, AtPixel(box, 200, 100));
    }

    /// <summary>Only the editor needs to see it; a saved picture or the small map stays as the game shows it.</summary>
    [Fact]
    public void A_missing_picture_has_a_sign_only_together_with_the_edge()
    {
        var scene = MapScene.Build(Objects(State(), TinyClient.Picture("Gone", 5, 5)), client, 256);
        Assert.Equal("Gone", Assert.Single(scene.Markers).Text);
        Assert.Equal(SKColors.Black, At(Draw(Still(scene), MapLayers.Standing), 5, 5));
        Assert.NotEqual(SKColors.Black, At(Draw(Still(scene), MapLayers.Standing | MapLayers.Edge), 5, 5));
        Assert.Equal(SKColors.Black, At(Draw(Still(scene), MapLayers.Lying | MapLayers.Edge), 5, 5));
    }
}
