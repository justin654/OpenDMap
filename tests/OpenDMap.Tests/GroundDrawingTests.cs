using System.Collections.Immutable;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using SkiaSharp;

namespace OpenDMap.Tests;

/// <summary>Backgrounds, painted ground and what the paint tool shows, on the maps of <see cref="TinyClient.WithGrounds"/>.</summary>
public sealed class GroundDrawingTests : IDisposable
{
    private readonly PaintFixture mud = new("mud"), blend = new("blend");
    private static readonly PaintTile First = new([new(0, PaintPlane.Full)]);
    /// <summary>On none of the maps.</summary>
    private static readonly PaintSource Red = new(PaintKind.Texture, ["data/red.tga"]);

    public void Dispose()
    {
        mud.Dispose();
        blend.Dispose();
    }

    private static readonly BackgroundObject Sky = new() { File = new(260, "map/puzzle/sky.pul") };

    private static MapState With(MapState map, params int[] layers) =>
        map with { Layers = [.. layers.Select(index => new PlacedLayer(new(index, 4, 30, 30, [], []), [new(Placed.NewId(), Sky)]))] };

    /// <summary>The whole ground.</summary>
    private static SKColor[] Draw(MapPainter painter, MapScene scene, GroundPaint? paint,
        MapLayers layers = MapLayers.Ground | MapLayers.Water, ToolPreview? preview = null, int line = 1, params ImmutableHashSet<int> hidden)
    {
        var place = scene.GroundPlace;
        var window = new MapWindow(place.Left, place.Top, 1, place.Width, place.Height, line);
        using var bitmap = new SKBitmap(new SKImageInfo(window.Width, window.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        painter.Draw(canvas, window, App.OpenMap.Still(scene, paint) with { Preview = preview ?? ToolPreview.None }, layers, 0, hidden);
        return bitmap.Pixels;
    }

    private static SKColor[] Draw(GameFiles files, MapScene scene, GroundPaint? paint,
        MapLayers layers = MapLayers.Ground | MapLayers.Water, ToolPreview? preview = null, int line = 1)
    {
        using var pictures = new PictureStore(files) { Wait = true };
        using var painter = new MapPainter(pictures);
        return Draw(painter, scene, paint, layers, preview, line);
    }

    /// <summary>One tile of a picture of the whole ground, as <see cref="GroundPixels.Tile"/> gives it.</summary>
    private static byte[] TileOf(SKColor[] picture, GroundPaint of, int column, int row) => [.. Enumerable.Range(0, PaintPlane.Count)
        .Select(i => picture[(row * 256 + i / 256) * of.Columns * 256 + column * 256 + i % 256])
        .SelectMany(c => (byte[])[c.Blue, c.Green, c.Red, c.Alpha])];

    private static int Distance(SKColor a, SKColor b) =>
        Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));

    public static TheoryData<int[], BackgroundPlace[]> Places => new()
    {
        { [0, 1], [BackgroundPlace.BelowGround, BackgroundPlace.BelowGround] },
        { [0, 2], [BackgroundPlace.BelowGround, BackgroundPlace.OverGround] },
        { [1], [BackgroundPlace.OverGround] },
        { [2], [BackgroundPlace.OverLying] },
        { [1, 0], [BackgroundPlace.BelowGround, BackgroundPlace.OverGround] },
        { [5, 6], [BackgroundPlace.InFront, BackgroundPlace.InFront] },
    };

    [Theory, MemberData(nameof(Places))]
    public void The_index_of_a_layer_says_what_its_background_lies_over(int[] layers, BackgroundPlace[] places) =>
        Assert.Equal(places, MapScene.Build(With(mud.State, layers), mud.Files, 128).Backgrounds.Select(b => b.Place));

    [Theory, InlineData(0, "ground leaf tree"), InlineData(1, "leaf tree"), InlineData(2, "tree"), InlineData(3, "")]
    public void A_background_covers_all_that_lies_below_it(int layer, string seen)
    {
        var map = With(mud.State, layer);
        var leaf = TinyClient.Picture("Leaf", 8, 12) with { OnGround = true };
        map = map with { Lying = [new(Placed.NewId(), leaf)], Objects = [new(Placed.NewId(), TinyClient.Picture("Tree", 5, 12))] };
        var scene = MapScene.Build(map, mud.Files, 128);
        var (all, sky) = (Draw(mud.Files, scene, null, MapLayers.Pictures), Draw(mud.Files, scene, null, MapLayers.Backgrounds));
        var (ground, lies, stands) = (scene.GroundPlace, Assert.Single(scene.Lying).Place, Assert.Single(scene.Standing).Place);
        bool Shows(int x, int y) => (y - ground.Top) * ground.Width + x - ground.Left is var at && all[at] != sky[at];
        (string Name, bool Seen)[] found = [("ground", Shows(ground.Left + 20, ground.Top + 20)),
            ("leaf", Shows(lies.MidX, lies.MidY)), ("tree", Shows(stands.MidX, stands.MidY))];
        Assert.Equal(seen, string.Join(' ', found.Where(f => f.Seen).Select(f => f.Name)));
    }

    [Fact]
    public void One_background_can_be_hidden_alone()
    {
        using var pictures = new PictureStore(mud.Files) { Wait = true };
        using var painter = new MapPainter(pictures);
        var scene = MapScene.Build(With(mud.State, 0, 3), mud.Files, 128);
        int[] ids = [.. scene.Backgrounds.Select(b => b.Id)];
        Assert.Equal(scene.State.Layers.Select(l => l.Items.Single().Id), ids);
        Assert.Equal(Seen(MapScene.Build(With(mud.State, 0), mud.Files, 128)), Seen(scene, [ids[1]]));
        Assert.Equal(Seen(MapScene.Build(With(mud.State), mud.Files, 128)), Seen(scene, [.. ids]));
        Assert.NotEqual(Seen(scene, [ids[1]]), Seen(scene, [.. ids]));
        Assert.Equal(Draw(mud.Files, scene, null, MapLayers.Pictures), Seen(scene));

        SKColor[] Seen(MapScene of, params ImmutableHashSet<int> hidden) =>
            Draw(painter, of, null, MapLayers.Pictures, hidden: hidden);
    }

    /// <summary>What is seen is what will be installed.</summary>
    [Theory, InlineData("mud"), InlineData("blend")]
    public void The_ground_looks_as_its_pixels_say(string map)
    {
        var fixture = map == "mud" ? mud : blend;
        byte[] half = [.. Enumerable.Range(0, PaintPlane.Count).Select(i => (byte)(i % 256))];
        var paint = fixture.With(PaintFixture.Earth, PaintFixture.Road, PaintSource.Hole)
            .WithTiles([(0, 0, First), (1, 0, new([new(1, PaintPlane.Of(half)!)])), (2, 1, new([new(2, PaintPlane.Full)]))]);
        var scene = MapScene.Build(fixture.State, fixture.Files, 128);
        var corners = map == "blend" ? CornerPaint.Set(paint, [6 * 13 + 6, 7 * 13 + 6], GroundPaint.FirstSource + 1) : paint;
        foreach (var shown in (GroundPaint?[])[null, paint, corners])
        {
            var picture = Draw(fixture.Files, scene, shown);
            for (int row = 0; row < paint.Rows; row++)
                for (int column = 0; column < paint.Columns; column++)
                {
                    byte[] wanted = fixture.Tile(shown, column, row), now = TileOf(picture, paint, column, row);
                    int off = 0;
                    for (int i = 0; i < now.Length; i++)
                        off = Math.Max(off, Math.Abs(now[i] - (i % 4 == 3 ? 255 : wanted[i] * wanted[i / 4 * 4 + 3] / 255))); // over black
                    Assert.InRange(off, 0, 1);
                }
        }
    }

    /// <summary>
    /// From far away the pieces are drawn together on sheets. The background has moved by some of its own widths, and what is
    /// painted, taken back or cut out must be seen each time.
    /// </summary>
    [Theory, InlineData("mud", 4), InlineData("mud", 8), InlineData("blend", 4), InlineData("blend", 16)]
    public void From_far_away_it_looks_the_same(string map, int smaller)
    {
        var fixture = map == "mud" ? mud : blend;
        var scene = MapScene.Build(With(fixture.State, 0), fixture.Files, 128);
        using var pictures = new PictureStore(fixture.Files) { Wait = true };
        using var painter = new MapPainter(pictures);
        var (red, hole) = (fixture.With(Red).WithTiles([(1, 1, First)]), fixture.With(PaintSource.Hole).WithTiles([(1, 1, First)]));
        foreach (var (paint, time) in (ReadOnlySpan<(GroundPaint?, long)>)[(null, 0), (red, 0), (hole, 1_000_000), (null, 1_000_000)])
        {
            var wanted = PictureReader.Halved(Seen(1, paint, time), int.Log2(smaller));
            var (most, mean) = PictureFiles.Apart(wanted, Seen(smaller, paint, time));
            Assert.True(most <= 24 && mean < 3, $"{most} at most, {mean:0.00}");
        }

        Picture Seen(int smaller, GroundPaint? paint, long time)
        {
            var place = scene.GroundPlace;
            var window = new MapWindow(place.Left, place.Top, 1.0 / smaller, place.Width / smaller, place.Height / smaller);
            using var bitmap = new SKBitmap(new SKImageInfo(window.Width, window.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            using var canvas = new SKCanvas(bitmap);
            painter.Draw(canvas, window, App.OpenMap.Still(scene, paint), MapLayers.Ground | MapLayers.Backgrounds, time);
            return new(window.Width, window.Height, bitmap.Bytes);
        }
    }

    [Fact]
    public void Blocks_are_mixed_by_the_shares_of_their_corners()
    {
        const int corner = 6 * 13 + 6; // in the middle of the middle block, where earth lies over grass
        var scene = MapScene.Build(blend.State, blend.Files, 256);
        var paint = blend.With(PaintFixture.Road);
        SKColor[] before = Draw(blend.Files, scene, null), road = Draw(blend.Files, scene, paint.WithTiles([(1, 1, First)]));
        var after = Draw(blend.Files, scene, CornerPaint.Set(paint, [corner], GroundPaint.FirstSource));
        for (int y = 0; y < 256; y += 3)
            for (int x = 0; x < 256; x += 3)
            {
                int at = (256 + y) * 768 + 256 + x;
                float share = CornerPaint.Share(1u << 2 * 5 + 2, (x + 0.5f) / 64, (y + 0.5f) / 64);
                if (share == 0)
                    Assert.Equal(before[at], after[at]);
                else if (share == 1)
                    Assert.Equal(road[at], after[at]);
                else if (x is > 64 and < 192 && y is > 64 and < 192)
                {
                    int one = before[at].Blue, other = road[at].Blue;
                    Assert.InRange(after[at].Blue, Math.Min(one, other) - 1, Math.Max(one, other) + 1);
                }
            }
        Assert.InRange(Distance(road[384 * 768 + 384], after[384 * 768 + 384]), 0, 4);
    }

    [Fact]
    public void A_hole_shows_the_background()
    {
        var scene = MapScene.Build(With(mud.State, 0), mud.Files, 128);
        var paint = mud.With(PaintSource.Hole).WithTiles([(1, 1, First)]);
        var sky = Draw(mud.Files, scene, paint, MapLayers.Backgrounds);
        var all = Draw(mud.Files, scene, paint, MapLayers.Backgrounds | MapLayers.Ground);
        Assert.Equal(TileOf(sky, paint, 1, 1), TileOf(all, paint, 1, 1));
        Assert.NotEqual(TileOf(sky, paint, 2, 1), TileOf(all, paint, 2, 1));
    }

    /// <summary>Waits until all that was asked for has come in.</summary>
    private static SKColor[] Settled(MapPainter painter, MapScene scene, GroundPaint? paint, Predicate<SKColor[]> done)
    {
        SKColor[] picture = [];
        BlockUntil(() => done(picture = Draw(painter, scene, paint)));
        return picture;
    }

    [Theory, InlineData("mud"), InlineData("blend")]
    public void The_old_picture_stays_until_the_new_one_is_there(string map)
    {
        var fixture = map == "mud" ? mud : blend;
        using var held = new ManualResetEventSlim(true);
        var files = new FailingFiles(fixture.Files);
        var scene = MapScene.Build(fixture.State, files, 128);
        GroundPaint grass = fixture.With(PaintFixture.Grass).WithTiles([(1, 1, First)]),
            red = fixture.With(Red).WithTiles([(1, 1, First)]);
        SKColor[] bare = Draw(fixture.Files, scene, null), green = Draw(fixture.Files, scene, grass),
            after = Draw(fixture.Files, scene, red);
        scene = MapScene.Build(fixture.State, new FailingFiles(files), 128); // with nothing remembered
        files.Fail = path =>
        {
            if (path.Contains("red"))
                held.Wait(Long);
            return null;
        };
        using var pictures = new PictureStore(files);
        using var painter = new MapPainter(pictures);
        Settled(painter, scene, null, p => p.SequenceEqual(bare));
        Settled(painter, scene, grass, p => p.SequenceEqual(green));
        held.Reset();
        for (int i = 0; i < 20; i++)
        {
            Assert.Equal(TileOf(green, grass, 1, 1), TileOf(Draw(painter, scene, red), red, 1, 1));
            Thread.Sleep(5);
        }
        Assert.Equal(TileOf(green, grass, 1, 1), TileOf(Draw(painter, scene, grass), grass, 1, 1)); // taken back
        held.Set();
        Settled(painter, scene, red, p => p.SequenceEqual(after));
        Settled(painter, scene, null, p => p.SequenceEqual(bare));
    }

    /// <summary>Painted, taken back and painted again: the first paint must not flash up.</summary>
    [Fact]
    public void Paint_that_was_taken_back_is_not_seen_again()
    {
        using var held = new ManualResetEventSlim();
        var files = new FailingFiles(mud.Files) { Fail = path => path.Contains("red") && !held.Wait(Long) ? new IOException() : null };
        var scene = MapScene.Build(mud.State, files, 128);
        GroundPaint grass = mud.With(PaintFixture.Grass).WithTiles([(1, 1, First)]), red = mud.With(Red).WithTiles([(1, 1, First)]);
        SKColor[] bare = Draw(mud.Files, scene, null), green = Draw(mud.Files, scene, grass);
        using var pictures = new PictureStore(files);
        using var painter = new MapPainter(pictures);
        Settled(painter, scene, grass, p => p.SequenceEqual(green));
        Settled(painter, scene, null, p => p.SequenceEqual(bare));
        Settled(painter, scene, red, p => p.SequenceEqual(bare));
        held.Set();
    }

    [Theory, InlineData("ani"), InlineData("data")]
    public void A_table_or_picture_in_use_is_tried_again(string folder)
    {
        bool inUse = true;
        var files = new FailingFiles(blend.Files);
        var pixels = new GroundPixels(files, new(files), blend.Ground);
        files.Fail = path => Volatile.Read(ref inUse) && path.StartsWith(folder) ? new IOException("in use") : null;
        using var tiles = new TileStore { Pause = 20 };
        void Ask() => tiles.Ask(pixels, null, new(blend.Ground.Place.Left, blend.Ground.Place.Top, 1, 768, 768), blend.Ground.Place);
        Ask();
        BlockUntil(() => !tiles.Busy);
        Ask();
        Assert.False(tiles.Covers(1, 1));
        Volatile.Write(ref inUse, false);
        BlockUntil(() => { Ask(); return tiles.Covers(1, 1); });
    }

    [Fact]
    public void Water_is_drawn_anew_when_it_changes_or_goes()
    {
        mud.Tiny.WithWater();
        var files = mud.Tiny.Open();
        var scene = MapScene.Build(mud.State, files, 128);
        using var pictures = new PictureStore(files);
        using var painter = new MapPainter(pictures);
        var pixels = new GroundPixels(files, new(files), mud.Ground);
        var land = mud.With(PaintFixture.Road).WithTiles([(1, 1, First)]);
        foreach (var paint in new[] { land, WaterFiles.Shore(land), WaterFiles.Shore(land, WaterEdits.Flat), land })
        {
            var right = Draw(files, scene, paint);
            byte[] seen = TileOf(right, paint, 1, 1), want = new byte[seen.Length];
            pixels.Tile(paint, 1, 1, want);
            for (int i = 0; i < want.Length; i++)
                if (i % 4 != 3)
                    Assert.InRange(seen[i] - want[i] * want[i | 3] / 255, -2, 2); // over black
            Settled(painter, scene, paint, p => p.SequenceEqual(right));
        }
    }

    [Fact]
    public void Tiles_out_of_sight_go_when_there_are_too_many()
    {
        using var tiles = new TileStore { Wait = true, Budget = 300_000 }; // one tile takes 262,144
        var place = blend.Ground.Place;
        for (int i = 0; i < 3; i++)
            tiles.Ask(blend.Pixels, null, new(place.Left + i * 256 + 100, place.Top + 100, 1, 10, 10), place);
        Assert.True(tiles.Bytes < 9 * 262_144);
        Assert.True(tiles.Covers(2, 0));
    }

    [Fact]
    public void All_scenes_of_a_map_share_the_ground_to_paint_on()
    {
        var files = new FailingFiles(mud.Files) { Fail = path => path.Contains("mud.pul") ? new IOException("in use") : null };
        var first = MapScene.Build(mud.State, files, 128);
        Assert.True(first.InUse);
        Assert.Null(first.Pixels);
        files.Fail = _ => null;
        var second = MapScene.Build(mud.State, files, 128, first);
        Assert.NotNull(second.Pixels);
        var third = MapScene.Build(mud.State with { Objects = [] }, files, 128, second);
        Assert.Same(second.Pixels, third.Pixels);
        Assert.Same(second.Pixels, third.Pixels);
        Assert.Null(MapScene.Build(mud.State with { Ground = new(260) }, files, 128).Pixels);
    }

    [Fact]
    public void The_brush_shows_its_rim_and_the_line_to_the_last_stroke()
    {
        var scene = MapScene.Build(mud.State, mud.Files, 128);
        var bare = Draw(mud.Files, scene, null);
        HashSet<(int X, int Y)> Changed(BrushShape brush)
        {
            var now = Draw(mud.Files, scene, null, preview: ToolPreview.None with { Brush = brush });
            return [.. Enumerable.Range(0, now.Length).Where(i => now[i] != bare[i]).Select(i => (i % 1024, i / 1024))];
        }
        var rim = Changed(new(500, 400, 200, 0, []));
        Assert.True(rim.IsSupersetOf([(400, 400), (599, 400), (500, 350), (500, 449)]));
        Assert.DoesNotContain((500, 400), rim);
        Assert.All(rim, p => Assert.InRange((p.X - 500) * (p.X - 500) + 4 * (p.Y - 400) * (p.Y - 400), 95 * 95, 107 * 107));
        Assert.True(Changed(new(500, 400, 200, 0.5, [])).IsSupersetOf([(400, 400), (450, 400), (549, 400)]));
        Assert.Contains((400, 300), Changed(new(500, 400, 20, 0, [], (300, 200))));
        var corners = Changed(new(500, 400, 200, 0, [(3, 4), (4, 4)]));
        Assert.True(corners.IsSupersetOf([(192, 256), (256, 256)]));
        Assert.DoesNotContain((400, 400), corners); // no rim beside them
        var steps = Changed(new(500, 400, 200, 0, [], Rows: [new(480, 384, 512), new(464, 400, 528)]));
        Assert.True(steps.IsSupersetOf([(480, 390), (511, 390), (470, 400), (464, 408), (527, 408), (500, 415)]));
        Assert.DoesNotContain((500, 400), steps); // no line between them
        Assert.DoesNotContain((400, 400), steps);
    }

    /// <summary>Dark, light and dark again across each side.</summary>
    [Theory, InlineData(1), InlineData(2)]
    public void Area_and_stamp_have_an_outline_that_is_seen_on_snow(int line)
    {
        mud.Tiny.Write("data/red.tga", TinyClient.Tga(256, 256, 0xFFFFFFFF));
        var all = Enumerable.Range(0, mud.None.Columns * mud.None.Rows).Select(i => (i % mud.None.Columns, i / mud.None.Columns, First));
        var snow = mud.With(Red).WithTiles([.. all]);
        var (places, ground) = (mud.State.Places, mud.Ground.Place);
        var scene = MapScene.Build(mud.State with { Paint = snow }, mud.Files, 128);
        Assert.All(Draw(mud.Files, scene, snow), c => Assert.Equal(SKColors.White, c));
        var (x, y) = places.CellAt(ground.Left + ground.Width / 2, ground.Top + ground.Height / 2);
        CellRect area = new(x, y, x + 3, y + 1);
        var pick = GroundPick.Of(mud.State with { Paint = snow }, mud.Ground, area, mud.Files);
        foreach (var preview in (ToolPreview[])[ToolPreview.None with { Area = area }, ToolPreview.None with { Stamp = new(pick, x, y) }])
        {
            var seen = Draw(mud.Files, scene, snow, preview: preview, line: line);
            foreach (var (cellX, cellY) in ((double, double)[])[(x + 2, y), (x + 2, y + 2), (x, y + 1), (x + 4, y + 1)])
            {
                int right = (int)(places.PixelWidth / 2 + (cellX - cellY) * 32 - ground.Left);
                int down = (int)((cellX + cellY) * 16 - ground.Top);
                var across = Enumerable.Range(down - 6, 13).Select(row => seen[row * ground.Width + right].Green > 200 ? 'o' : '#');
                Assert.Matches($"^o+#+o{{{line},{line + 1}}}#+o+$", string.Concat(across));
            }
        }
    }

    [Theory, InlineData("mud"), InlineData("blend")]
    public void The_pick_is_seen_through_where_it_is_held(string map)
    {
        var fixture = map == "mud" ? mud : blend;
        var paint = fixture.With(PaintFixture.Road).WithTiles([(1, 1, First)]);
        var middle = fixture.State.Places.CellAt(fixture.Ground.Place.Left + 384, fixture.Ground.Place.Top + 340);
        var area = new CellRect(middle.X, middle.Y, middle.X + 1, middle.Y + 1);
        var pick = GroundPick.Of(fixture.State with { Paint = paint }, fixture.Ground, area, fixture.Files);
        var scene = MapScene.Build(fixture.State, fixture.Files, 128);
        var bare = Draw(fixture.Files, scene, null);
        var held = Draw(fixture.Files, scene, null, preview: ToolPreview.None with { Stamp = new(pick, middle.X, middle.Y - 3) });
        var (place, ground) = (pick.Place(fixture.State.Places, middle.X, middle.Y - 3), fixture.Ground.Place);
        int across = fixture.None.Columns * 256;
        int at = ((place.Top + place.Bottom) / 2 - ground.Top) * across + (place.Left + place.Right) / 2 - ground.Left;
        Assert.InRange(held[at].Blue - bare[at].Blue / 5 - 150 * 4 / 5, -16, 16); // the road is 150 with waves
        Assert.Equal(bare[5 * across + 5], held[5 * across + 5]);
    }

    [Fact]
    public async Task Pictures_and_grounds_have_thumbnails()
    {
        using var thumbnails = new Thumbnails(mud.Files);
        var grass = (await thumbnails.GetPicture("DATA\\map/puzzle/grass/grass000.tga", Stop))!;
        Assert.Equal((96, 96, 255), (grass.Width, grass.Height, grass.Pixels[96 * 48 * 4 + 3]));
        var ground = (await thumbnails.GetGround("map/puzzle/mud.pul", 128, Stop))!;
        Assert.Equal((96, 72), (ground.Width, ground.Height));
        int hole = 42 * 96 + 30; // piece 2, 3 of 12 pixels each
        Assert.Equal((0, 255), (ground.Pixels[hole * 4 + 3], ground.Pixels[(hole + 12) * 4 + 3]));
        var blocks = (await thumbnails.GetGround("map/puzzlesave/blend.pux", 128, Stop))!;
        Assert.Equal((96, 96), (blocks.Width, blocks.Height));
    }

    [Fact]
    public async Task What_can_not_be_read_has_no_thumbnail()
    {
        mud.Tiny.Write("data/broken.tga", [1, 2, 3]);
        mud.Tiny.Write("map/puzzle/broken.pul", "PUZZLE"u8.ToArray());
        mud.Tiny.Write("map/puzzle/bare.pul", TinyClient.Ground("ani/none.ani", 2, 2, _ => 0));
        using var thumbnails = new Thumbnails(mud.Tiny.Open());
        foreach (string path in (string[])["data/broken.tga", "data/gone.tga", ""])
            Assert.Null(await thumbnails.GetPicture(path, Stop));
        foreach (string path in (string[])["map/puzzle/broken.pul", "map/puzzle/bare.pul", "map/puzzle/gone.pul", ""])
            Assert.Null(await thumbnails.GetGround(path, 256, Stop));
        using (File.Open(mud.Tiny.PathOf("map/puzzle/mud.pul"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Null(await thumbnails.GetGround("map/puzzle/mud.pul", 128, Stop));
        Assert.NotNull(await thumbnails.GetGround("map/puzzle/mud.pul", 128, Stop));
    }

    [Fact]
    public async Task An_open_map_gives_what_painting_needs()
    {
        var client = blend.Tiny.Open();
        var project = MapProject.FromClient(client, "map/map/blend.DMap", null, 256, () => false);
        var map = new App.OpenMap(client, project);
        Assert.Equal((true, 3, 3), (map.Ground!.Stamp.Blended, map.Ground.Stamp.Columns, map.Ground.Stamp.Rows));
        Assert.NotNull(map.Pixels);
        var colours = map.Colours();
        Assert.Same(colours, map.Colours());
        Assert.NotNull(await colours);
        var paint = blend.With(PaintFixture.Road).WithTiles([(1, 1, First)]);
        using var small = SKBitmap.Decode(map.Overview(map.Scene, paint, 96, 96));
        Assert.InRange(Distance(new(150, 150, 150), small.GetPixel(48, 48)), 0, 4);
        map.Dispose();
        Assert.Null(map.Overview(map.Scene, paint, 200, 150));
        var closed = new App.OpenMap(client, project);
        closed.Dispose();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(closed.Colours);
    }
}
