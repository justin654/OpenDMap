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
    public void A_map_has_one_look_of_water()
    {
        OpenWater();
        Drag(At(100, 100));
        Take(WaterEdits.Flat, "Water");
        Drag(At(500, 500));
        Assert.Equal([WaterFiles.Look], Paint!.Water!.Sources);
        Assert.True(IsWet(500, 500));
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
        (tool.Shape, tool.Alike) = (PaintShape.Fill, 5);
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
        (tool.Shape, tool.Alike) = (PaintShape.Fill, 100);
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
        Assert.Equal(WaterFiles.Look, pick.WaterLook);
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
