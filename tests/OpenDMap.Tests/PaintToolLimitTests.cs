using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Rendering;

namespace OpenDMap.Tests;

/// <summary>What the paint tool refuses, and what happens when something comes between.</summary>
public sealed class PaintToolLimitTests : PaintToolTestBase
{
    [Fact]
    public void What_can_not_be_done_is_refused_with_a_reason()
    {
        Open("mud", ground: TinyClient.Ground("ani/mud.ani", 40, 40, _ => 0));
        var large = MapState.From(TinyClient.Map(1004, 150, 150)) with { Ground = fixture.State.Ground };
        Take(new(large));
        tool.Pixels = new(fixture.Files, new(fixture.Files), PaintBase.Of(large, fixture.Files, 128)!);
        tool.Shape = PaintShape.Stamp;
        var (left, right) = (Middle(10), Middle(110));
        Drag(left, right);
        Assert.Equal(["That is too large to pick up"], refused);
        Assert.Null(tool.Pick);
        right = Middle(109);
        Drag(left, right);
        Assert.Equal(100, tool.Pick!.CellsX);

        // the whole stamp is refused, not only its lying things
        refused.Clear();
        tool.Pick = tool.Pick with { Things = new([new(TinyClient.Picture("Leaf", 5, 5) with { OnGround = true }, null)], 5, 5) };
        Drag(right);
        Assert.Equal(["This map's file format (1004) can't hold lying pictures."], refused);
        Assert.Same(large, editor.State);
        tool.WithThings = false;
        Drag(right);
        Assert.NotNull(Paint);

        ToolPoint Middle(int x)
        {
            var (across, down) = large.Places.CellMiddle(x, 20);
            return new(across, down, false, false, false, false);
        }
    }

    [Fact]
    public void Without_its_ground_or_on_one_of_another_size_nothing_is_painted()
    {
        Open("mud");
        Drag(At(300, 300));
        var painted = editor.State;
        var pixels = tool.Pixels;
        foreach (var shape in Enum.GetValues<PaintShape>())
        {
            tool.Shape = shape;
            foreach (var at in (ToolPoint[])[At(300, 300), At(300, 300, alt: true)])
            {
                refused.Clear();
                tool.Pixels = null;
                tool.Move(at);
                Drag(at);
                Assert.Equal(["This map's ground is missing"], refused);
                Assert.Equal(ToolPreview.None, tool.Preview);
                using var other = new PaintFixture("mud", TinyClient.Ground("ani/mud.ani", 9, 6, _ => 0));
                tool.Pixels = other.Pixels;
                Drag(at);
                Assert.Equal("The painted ground has another size than this client's", refused[^1]);
                Assert.Same(painted, editor.State);
                Assert.False(tool.Active || editor.Busy);
                tool.Pixels = pixels;
            }
        }
    }

    [Theory, MemberData(nameof(Grounds))]
    public void Esc_in_the_middle_leaves_everything_as_it_was(string map, bool fine)
    {
        Open(map, fine);
        Drag(At(500, 500));
        var before = editor.State;
        foreach (var shape in Enum.GetValues<PaintShape>())
            foreach (bool full in (bool[])[false, true])
            {
                tool.Shape = shape;
                tool.Pick = full ? GroundPick.Of(editor.State, fixture.Ground, new(3, 3, 5, 5), fixture.Files) : null;
                tool.Down(At(200, 300));
                tool.Move(At(400, 380));
                Assert.True(tool.Active);
                tool.Cancel();
                Assert.Same(before, editor.State);
                Assert.Equal((1, false, false, ToolPreview.None), (editor.Done, editor.Busy, tool.Active, tool.Preview));
                Assert.Equal(full, tool.Pick is not null); // that takes a second one
                tool.Move(At(400, 380));
                tool.Up(At(400, 380));
                Assert.Same(before, editor.State);
            }
        tool.Shape = PaintShape.Stamp;
        tool.Cancel();
        Assert.Equal((null, 1), (tool.Pick, pickedUp.Count));
        tool.Cancel();
        Assert.Single(pickedUp);
    }

    [Theory, MemberData(nameof(Grounds))]
    public void Another_tool_or_shape_in_the_middle_keeps_a_stroke_and_drops_the_rest(string map, bool fine)
    {
        Open(map, fine);
        var tools = new MapTools(editor, new HitTester(fixture.Files));
        tool = tools.Paint;
        (tool.Pixels, tool.Source, tool.Fine) = (fixture.Pixels, PaintFixture.Road, fine);
        Action undo = tools.Undo;
        Action[] ends =
        [
            () => tools.Choose(ToolKind.Select), undo,
            () => tool.Shape = tool.Shape == PaintShape.Fill ? PaintShape.Brush : PaintShape.Fill,
        ];
        foreach (var shape in Enum.GetValues<PaintShape>())
            foreach (var end in ends)
            {
                tools.Choose(ToolKind.Paint);
                tool.Shape = shape;
                tool.Pick = null;
                var before = editor.State;
                tools.Down(At(200, 300));
                tool.Move(At(400, 380));
                end();
                Assert.Equal((false, false, ToolPreview.None), (tool.Active, editor.Busy, tool.Preview));
                tool.Up(At(600, 380));
                Assert.Equal(shape == PaintShape.Brush && end != undo, !ReferenceEquals(before, editor.State));
                if (!ReferenceEquals(before, editor.State))
                {
                    AssertSame(Stroke(null, PaintFixture.Road, (200, 300), (400, 380)), Paint);
                    editor.Undo();
                }
            }
    }

    [Theory, MemberData(nameof(Grounds))]
    public void Whoever_listens_gets_the_slow_work(string map, bool fine)
    {
        foreach (var shape in (PaintShape[])[PaintShape.Area, PaintShape.Fill])
        {
            Open(map, fine);
            var before = editor.State;
            (tool.Shape, tool.Tolerance) = (shape, 60);
            Drag(At(600, 500), At(600, 740));
            var wanted = Paint;
            Assert.NotNull(wanted);

            Take(new(before));
            (tool.Shape, tool.Tolerance, tool.Fine) = (shape, 60, fine);
            var asked = new List<(string Name, Func<MapState, CancellationToken, MapState> Do)>();
            tool.Work += (name, work) => asked.Add((name, work));
            int waited = 0;
            tool.Colours = stop =>
            {
                waited++;
                return GroundColours.Of(fixture.Pixels, stop);
            };
            Drag(At(600, 500), At(600, 740));
            Assert.Same(before, editor.State);
            Assert.Equal(0, waited);
            Assert.Equal(shape == PaintShape.Area ? "Area road" : "Fill road", asked.Single().Name);
            // what is set meanwhile is for the next one
            (tool.Tolerance, tool.Strength, tool.Soft, tool.Fine, tool.Source) = (0, 1, 100, !fine, null);
            var made = asked[0].Do(before, Stop);
            AssertSame(wanted, made.Paint);
            Assert.Equal(shape == PaintShape.Fill && (map == "mud" || fine) ? 1 : 0, waited);
            if (shape == PaintShape.Fill && (map == "mud" || fine))
                Assert.ThrowsAny<OperationCanceledException>(() => asked[0].Do(before, new(true)));

            // nothing to do
            editor.Apply("Paint", _ => made);
            (tool.Tolerance, tool.Strength, tool.Soft, tool.Fine, tool.Source) = (60, 100, 0, fine, PaintFixture.Road);
            Drag(At(600, 620));
            Assert.Same(editor.State, asked[1].Do(editor.State, Stop));
        }
    }

    /// <summary>In a file one byte says how many textures a block has.</summary>
    [Fact]
    public void More_textures_than_a_file_can_hold_are_refused()
    {
        Open("mud");
        var full = fixture.With([.. Enumerable.Range(0, 255).Select(i => new PaintSource(PaintKind.Texture, [$"data/{i}.tga"]))]);
        byte[] one = new byte[PaintPlane.Count];
        one.AsSpan().Fill(1);
        var plane = PaintPlane.Of(one)!;
        full = full.WithTiles([(1, 1, new([.. Enumerable.Range(0, 255).Select(i => new PaintPart(i, plane))]))]);
        Take(new(fixture.State with { Paint = full }));
        var before = editor.State;
        tool.Size = 1;
        Drag(At(384, 384));
        tool.Shape = PaintShape.Stamp;
        tool.Pick = GroundPick.OfPicture("data/bush.tga", 32, 32, fixture.Files);
        Drag(At(384, 384));
        Assert.Equal(["Too many textures here", "Too many textures here"], refused);
        tool.Shape = PaintShape.Area;
        Assert.Equal("Too many textures here", Assert.Throws<InvalidOperationException>(() => Drag(At(384, 384))).Message);
        Assert.Same(before, editor.State);
        Assert.False(tool.Active || editor.Busy);
        Drag(At(700, 384), At(720, 384)); // beside it there is room
        Assert.NotSame(before, editor.State);
    }

    [Fact]
    public void On_corners_the_textures_of_the_ground_count_too()
    {
        Open("blend");
        var textures = Enumerable.Repeat(("ani/ty.ani", "Puzzle0"), 255).ToArray();
        fixture.Tiny.Write("map/puzzle/many.pux", TinyClient.Blended(3, 3, textures, (_, _, _) => true));
        var state = fixture.State with { Ground = new(260, "map/puzzle/many.pux") };
        Take(new(state));
        tool.Pixels = new(fixture.Files, new(fixture.Files), PaintBase.Of(state, fixture.Files, 256)!);
        Drag(At(384, 384));
        Assert.Equal(["Too many textures here"], refused);
        Assert.Same(state, editor.State);
        tool.Fine = true;
        Drag(At(384, 384));
        Assert.NotNull(Paint);
    }

    [Fact]
    public void A_second_button_and_an_open_edit_do_no_harm()
    {
        Open("mud");
        tool.Down(At(200, 200));
        tool.Down(At(250, 200, right: true));
        tool.Up(At(300, 200));
        AssertSame(Stroke(null, PaintFixture.Road, (200, 200), (300, 200)), Paint);
        editor.Undo();
        using (editor.Begin("Arrow keys"))
            Assert.Throws<InvalidOperationException>(() => tool.Down(At(200, 200)));
        Assert.False(tool.Active);
        Drag(At(200, 200));
        Assert.Equal("Paint road", editor.UndoName);
    }

    /// <summary>Not even that its texture is in the list of the paint now.</summary>
    [Fact]
    public void A_stroke_that_changes_nothing_is_no_step()
    {
        Open("mud");
        Drag(At(-3000, 100), At(-2000, 100));
        tool.Size = 10;
        Drag(At(400, 300));
        tool.Size = 1;
        var painted = editor.State;
        Drag(At(400, 300));
        tool.Source = PaintFixture.Earth;
        Drag(At(-3000, 100));
        Assert.Same(painted, editor.State);
        Assert.Equal(1, editor.Done);
    }

    [Theory, MemberData(nameof(Grounds))]
    public void Whatever_the_hand_does_all_of_it_can_be_undone(string map, bool fine)
    {
        Open(map, fine);
        var start = editor.State;
        var random = new Random(5);
        for (int i = 0; i < 120; i++)
        {
            tool.Shape = (PaintShape)random.Next(4);
            tool.Source = random.Next(5) switch
            {
                0 => null, 1 => PaintSource.Hole, 2 => PaintFixture.Earth, 3 => PaintFixture.Road, _ => tool.Source,
            };
            (tool.Size, tool.Strength, tool.Tolerance) = (random.Next(1, 9), random.Next(1, 101), random.Next(101));
            (tool.Soft, tool.StampSoft) = (random.Next(101), random.Next(101));
            ToolPoint Point() => At(random.Next(-100, 1100), random.Next(-100, 850));
            var press = Point() with { Right = random.Next(4) == 0, Shift = random.Next(4) == 0, Alt = random.Next(5) == 0 };
            tool.Move(press);
            tool.Down(press);
            for (int move = random.Next(4); move > 0; move--)
                tool.Move(Point());
            switch (random.Next(8))
            {
                case 0: tool.Cancel(); break;
                case 1: tool.Finish(); break;
                default: tool.Up(Point()); break;
            }
            Assert.False(tool.Active || editor.Busy);
        }
        var end = editor.State;
        int steps = editor.Done;
        Assert.InRange(steps, 40, 120);
        editor.GoTo(0);
        Assert.Same(start, editor.State);
        editor.GoTo(steps);
        Assert.Same(end, editor.State);
        Assert.All(refused, r => Assert.Equal("No ground here", r));
    }
}
