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
    public void Painted_land_stays()
    {
        OpenLake();
        Drag(At(800, 384));
        var taken = Take(Paint);
        Assert.Equal(0, PaintFixture.Share(taken.Water!, 0, 800, 384));
        Assert.Equal(255, PaintFixture.Share(taken.Water!, 0, 800, 100));
        AssertSame(Paint, taken with { Water = null });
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
