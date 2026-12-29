using OpenDMap.Editing;

namespace OpenDMap.Tests;

/// <summary>What the mouse does with each shape of the paint tool, without the window.</summary>
public sealed class PaintToolTests : PaintToolTestBase
{
    [Theory, MemberData(nameof(Grounds))]
    public void The_brush_paints_with_the_left_button_and_brings_the_original_back_with_the_right_one(string map, bool fine)
    {
        Open(map, fine);
        var start = editor.State;
        tool.Down(At(200, 300));
        Assert.True(tool.Active && Paint is not null); // it shows while painting
        tool.Move(At(400, 380));
        tool.Up(At(500, 300));
        AssertSame(Stroke(null, PaintFixture.Road, (200, 300), (400, 380), (500, 300)), Paint);
        Assert.Equal(map == "blend" && !fine, Paint!.Tiles.All(r => r.All(t => t is null)));
        AssertUndone("Paint road", start);

        var painted = editor.State;
        Drag(At(250, 300, right: true), At(400, 380, right: true));
        AssertSame(Stroke(painted.Paint, null, (250, 300), (400, 380)), Paint);
        AssertUndone("Original", painted);

        tool.Size = 12;
        Drag(At(200, 300, right: true), At(400, 380, right: true), At(500, 300, right: true));
        Assert.Null(Paint);
        Assert.Equal(3, editor.Done);
        tool.Source = PaintSource.Hole;
        Drag(At(300, 300));
        AssertSame(Stroke(null, PaintSource.Hole, (300, 300)), Paint);
        Assert.Equal("Empty", editor.UndoName);
        Assert.Empty(refused);
    }

    [Theory, MemberData(nameof(Grounds))]
    public void Shift_and_a_click_paint_a_straight_line_that_was_shown_before(string map, bool fine)
    {
        Open(map, fine);
        tool.Size = 1;
        tool.Move(At(100, 100, shift: true));
        Assert.Null(tool.Preview.Brush!.Value.From); // nothing was painted yet
        Drag(At(100, 100, shift: true));
        AssertSame(Stroke(null, PaintFixture.Road, (100, 100)), Paint);

        tool.Move(At(600, 500, shift: true));
        var shown = tool.Preview.Brush!.Value;
        Assert.Equal((600.0, 500.0, (100.0, 100.0)), (shown.X, shown.Y, shown.From!.Value));
        var before = editor.State;
        tool.Down(At(600, 500, shift: true));
        tool.Move(At(600, 500, shift: true));
        Assert.Null(tool.Preview.Brush!.Value.From); // it is painted now
        tool.Up(At(600, 500, shift: true));
        AssertSame(Stroke(before.Paint, PaintFixture.Road, (100, 100), (600, 500)), Paint);
        AssertUndone("Paint road", before);
        if (map == "blend" && !fine)
            Assert.All(shown.Corners, c => Assert.NotEqual(GroundPaint.NotPainted, Paint!.Corner(c.X, c.Y)));
        else
            Assert.Empty(shown.Corners);

        // a stroke that was cancelled or undone is no last point
        tool.Down(At(50, 50));
        tool.Cancel();
        editor.Undo();
        tool.Move(At(600, 100, shift: true));
        Assert.Equal((100, 100), tool.Preview.Brush!.Value.From);
        editor.Redo();
        tool.Move(At(600, 101, shift: true));
        Assert.Equal((600, 500), tool.Preview.Brush!.Value.From);
        tool.Move(At(600, 100));
        Assert.Null(tool.Preview.Brush!.Value.From);
        before = editor.State;
        Drag(At(600, 100, right: true, shift: true));
        AssertSame(Stroke(before.Paint, null, (600, 500), (600, 100)), Paint ?? fixture.None);
    }

    [Theory, InlineData(PaintShape.Brush), InlineData(PaintShape.Area), InlineData(PaintShape.Fill)]
    public void Alt_takes_what_is_there(PaintShape shape)
    {
        foreach (string map in (string[])["mud", "blend"])
        {
            Open(map);
            picked.Clear();
            Drag(At(300, 300));
            tool.Shape = shape;
            tool.Source = null;
            var before = editor.State;
            tool.Down(At(300, 300, alt: true));
            Assert.False(tool.Active);
            tool.Up(At(300, 300, alt: true));
            Assert.Equal((PaintFixture.Road, 1), (tool.Source, picked.Count));
            Drag(At(700, 700, alt: true));
            // a blended ground has textures of its own, pieces only show where they are
            Assert.Equal(map == "blend" ? PaintFixture.Grass : new(PaintKind.Ground, ["map/puzzle/mud.pul"], 700, 700, 128), tool.Source);
            Assert.Equal([PaintFixture.Road, tool.Source], picked);
            Drag(At(-1, 700, alt: true));
            Assert.Equal(["No ground here"], refused);
            Assert.Equal(2, picked.Count);
            Assert.Same(before, editor.State);
            refused.Clear();
        }
    }

    [Theory, MemberData(nameof(Grounds))]
    public void Alt_takes_a_hole_that_was_painted(string map, bool fine)
    {
        Open(map, fine);
        tool.Source = PaintSource.Hole;
        Drag(At(400, 400));
        tool.Source = null;
        Drag(At(400, 400, alt: true));
        Assert.Equal(PaintSource.Hole, tool.Source);
    }

    [Theory, InlineData(PaintShape.Brush), InlineData(PaintShape.Area), InlineData(PaintShape.Fill)]
    public void The_first_press_after_taking_ground_from_here_says_how_far_it_moves(PaintShape shape)
    {
        Open("mud");
        (tool.Shape, tool.Soft) = (shape, 0);
        Drag(At(700, 600, alt: true));
        var named = tool.Source;
        if (shape != PaintShape.Fill) // elsewhere the original would be filled with itself
            Drag(At(100, 100, right: true));
        tool.Down(At(50, 60));
        tool.Cancel(); // never was

        Drag(At(300, 200), At(310, 200));
        var moved = Assert.Single(Paint!.Sources);
        Assert.Equal((400, 400, 128), (moved.X, moved.Y, moved.Width));
        Assert.Equal(fixture.At(null, 700, 600), fixture.At(Paint, 300, 200));
        Assert.Same(named, tool.Source); // the window keeps showing the same
        tool.Source = named! with { }; // and may hand it over again

        Drag(At(500, 300), At(510, 300));
        Assert.Equal(moved, Assert.Single(Paint!.Sources));
        Drag(At(700, 600, alt: true)); // the same place again
        Drag(At(690, 500));
        Assert.Equal(new[] { (400, 400), (10, 100) }, Paint!.Sources.Select(s => (s.X, s.Y)).Distinct());
    }

    [Theory, MemberData(nameof(Grounds))]
    public void An_area_goes_from_cell_to_cell(string map, bool fine)
    {
        Open(map, fine);
        tool.Shape = PaintShape.Area;
        var start = editor.State;
        var (from, to) = (At(200, 300), At(520, 420));
        tool.Move(from);
        Assert.Equal(Cells(from, from), tool.Preview.Area);
        tool.Down(from);
        tool.Move(to);
        Assert.Equal(Cells(from, to), tool.Preview.Area);
        Assert.Same(start, editor.State); // nothing changes before the button is up
        tool.Up(to);
        var (with, _) = PaintEdits.With(fixture.None, PaintFixture.Road);
        AssertSame(Area(with, 0, Cells(from, to)), Paint);
        AssertUndone("Paint road", start);

        var painted = editor.State;
        Drag(to with { Right = true }, At(300, 380, right: true));
        AssertSame(Area(painted.Paint!, -1, Cells(to, At(300, 380))), Paint);
        AssertUndone("Original", painted);
        Drag(At(-2000, -2000), At(-1900, -1900)); // beside the ground
        Assert.Equal(2, editor.Done);

        GroundPaint Area(GroundPaint paint, int source, CellRect area) =>
            PaintEdits.Area(paint, fixture.Pixels, editor.State.Places, area, source, tool.Soft, tool.Strength, !fine, Stop);
    }

    [Theory, MemberData(nameof(Grounds))]
    public void A_fill_stays_in_what_hangs_together_and_with_shift_it_does_not(string map, bool fine)
    {
        // red, and a green line
        Open(map, fine, map == "mud" ? TinyClient.Ground("ani/test.ani", 8, 6, i => (ushort)(i % 8 == 4 ? 1 : 0)) : null);
        if (map == "blend")
        {
            // a line of earth over the grass
            (tool.Source, tool.Size) = (PaintFixture.Earth, 1);
            Drag(At(576, -50), At(576, 900));
            tool.Source = PaintFixture.Road;
        }
        tool.Shape = PaintShape.Fill;
        var start = editor.State;
        var click = map == "mud" ? At(200, 700) : At(700, 700);
        tool.Down(click);
        tool.Move(At(900, 100));
        Assert.Same(start, editor.State);
        tool.Up(At(900, 100)); // it fills where it was pressed
        Assert.Equal((true, false), (Shows(click), Shows(Far)));
        AssertUndone("Fill road", start);

        var once = editor.State;
        Drag(click with { Right = true });
        Assert.False(Shows(click));
        Assert.Equal("Original", editor.UndoName);
        editor.Undo();
        Assert.Same(once, editor.State);
        Drag(click);
        Assert.Same(once, editor.State); // filled already
        editor.Undo();

        Drag(click with { Shift = true });
        Assert.Equal((true, true), (Shows(click), Shows(Far)));
        Drag(At(400, -3));
        Assert.Equal(["No ground here"], refused);

        bool Shows(ToolPoint at) =>
            PaintFixture.Road.Equals(fixture.Pixels.At(Paint, at.X - fixture.Ground.Place.Left, at.Y - fixture.Ground.Place.Top));
    }

    private ToolPoint Far => fixture.Ground.Stamp.Blended ? At(128, 700) : At(900, 700);

    [Theory, MemberData(nameof(Grounds))]
    public void An_empty_stamp_picks_up_and_a_full_one_is_put_down(string map, bool fine)
    {
        Open(map, fine);
        Drag(At(300, 300));
        editor.Apply("Prepare", s => CellEdits.Area(s, Cells(At(300, 300), At(300, 300)), new(CellField.Height, 40)));
        tool.Shape = PaintShape.Stamp;
        var before = editor.State;
        Drag(At(300, 300, right: true));
        Assert.Null(tool.Pick);
        Assert.Empty(pickedUp);

        foreach (bool alt in (bool[])[false, true]) // full the second time
        {
            var (from, to) = (At(260, 300, alt: alt), At(alt ? 420 : 340, 300, alt: alt));
            tool.Move(from);
            Assert.Equal(Cells(from, from), tool.Preview.Area);
            tool.Down(from);
            tool.Move(to);
            Assert.Equal(Cells(from, to), tool.Preview.Area);
            tool.Up(to);
            Assert.Same(tool.Pick, pickedUp[^1]);
            var area = Cells(from, to);
            Assert.Equal((area.Right - area.Left + 1, area.Bottom - area.Top + 1), (tool.Pick!.CellsX, tool.Pick.CellsY));
        }
        Assert.Equal(2, pickedUp.Count);
        Assert.Same(before, editor.State);

        var pick = tool.Pick!;
        var target = At(500, 500);
        var (x, y) = CellAt(target);
        tool.Move(target with { Alt = true });
        Assert.NotNull(tool.Preview.Area); // Alt would pick up anew
        tool.Move(target);
        Assert.Equal(new StampShape(pick, x - pick.CellsX / 2, y - pick.CellsY / 2), tool.Preview.Stamp);
        var shown = tool.Preview.Stamp!.Value;
        Drag(target);
        var wanted = StampEdits.Stamp(before, fixture.Pixels, pick, shown.CellX, shown.CellY, 0, StampParts.All);
        AssertSame(wanted.Paint, Paint);
        Assert.Equal(wanted.Cells.ToArray(), editor.State.Cells.ToArray());
        AssertUndone("Stamp", before);
        Assert.Same(pick, tool.Pick); // it stays in the hand

        var stamped = editor.State;
        Drag(target with { Right = true });
        Assert.Equal((null, null), (tool.Pick, pickedUp[^1]));
        Assert.Same(stamped, editor.State);
        Assert.Empty(refused);
    }

    [Fact]
    public void The_ticks_count_only_for_a_stamp_from_a_map()
    {
        Open("mud");
        var before = editor.State;
        (tool.WithGround, tool.WithCells, tool.WithThings, tool.Shape) = (false, false, false, PaintShape.Stamp);
        Drag(At(512, 130), At(512, 330));
        Drag(At(500, 400));
        Assert.Same(before, editor.State);
        tool.WithThings = true;
        Drag(At(500, 400));
        Assert.Same(before.Cells, editor.State.Cells);
        Assert.Null(Paint);
        Assert.Equal(before.Objects.Length + tool.Pick!.Things.Things.Length, editor.State.Objects.Length);
        Assert.NotEmpty(tool.Pick.Things.Things);

        tool.Pick = GroundPick.OfPicture("data/red.tga", 256, 256, fixture.Files);
        Drag(At(500, 400));
        Assert.Equal([0, 0, 255, 255], fixture.At(Paint, 500, 400));
    }
}
