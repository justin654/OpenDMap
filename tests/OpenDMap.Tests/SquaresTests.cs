using OpenDMap.Editing;

namespace OpenDMap.Tests;

/// <summary>Paint in whole squares: each of them is new all over, or as it was.</summary>
public class SquaresTests : PaintToolTestBase
{
    private const int Side = 16;
    private static readonly PaintSource Red = WaterEdits.Flat with { Tint = 0xFFD02040 };

    private void Take(PaintSource source, string name) => (tool.Source, tool.SourceName) = (source, name);

    /// <summary>For every square: how many of its pixels look different now.</summary>
    private int[] Changed(GroundPaint? before) =>
        [.. Enumerable.Range(0, 9).SelectMany(i => InTile(before, i % 3, i / 3))];

    private int[] InTile(GroundPaint? before, int column, int row)
    {
        int[] changed = new int[256 / Side * (256 / Side)];
        byte[] was = fixture.Tile(before, column, row), now = fixture.Tile(Paint, column, row);
        for (int i = 0; i < 256 * 256; i++)
            if (!was.AsSpan(i * 4, 4).SequenceEqual(now.AsSpan(i * 4, 4)))
                changed[i / 256 / Side * (256 / Side) + i % 256 / Side]++;
        return changed;
    }

    private void AssertSquares(GroundPaint? before)
    {
        Assert.Equal([0, Side * Side], Changed(before).Distinct().Order());
        Assert.Empty(refused);
    }

    [Theory, InlineData(PaintShape.Brush, false), InlineData(PaintShape.Brush, true), InlineData(PaintShape.Area, false),
        InlineData(PaintShape.Area, true)]
    public void Brush_and_area(PaintShape shape, bool water)
    {
        Open("mud", ground: WaterFiles.Whole, water: true);
        if (water)
            Take(Red, "Water");
        (tool.Shape, tool.Squares, tool.Soft) = (shape, true, 100);
        Drag(At(301, 303), At(405, 377));
        AssertSquares(null);
        tool.Squares = false;
        Drag(At(301, 303), At(405, 377));
        Assert.Contains(Changed(null), n => n is > 0 and < Side * Side);
    }

    [Theory, InlineData(1), InlineData(2), InlineData(5)]
    public void A_click_of_the_brush(int size)
    {
        Open("mud", ground: WaterFiles.Whole);
        (tool.Squares, tool.Size) = (true, size);
        for (int i = 0; i < Side; i += 5)
        {
            Drag(At(384 + i, 384 + i));
            AssertSquares(null);
            editor.Undo();
        }
    }

    [Fact]
    public void The_brush_shows_the_squares_it_takes()
    {
        Open("mud", ground: WaterFiles.Whole);
        tool.Squares = true;
        for (int i = 0; i < 60; i++)
        {
            tool.Size = 1 + i % 7;
            var at = At(300 + i * 2.3, 360 + i * 1.7);
            tool.Move(at);
            var shown = from row in tool.Preview.Brush!.Value.Rows
                from left in Enumerable.Range(row.Left / Side, (row.Right - row.Left) / Side)
                select (left, row.Top / Side);
            Drag(at);
            Assert.Equal(Painted().Order(), shown.Order());
            editor.Undo();
        }

        IEnumerable<(int X, int Y)> Painted() => from y in Enumerable.Range(0, 48)
            from x in Enumerable.Range(0, 48)
            where PaintFixture.Share(Paint!, 0, x * Side, y * Side) > 0
            select (x, y);
    }

    [Theory, InlineData(true, 30), InlineData(true, 100), InlineData(false, 30), InlineData(false, 100)]
    public void Fill_around_a_soft_pond(bool water, int soft)
    {
        Open("mud", ground: WaterFiles.Whole, water: true);
        Take(WaterFiles.Look, "Water");
        (tool.Size, tool.Soft) = (6, soft);
        Drag(At(384, 384));
        var (pond, middle) = (Paint, fixture.At(Paint, 384, 384));
        Take(water ? Red : PaintFixture.Road, "new");
        (tool.Shape, tool.Squares, tool.Tolerance) = (PaintShape.Fill, true, 100);
        Drag(At(20, 20));
        AssertSquares(pond);
        Assert.Equal(middle, fixture.At(Paint, 384, 384));
        Assert.NotEqual(fixture.At(pond, 110, 110), fixture.At(Paint, 110, 110));
        Assert.Single(Enumerable.Range(6, 6).Select(i => fixture.At(Paint, i * Side, 110)[3]).Distinct());
    }

    [Fact]
    public void Fill_gives_a_pond_another_look_without_a_rest_of_the_old_one()
    {
        Open("mud", ground: WaterFiles.Whole, water: true);
        Take(WaterFiles.Look, "Water");
        (tool.Size, tool.Soft) = (5, 80);
        Drag(At(384, 384));
        var pond = Paint;
        Take(Red, "Water");
        (tool.Shape, tool.Squares) = (PaintShape.Fill, true);
        Drag(At(384, 384));
        AssertSquares(pond);
        Assert.Equal([Red], WaterEdits.LooksOn(Paint).Where(look => Paint!.Water!.Tiles.SelectMany(row => row)
            .Any(tile => tile?.Parts.Any(part => Paint.Water.Sources[part.Source] == look) == true)));
        Drag(At(384, 384, right: true));
        Assert.Null(Paint);
    }

    /// <summary>There the press is on a square that is mostly pond, but shows the land.</summary>
    [Fact]
    public void Fill_from_the_shore()
    {
        Open("mud", ground: WaterFiles.Whole, water: true);
        Take(WaterFiles.Look, "Water");
        (tool.Size, tool.Soft) = (6, 100);
        Drag(At(384, 384));
        Take(PaintFixture.Earth, "earth");
        (tool.Shape, tool.Squares, tool.Tolerance) = (PaintShape.Fill, true, 100);
        for (int x = 200; x < 384; x += 7)
        {
            Drag(At(x, 384));
            Assert.StartsWith("Fill", editor.UndoName);
            editor.Undo();
        }
        Assert.Empty(refused);
    }

    private void Pond(int x, int y, int size, int soft, int strength = 100)
    {
        (tool.Shape, tool.Squares, tool.Size, tool.Soft, tool.Strength) = (PaintShape.Brush, false, size, soft, strength);
        Drag(At(x, y));
        (tool.Shape, tool.Squares, tool.Strength, tool.Tolerance) = (PaintShape.Fill, true, 100, 100);
    }

    private int ShareOf(PaintSource source, GroundPaint paint, int x, int y) =>
        PaintFixture.Share(paint, paint.Sources.IndexOf(source), x, y);

    [Theory, InlineData(false), InlineData(true)]
    public void Fill_leaves_a_patch_that_it_goes_around(bool everywhere)
    {
        Open("mud", ground: WaterFiles.Whole, water: true);
        Pond(384, 384, 3, 50);
        var patch = fixture.At(Paint, 384, 384);
        Take(PaintFixture.Earth, "earth");
        Drag(At(20, 20, shift: everywhere));
        Assert.Equal(patch, fixture.At(Paint, 384, 384));
        Assert.Equal(255, ShareOf(PaintFixture.Earth, Paint!, 100, 384));
        Take(PaintFixture.Grass, "grass");
        Drag(At(20, 20, right: true, shift: everywhere));
        Assert.Equal(patch, fixture.At(Paint, 384, 384));
    }

    [Fact]
    public void An_island_stays_dry()
    {
        Open("mud", ground: WaterFiles.Whole, water: true);
        Take(WaterFiles.Look, "Water");
        Pond(384, 384, 9, 0);
        (tool.Shape, tool.Squares, tool.Size) = (PaintShape.Brush, false, 2);
        Drag(At(384, 384, right: true));
        tool.Shape = PaintShape.Fill;
        tool.Squares = true;
        var dry = fixture.At(null, 384, 384);
        Assert.Equal(dry, fixture.At(Paint, 384, 384));
        Take(Red, "Water");
        Drag(At(200, 384));
        Assert.Equal(255, ShareOf(Red, Paint!.Water!, 200, 384));
        Assert.Equal(dry, fixture.At(Paint, 384, 384));
    }

    /// <summary>Under the second paint is still some of the first, which is what is filled.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void What_shows_more_than_the_filled_stays(bool water)
    {
        Open("mud", ground: WaterFiles.Whole, water: true);
        Take(water ? WaterFiles.Look : PaintFixture.Road, "first");
        Pond(384, 384, 9, 0);
        Take(water ? Red : PaintFixture.Earth, "second");
        Pond(520, 384, 3, 0, strength: 60);
        var before = fixture.At(Paint, 520, 384);
        Take(water ? WaterFiles.Look with { Tint = 0xFF20D040 } : PaintFixture.Grass, "third");
        Drag(At(200, 384));
        Assert.NotEqual(fixture.At(null, 200, 384), fixture.At(Paint, 200, 384));
        Assert.Equal(before, fixture.At(Paint, 520, 384));
        Drag(At(200, 384, right: true));
        Assert.Equal(before, fixture.At(Paint, 520, 384));
    }

    [Theory, InlineData(false, false), InlineData(false, true), InlineData(true, false), InlineData(true, true)]
    public void A_pond_keeps_the_squares_that_are_mostly_water(bool painted, bool water)
    {
        Open("mud", ground: WaterFiles.Whole, water: true);
        (tool.Size, tool.Soft) = (40, 0);
        if (painted)
            Drag(At(384, 384));
        Take(WaterFiles.Look, "Water");
        Pond(384, 384, 5, 0);
        var mostly = Wet(Paint!, Side * Side / 2 + 1);
        Take(water ? Red : PaintFixture.Earth, "new");
        Drag(At(20, 384));
        Assert.Equal(mostly, Wet(Paint!, 1));

        int[] Wet(GroundPaint paint, int least)
        {
            byte[][] tiles = [.. Enumerable.Range(0, 9).Select(i => paint.Water!.Tile(i % 3, i / 3)?.Parts
                .FirstOrDefault(p => p.Source == 0).Weight is { } weight ? PaintFixture.Raw(weight) : new byte[256 * 256])];
            return [.. Enumerable.Range(0, 48 * 48).Where(square => Enumerable.Range(0, Side * Side).Count(i =>
            {
                int x = square % 48 * Side + i % Side, y = square / 48 * Side + i / Side;
                return tiles[y / 256 * 3 + x / 256][y % 256 * 256 + x % 256] >= 128;
            }) >= least)];
        }
    }

    /// <summary>The original is less than half there, but still more than each of the two over it.</summary>
    [Fact]
    public void Fill_spreads_below_two_thin_paints()
    {
        Open("mud", ground: WaterFiles.Whole);
        Pond(384, 384, 9, 0, strength: 30);
        Take(PaintFixture.Earth, "earth");
        Pond(384, 384, 9, 0, strength: 30);
        Take(PaintFixture.Grass, "grass");
        Drag(At(384, 384));
        Assert.Equal(255, ShareOf(PaintFixture.Grass, Paint!, 250, 384));
        Assert.Equal(255, ShareOf(PaintFixture.Grass, Paint!, 40, 384));
    }

    [Theory, InlineData(100), InlineData(40)]
    public void Land_in_place_of_a_soft_pond_has_no_soft_edge(int strength)
    {
        Open("mud", ground: WaterFiles.Whole, water: true);
        Take(WaterFiles.Look, "Water");
        Pond(384, 384, 6, 100);
        var pond = Paint!;
        Take(PaintFixture.Earth, "earth");
        tool.Strength = strength;
        Drag(At(384, 384));
        int most = (strength * 255 + 50) / 100;
        int filled = 0;
        for (int y = 200; y < 570; y += 3)
            for (int x = 170; x < 600; x += 3)
            {
                // what is seen of the land, below the rest of the water
                int left = Paint!.Water is { } water ? PaintFixture.Share(water, 0, x, y) : 0;
                int old = (255 - ShareOf(PaintFixture.Earth, Paint, x, y)) * (255 - left) / 255;
                int was = 255 - PaintFixture.Share(pond.Water!, 0, x, y);
                if (Math.Abs(old - was) <= 2 && was > 5)
                    continue;
                Assert.InRange(old, was * (255 - most) / 255 - 3, was * (255 - most) / 255 + 3);
                filled++;
            }
        Assert.InRange(filled, 3000, 9000);
    }

    /// <summary>The tick is grey there.</summary>
    [Theory, InlineData(PaintShape.Brush), InlineData(PaintShape.Area), InlineData(PaintShape.Fill)]
    public void Land_on_corners_has_none_not_even_in_the_water(PaintShape shape)
    {
        Open("blend", water: true);
        Take(WaterFiles.Look, "Water");
        Pond(384, 384, 7, 60);
        Take(PaintFixture.Earth, "earth");
        (tool.Shape, tool.Size) = (shape, 2);
        var results = new List<GroundPaint?>();
        foreach (bool squares in (bool[])[false, true])
        {
            tool.Squares = squares;
            Drag(At(384, 384), At(420, 400));
            results.Add(Paint);
            editor.Undo();
        }
        AssertSame(results[0], results[1]);
        Assert.NotSame(results[0], Paint);
    }

    [Theory, MemberData(nameof(Grounds))]
    public void On_every_ground(string map, bool fine)
    {
        Open(map, fine);
        var before = editor.State;
        tool.Squares = true;
        foreach (var shape in (PaintShape[])[PaintShape.Brush, PaintShape.Area, PaintShape.Fill])
        {
            tool.Shape = shape;
            Drag(At(300, 300), At(420, 380));
            Assert.NotNull(Paint);
            Drag(At(300, 300, right: true), At(420, 380, right: true));
            editor.Undo();
            editor.Undo();
            Assert.Same(before, editor.State);
        }
        Assert.Empty(refused);
    }
}
