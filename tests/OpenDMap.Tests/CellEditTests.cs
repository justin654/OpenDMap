using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

public class CellEditTests
{
    private static MapState State(int width, int height, Func<int, int, MapCell> cell) =>
        MapState.From(TinyClient.Map(1004, width, height))
            with { Cells = CellGrid.From(width, height, [.. Enumerable.Range(0, width * height).Select(i => cell(i % width, i / width))]) };

    [Theory]
    [InlineData(CellField.Blocked, 1, false, 1, 7, 100)]
    [InlineData(CellField.Blocked, 0, false, 0, 7, 100)]
    [InlineData(CellField.Blocked, 70000, false, 65535, 7, 100)]
    [InlineData(CellField.Height, 40, false, 0, 7, 40)]
    [InlineData(CellField.Height, 5, true, 0, 7, 105)]
    [InlineData(CellField.Height, -40000, false, 0, 7, -32768)]
    [InlineData(CellField.Height, int.MaxValue, true, 0, 7, 32767)]
    [InlineData(CellField.Height, int.MinValue, true, 0, 7, -32768)]
    [InlineData(CellField.GroundType, 9, false, 0, 9, 100)]
    [InlineData(CellField.GroundType, -1, false, 0, 0, 100)]
    [InlineData(CellField.GroundType, 70000, false, 0, 65535, 100)]
    public void A_cell_gets_the_value_in_this_field_only(CellField field, int value, bool add, int blocked, int type, int height)
    {
        var s = State(5, 4, (_, _) => new(0, 7, 100));
        var expected = new MapCell((ushort)blocked, (ushort)type, (short)height);
        var change = new CellChange(field, value, add);
        foreach (var next in (MapState[])[CellEdits.Set(s, [(2, 1)], change), CellEdits.Area(s, new(2, 1, 2, 1), change)])
        {
            Assert.Equal(expected, next.Cells[2, 1]);
            Assert.All(Enumerable.Range(0, 20).Where(i => i != 7), i => Assert.Equal(new(0, 7, 100), next.Cells[i % 5, i / 5]));
        }
        Assert.All(CellEdits.Fill(s, 2, 1, change).Cells.ToArray(), c => Assert.Equal(expected, c));
    }

    [Fact]
    public void Blocking_and_freeing_toggle_bit_1_while_preserving_surface_flag_bit_4()
    {
        var s = State(4, 1, (x, _) => new((ushort)(x switch { 0 => 0, 1 => 1, 2 => 4, _ => 5 }), 0, 0));
        Assert.Equal([false, true, false, true], s.Cells.ToArray().Select(c => c.IsBlocked));
        Assert.Equal([false, false, true, true], s.Cells.ToArray().Select(c => c.HasSurfaceFlag));

        var allBlocked = CellEdits.Area(s, new(0, 0, 3, 0), new(CellField.Blocked, 1));
        Assert.Equal([1, 1, 5, 5], allBlocked.Cells.ToArray().Select(c => (int)c.Blocked));

        var allFreed = CellEdits.Area(allBlocked, new(0, 0, 3, 0), new(CellField.Blocked, 0));
        Assert.Equal([0, 0, 4, 4], allFreed.Cells.ToArray().Select(c => (int)c.Blocked));

        var flagged = CellEdits.Set(allFreed, [(0, 0)], new(CellField.SurfaceFlag, 1));
        var unflagged = CellEdits.Set(flagged, [(2, 0)], new(CellField.SurfaceFlag, 0));
        Assert.Equal([4, 0, 0, 4], unflagged.Cells.ToArray().Select(c => (int)c.Blocked));
    }

    [Fact]
    public void Cells_outside_the_map_are_skipped()
    {
        var s = State(5, 4, (_, _) => default);
        var raise = new CellChange(CellField.Height, 1);
        Assert.Equal(1, CellEdits.Set(s, [(-1, 0), (5, 0), (0, 4), (0, -1), (4, 3)], raise).Cells.ToArray().Sum(c => c.Height));
        Assert.Equal(6, CellEdits.Area(s, new(3, 1, 99, 99), raise).Cells.ToArray().Sum(c => c.Height));
        Assert.Equal(20, CellEdits.Area(s, new(int.MinValue, int.MinValue, int.MaxValue, int.MaxValue), raise).Cells.ToArray()
            .Sum(c => c.Height));
        Assert.Same(s, CellEdits.Area(s, new(5, 0, 9, 3), raise));
        Assert.Same(s, CellEdits.Area(s, new(-9, -9, -1, -1), raise));
        Assert.Same(s, CellEdits.Area(s, new(3, 3, 1, 1), raise));
        Assert.Same(s, CellEdits.Set(s, [(-1, 0), (5, 0)], raise));
        foreach (var (x, y) in ((int, int)[])[(-1, 0), (0, -1), (5, 0), (0, 4)])
            Assert.Same(s, CellEdits.Fill(s, x, y, raise));
    }

    [Fact]
    public void Without_a_change_the_state_stays()
    {
        var s = State(70, 70, (_, _) => new(1, 2, 3));
        foreach (var change in (CellChange[])[new(CellField.Blocked, 1), new(CellField.GroundType, 2), new(CellField.Height, 3),
            new(CellField.Height, 0, Add: true)])
        {
            Assert.Same(s, CellEdits.Set(s, [(1, 1), (69, 69)], change));
            Assert.Same(s, CellEdits.Area(s, new(0, 0, 69, 69), change));
            Assert.Same(s, CellEdits.Fill(s, 5, 5, change));
        }
        Assert.Same(s, CellEdits.Set(s, [], new(CellField.Height, 9)));
    }

    [Fact]
    public void A_cell_named_twice_is_raised_once()
    {
        var s = State(3, 3, (_, _) => new(0, 0, 10));
        Assert.Equal(15, CellEdits.Set(s, [(1, 1), (0, 0), (1, 1)], new(CellField.Height, 5, Add: true)).Cells[1, 1].Height);
    }

    [Fact]
    public void Fill_stops_at_other_values_and_does_not_slip_through_corners()
    {
        string[] map = ["...#..", ".##...", "#...#.", "...##."];
        var s = State(6, 4, (x, y) => new((ushort)(map[y][x] == '#' ? 1 : 0), 0, 0));
        var filled = CellEdits.Fill(s, 1, 0, new(CellField.Blocked, 1)).Cells;
        Assert.Equal(["####..", "###...", "#...#.", "...##."], Enumerable.Range(0, 4)
            .Select(y => string.Concat(Enumerable.Range(0, 6).Select(x => filled[x, y].IsBlocked ? '#' : '.'))));
    }

    [Fact]
    public void Fill_groups_cells_by_walkability_bit_1_preserving_bit_4()
    {
        var s = State(5, 1, (x, _) => new((ushort)(x switch { 0 => 1, 1 => 5, 2 => 3, 3 => 4, _ => 0 }), 0, 0));
        Assert.Equal([0, 4, 2, 4, 0], CellEdits.Fill(s, 1, 0, new(CellField.Blocked, 0)).Cells.ToArray().Select(c => (int)c.Blocked));
        Assert.Equal([1, 5, 3, 5, 1], CellEdits.Fill(s, 4, 0, new(CellField.Blocked, 1)).Cells.ToArray().Select(c => (int)c.Blocked));
    }

    /// <summary>
    /// Against the simplest way to do it, on maps full of holes and dead ends that reach over several squares of the grid.
    /// </summary>
    [Fact]
    public void Fill_reaches_the_same_cells_as_going_one_by_one()
    {
        var random = new Random(7);
        for (int round = 0; round < 40; round++)
        {
            int width = random.Next(1, 150), height = random.Next(1, 90), walls = random.Next(10, 50);
            var s = State(width, height, (_, _) => new(0, (ushort)(random.Next(100) < walls ? 1 : 0), (short)random.Next(3)));
            int startX = random.Next(width), startY = random.Next(height);
            var expected = new HashSet<(int, int)> { (startX, startY) };
            var open = new Queue<(int X, int Y)>(expected);
            while (open.TryDequeue(out var at))
                foreach (var next in ((int X, int Y)[])[(at.X + 1, at.Y), (at.X - 1, at.Y), (at.X, at.Y + 1), (at.X, at.Y - 1)])
                    if (s.Places.Contains(next.X, next.Y) && s.Cells[next.X, next.Y].GroundType == s.Cells[startX, startY].GroundType
                        && expected.Add(next))
                        open.Enqueue(next);
            var filled = CellEdits.Fill(s, startX, startY, new(CellField.GroundType, 9)).Cells;
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    Assert.Equal(expected.Contains((x, y)) ? s.Cells[x, y] with { GroundType = 9 } : s.Cells[x, y], filled[x, y]);
        }
    }

    [Fact]
    public void A_fill_that_raises_raises_each_cell_once()
    {
        var s = State(80, 70, (x, _) => new(0, 0, (short)(x == 40 ? 5 : 0)));
        var filled = CellEdits.Fill(s, 3, 3, new(CellField.Height, 5, Add: true)).Cells; // becomes what the border is
        Assert.All(Enumerable.Range(0, 80 * 70), i => Assert.Equal(i % 80 <= 40 ? 5 : 0, filled[i % 80, i / 80].Height));
    }
}
