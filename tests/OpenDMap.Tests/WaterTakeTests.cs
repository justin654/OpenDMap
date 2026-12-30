using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>The water that is in the ground of a map becomes painted water.</summary>
public class WaterTakeTests : PaintToolTestBase
{
    private GroundPaint Take(GroundPaint? paint) => WaterEdits.Take(paint ?? fixture.None, fixture.Pixels, WaterFiles.Look,
        TestContext.Current.CancellationToken);

    private void OpenLake()
    {
        Open("mud", ground: WaterFiles.Lake, water: true);
        (tool.Soft, tool.Size) = (0, 3);
    }

    [Fact]
    public void Only_the_clear_part_is_taken_and_only_once()
    {
        OpenLake();
        var taken = Take(null);
        Assert.Equal(255, PaintFixture.Share(taken.Water!, 0, 800, 384));
        Assert.Equal(0, PaintFixture.Share(taken.Water!, 0, 200, 384));
        Assert.Same(taken, Take(taken));
        Open("mud", ground: WaterFiles.Whole, water: true);
        Assert.Same(fixture.None, Take(fixture.None));
    }

    [Fact]
    public void Painted_water_keeps_its_look_beside_what_is_taken()
    {
        OpenLake();
        (tool.Source, tool.Soft) = (WaterEdits.Flat, 100);
        Drag(At(800, 384));
        var taken = Take(Paint);
        Assert.Equal([WaterEdits.Flat, WaterFiles.Look], WaterEdits.LooksOn(taken));
        Assert.Equal(WaterEdits.Flat, WaterEdits.LookAt(taken, 800, 384));
        Assert.Equal(WaterFiles.Look, WaterEdits.LookAt(taken, 800, 100));
        byte[] all = new byte[PaintPlane.Count];
        WaterEdits.Total(taken.Water!.Tile(3, 1), all);
        Assert.All(all.Where((_, i) => i % PaintPlane.Size < 240), one => Assert.Equal(255, one)); // the ground ends on the right
        Assert.Same(taken, Take(taken));
    }

    [Fact]
    public void Painted_land_stays()
    {
        OpenLake();
        Drag(At(800, 384));
        var taken = Take(Paint);
        Assert.Equal(0, PaintFixture.Share(taken.Water!, 0, 800, 384));
        Assert.Equal(255, PaintFixture.Share(taken.Water!, 0, 800, 100));
        Assert.Equal((255, 0), (PaintFixture.Share(taken, 0, 800, 384), PaintFixture.Share(taken, 0, 800, 100)));
    }

    [Fact]
    public void What_was_taken_can_be_erased_and_brought_back()
    {
        OpenLake();
        editor.Apply("Take", s => PaintEdits.SetPaint(s, Take(null)));
        Assert.Equal(WaterFiles.Pixel, fixture.At(Paint, 800, 384));
        Water();
        Drag(At(800, 384, right: true));
        Assert.Equal(0, fixture.At(Paint, 800, 384)[3]);
        Assert.Equal(WaterFiles.Pixel, fixture.At(Paint, 800, 100));
        (tool.Source, tool.SourceName) = (null, "Original");
        Drag(At(800, 384));
        Assert.Equal(WaterFiles.Pixel, fixture.At(Paint, 800, 384));
    }

    [Fact]
    public void Below_water_painted_on_land_beside_it_no_hole_is_left()
    {
        Open("mud", ground: WaterFiles.WithShore, water: true);
        (tool.Soft, tool.Size) = (0, 2);
        Water();
        Drag(At(530, 384));
        editor.Apply("Take", s => PaintEdits.SetPaint(s, Take(Paint)));
        tool.Size = 6;
        Drag(At(560, 384, right: true));
        Assert.Equal((255, 0), (fixture.At(Paint, 530, 384)[3], fixture.At(Paint, 620, 384)[3]));
    }

    [Theory, InlineData(PaintShape.Brush), InlineData(PaintShape.Area), InlineData(PaintShape.Fill)]
    public void Erasing_where_nothing_is_painted_says_why(PaintShape shape)
    {
        OpenLake();
        Water();
        tool.Shape = shape;
        tool.Work += (_, work) => refused.Add(
            Assert.Throws<InvalidOperationException>(() => work(editor.State, TestContext.Current.CancellationToken)).Message);
        Drag(At(800, 384, right: true));
        Drag(At(200, 384, right: true));
        Assert.Equal(["Take map's water first", "No painted water here"], refused);
        Assert.Null(editor.UndoName);
    }

    private void Water() => (tool.Source, tool.SourceName, tool.Blocks) = (WaterFiles.Look, "Water", false);

    [Fact]
    public void A_shore_is_split_where_its_water_begins()
    {
        Open("mud", ground: WaterFiles.WithShore, water: true);
        int[] places = [500, 540, 600, 700]; // the last piece of land, both halves of the shore, water
        Assert.Equal([255, 255, 0, 0], Alphas(fixture.Pixels.Part(wet: false)));
        Assert.Equal([0, 0, 204, 204], Alphas(fixture.Pixels.Part(wet: true)));
        Assert.Equal([255, 255, 204, 204], Alphas(fixture.Pixels));
        Assert.True(fixture.Pixels.Part(wet: false).HasShore(2, 1));
        Assert.False(fixture.Pixels.Part(wet: false).HasShore(3, 1) || fixture.Pixels.HasShore(2, 1));

        int[] Alphas(GroundPixels of)
        {
            byte[] tile = new byte[PaintPlane.Count * 4];
            return [.. places.Select(x =>
            {
                of.Tile(null, x / 256, 1, tile);
                return (int)tile[GroundPixels.AlphaAt(x, 384)];
            })];
        }
    }

    [Fact]
    public void Hidden_water_is_not_picked_up_with_alt()
    {
        OpenLake();
        (tool.Source, tool.SourceName) = (WaterFiles.Look with { Tint = 0xFF123456 }, "Water");
        Drag(At(200, 384));
        tool.SeesWater = false;
        Drag(At(200, 384, alt: true));
        Drag(At(800, 384, alt: true));
        tool.SeesWater = true;
        Drag(At(200, 384, alt: true));
        Drag(At(800, 384, alt: true));
        Assert.Equal([false, false, true, true], picked.Select(p => p is { Kind: PaintKind.Water }));
    }

    [Fact]
    public void Water_behind_a_hole_is_picked_up_with_alt()
    {
        Open("mud", ground: WaterFiles.Holes, water: true);
        var s = LayerEdits.Add(editor.State with { Layers = [] }, WaterFiles.Waves);
        Assert.Null(WaterBehind.Of(s, fixture.Pixels, 128)); // it goes along slower than the ground
        s = LayerEdits.SetSpeed(s, 0, 100, 100);
        tool.Behind = WaterBehind.Of(s, fixture.Pixels, 128);
        var look = new PaintSource(PaintKind.Water, ["data/map/puzzle/wave/wave000.tga"], Tint: 0xFF1040D0);
        Assert.Equal(look, tool.Behind!.Look);
        Drag(At(800, 384, alt: true));
        Drag(At(200, 384, alt: true));
        Assert.Equal(look, picked[0]);
        Assert.NotEqual(PaintKind.Water, picked[1]?.Kind);

        s = LayerEdits.SetSpeed(LayerEdits.Add(s, WaterFiles.Film), 1, 100, 100);
        Assert.Equal(0xFF871F67, WaterBehind.Of(s, fixture.Pixels, 128)!.Look.Tint);
    }

    [Fact]
    public void Very_clear_water_is_no_hole()
    {
        Open("mud", ground: WaterFiles.Whole, water: true);
        (tool.Source, tool.SourceName, tool.Blocks) = (WaterFiles.Look with { Tint = 0x100098A0 }, "Water", false);
        int before = Holes();
        Drag(At(300, 384), At(500, 384));
        Assert.NotNull(Paint!.Water);
        Assert.Equal(before, Holes());

        int Holes()
        {
            CellEdits.BlockHoles(editor.State, fixture.Pixels, null, TestContext.Current.CancellationToken, out int count);
            return count;
        }
    }
}
