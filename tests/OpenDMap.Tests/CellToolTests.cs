using OpenDMap.Editing;

namespace OpenDMap.Tests;

public class CellToolTests : ToolTestBase
{
    private static (int X, int Y)[] Blocked(MapEditor editor) =>
        [.. Enumerable.Range(0, 20 * 16).Select(i => (i % 20, i / 20)).Where(c => editor.State.Cells[c.Item1, c.Item2].IsBlocked)];

    [Fact]
    public void A_fast_stroke_has_no_gaps_and_is_one_step()
    {
        var editor = Editor();
        var start = editor.State;
        var tool = new CellTool(editor);
        Drag(tool, At(2, 2), At(15, 7), At(15, 14), At(3, 14));
        var blocked = Blocked(editor);
        foreach (var corner in ((int, int)[])[(2, 2), (15, 7), (15, 14), (3, 14)])
            Assert.Contains(corner, blocked);
        Assert.Equal(1 + 13 + 5 + 7 + 12, blocked.Length);
        // every cell touches another with a side
        Assert.All(blocked, c => Assert.Contains(blocked, o => Math.Abs(o.X - c.X) + Math.Abs(o.Y - c.Y) == 1));
        Assert.False(editor.Busy);
        Assert.Equal("Block cells", editor.UndoName);
        Assert.Equal(1, Steps(editor));
        Assert.Same(start, editor.State);
    }

    [Theory, InlineData(5, -5), InlineData(-5, 5), InlineData(4, 4), InlineData(-4, -4), InlineData(7, 2),
        InlineData(-1, 6), InlineData(0, 0)]
    public void A_line_goes_right_there_in_every_direction(int right, int down)
    {
        var editor = Editor();
        Drag(new CellTool(editor), At(8, 8), At(8 + right, 8 + down));
        var blocked = Blocked(editor);
        Assert.Equal(1 + Math.Abs(right) + Math.Abs(down), blocked.Length);
        Assert.Contains((8, 8), blocked);
        Assert.Contains((8 + right, 8 + down), blocked);
        // never further than a cell from the straight line
        Assert.All(blocked, c => Assert.True(Math.Abs((c.X - 8) * down - (c.Y - 8) * right) <= Math.Max(Math.Abs(right), Math.Abs(down))));
    }

    [Fact]
    public void Raising_raises_each_cell_once_a_stroke()
    {
        var editor = Editor();
        var tool = new CellTool(editor) { Field = CellField.Height, Mode = HeightMode.Raise, Value = 5, Size = 3 };
        Drag(tool, At(5, 5), At(9, 5), At(5, 5), At(9, 5));
        Assert.All(editor.State.Cells.ToArray(), c => Assert.True(c.Height is 0 or 5));
        Assert.Equal(7 * 3, editor.State.Cells.ToArray().Count(c => c.Height == 5));
        Drag(tool, At(5, 5), At(6, 5));
        Assert.Equal(10, editor.State.Cells[5, 5].Height); // a new stroke raises again
        Assert.Equal(2, Steps(editor));
    }

    [Theory]
    [InlineData(CellField.Blocked, HeightMode.Set, 7, 1, 0)]
    [InlineData(CellField.Blocked, HeightMode.Lower, 0, 1, 0)] // the value is for the other two
    [InlineData(CellField.SurfaceFlag, HeightMode.Set, 0, 4, 0)]
    [InlineData(CellField.GroundType, HeightMode.Lower, 7, 7, 0)]
    [InlineData(CellField.Height, HeightMode.Set, 7, 7, 0)]
    [InlineData(CellField.Height, HeightMode.Raise, 7, 107, 93)]
    [InlineData(CellField.Height, HeightMode.Lower, 7, 93, 107)]
    public void The_right_button_does_the_opposite(CellField field, HeightMode mode, int value, int left, int right)
    {
        var (step, opposite) = (field, mode) switch
        {
            (CellField.Blocked, _) => ("Block cells", "Free cells"),
            (CellField.SurfaceFlag, _) => ("Flag cells", "Unflag cells"),
            (CellField.GroundType, _) => ("Ground type 7", "Ground type 0"),
            (_, HeightMode.Raise) => ("Raise by 7", "Lower by 7"),
            (_, HeightMode.Lower) => ("Lower by 7", "Raise by 7"),
            _ => ("Height 7", "Height 0"),
        };
        foreach (var shape in Enum.GetValues<CellShape>())
            foreach (bool rightButton in (bool[])[false, true])
            {
                var start = CellEdits.Area(Editor().State, new(0, 0, 19, 15), new(CellField.Height, 100));
                var editor = new MapEditor(CellEdits.Area(start, new(0, 0, 19, 15), new(CellField.GroundType, 50)));
                if (field == CellField.Blocked && rightButton)
                    editor = new(CellEdits.Area(editor.State, new(0, 0, 19, 15), new(CellField.Blocked, 1)));
                else if (field == CellField.SurfaceFlag && rightButton)
                    editor = new(CellEdits.Area(editor.State, new(0, 0, 19, 15), new(CellField.SurfaceFlag, 1)));
                Drag(new CellTool(editor) { Field = field, Mode = mode, Value = value, Shape = shape }, At(3, 3, rightButton: rightButton));
                var cell = editor.State.Cells[3, 3];
                Assert.Equal(rightButton ? right : left, field switch { CellField.Blocked or CellField.SurfaceFlag => cell.Blocked,
                    CellField.Height => cell.Height, _ => cell.GroundType });
                Assert.Equal(rightButton ? opposite : step, editor.UndoName);
            }
    }

    [Fact]
    public void The_brush_works_over_the_edge_of_the_map()
    {
        var editor = Editor();
        var tool = new CellTool(editor) { Size = 5 };
        Drag(tool, At(-4, 0), At(0, 0), At(0, -9));
        Assert.Equal(9, Blocked(editor).Length);
        editor.Undo();
        Drag(tool, At(-20, -20), At(-9, 30));
        Assert.Null(editor.UndoName);
        Assert.False(editor.Busy);
        Drag(tool, At(19, 15));
        Assert.Equal(9, Blocked(editor).Length);
    }

    [Theory, InlineData(1), InlineData(2), InlineData(3), InlineData(4), InlineData(50)]
    public void The_brush_is_a_square_as_shown(int size)
    {
        var editor = Editor();
        var tool = new CellTool(editor) { Size = size };
        tool.Move(At(9, 8));
        var shown = tool.Preview.Area!.Value;
        Drag(tool, At(9, 8));
        Assert.Equal(size == 50 ? 320 : size * size, Blocked(editor).Length);
        Assert.All(Blocked(editor), c => Assert.True(c.X >= shown.Left && c.X <= shown.Right && c.Y >= shown.Top && c.Y <= shown.Bottom));
        Assert.Contains((9, 8), Blocked(editor));
    }

    [Fact]
    public void The_size_stays_between_1_and_50()
    {
        Assert.Equal((1, 50, 1), (new CellTool(Editor()) { Size = 0 }.Size, new CellTool(Editor()) { Size = 51 }.Size,
            new CellTool(Editor()).Size));
    }

    [Fact]
    public void A_cancelled_stroke_never_was()
    {
        var editor = Editor();
        var start = editor.State;
        var tool = new CellTool(editor);
        tool.Down(At(2, 2));
        tool.Move(At(9, 2));
        Assert.True(tool.Active && editor.Busy);
        Assert.Equal(8, Blocked(editor).Length); // it shows while painting
        tool.Cancel();
        Assert.Same(start, editor.State);
        Assert.Equal((null, false, false, ToolPreview.None), (editor.UndoName, editor.Busy, tool.Active, tool.Preview));
        tool.Move(At(5, 5));
        tool.Up(At(5, 5));
        Assert.Same(start, editor.State);
    }

    [Fact]
    public void Shift_and_a_click_draw_a_straight_line_that_is_shown_before()
    {
        var editor = Editor();
        var tool = new CellTool(editor);
        int changes = 0;
        tool.PreviewChanged += () => changes++;
        Drag(tool, At(2, 2, shift: true));
        Assert.Equal([(2, 2)], Blocked(editor)); // no stroke before it
        tool.Move(At(9, 5, shift: true));
        var shown = tool.Preview.Cells;
        Assert.Equal((1 + 7 + 3, new CellRect(9, 5, 9, 5)), (shown.Length, tool.Preview.Area));
        int before = changes;
        tool.Move(At(9, 5, right: 3, shift: true));
        Assert.Equal(before, changes);
        tool.Move(At(9, 5));
        Assert.Empty(tool.Preview.Cells);
        Drag(tool, At(9, 5, shift: true));
        Assert.Equal(shown.Order(), Blocked(editor).Order());

        // neither a cancelled stroke nor an undone one is the last: the line comes from the first again
        tool.Down(At(15, 15));
        tool.Cancel();
        editor.Undo();
        tool.Size = 3;
        Drag(tool, At(9, 9, rightButton: true, shift: true));
        Assert.Empty(Blocked(editor));
        Drag(tool, At(13, 9, shift: true));
        Assert.Equal(7 * 3, Blocked(editor).Length);
        tool.Shape = CellShape.Area;
        tool.Move(At(4, 4, shift: true));
        Assert.Empty(tool.Preview.Cells);
    }

    /// <summary>A line that begins or ends beside the map shows only what is on it.</summary>
    [Fact]
    public void A_straight_line_may_begin_beside_the_map()
    {
        var editor = Editor();
        var tool = new CellTool(editor);
        Drag(tool, At(3, 3), At(3, -3));
        tool.Move(At(6, 2, shift: true));
        Assert.NotEmpty(tool.Preview.Cells);
        Assert.All(tool.Preview.Cells, c => Assert.True(editor.State.Places.Contains(c.X, c.Y)));
        tool.Move(At(6, -2, shift: true));
        Assert.Equal(ToolPreview.None, tool.Preview);
    }

    [Fact]
    public void Finish_keeps_a_stroke()
    {
        var editor = Editor();
        var tool = new CellTool(editor);
        tool.Down(At(2, 2));
        tool.Move(At(9, 2));
        tool.Finish();
        Assert.Equal((8, "Block cells", false, false), (Blocked(editor).Length, editor.UndoName, editor.Busy, tool.Active));
        tool.Finish();
        tool.Up(At(12, 2));
        Assert.Equal(8, Blocked(editor).Length);
        Assert.Equal(1, Steps(editor));
    }

    [Theory, InlineData(CellShape.Area), InlineData(CellShape.Fill)]
    public void Finish_and_cancel_drop_an_area_and_a_fill(CellShape shape)
    {
        var editor = Editor();
        var start = editor.State;
        var tool = new CellTool(editor) { Shape = shape };
        foreach (var end in (Action[])[tool.Finish, tool.Cancel])
        {
            tool.Down(At(2, 2));
            tool.Move(At(4, 4));
            Assert.True(tool.Active);
            end();
            tool.Up(At(4, 4));
            Assert.Same(start, editor.State);
            Assert.Equal((false, ToolPreview.None), (tool.Active, tool.Preview));
        }
    }

    [Fact]
    public void An_area_goes_from_corner_to_corner_in_any_direction()
    {
        foreach (var (from, to) in ((ToolPoint, ToolPoint)[])[(At(3, 4), At(6, 5)), (At(6, 5), At(3, 4)), (At(3, 5), At(6, 4))])
        {
            var editor = Editor();
            var tool = new CellTool(editor) { Shape = CellShape.Area };
            tool.Down(from);
            tool.Move(to);
            Assert.Equal(new CellRect(3, 4, 6, 5), tool.Preview.Area);
            Assert.Empty(Blocked(editor)); // nothing changes before the button is up
            tool.Up(to);
            Assert.Equal(8, Blocked(editor).Length);
            Assert.Equal(1, Steps(editor));
        }
        var outside = Editor();
        Drag(new CellTool(outside) { Shape = CellShape.Area }, At(-5, -5), At(1, 1));
        Assert.Equal(4, Blocked(outside).Length);
    }

    [Fact]
    public void A_fill_stays_inside_a_painted_line()
    {
        var editor = Editor();
        var tool = new CellTool(editor);
        Drag(tool, At(5, 2), At(10, 7), At(5, 12), At(0, 7), At(5, 2)); // slanted, so a line that only touched with corners would leak
        int line = Blocked(editor).Length;
        tool.Shape = CellShape.Fill;
        Drag(tool, At(5, 7));
        Assert.True(Blocked(editor).Length > line);
        Assert.False(editor.State.Cells[0, 0].IsBlocked);
        Assert.False(editor.State.Cells[19, 15].IsBlocked);
        Assert.True(editor.State.Cells[5, 6].IsBlocked);
        Assert.Equal("Block cells", editor.UndoName);
        var before = editor.State;
        Drag(tool, At(-3, 5)); // outside
        Assert.Same(before, editor.State);
    }

    [Fact]
    public void Alt_takes_the_value_under_the_mouse()
    {
        var editor = Editor();
        editor.Apply("Prepare", s => CellEdits.Set(CellEdits.Set(s, [(4, 4)], new(CellField.Height, -30)), [(4, 4)],
            new(CellField.GroundType, 12)));
        var start = editor.State;
        var tool = new CellTool(editor) { Field = CellField.Height, Value = 1 };
        var picked = new List<int>();
        tool.Picked += picked.Add;
        Drag(tool, At(4, 4, alt: true));
        tool.Field = CellField.GroundType;
        Drag(tool, At(4, 4, alt: true));
        Assert.Equal(12, tool.Value);
        Drag(tool, At(-4, 4, alt: true));
        tool.Field = CellField.Blocked;
        Drag(tool, At(4, 4, alt: true));
        Assert.Equal([-30, 12], picked);
        Assert.Equal(12, tool.Value);
        Assert.Same(start, editor.State);
    }

    [Fact]
    public void The_preview_follows_the_mouse_and_only_tells_when_it_changes()
    {
        var tool = new CellTool(Editor());
        int changes = 0;
        tool.PreviewChanged += () => changes++;
        tool.Move(At(4, 4));
        tool.Move(At(4, 4, right: 3));
        Assert.Equal((1, new CellRect(4, 4, 4, 4)), (changes, tool.Preview.Area));
        tool.Move(At(40, 4));
        Assert.Equal((2, ToolPreview.None), (changes, tool.Preview));
        tool.Move(At(4, 4));
        tool.Finish(); // another tool was picked
        Assert.Equal((4, ToolPreview.None), (changes, tool.Preview));
    }

    [Fact]
    public void A_second_button_does_not_disturb_a_stroke()
    {
        var editor = Editor();
        var tool = new CellTool(editor);
        tool.Down(At(2, 2));
        tool.Down(At(3, 2, rightButton: true));
        tool.Move(At(5, 2));
        tool.Up(At(5, 2));
        Assert.Equal(4, Blocked(editor).Length);
        Assert.Equal(1, Steps(editor));
    }

    [Fact]
    public void If_another_edit_is_open_the_tool_does_not_get_stuck()
    {
        var editor = Editor();
        var tool = new CellTool(editor);
        using (editor.Begin("Arrow keys"))
            Assert.Throws<InvalidOperationException>(() => tool.Down(At(2, 2)));
        Assert.False(tool.Active);
        Drag(tool, At(2, 2));
        Assert.Single(Blocked(editor));
    }
}
