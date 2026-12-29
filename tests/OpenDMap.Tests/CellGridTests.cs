using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

public class CellGridTests
{
    private static MapCell[] Cells(int width, int height) =>
        [.. Enumerable.Range(0, width * height).Select(i => new MapCell((ushort)(i % 3), (ushort)(i % 7), (short)(i % 1000 - 500)))];

    [Theory, InlineData(1, 1), InlineData(64, 64), InlineData(65, 64), InlineData(63, 130), InlineData(200, 7)]
    public void Cells_of_any_size_come_back(int width, int height)
    {
        var cells = Cells(width, height);
        var grid = CellGrid.From(width, height, cells);
        Assert.Equal(cells, grid.ToArray());
        Assert.Equal(((width + 63) / 64, (height + 63) / 64), (grid.ChunkColumns, grid.ChunkRows));
        Assert.Equal(cells[^1], grid[width - 1, height - 1]);
        Assert.Equal(grid[width - 1, height - 1],
            grid.Chunk(grid.ChunkColumns - 1, grid.ChunkRows - 1).Cells[(height - 1) % 64 * 64 + (width - 1) % 64]);
        Assert.Throws<ArgumentOutOfRangeException>(() => grid[width, 0]);
        Assert.Throws<ArgumentOutOfRangeException>(() => grid[0, -1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => grid.Chunk(grid.ChunkColumns, 0));
        Assert.Throws<ArgumentException>(() => CellGrid.From(width, height + 1, cells));
    }

    [Fact]
    public void Only_touched_squares_are_new()
    {
        var old = CellGrid.From(200, 200, Cells(200, 200));
        var writer = old.Edit();
        writer[70, 10] = new(9, 9, 9);
        Assert.Equal(new MapCell(9, 9, 9), writer[70, 10]);
        Assert.Equal(old[71, 10], writer[71, 10]);
        var grid = writer.Done();
        Assert.Equal(1, old.ChangedChunks(grid));
        Assert.NotSame(old.Chunk(1, 0), grid.Chunk(1, 0));
        Assert.Same(old.Chunk(0, 0), grid.Chunk(0, 0));
        Assert.NotEqual(9, old[70, 10].Blocked);
    }

    [Fact]
    public void Without_a_real_change_the_grid_stays()
    {
        var old = CellGrid.From(100, 100, Cells(100, 100));
        var writer = old.Edit();
        Assert.Same(old, writer.Done());
        writer[5, 5] = old[5, 5];
        Assert.Same(old, writer.Done());
        writer[5, 5] = new(9, 9, 9);
        writer[5, 5] = old[5, 5]; // there and back
        Assert.Same(old, writer.Done());
    }

    [Fact]
    public void A_writer_that_goes_on_leaves_the_grid_it_gave_alone()
    {
        var writer = CellGrid.From(10, 10, new MapCell[100]).Edit();
        writer[1, 1] = new(1, 0, 0);
        var first = writer.Done();
        writer[1, 1] = new(2, 0, 0);
        var second = writer.Done();
        Assert.Equal((1, 2), (first[1, 1].Blocked, second[1, 1].Blocked));
    }

    [Fact]
    public void Heights_beyond_the_edge_do_not_count()
    {
        var cells = new MapCell[70 * 3];
        Array.Fill(cells, new(0, 0, 50));
        cells[69] = new(0, 0, 80);
        var grid = CellGrid.From(70, 3, cells);
        Assert.Equal((50, 50), (grid.Chunk(0, 0).Low, grid.Chunk(0, 0).High));
        Assert.Equal((50, 80), (grid.Chunk(1, 0).Low, grid.Chunk(1, 0).High));
    }
}
