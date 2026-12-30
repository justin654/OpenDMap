using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>What painted water does beside the ground: it blocks cells and brings a background.</summary>
public class WaterCellTests : PaintToolTestBase
{
    private void OpenWater(byte[]? ground = null, Func<MapState, MapState>? change = null)
    {
        Open("mud", ground: ground, water: true);
        Take(new((change ?? (s => s))(fixture.State)));
        (tool.Source, tool.SourceName, tool.Soft) = (WaterFiles.Look, "Water", 0);
    }

    private bool IsBlocked(int x, int y) => editor.State.Cells[x, y].IsBlocked;

    private static MapState With(MapState s, int x, int y, ushort blocked)
    {
        var cells = s.Cells.Edit();
        cells[x, y] = cells[x, y] with { Blocked = blocked };
        return s with { Cells = cells.Done() };
    }

    private IEnumerable<(int X, int Y, bool IsWet)> AllCells()
    {
        for (int y = 0; y < editor.State.Cells.Height; y++)
            for (int x = 0; x < editor.State.Cells.Width; x++)
                if (fixture.Ground.Below(editor.State.Places, x, y) is var (left, top))
                    yield return (x, y, Paint?.Water is { } water && PaintFixture.Share(water, 0, left, top) >= 128);
    }

    [Fact]
    public void Just_the_cells_below_water_are_blocked_and_all_are_free_again_without_it()
    {
        OpenWater();
        var before = editor.State;
        tool.Size = 5;
        Drag(At(300, 300), At(600, 500));
        Assert.Contains(AllCells(), c => c.IsWet);
        Assert.All(AllCells(), c => Assert.Equal(c.IsWet, IsBlocked(c.X, c.Y)));
        AssertUndone("Paint Water", before);
        Drag(At(300, 300, right: true));
        Assert.Contains(AllCells(), c => c.IsWet);
        Assert.All(AllCells(), c => Assert.Equal(c.IsWet, IsBlocked(c.X, c.Y)));
        tool.Size = 40;
        Drag(At(400, 400, right: true));
        Assert.Equal(before.Cells.ToArray(), editor.State.Cells.ToArray());
        Assert.Null(editor.State.Flooded);
    }

    [Fact]
    public void Cells_that_were_blocked_or_freed_by_hand_stay_so()
    {
        OpenWater();
        var (x, y) = CellAt(At(400, 400));
        Take(new(With(fixture.State, x, y, 7)));
        (tool.Source, tool.Size) = (WaterFiles.Look, 6);
        Drag(At(400, 400));
        Assert.True(IsBlocked(x - 1, y));
        editor.Apply("Free", s => With(s, x - 1, y, 0));
        Drag(At(400, 400, right: true));
        Assert.Equal(7, editor.State.Cells[x, y].Blocked);
        Assert.False(IsBlocked(x - 1, y));
        Assert.False(IsBlocked(x + 1, y));
    }

    [Fact]
    public void Cells_blocked_by_hand_under_water_stay_blocked_without_it()
    {
        OpenWater();
        tool.Size = 6;
        Drag(At(400, 400));
        var (x, y) = CellAt(At(400, 400));
        var flooded = editor.State.Flooded;
        editor.Apply("Height", s => CellEdits.Set(s, [(x, y)], new(CellField.Height, 5)));
        Assert.Same(flooded, editor.State.Flooded);
        editor.Apply("Block", s => CellEdits.Area(s, new(x, y, x, y), new(CellField.Blocked, 1)));
        foreach (int blocked in (int[])[0, 1])
            editor.Apply("Cell", s => CellEdits.Set(s, [(x - 1, y)], new(CellField.Blocked, blocked)));
        tool.Size = 10;
        Drag(At(400, 400, right: true));
        Assert.Null(Paint?.Water);
        Assert.Equal((true, true, false), (IsBlocked(x, y), IsBlocked(x - 1, y), IsBlocked(x + 1, y)));
    }

    [Fact]
    public void Without_the_tick_nothing_is_blocked()
    {
        OpenWater();
        tool.Blocks = false;
        Drag(At(400, 400));
        Assert.Same(fixture.State.Cells, editor.State.Cells);
        Assert.Null(editor.State.Flooded);
    }

    [Theory, InlineData(16, 24), InlineData(1, 1), InlineData(3, 5)]
    public void The_cells_are_kept_as_bits(int width, int height)
    {
        var cells = CellGrid.From(width, height, [.. Enumerable.Range(0, width * height)
            .Select(i => new MapCell((ushort)(i % 3 == 0 ? 1 : 0), 0, 0))]);
        byte[] bits = WaterCells.Pack(cells);
        Assert.Equal(cells.ToArray(), WaterCells.Read(bits, width, height)!.ToArray());
        Assert.Null(WaterCells.Read([.. bits, 0], width, height));
        Assert.All(CellGrid.Empty(width, height).ToArray(), c => Assert.Equal(default, c));
    }

    private string[] Backgrounds() => [.. LayerEdits.Rows(editor.State).TakeWhile(r => r != LayerOrder.Ground)
        .SelectMany(r => editor.State.Layers[r].Items).Select(i => i.Thing).OfType<BackgroundObject>().Select(b => b.File.Value)];

    private static MapState Bare(MapState s) => s with { Layers = [] };

    [Theory, InlineData(PaintShape.Brush), InlineData(PaintShape.Area), InlineData(PaintShape.Fill)]
    public void The_first_water_brings_a_moving_background(PaintShape shape)
    {
        OpenWater(WaterFiles.Whole, Bare);
        var before = editor.State;
        tool.Shape = shape;
        Drag(At(400, 400), At(500, 400));
        Assert.Equal([WaterFiles.Sky], Backgrounds());
        Assert.Equal((30, 30), (editor.State.Layers[0].Info.MoveRateX, editor.State.Layers[0].Info.MoveRateY));
        editor.Undo();
        Assert.Same(before, editor.State);
        editor.Redo();
        editor.Apply("Delete background", Bare);
        Drag(At(700, 300));
        Assert.Empty(Backgrounds());
    }

    [Fact]
    public void It_goes_with_the_last_water()
    {
        OpenWater(WaterFiles.Whole, Bare);
        tool.Size = 3;
        Drag(At(400, 400));
        Drag(At(700, 400));
        tool.Size = 5;
        Drag(At(400, 400, right: true));
        Assert.Equal([WaterFiles.Sky], Backgrounds());
        Drag(At(700, 400, right: true));
        Assert.Empty(Backgrounds());

        OpenWater();
        Drag(At(400, 400));
        tool.Size = 9;
        Drag(At(400, 400, right: true));
        Assert.Equal(["map/puzzle/sky.pul"], Backgrounds());
    }

    [Theory, InlineData(PaintTool.LeastBlocking, true), InlineData(PaintTool.LeastBlocking - 1, false)]
    public void Weak_water_blocks_nothing(int strength, bool blocks)
    {
        OpenWater();
        tool.Strength = strength;
        Drag(At(400, 400));
        Drag(At(400, 400));
        var (x, y) = CellAt(At(400, 400));
        Assert.Equal(blocks, IsBlocked(x, y));
    }

    [Fact]
    public void A_stamp_with_water_brings_one_too()
    {
        OpenWater();
        Drag(At(700, 200));
        tool.Shape = PaintShape.Stamp;
        Drag(At(700, 150), At(700, 250));
        var pick = Assert.Single(pickedUp)!;
        OpenWater(WaterFiles.Whole, Bare);
        (tool.Shape, tool.Pick) = (PaintShape.Stamp, pick);
        Drag(At(400, 400));
        Assert.Equal([WaterFiles.Sky], Backgrounds());
    }

    [Fact]
    public void Where_it_would_be_seen_through_holes_or_there_is_one_nothing_is_added()
    {
        OpenWater();
        Drag(At(400, 400));
        Assert.Equal(["map/puzzle/sky.pul"], Backgrounds());
        OpenWater(change: Bare);
        Drag(At(700, 100));
        Assert.Empty(Backgrounds());

        // earth over the hole of the mud, which is at 2, 3
        editor.Undo();
        (tool.Source, tool.Size) = (PaintFixture.Earth, 8);
        Drag(At(320, 448));
        (tool.Source, tool.Size) = (WaterFiles.Look, 3);
        Drag(At(700, 100));
        Assert.Equal([WaterFiles.Sky], Backgrounds());
    }

    [Fact]
    public void A_new_map_gets_one_although_most_of_it_is_still_empty()
    {
        OpenWater(TinyClient.Ground("", 8, 6, _ => PieceGround.Empty), Bare);
        tool.Source = PaintFixture.Earth;
        Drag(At(400, 400));
        tool.Source = WaterFiles.Look;
        Drag(At(400, 400));
        Assert.Equal([WaterFiles.Sky], Backgrounds());
    }

    [Fact]
    public void Tiles_that_hang_over_the_ground_are_no_holes()
    {
        OpenWater(TinyClient.Ground("ani/lake.ani", 7, 5, i => (ushort)(i % 4)), Bare);
        Drag(At(400, 300));
        Assert.Equal([WaterFiles.Sky], Backgrounds());
    }
}
