using OpenDMap.Editing;

namespace OpenDMap.Tests;

public class PaintTests
{
    private const int Count = PaintPlane.Count;

    private static byte[] Flat(int value)
    {
        byte[] cover = new byte[Count];
        cover.AsSpan().Fill((byte)value);
        return cover;
    }

    private static byte[] Random(Random random, int least = 0)
    {
        byte[] cover = new byte[Count];
        for (int i = 0; i < Count; i++)
            cover[i] = (byte)random.Next(least, 256);
        return cover;
    }

    private static byte[][] Shares(PaintTile? tile, int sources)
    {
        var shares = Enumerable.Range(0, sources).Select(_ => new byte[Count]).ToArray();
        foreach (var part in tile?.Parts ?? [])
            part.Weight.Read(shares[part.Source]);
        return shares;
    }

    /// <summary>Every pixel has 255 in all, so neither more than that nor a share twice.</summary>
    private static void AssertWhole(PaintTile? tile)
    {
        if (tile is null)
            return;
        Assert.NotEmpty(tile.Parts);
        Assert.Equal(tile.Parts.Length, tile.Parts.Select(p => p.Source).Distinct().Count());
        int[] sums = new int[Count];
        foreach (var part in tile.Parts)
        {
            byte[] raw = PaintFixture.Raw(part.Weight);
            Assert.True(raw.AsSpan().ContainsAnyExcept((byte)0));
            for (int i = 0; i < Count; i++)
                sums[i] += raw[i];
        }
        Assert.True(sums.Max() <= 255);
    }

    [Fact]
    public void The_shares_of_a_pixel_are_always_255_together()
    {
        var random = new Random(3);
        PaintTile? tile = null;
        for (int i = 0; i < 60; i++)
        {
            tile = random.Next(3) switch
            {
                0 => TileEdits.Put(tile, random.Next(-1, 4), Random(random)),
                1 => TileEdits.Replace(tile, random.Next(-1, 4), random.Next(-1, 4), Random(random)),
                _ => Stamp(tile),
            };
            AssertWhole(tile);
        }

        PaintTile? Stamp(PaintTile? on)
        {
            byte[] first = Random(random), second = new byte[Count];
            for (int i = 0; i < Count; i++)
                second[i] = (byte)random.Next(256 - first[i]);
            return TileEdits.Put(on, [(random.Next(-1, 2), first), (random.Next(2, 4), second)]);
        }
    }

    [Theory]
    [InlineData(1, 183)]
    [InlineData(10, 41)]
    [InlineData(100, 1)]
    public void A_weak_brush_comes_to_its_end_and_back(int strength, int passes)
    {
        byte[] cover = Flat((strength * 255 + 50) / 100);
        PaintTile? tile = null;
        int there = 0;
        for (; there < passes && !(tile?.Parts is [{ } only] && ReferenceEquals(only.Weight, PaintPlane.Full)); there++)
            tile = TileEdits.Put(tile, 0, cover);
        Assert.Same(PaintPlane.Full, Assert.Single(tile!.Parts).Weight);
        Assert.Same(tile, TileEdits.Put(tile, 0, cover));
        for (int back = 0; back < passes && tile is not null; back++)
            tile = TileEdits.Put(tile, -1, cover);
        Assert.Null(tile);
    }

    /// <summary>Rounding must not add up. The limits were measured; for covers from 26 on it is less.</summary>
    [Theory]
    [InlineData(0, 6)]
    [InlineData(26, 4)]
    public void Many_strokes_stay_near_exact_arithmetic(int least, int limit)
    {
        var random = new Random(7);
        PaintTile? tile = null;
        double[][] exact = [.. Enumerable.Range(0, 4).Select(_ => new double[Count])];
        for (int stroke = 0; stroke < 25; stroke++)
        {
            byte[] cover = Random(random, least);
            int source = random.Next(4);
            tile = TileEdits.Put(tile, source, cover);
            for (int s = 0; s < 4; s++)
                for (int i = 0; i < Count; i++)
                    exact[s][i] += ((s == source ? 255 : 0) - exact[s][i]) * cover[i] / 255;
        }
        var shares = Shares(tile, 4);
        double off = Enumerable.Range(0, 4).Max(s => Enumerable.Range(0, Count).Max(i => Math.Abs(shares[s][i] - exact[s][i])));
        Assert.InRange(off, 0, limit);
    }

    [Fact]
    public void Nothing_new_gives_the_same_object_back()
    {
        var tile = TileEdits.Put(null, 2, Random(new(1)))!;
        Assert.Same(tile, TileEdits.Put(tile, 1, Flat(0)));
        Assert.Same(tile, TileEdits.Replace(tile, 5, 1, Flat(200))); // 5 has no share
        Assert.Same(tile, TileEdits.Replace(tile, 2, 2, Flat(200)));
        Assert.Null(TileEdits.Put(null, -1, Flat(255)));
        Assert.Null(TileEdits.Put(null, 1, Flat(0)));
        Assert.Null(TileEdits.Replace(null, 3, 1, Flat(255)));
        Assert.Null(TileEdits.Put(tile, -1, Flat(255)));

        // a part that keeps its share keeps its plane
        var two = TileEdits.Replace(tile, -1, 0, Flat(100))!;
        Assert.Same(tile.Parts[0].Weight, two.Parts.Single(p => p.Source == 2).Weight);
    }

    [Fact]
    public void Several_get_what_their_covers_say()
    {
        var full = TileEdits.Put(null, 0, Flat(255));
        var tile = TileEdits.Put(full, [(1, Flat(51)), (2, Flat(102)), (-1, Flat(51))]);
        var shares = Shares(tile, 3);
        Assert.Equal((51, 51, 102), (shares[0][9], shares[1][9], shares[2][9]));
        Assert.Throws<OverflowException>(() => TileEdits.Put(full, [(1, Flat(200)), (2, Flat(56))]));
        Assert.Throws<ArgumentException>(() => TileEdits.Put(full, 1, new byte[100]));
    }

    [Fact]
    public void An_equal_source_is_taken_again()
    {
        using var fixture = new PaintFixture("mud");
        var (paint, first) = PaintEdits.With(fixture.None, PaintFixture.Grass);
        var (same, again) = PaintEdits.With(paint, new(PaintKind.Texture, ["DATA\\map\\puzzle\\grass\\grass000.tga"]));
        Assert.Equal((0, 0), (first, again));
        Assert.Same(paint, same);
        Assert.Equal(1, PaintEdits.With(paint, PaintSource.Hole).Source);
    }

    [Fact]
    public void A_line_is_the_same_in_one_move_or_in_ten()
    {
        using var fixture = new PaintFixture("mud");
        var paint = fixture.With(PaintFixture.Grass);
        var once = new PaintStroke(paint, fixture.Pixels, 0, 150, 60, 70, false);
        once.To(100, 80);
        var straight = once.To(900, 580);
        var often = new PaintStroke(paint, fixture.Pixels, 0, 150, 60, 70, false);
        var steps = paint;
        for (int i = 0; i <= 10; i++)
            steps = often.To(100 + i * 80, 80 + i * 50);
        steps = often.To(500, 330); // back over itself
        AssertNear(straight, steps, 0, 1);
        Assert.Equal(179, PaintFixture.Share(straight, 0, 500, 330)); // 70 of 100, not more where it went twice

        static void AssertNear(GroundPaint a, GroundPaint b, int source, int off)
        {
            for (int row = 0; row < a.Rows; row++)
                for (int column = 0; column < a.Columns; column++)
                    Assert.InRange(Shares(a.Tile(column, row), 1)[source]
                        .Zip(Shares(b.Tile(column, row), 1)[source], (x, y) => Math.Abs(x - y)).Max(), 0, off);
        }
    }

    [Fact]
    public void The_brush_is_twice_as_wide_as_high_and_soft_at_its_rim()
    {
        using var fixture = new PaintFixture("mud");
        var paint = new PaintStroke(fixture.With(PaintFixture.Grass), fixture.Pixels, 0, 200, 50, 100, false).To(400, 300);
        Assert.Equal(255, PaintFixture.Share(paint, 0, 400, 300));
        Assert.Equal(255, PaintFixture.Share(paint, 0, 448, 300)); // the core
        Assert.InRange(PaintFixture.Share(paint, 0, 474, 300), 110, 145); // halfway over the rim
        Assert.InRange(PaintFixture.Share(paint, 0, 400, 337), 110, 145);
        Assert.Equal((0, 0), (PaintFixture.Share(paint, 0, 501, 300), PaintFixture.Share(paint, 0, 400, 351)));
    }

    [Fact]
    public void The_original_comes_back_and_a_stroke_beside_the_ground_is_nothing()
    {
        using var fixture = new PaintFixture("mud");
        var start = fixture.With(PaintFixture.Grass);
        var paint = new PaintStroke(start, fixture.Pixels, 0, 300, 50, 100, false).To(400, 300);
        Assert.False(paint.IsEmpty);
        var back = new PaintStroke(paint, fixture.Pixels, -1, 500, 0, 100, false).To(400, 300);
        Assert.True(back.IsEmpty);
        Assert.Null(PaintEdits.SetPaint(fixture.State, back).Paint);
        Assert.Same(fixture.State, PaintEdits.SetPaint(fixture.State, back));

        var beside = new PaintStroke(start, fixture.Pixels, 0, 100, 50, 100, false);
        Assert.Same(start, beside.To(-500, -500));
        Assert.Same(start, beside.To(-1e12, 1e12));
        Assert.Same(start, new PaintStroke(start, fixture.Pixels, -1, 100, 50, 100, false).To(300, 300));
        Assert.Same(start, new PaintStroke(start, fixture.Pixels, 0, 100, 50, 0, false).To(300, 300));
    }

    [Fact]
    public void A_stroke_costs_undo_only_what_it_changes()
    {
        using var fixture = new PaintFixture("mud");
        var editor = new MapEditor(fixture.State);
        var paint = new PaintStroke(fixture.With(PaintFixture.Grass), fixture.Pixels, 0, 100, 50, 100, false).To(300, 300);
        long planes = paint.Tiles.SelectMany(r => r).Where(t => t is not null).Sum(t => t!.Parts.Sum(p => (long)p.Weight.Bytes));
        Assert.InRange(planes, 100, 20_000);
        // there is room for the first and for one that touches only another row, not for all twice
        editor.Apply("Paint", s => PaintEdits.SetPaint(s, paint));
        var second = new PaintStroke(paint, fixture.Pixels, 0, 60, 0, 100, false).To(900, 700);
        Assert.Same(paint.Tile(1, 1), second.Tile(1, 1));
        Assert.True(paint.Tiles[1] == second.Tiles[1] && paint.Tiles[2] != second.Tiles[2]);
        editor.Apply("Paint", s => PaintEdits.SetPaint(s, second));
        editor.Undo();
        Assert.Same(paint, editor.State.Paint);
        editor.Undo();
        Assert.Null(editor.State.Paint);
    }

    [Fact]
    public void The_largest_map_is_painted_like_a_small_one()
    {
        // 2028 x 2028 cells
        using var fixture = new PaintFixture("mud", TinyClient.Ground("ani/mud.ani", 1014, 507, _ => 0));
        Assert.Equal((507, 254), (fixture.None.Columns, fixture.None.Rows));
        var stroke = new PaintStroke(fixture.With(PaintFixture.Grass), fixture.Pixels, 0, 640, 50, 100, false);
        stroke.To(129_000, 64_000);
        var paint = stroke.To(129_790, 64_890);
        Assert.Equal((255, 0), (PaintFixture.Share(paint, 0, 129_700, 64_800), PaintFixture.Share(paint, 0, 100, 100)));
        Assert.Equal(0, PaintFixture.Share(paint, 0, 129_700, 64_900)); // the last row of tiles hangs over the ground
        Assert.True(paint.Tiles[0] == fixture.None.Tiles[0]);
        Assert.InRange(paint.Tiles.SelectMany(r => r).Count(t => t is not null), 6, 30);
    }

    [Fact]
    public void An_area_paints_just_its_cells()
    {
        using var fixture = new PaintFixture("mud");
        var (places, paint) = (fixture.State.Places, fixture.With(PaintFixture.Grass));
        var stop = Stop;
        CellRect area = new(6, 9, 8, 13);
        var hard = PaintEdits.Area(paint, fixture.Pixels, places, area, 0, 0, 100, false, stop);
        for (int y = 2; y < 768; y += 5)
            for (int x = 3; x < 1024; x += 7)
            {
                var (cx, cy) = places.CellAt(fixture.Ground.Place.Left + x + 0.5, fixture.Ground.Place.Top + y + 0.5);
                Assert.Equal(cx is >= 6 and <= 8 && cy is >= 9 and <= 13 ? 255 : 0, PaintFixture.Share(hard, 0, x, y));
            }
        // two beside each other leave no line
        var two = PaintEdits.Area(hard, fixture.Pixels, places, new(9, 9, 11, 13), 0, 0, 100, false, stop);
        var one = PaintEdits.Area(paint, fixture.Pixels, places, new(6, 9, 11, 13), 0, 0, 100, false, stop);
        for (int row = 0; row < 3; row++)
            for (int column = 0; column < 4; column++)
                Assert.Equal(Shares(one.Tile(column, row), 1)[0], Shares(two.Tile(column, row), 1)[0]);
        // a soft one stays inside
        var soft = PaintEdits.Area(paint, fixture.Pixels, places, area, 0, 100, 100, false, stop);
        for (int row = 0; row < 3; row++)
            for (int column = 0; column < 4; column++)
                Assert.True(Shares(soft.Tile(column, row), 1)[0].Zip(Shares(hard.Tile(column, row), 1)[0]).All(p => p.First <= p.Second));

        Assert.Same(paint, PaintEdits.Area(paint, fixture.Pixels, places, new(500, 500, 510, 510), 0, 0, 100, false, stop));
        Assert.Same(paint, PaintEdits.Area(paint, fixture.Pixels, places, new(5, 5, 4, 4), 0, 0, 100, false, stop));
        Assert.True(PaintEdits.Area(hard, fixture.Pixels, places, area, -1, 0, 100, false, stop).IsEmpty);
        Assert.ThrowsAny<OperationCanceledException>(() => PaintEdits.Area(paint, fixture.Pixels, places, area, 0, 0, 100,
            false, new(true)));
    }

    [Fact]
    public void A_picture_over_the_whole_ground_makes_holes_where_it_is_clear()
    {
        using var fixture = new PaintFixture("mud");
        fixture.Tiny.Write("data/whole.tga", TinyClient.Tga(512, 384, 0xFF204060, clear: 20));
        var picture = new PaintSource(PaintKind.Picture, ["data/whole.tga"], 0, 0, 1024, 768);
        double last = 0;
        var paint = PaintEdits.WholeGround(fixture.None, picture, fixture.Pixels, new Told(p => last = Math.Max(last, p)),
            Stop);
        Assert.Equal(1, last);
        Assert.Equal([0x60, 0x40, 0x20, 255], fixture.At(paint, 500, 300));
        Assert.Equal(0, fixture.At(paint, 10, 300)[3]);
        Assert.Equal(0, PaintFixture.Share(paint, -1, 10, 300));
        Assert.All(paint.Tiles.SelectMany(r => r), AssertWhole);
        Assert.ThrowsAny<OperationCanceledException>(() => PaintEdits.WholeGround(fixture.None, picture, fixture.Pixels, null, new(true)));
    }

    /// <summary>They need pixels: with "corners" on, softness and strength count just the same.</summary>
    [Fact]
    public void Where_corners_can_not_take_it_an_area_is_soft_and_weak_too()
    {
        foreach (var (map, source) in new[] { ("mud", PaintFixture.Grass),
            ("blend", new(PaintKind.Picture, ["data/red.tga"], 0, 0, 768, 768)),
            ("blend", new(PaintKind.Ground, ["map/puzzle/mud.pul"], Width: 128)) })
        {
            using var fixture = new PaintFixture(map);
            GroundPaint Area(bool corners) =>
                PaintEdits.Area(fixture.With(source), fixture.Pixels, fixture.State.Places, new(4, 6, 11, 15), 0, 100, 50, corners,
                Stop);
            var (paint, same) = (Area(true), Area(false));
            Assert.False(paint.IsEmpty);
            Assert.True(PaintFile.Same(same, paint));
            Assert.InRange(paint.Tiles.SelectMany(r => r).OfType<PaintTile>().Max(t => PaintFixture.Raw(t.Parts[0].Weight).Max()),
                100, 128);
        }
    }

    /// <summary>
    /// A picture taken from the map with the pipette, and ground taken "from here": neither makes holes where it has nothing.
    /// </summary>
    [Fact]
    public void A_stroke_and_an_area_leave_alone_what_their_source_does_not_reach()
    {
        using var fixture = new PaintFixture("mud", TinyClient.Ground("ani/test.ani", 8, 6, _ => 0)); // red
        fixture.Tiny.Write("data/half.tga", TinyClient.Tga(200, 200, 0xFF112233, clear: 50));
        var paint = fixture.With(new(PaintKind.Picture, ["data/half.tga"], 300, 300, 200, 200),
            PaintEdits.OwnGround(fixture.Ground.Stamp) with { X = -400 });
        foreach (int source in new[] { 0, 1 })
        {
            var stroke = new PaintStroke(paint, fixture.Pixels, source, 500, 0, 100, false);
            stroke.To(200, 400);
            var area = PaintEdits.Area(paint, fixture.Pixels, fixture.State.Places, new(-50, -50, 50, 50), source, 0, 100, false,
                Stop);
            foreach (var painted in new[] { stroke.To(700, 400), area })
                for (int x = 120; x < 760; x += 5)
                {
                    Assert.Equal(255, fixture.At(painted, x, 400)[3]);
                    Assert.Equal(source == 0 ? x is >= 350 and < 450 : x >= 400, PaintFixture.Share(painted, source, x, 400) == 255);
                }
        }
        Assert.Same(paint, new PaintStroke(paint, fixture.Pixels, 0, 100, 50, 100, false).To(900, 100));
    }
}
