using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>Water is painted over the ground, which stays as it is below.</summary>
public class WaterTests : PaintToolTestBase
{
    private void OpenWater(string map = "mud", bool fine = false, byte[]? ground = null)
    {
        Open(map, fine, ground, water: true);
        TakeWater();
    }

    private void TakeWater() => Take(WaterFiles.Look, "Water");
    private void TakeEarth() => Take(PaintFixture.Earth, "earth");
    private void Take(PaintSource source, string name) => (tool.Source, tool.SourceName) = (source, name);

    private byte[] Seen(double x, double y) => fixture.At(Paint, (int)x, (int)y);
    private bool IsWet(double x, double y) => Seen(x, y).SequenceEqual(WaterFiles.Pixel);

    [Theory, MemberData(nameof(Grounds))]
    public void What_was_painted_is_there_again_when_the_water_goes(string map, bool fine)
    {
        OpenWater(map, fine);
        TakeEarth();
        Drag(At(200, 300), At(500, 300));
        var land = Paint;
        TakeWater();
        var before = editor.State;
        Drag(At(200, 300), At(500, 300));
        Assert.True(IsWet(350, 300));
        AssertSame(land, Paint! with { Water = null });
        AssertUndone("Paint Water", before);
        tool.Size = 20;
        Drag(At(200, 300, right: true), At(500, 300, right: true));
        Assert.Equal("Erase Water", editor.UndoName);
        AssertSame(land, Paint);
        Assert.Empty(refused);
    }

    [Theory, MemberData(nameof(Grounds))]
    public void Land_takes_the_water_away_only_where_it_is_seen(string map, bool fine)
    {
        OpenWater(map, fine);
        (tool.Size, tool.Soft) = (8, 0);
        Drag(At(384, 384));
        TakeEarth();
        tool.Size = 3;
        tool.SeesWater = false;
        Drag(At(384, 384));
        Assert.True(IsWet(384, 384));
        editor.Undo();
        tool.SeesWater = true;
        Drag(At(384, 384));
        Assert.Equal(255, Seen(384, 384)[3]);
        Assert.True(IsWet(384 - 180, 384));
        Assert.Equal(0, PaintFixture.Share(Paint!.Water!, 0, 384, 384));
    }

    [Fact]
    public void The_right_button_with_land_brings_the_original_back()
    {
        OpenWater();
        Drag(At(300, 300));
        TakeEarth();
        tool.Size = 20;
        Drag(At(300, 300, right: true));
        Assert.Null(Paint);
        Assert.Null(editor.State.Flooded);
    }

    [Fact]
    public void A_soft_shore_mixes_land_and_water_by_what_is_seen_of_them()
    {
        OpenWater();
        var paint = WaterFiles.Shore(fixture.None);
        byte[] land = fixture.At(null, 100, 100), mixed = fixture.At(paint, 100, 100);
        double wet = 72 / 255.0, alpha = 204 * wet + 255 * (1 - wet);
        Assert.Equal(alpha, mixed[3], 1.0);
        for (int i = 0; i < 3; i++)
            Assert.Equal((WaterFiles.Pixel[i] * 204 * wet + land[i] * 255 * (1 - wet)) / alpha, mixed[i], 1.0);

        byte[] half = new byte[128 * 128 * 4];
        fixture.Pixels.Tile(paint, 0, 0, half, 1);
        for (int i = 0; i < 4; i++)
            Assert.Equal(mixed[i], half[(50 * 128 + 50) * 4 + i], 4.0);
    }

    [Fact]
    public void A_tint_gives_the_picture_another_colour_and_keeps_its_waves()
    {
        OpenWater();
        var road = PaintFixture.Road.Paths;
        byte[] Drawn(PaintSource look) => fixture.Tile(WaterFiles.Shore(fixture.None, look), 1, 0);
        byte[] plain = Drawn(new(PaintKind.Water, road)), tinted = Drawn(new(PaintKind.Water, road, Tint: 0x80405060));
        double[] Means(byte[] tile) => [.. Enumerable.Range(0, 4).Select(c => tile.Where((_, i) => i % 4 == c).Average(b => (double)b))];
        Assert.Equal([0x60, 0x50, 0x40, 0x80], Means(tinted).Select(m => (int)Math.Round(m)));
        int apart = tinted[0] - plain[0];
        Assert.All(Enumerable.Range(0, PaintPlane.Count), i => Assert.Equal(apart, tinted[i * 4] - plain[i * 4]));
        Assert.Equal([0x30, 0x20, 0x10, 0x90], Drawn(new(PaintKind.Water, [], Tint: 0x90102030))[..4]);
    }

    [Fact]
    public void Alt_takes_the_water_of_the_map_and_what_was_painted()
    {
        OpenWater(ground: WaterFiles.Lake);
        Assert.Equal([(ushort)4], fixture.Pixels.Water!.Pieces);
        tool.TakeAt(At(700, 100));
        Assert.Equal(WaterFiles.Look, tool.Source);
        Drag(At(100, 100));
        TakeEarth();
        tool.TakeAt(At(100, 100));
        Assert.Equal(WaterFiles.Look, tool.Source);
        tool.TakeAt(At(300, 400));
        Assert.Equal(PaintKind.Ground, tool.Source!.Kind);
    }

    [Fact]
    public void Each_water_keeps_its_look()
    {
        OpenWater();
        tool.Soft = 0;
        Drag(At(100, 100));
        Take(Red, "Water");
        Drag(At(500, 500));
        Assert.Equal([WaterFiles.Look, Red], WaterEdits.LooksOn(Paint));
        Assert.Equal(WaterFiles.Pixel, Seen(100, 100));
        Assert.Equal(RedPixel, Seen(500, 500));
        tool.TakeAt(At(100, 100));
        Assert.Equal(WaterFiles.Look, tool.Source);
        tool.Size += 2;
        Drag(At(500, 500, right: true));
        Assert.Equal([WaterFiles.Look], WaterEdits.LooksOn(Paint));
    }

    private static readonly PaintSource Red = new(PaintKind.Water, [], Tint: 0x80F01020);
    private static readonly byte[] RedPixel = [0x20, 0x10, 0xF0, 0x80];

    [Fact]
    public void Where_two_waters_meet_the_land_does_not_show_through()
    {
        OpenWater();
        (tool.Size, tool.Soft) = (20, 0);
        Drag(At(384, 384));
        var cells = editor.State.Cells;
        Take(Red, "Water");
        (tool.Size, tool.Soft) = (6, 100);
        Drag(At(384, 384));
        var tile = Paint!.Water!.Tile(1, 1)!;
        Assert.Equal(2, tile.Parts.Length);
        byte[] all = new byte[PaintPlane.Count];
        WaterEdits.Total(tile, all);
        Assert.All(all, one => Assert.Equal(255, one));
        Assert.True(cells.ToArray().SequenceEqual(editor.State.Cells.ToArray()));
        byte[] half = [.. fixture.Tile(Paint, 1, 1).Where((_, i) => i % 4 == 3)];
        Assert.InRange(half.Min(), 128, 130);
        Assert.InRange(half.Max(), 200, 204);
        Assert.Contains(half, a => a is > 150 and < 180);
    }

    [Fact]
    public void A_fill_gives_one_pond_another_look_and_leaves_the_other()
    {
        OpenWater();
        (tool.Size, tool.Soft) = (3, 50);
        Drag(At(150, 150));
        Drag(At(600, 600));
        byte[] shore = Weights(0, 0);
        Take(Red, "Water");
        tool.Shape = PaintShape.Fill;
        Drag(At(150, 150));
        Assert.Equal("Fill Water", editor.UndoName);
        Assert.Equal((RedPixel, WaterFiles.Pixel), (Seen(150, 150), Seen(600, 600)), (a, b) => a.Item1.SequenceEqual(b.Item1)
            && a.Item2.SequenceEqual(b.Item2));
        Assert.Equal(shore, Weights(0, 0));
        var before = editor.State;
        Drag(At(150, 150));
        Assert.Same(before, editor.State);
        Drag(At(600, 600, right: true));
        Assert.Equal([Red], WaterEdits.LooksOn(Paint));

        byte[] Weights(int column, int row)
        {
            byte[] all = new byte[PaintPlane.Count];
            WaterEdits.Total(Paint!.Water!.Tile(column, row), all);
            return all;
        }
    }

    [Theory, InlineData("mud", true), InlineData("mud", false), InlineData("blend", true), InlineData("blend", false)]
    public void A_fill_of_the_land_leaves_a_pond_in_it_as_it_was(string map, bool painted)
    {
        OpenWater(map, ground: map == "mud" ? WaterFiles.Whole : null);
        if (painted)
        {
            TakeEarth();
            tool.Size = 60;
            Drag(At(384, 384));
        }
        Take(Red, "Water");
        (tool.Size, tool.Soft) = (5, 50);
        Drag(At(384, 384));
        var pond = RedParts();
        TakeWater();
        (tool.Shape, tool.Tolerance) = (PaintShape.Fill, 100);
        Drag(At(384, 100));
        Assert.Equal("Fill Water", editor.UndoName);
        Assert.True(IsWet(384, 100));
        Assert.Equal(pond, RedParts());
        Assert.Equal(RedPixel, Seen(384, 384));

        byte[][] RedParts()
        {
            var water = Paint!.Water!;
            return [.. water.Tiles.SelectMany(row => row).SelectMany(tile => tile?.Parts ?? []).Where(p => water.Sources[p.Source] == Red)
                .Select(p => PaintFixture.Raw(p.Weight))];
        }
    }

    public static TheoryData<string, bool, bool, int> Shores => new(
        from map in (string[])["mud", "blend"] from painted in (bool[])[true, false] from land in (bool[])[true, false]
        from size in (int[])[12, 18] select (map, painted, land, size));

    [Theory, MemberData(nameof(Shores))]
    public void A_fill_around_a_pond_leaves_no_ring_on_its_shore(string map, bool painted, bool land, int size)
    {
        OpenWater(map, fine: map == "blend", map == "mud" ? WaterFiles.Whole : null);
        if (painted)
        {
            TakeEarth();
            (tool.Size, tool.Soft) = (60, 0);
            Drag(At(512, 384));
            TakeWater();
        }
        (tool.Size, tool.Soft) = (size, 100);
        Drag(At(512, 384));
        byte[] pond = Water();
        Take(land ? PaintFixture.Road : Red, "new");
        (tool.Shape, tool.Tolerance) = (PaintShape.Fill, 100);
        Drag(At(20, 20));
        byte[] water = Water(), road = Sum(Paint!, PaintFixture.Road);
        if (land)
            Assert.Equal(pond, water);
        Assert.All(Enumerable.Range(0, pond.Length).Where(i => pond[i] is > 0 and < 250),
            i => Assert.True(Math.Max(water[i], road[i]) >= 250, $"{i}: {pond[i]}, now {water[i]} and {road[i]}"));
        Assert.Equal(WaterFiles.Pixel, Seen(512, 384));

        byte[] Water() => Sum(Paint!.Water!, null);
        static byte[] Sum(GroundPaint paint, PaintSource? only) => [.. paint.Tiles.SelectMany(row => row).SelectMany(tile =>
        {
            byte[] all = new byte[PaintPlane.Count];
            foreach (var part in tile?.Parts.Where(p => only is null || paint.Sources[p.Source] == only) ?? [])
                TileBytes.Add(all, PaintFixture.Raw(part.Weight));
            return all;
        })];
    }

    [Theory, InlineData(5, true), InlineData(5, false), InlineData(18, true), InlineData(18, false)]
    public void A_fill_beside_a_half_clear_pond_does_not_mix_with_it(int size, bool painted)
    {
        OpenWater(ground: WaterFiles.Whole);
        if (painted)
        {
            TakeEarth();
            (tool.Size, tool.Soft) = (60, 0);
            Drag(At(512, 384));
            TakeWater();
        }
        (tool.Size, tool.Soft, tool.Strength) = (size, 50, 60);
        Drag(At(512, 384));
        byte[] pond = Seen(512, 384);
        Take(Red, "Water");
        (tool.Shape, tool.Tolerance, tool.Strength) = (PaintShape.Fill, 100, 100);
        Drag(At(20, 20));
        Assert.Equal(RedPixel, Seen(20, 20));
        Assert.Equal(pond, Seen(512, 384));
    }

    [Fact]
    public void Water_that_nobody_sees_does_not_take_the_click()
    {
        OpenWater(ground: WaterFiles.Whole);
        (tool.Size, tool.Strength) = (6, 5);
        Drag(At(384, 384));
        Take(Red, "Water");
        (tool.Shape, tool.Tolerance, tool.Strength) = (PaintShape.Fill, 100, 100);
        Drag(At(384, 384));
        Assert.InRange(Seen(384, 384)[2], 0xE0, 0xF0);
        Assert.Equal(RedPixel, Seen(60, 60));
    }

    [Fact]
    public void A_fill_gives_a_weak_pond_another_look()
    {
        OpenWater();
        (tool.Size, tool.Soft, tool.Strength) = (6, 50, 30);
        Drag(At(384, 384));
        byte[] weights = PaintFixture.Raw(Assert.Single(Paint!.Water!.Tile(1, 1)!.Parts).Weight);
        Take(Red, "Water");
        (tool.Shape, tool.Strength) = (PaintShape.Fill, 100);
        Drag(At(400, 390));
        Assert.Equal([Red], WaterEdits.LooksOn(Paint));
        Assert.Equal(weights, PaintFixture.Raw(Assert.Single(Paint!.Water!.Tile(1, 1)!.Parts).Weight));
        Assert.Null(Paint.Water.Tile(0, 0));
    }

    [Fact]
    public void A_click_on_the_shore_fills_the_land_and_not_the_pond()
    {
        OpenWater();
        TakeEarth();
        tool.Size = 60;
        Drag(At(384, 384));
        TakeWater();
        (tool.Size, tool.Soft) = (6, 100);
        Drag(At(384, 384));
        int shore = Enumerable.Range(384, 300).First(x => WaterEdits.WeightsOn(Paint, x / 256, 1)?[128 * 256 + x % 256] < 100);
        Assert.InRange(WaterEdits.WeightsOn(Paint, shore / 256, 1)![128 * 256 + shore % 256], 60, 99);
        Take(Red, "Water");
        tool.Shape = PaintShape.Fill;
        Drag(At(shore, 384));
        Assert.Equal((WaterFiles.Pixel[0], RedPixel[0]), (Seen(384, 384)[0], Seen(60, 60)[0]));
    }

    [Fact]
    public void Two_weak_waters_over_each_other_are_water()
    {
        OpenWater();
        (tool.Size, tool.Soft, tool.Strength) = (6, 0, 50);
        Drag(At(384, 384));
        Take(Red, "Water");
        tool.Strength = 30;
        Drag(At(384, 384));
        var both = Paint;
        TakeEarth();
        tool.TakeAt(At(384, 384));
        Assert.Equal(WaterFiles.Look, tool.Source);
        (tool.Shape, tool.Strength) = (PaintShape.Fill, 100);
        Drag(At(384, 384, right: true));
        Assert.Equal([Red], WaterEdits.LooksOn(Paint));
        editor.Undo();
        Assert.Same(both, Paint);
        tool.Source = Red;
        Drag(At(384, 384));
        Assert.Equal([Red], WaterEdits.LooksOn(Paint));
        Assert.Empty(refused);
    }

    [Fact]
    public void Another_look_changes_only_the_water_that_has_the_old_one()
    {
        OpenWater();
        Drag(At(100, 100));
        Take(Red, "Water");
        Drag(At(600, 600));
        var paint = Paint!;
        var changed = WaterEdits.WithLook(paint, Red, WaterEdits.Flat);
        Assert.Equal([WaterFiles.Look, WaterEdits.Flat], WaterEdits.LooksOn(changed));
        Assert.Equal(paint.Water!.Tiles, changed.Water!.Tiles);
        var same = WaterEdits.WithLook(paint, Red, WaterFiles.Look);
        Assert.Equal([WaterFiles.Look], WaterEdits.LooksOn(same));
        Assert.Equal(WaterFiles.Pixel, fixture.At(same, 600, 600));
        Assert.Same(paint, WaterEdits.WithLook(paint, WaterEdits.Flat, Red));
    }

    [Fact]
    public void A_stamp_keeps_the_looks_of_its_water()
    {
        OpenWater();
        (tool.Size, tool.Soft) = (2, 0);
        Drag(At(150, 384));
        Take(Red, "Water");
        Drag(At(250, 384));
        (tool.Shape, tool.WithThings) = (PaintShape.Stamp, false);
        Drag(At(200, 250), At(200, 520));
        Assert.Equal([WaterFiles.Look, Red], Assert.Single(pickedUp)!.WaterLooks);
        editor.Undo();
        editor.Undo();
        Drag(At(500, 384));
        Assert.Equal(WaterFiles.Pixel, Seen(450, 384));
        Assert.Equal(RedPixel, Seen(550, 384));
    }

    [Theory, MemberData(nameof(Grounds))]
    public void An_area_of_water_and_one_that_takes_it_away(string map, bool fine)
    {
        OpenWater(map, fine);
        (tool.Shape, tool.Soft) = (PaintShape.Area, 0);
        Drag(At(384, 200), At(384, 500));
        Assert.Equal("Area Water", editor.UndoName);
        Assert.True(IsWet(384, 350));
        Assert.Empty(Paint!.Sources);
        Drag(At(384, 200, right: true), At(384, 500, right: true));
        Assert.Null(Paint);
    }

    [Theory, MemberData(nameof(Grounds))]
    public void A_fill_gives_a_painted_place_to_the_water_and_back(string map, bool fine)
    {
        OpenWater(map, fine);
        TakeEarth();
        tool.Soft = 0;
        Drag(At(384, 384));
        var land = Paint;
        TakeWater();
        (tool.Shape, tool.Tolerance) = (PaintShape.Fill, 5);
        Drag(At(384, 384));
        Assert.Equal("Fill Water", editor.UndoName);
        Assert.True(IsWet(384, 384));
        Assert.False(IsWet(384, 100));
        var wet = Paint;
        Drag(At(384, 384));
        Assert.Same(wet, Paint);

        Drag(At(384, 384, right: true));
        AssertSame(land, Paint);
        editor.Undo();
        Take(PaintFixture.Road, "road");
        Drag(At(384, 384));
        Assert.Null(Paint!.Water);
        PaintedInstallHelpers.AssertIsRoad(Seen(384, 384));
    }

    [Fact]
    public void A_fill_with_land_leaves_a_soft_shore_as_soft_as_it_was()
    {
        OpenWater();
        tool.Soft = 100;
        Drag(At(384, 384));
        byte[] weights = PaintFixture.Raw(Paint!.Water!.Tile(1, 1)!.Parts[0].Weight);
        Take(PaintFixture.Road, "road");
        tool.Shape = PaintShape.Fill;
        Drag(At(384, 384));
        Assert.Null(Paint!.Water);
        Assert.Equal(weights, PaintFixture.Raw(Paint.Tile(1, 1)!.Parts[0].Weight));
    }

    [Fact]
    public void Water_ends_a_fill_unless_it_is_hidden()
    {
        OpenWater(ground: WaterFiles.Whole);
        (tool.Size, tool.Soft) = (4, 0);
        Drag(At(400, -10), At(400, 800));
        Take(PaintFixture.Road, "road");
        (tool.Shape, tool.Tolerance) = (PaintShape.Fill, 100);
        Drag(At(60, 60));
        PaintedInstallHelpers.AssertIsRoad(Seen(60, 700));
        Assert.Equal(fixture.At(null, 900, 300), Seen(900, 300));
        editor.Undo();
        tool.SeesWater = false;
        Drag(At(60, 60));
        PaintedInstallHelpers.AssertIsRoad(Seen(900, 300));
        Assert.True(IsWet(400, 300));
    }

    [Theory(SkipTestWithoutData = true), MemberData(nameof(RealClientTests.Clients), MemberType = typeof(RealClientTests))]
    public void Real_maps_have_only_pictures_of_water_for_water(string folder)
    {
        string[] known = ["lake001", "city260", "pic033", "sand040005", "pic000", "city004"];
        using var client = GameClient.Open(folder);
        var pictures = new PixelCache(client);
        foreach (var map in client.Maps.DistinctBy(m => GameText.PathKey(m.File)))
            if (client.ReadMap(map.File) is { } file && PaintBase.Of(MapState.From(file), client, map.PieceSize) is { } ground
                && MapWater.Of(ground, client, pictures) is { } water)
                Assert.Contains(Path.GetFileNameWithoutExtension(water.Look.Paths[0]), known);
    }

    [Theory, InlineData("mud"), InlineData("blend")]
    public void A_stamp_brings_its_water_and_takes_away_what_is_there(string map)
    {
        OpenWater(map);
        tool.Size = 4;
        Drag(At(200, 384));
        tool.Shape = PaintShape.Stamp;
        Drag(At(200, 250), At(200, 520));
        var pick = Assert.Single(pickedUp)!;
        Assert.Equal([WaterFiles.Look], pick.WaterLooks);
        editor.Undo();
        Assert.Null(Paint);
        tool.WithThings = false;
        Drag(At(400, 384));
        Assert.True(IsWet(400, 384));
        Assert.NotNull(editor.State.Flooded);

        tool.Cancel();
        editor.Undo();
        Drag(At(200, 250), At(200, 520));
        editor.Redo();
        Drag(At(400, 384));
        Assert.False(IsWet(400, 384));
    }

    [Fact]
    public void A_stamp_goes_below_hidden_water()
    {
        OpenWater();
        tool.Size = 20;
        Drag(At(384, 384));
        var water = Paint!.Water;
        tool.Pick = GroundPick.OfPicture("data/red.tga", 256, 256, fixture.Files);
        (tool.Shape, tool.SeesWater) = (PaintShape.Stamp, false);
        Drag(At(384, 384));
        Assert.Same(water, Paint!.Water);
        Assert.True(IsWet(384, 384));
        tool.SeesWater = true;
        Drag(At(384, 384));
        Assert.Equal([0, 0, 255, 255], Seen(384, 384));
    }
}
