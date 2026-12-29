using OpenDMap.Editing;

namespace OpenDMap.Tests;

public class DrawOrderTests
{
    private static readonly PixelRect Same = new(0, 0, 100, 100);
    private static Footprint Cell(int x, int y) => new(x, y, x, y);
    private static int[] Sort(bool lying, params Footprint[] feet) => DrawOrder.Sort([.. feet.Select(_ => Same)], feet, lying);

    [Fact]
    public void Nearer_things_are_drawn_later()
    {
        Assert.Equal([1, 2, 0], Sort(false, Cell(9, 9), Cell(1, 1), Cell(5, 5)));
        Assert.Equal([1, 0], Sort(false, Cell(9, 1), Cell(1, 1)));
        Assert.Equal([1, 0], Sort(false, Cell(1, 9), Cell(1, 1)));
    }

    [Fact]
    public void On_the_same_cell_the_first_in_the_file_is_on_top() =>
        Assert.Equal([2, 1, 0], Sort(false, Cell(3, 3), Cell(3, 3), Cell(3, 3)));

    [Fact]
    public void Where_the_axes_disagree_lying_and_standing_pictures_differ()
    {
        Footprint wide = Cell(2, 9), deep = Cell(5, 1);
        Assert.Equal([1, 0], Sort(false, wide, deep)); // the nearer corner: 11 over 6
        Assert.Equal([0, 1], Sort(true, wide, deep)); // the column: 5 over 2
    }

    [Fact]
    public void A_long_wall_goes_behind_what_stands_before_it() => Assert.Equal([0, 1], Sort(false, new(0, 5, 20, 5), Cell(3, 6)));

    [Fact]
    public void A_circle_still_draws_everything_once()
    {
        // each lies behind the next, and the last behind the first
        PixelRect[] pictures = [new(0, 0, 60, 60), new(50, 0, 110, 60), new(0, 50, 110, 110)];
        Footprint[] feet = [new(0, 10, 9, 19), new(10, 0, 30, 9), new(0, 0, 40, 12)];
        Assert.Equal([0, 1, 2], DrawOrder.Sort(pictures, feet, false).Order());
        Assert.Equal([0, 1, 2], DrawOrder.Sort(pictures, feet, true).Order());
    }

    [Fact]
    public void The_file_order_fits_when_it_goes_from_back_to_front()
    {
        Footprint[] feet = [.. Enumerable.Range(0, 20).Select(i => Cell(i, i))];
        PixelRect[] pictures = [.. feet.Select(_ => Same)];
        Assert.Equal((1, 190), DrawOrder.FileOrderFit(pictures, feet));
        Assert.Equal((0, 190), DrawOrder.FileOrderFit(pictures, [.. feet.Reverse()]));
        Assert.Equal((1, 0), DrawOrder.FileOrderFit([], []));
    }

    [Fact]
    public void Pairs_across_large_squares_are_found()
    {
        PixelRect[] pictures = [new(-700, -700, 900, 900), new(500, 500, 1600, 1600)];
        Assert.Equal([1, 0], DrawOrder.Sort(pictures, [Cell(9, 9), Cell(1, 1)], false));
    }
}
