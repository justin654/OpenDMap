using OpenDMap.App;

namespace OpenDMap.Tests;

public sealed class TileLinesTests
{
    /// <summary>Three beside each other: 5 without a head, 4 in "b", and 3 rows in "c", one below the other.</summary>
    private static readonly TileLines lines = new([new("", 5), new("a", 0), new("b", 4), new("c", 3, AsRows: true)], 300, new(88, 90));

    [Fact]
    public void Each_part_begins_below_its_head()
    {
        Assert.Equal([("b", 196.0), ("c", 416.0)], lines.Heads);
        Assert.Equal((12, 512), (lines.Count, lines.Height));
        Assert.Equal(new(192, 0, 88, 90), lines.PlaceOf(2));
        Assert.Equal(new(0, 98, 88, 90), lines.PlaceOf(3));
        Assert.Equal(new(0, 220, 88, 90), lines.PlaceOf(5));
        Assert.Equal(new(0, 464, 210, 24), lines.PlaceOf(10));
        Assert.Equal([0, 98, 196, 318, 416, 464, 488], lines.Stops);
        Assert.Equal((98, 196, 488), (lines.TopOf(4), lines.TopOf(6), lines.TopOf(11)));
    }

    [Theory]
    [InlineData(0, 90, 0, 3)]
    [InlineData(0, 200, 0, 5)] // only the head of the next part
    [InlineData(99, 230, 3, 8)]
    [InlineData(400, 470, 8, 11)]
    [InlineData(200, 210, 5, 5)] // a head alone
    [InlineData(600, 700, 0, 0)]
    public void Only_what_is_in_view(double top, double bottom, int first, int end)
    {
        var (from, to) = lines.Between(top, bottom);
        Assert.Equal(end - first, to - from);
        if (end > first)
            Assert.Equal((first, end), (from, to));
    }

    [Fact]
    public void Up_and_down_go_through_all_parts()
    {
        List<int> down = [1], up = [11];
        while (lines.Next(down[^1], down: true) is var next && next != down[^1])
            down.Add(next);
        while (lines.Next(up[^1], down: false) is var next && next != up[^1])
            up.Add(next);
        Assert.Equal([1, 4, 6, 8, 9, 10, 11], down);
        Assert.Equal([11, 10, 9, 8, 5, 3, 0], up);
    }

    [Fact]
    public void A_width_for_less_than_one_is_enough()
    {
        var narrow = new TileLines([new("", 2), new("rows", 1, AsRows: true)], 60, new(88, 90));
        Assert.Equal((60, 60), (narrow.PlaceOf(1).Width, narrow.PlaceOf(2).Width));
        Assert.Equal(98, narrow.PlaceOf(1).Y);
        Assert.Equal((0, 0.0), (new TileLines([], 60, new(88, 90)).Count, new TileLines([], 60, new(88, 90)).Height));
    }
}
