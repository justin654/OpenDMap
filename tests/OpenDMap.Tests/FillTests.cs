using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>On grounds whose pieces have one plain colour each, so it is clear what must be filled.</summary>
public class FillTests
{
    /// <summary>A map on 8 x 6 pieces of 128 pixels, drawn as six lines: r red, g green, d a darker green, . a hole.</summary>
    private static PaintFixture EditFixture(params string[] lines)
    {
        var fixture = new PaintFixture("mud",
            TinyClient.Ground("ani/plain.ani", 8, 6,
            i => lines[i / 8][i % 8] switch { 'r' => 0, 'g' => 1, 'd' => 2, _ => PieceGround.Empty }));
        fixture.Tiny.Write("ani/plain.json",
            """{ "Puzzle0": [ "data/red.tga" ], "Puzzle1": [ "data/green.tga" ], "Puzzle2": [ "data/dark.tga" ] }"""u8.ToArray());
        fixture.Tiny.Write("data/dark.tga", TinyClient.Tga(128, 128, 0xFF00E100));
        return fixture;
    }

    private static readonly string[] Lake = ["gggggggg", "ggrrrrgg", "ggrrrrgg", "ggrrrrgg", "gggggggg", "grrggggg"];

    private static GroundPaint? Fill(PaintFixture fixture, GroundPaint paint, double x, double y, int source = 0, int tolerance = 10,
        int strength = 100, bool everywhere = false) =>
        PaintFill.Pixels(paint, fixture.Colours, x, y, source, new(tolerance, strength, everywhere), Stop);

    [Fact]
    public void It_stops_where_the_colour_changes()
    {
        using var fixture = EditFixture(Lake);
        var paint = Fill(fixture, fixture.With(PaintFixture.Road), 400, 300)!;
        Assert.Equal((255, 255), (PaintFixture.Share(paint, 0, 400, 300), PaintFixture.Share(paint, 0, 290, 160)));
        // the other lake doesn't hang together with it
        Assert.Equal((0, 0, 0),
            (PaintFixture.Share(paint, 0, 230, 300), PaintFixture.Share(paint, 0, 400, 100), PaintFixture.Share(paint, 0, 200, 700)));
        Assert.InRange(PaintFixture.Share(paint, 0, 255, 300), 90, 165); // it goes over softly, half on the edge

        var all = Fill(fixture, fixture.With(PaintFixture.Road), 400, 300, everywhere: true)!;
        Assert.Equal((255, 255, 0),
            (PaintFixture.Share(all, 0, 400, 300), PaintFixture.Share(all, 0, 250, 700), PaintFixture.Share(all, 0, 400, 100)));
        Assert.Equal(128, PaintFixture.Share(Fill(fixture, fixture.With(PaintFixture.Road), 400, 300, strength: 50)!, 0, 400, 300));
    }

    [Fact]
    public void Alike_says_which_colours_go_along()
    {
        using var fixture = EditFixture("ggggdddd", "ggggdddd", "ggggdddd", "ggggdddd", "ggggdddd", "ggggdddd"); // 30 apart
        Assert.Equal(0, PaintFixture.Share(Fill(fixture, fixture.With(PaintFixture.Road), 100, 300, tolerance: 9)!, 0, 900, 300));
        Assert.Equal(255, PaintFixture.Share(Fill(fixture, fixture.With(PaintFixture.Road), 100, 300, tolerance: 10)!, 0, 900, 300));
    }

    [Fact]
    public void Clear_ground_is_filled_for_itself()
    {
        using var fixture = EditFixture("gggggggg", "g....ggg", "g....ggg", "gggggggg", "gggggggg", "gggggggg");
        var paint = Fill(fixture, fixture.With(PaintFixture.Road), 300, 250, tolerance: 100)!;
        Assert.Equal((255, 0), (PaintFixture.Share(paint, 0, 300, 250), PaintFixture.Share(paint, 0, 60, 60)));
    }

    [Fact]
    public void Small_things_inside_are_gone_over()
    {
        // one piece has 64 squares
        using var fixture = EditFixture("gggggggg", "ggrggggg", "gggggggg", "gggggrrr", "gggggrrr", "gggggrrr");
        var paint = Fill(fixture, fixture.With(PaintFixture.Road), 100, 600)!;
        Assert.Equal(255, PaintFixture.Share(paint, 0, 320, 190));
        Assert.Equal(0, PaintFixture.Share(paint, 0, 850, 600)); // at the edge of the ground it is no hole

        using var large = EditFixture("gggggggg", "grrrgggg", "grrrgggg", "grrrgggg", "gggggggg", "gggggggg"); // 576 squares
        Assert.Equal(0, PaintFixture.Share(Fill(large, large.With(PaintFixture.Road), 100, 700)!, 0, 320, 320));
    }

    [Fact]
    public void A_soft_road_keeps_its_edge_and_nothing_old_is_left_beside_it()
    {
        using var fixture = EditFixture([.. Enumerable.Repeat("gggggggg", 6)]);
        var road = new PaintStroke(fixture.With(PaintFixture.Road, PaintFixture.Earth), fixture.Pixels, 0, 200, 50, 100, false);
        road.To(-200, 380);
        var paint = road.To(1200, 380);
        var filled = Fill(fixture, paint, 500, 100, source: 1)!;
        int soft = 0;
        for (int y = 0; y < 380; y += 3)
        {
            int before = PaintFixture.Share(paint, 0, 500, y);
            Assert.Equal(before, PaintFixture.Share(filled, 0, 500, y));
            Assert.Equal((0, 255 - before), (PaintFixture.Share(filled, -1, 500, y), PaintFixture.Share(filled, 1, 500, y)));
            soft += before is > 0 and < 255 ? 1 : 0;
        }
        Assert.True(soft > 5);
        Assert.Equal(255, PaintFixture.Share(filled, -1, 500, 700)); // the road was in the way
    }

    [Fact]
    public void A_painted_patch_changes_whole()
    {
        using var fixture = EditFixture(Lake);
        var paint = new PaintStroke(fixture.With(PaintFixture.Road, PaintFixture.Earth), fixture.Pixels, 0, 400, 100, 100,
            false).To(300, 300);
        var filled = Fill(fixture, paint, 300, 300, source: 1, tolerance: 0)!;
        for (int x = 80; x < 520; x += 5)
            Assert.Equal((0, PaintFixture.Share(paint, 0, x, 300)),
                (PaintFixture.Share(filled, 0, x, 300), PaintFixture.Share(filled, 1, x, 300)));
        Assert.True(Fill(fixture, paint, 300, 300, source: -1)!.IsEmpty);
    }

    [Fact]
    public void Where_nothing_is_to_fill_it_says_so()
    {
        using var fixture = EditFixture(Lake);
        var paint = new PaintStroke(fixture.With(PaintFixture.Road), fixture.Pixels, 0, 400, 0, 100, false).To(300, 300);
        Assert.Null(Fill(fixture, paint, 300, 300)); // it is the road already
        Assert.Null(Fill(fixture, paint, 900, 50, source: -1));
        Assert.Null(Fill(fixture, paint, -1, 50));
        Assert.Null(Fill(fixture, paint, 50, 768));
        Assert.Null(Fill(fixture, paint, 900, 50, strength: 0));
        Assert.ThrowsAny<OperationCanceledException>(() => PaintFill.Pixels(paint, fixture.Colours, 900, 50, 0, new(10), new(true)));
        Assert.ThrowsAny<OperationCanceledException>(() => GroundColours.Of(fixture.Pixels, new(true)));
    }

    [Fact]
    public void Corners_are_filled_by_the_texture_on_top()
    {
        using var fixture = new PaintFixture("blend");
        var stop = Stop;
        var start = fixture.With(PaintFixture.Road, PaintFixture.Earth, new(PaintKind.Picture, ["data/red.tga"], 0, 0, 9, 9));
        // the round of earth in the middle has 21 corners
        var paint = PaintFill.Corners(start, fixture.Pixels, 384, 384, 0, false, stop)!;
        Assert.Equal(21, paint.Corners.Sum(r => r.Count(c => c == 2)));
        // the grass around it, without the road over the top left corner
        var grass = PaintFill.Corners(paint, fixture.Pixels, 700, 700, 1, false, stop)!;
        Assert.Equal(169 - 21 - 15, grass.Corners.Sum(r => r.Count(c => c == 3)));
        // painted corners are for themselves
        Assert.Equal(21, PaintFill.Corners(paint, fixture.Pixels, 384, 384, 1, false, stop)!.Corners.Sum(r => r.Count(c => c == 3)));
        Assert.True(PaintFill.Corners(paint, fixture.Pixels, 384, 384, -1, false, stop)!.IsEmpty);
        Assert.Null(PaintFill.Corners(paint, fixture.Pixels, 384, 384, 0, false, stop));
        Assert.Null(PaintFill.Corners(paint, fixture.Pixels, 768, 384, 0, false, stop));
        Assert.Throws<ArgumentException>(() => PaintFill.Corners(paint, fixture.Pixels, 384, 384, 2, false, stop));
        var fine = new PaintStroke(paint, fixture.Pixels, 1, 100, 0, 100, false).To(384, 384);
        Assert.Throws<ArgumentException>(() => PaintFill.Corners(fine, fixture.Pixels, 384, 384, 2, false, stop)); // also over fine paint
    }

    [Fact]
    public void A_fine_fill_over_painted_corners_leaves_no_rim_of_the_old()
    {
        using var fixture = new PaintFixture("blend");
        var paint = new PaintStroke(fixture.With(PaintFixture.Road, PaintFixture.Earth), fixture.Pixels, 0, 300, 50, 100, true)
            .To(384, 384);
        // everything that isn't road, whatever its colour
        var filled = PaintFill.Pixels(paint, fixture.Colours, 700, 700, 1, new(100, Everywhere: true), Stop)!;
        int own = filled.Sources.IndexOf(PaintEdits.OwnGround(fixture.Ground.Stamp));
        for (int x = 1; x < 768; x += 3)
            if (CornerPaint.Any(filled, x / 256, 1))
                // so no corner shows from below either
                Assert.Equal((0, 0), (PaintFixture.Share(filled, own, x, 384), PaintFixture.Share(filled, -1, x, 384)));
        Assert.Equal(fixture.At(paint, 384, 384), fixture.At(filled, 384, 384));
        // and the road itself is changed on its corners
        var road = PaintFill.Pixels(paint, fixture.Colours, 384, 384, 1, new(), Stop)!;
        Assert.Same(paint.Tile(1, 1), road.Tile(1, 1));
        Assert.Equal(paint.Corners.Sum(r => r.Count(c => c == 2)), road.Corners.Sum(r => r.Count(c => c == 3)));
    }

    [Theory, InlineData(100), InlineData(50)]
    public void A_fine_fill_with_the_original_takes_the_paint_off_the_corners(int strength)
    {
        using var fixture = new PaintFixture("blend");
        var paint = new PaintStroke(fixture.With(PaintFixture.Road), fixture.Pixels, 0, 300, 50, 100, true).To(384, 384);
        var filled = PaintFill.Pixels(paint, fixture.Colours, 384, 384, -1, new(Strength: strength), Stop)!;
        if (strength == 100)
        {
            Assert.True(filled.IsEmpty);
            return;
        }
        int own = filled.Sources.IndexOf(PaintEdits.OwnGround(fixture.Ground.Stamp));
        Assert.Equal((128, 127), (PaintFixture.Share(filled, own, 384, 384), PaintFixture.Share(filled, 0, 384, 384)));
    }

    [Fact]
    public void Where_the_original_was_brought_back_over_corners_it_is_filled_like_the_rest_of_it()
    {
        using var fixture = new PaintFixture("blend");
        var paint = new PaintStroke(fixture.With(PaintFixture.Road, PaintFixture.Earth), fixture.Pixels, 0, 300, 50, 100, true)
            .To(640, 640);
        paint = new PaintStroke(paint, fixture.Pixels, -1, 900, 0, 100, false).To(640, 640);
        fixture.AssertLooksSame(null, paint);
        var filled = PaintFill.Pixels(paint, fixture.Colours, 640, 640, 1, new(100), Stop)!;
        Assert.Equal((255, 255), (PaintFixture.Share(filled, 1, 640, 640), PaintFixture.Share(filled, 1, 700, 300)));
        Assert.Null(PaintFill.Pixels(paint, fixture.Colours, 640, 640, -1, new(100), Stop));
    }

    [Fact]
    public void A_fill_by_corners_changes_the_original_that_was_brought_back_over_them()
    {
        using var fixture = new PaintFixture("blend");
        var stop = Stop;
        var paint = new PaintStroke(fixture.With(PaintFixture.Road, PaintFixture.Earth), fixture.Pixels, 0, 700, 50, 100, true)
            .To(384, 384);
        paint = new PaintStroke(paint, fixture.Pixels, -1, 200, 0, 100, false).To(384, 384);
        Assert.Equal(fixture.Pixels.At(null, 384, 384), fixture.Pixels.At(paint, 384, 384));
        var filled = PaintFill.Corners(paint, fixture.Pixels, 384, 384, 1, false, stop)!;
        Assert.Equal((255, 0), (PaintFixture.Share(filled, 1, 384, 384), PaintFixture.Share(filled, 1, 384, 500)));
        Assert.Equal(paint.Corners, filled.Corners); // what lies around it stays
        Assert.Null(PaintFill.Corners(paint, fixture.Pixels, 384, 384, -1, false, stop)); // it is the original already
    }

    [Fact]
    public void A_fill_leaves_alone_what_its_picture_or_ground_does_not_reach()
    {
        using var fixture = EditFixture([.. Enumerable.Repeat("gggggggg", 6)]);
        fixture.Tiny.Write("data/clear.tga", TinyClient.Tga(256, 256, 0xFF112233, clear: 64));
        var start = fixture.With(new(PaintKind.Picture, ["data/clear.tga"], 256, 256, 256, 256),
            PaintEdits.OwnGround(fixture.Ground.Stamp) with { X = 600 }, PaintEdits.OwnGround(fixture.Ground.Stamp) with { X = 5000 });
        var filled = Fill(fixture, start, 900, 700)!;
        Assert.Equal((255, 0, 0),
            (PaintFixture.Share(filled, 0, 400, 400), PaintFixture.Share(filled, 0, 260, 400), PaintFixture.Share(filled, 0, 700, 400)));
        filled = Fill(fixture, start, 900, 700, source: 1)!;
        Assert.Equal((255, 0), (PaintFixture.Share(filled, 1, 1024 - 601, 400), PaintFixture.Share(filled, 1, 1024 - 600, 400)));
        Assert.Null(Fill(fixture, start, 900, 700, source: 2)); // it doesn't reach here at all
    }
}
