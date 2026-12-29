using System.Collections.Concurrent;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.TextureHelpers;

namespace OpenDMap.Tests;

public sealed class TextureTests : IDisposable
{
    private readonly TinyClient tiny = TinyClient.WithGrounds(TinyKind.Json);
    public void Dispose() => tiny.Dispose();

    private static string[] Names(IEnumerable<TextureItem> items) => [.. items.Select(i => i.Name)];

    [Theory, InlineData(TinyKind.Json), InlineData(TinyKind.Ani), InlineData(TinyKind.Packed), InlineData(TinyKind.Twins)]
    public void Textures_and_families_are_found(TinyKind kind)
    {
        using var other = TinyClient.WithGrounds(kind);
        var client = other.Open();
        var found = Gather(client);
        // not the copy of the grass, nor the one without a picture
        Assert.Equal(["earth000", "grass000", "mud 00", "road000"], Names(found.Items));
        var mud = found.Items.Single(i => i.Group == "mud");
        Assert.Equal(Enumerable.Range(0, 4).Select(i => $"{Folder}mud/mud{i:000}.tga"), mud.Paths.Order(StringComparer.Ordinal));
        Assert.Equal((128, 128), (mud.Width, mud.Height));
        Assert.Equal((120, 90, 60), ((int)(mud.Colour >> 16 & 255), (int)(mud.Colour >> 8 & 255), (int)(mud.Colour & 255)));
        // the pieces of the plain ground are of one colour, and the sky is only a background
        Assert.DoesNotContain(found.Items, i => i.Paths.Any(p => p.Contains("red") || p.Contains("sky")));

        var library = Library.Gather(client, null, Stop);
        Assert.Equal(found.Items.Select(i => TexturePanel.KeyOf(i.Paths)),
            TextureLibrary.Gather(client, null, Stop, library).Items.Select(i => TexturePanel.KeyOf(i.Paths)));
    }

    [Fact]
    public void A_client_without_grounds_to_paint_with_has_none()
    {
        using var bare = new TinyClient(TinyKind.NoList);
        Assert.Empty(Gather(bare.Open()).Items);
    }

    [Fact]
    public void Painted_pieces_of_ours_are_no_textures()
    {
        // the ground of an installed map: two pieces are ours, the others are still the client's
        byte[] painted = tiny.Read($"{Folder}mud/mud001.tga");
        painted[^2]++;
        string ours = OwnFiles.Picture(painted);
        tiny.Write(ours, painted);
        byte[] table =
            AniTable.Write([.. Enumerable.Range(0, 4).Select(i => ($"Puzzle{i}", (IReadOnlyList<string>)[$"{Folder}mud/mud{i:000}.tga"])),
            ("Puzzle4", [ours])], TableForm.Json);
        tiny.Write(OwnFiles.Table(table), table);
        byte[] ground = TinyClient.Ground(OwnFiles.InMaps(OwnFiles.Table(table)), 8, 6, i => (ushort)(i % 5));
        string path = OwnFiles.Ground(ground);
        tiny.Write(path, ground);
        var map = tiny.Open().ReadMap(tiny.FileOf("mud"))!;
        tiny.WriteMap("mud", new(map.Head, new(260, path), map.Width, map.Height, map.Cells, map.Exits, map.GroundObjects, map.Objects,
            map.Layers), false);
        var client = tiny.Open();
        var items = Gather(client).Items;
        Assert.DoesNotContain(items.SelectMany(i => i.Paths), OwnFiles.IsOurs);
        Assert.Equal(4, items.Single(i => i.Group == "mud").Paths.Length); // so the family doesn't vanish with the first install
    }

    [Fact]
    public void Broken_and_locked_files_are_left_out()
    {
        tiny.Write($"{Folder}earth/earth000.tga", tiny.Read($"{Folder}earth/earth000.tga")[..5000]);
        tiny.Write($"{Folder}mud/mud002.tga", [1, 2, 3]);
        tiny.Write("map/puzzle/plain.pul", [1, 2, 3]);
        var client = tiny.Open();
        using var held = new FileStream(tiny.PathOf($"{Folder}road/road000.tga"), FileMode.Open, FileAccess.Read, FileShare.None);
        var items = Gather(client).Items;
        Assert.Equal(["grass", "mud"], items.Select(i => i.Group));
        Assert.Equal(3, items[1].Paths.Length);
    }

    [Fact]
    public void It_can_be_stopped_and_tells_how_far_it_is()
    {
        var client = tiny.Open();
        var told = new ConcurrentBag<double>();
        TextureLibrary.Gather(client, new Told(told.Add), Stop);
        Assert.Equal(1, told.Max());
        Assert.All(told, t => Assert.InRange(t, 0, 1));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => TextureLibrary.Gather(client, null, stop.Token));
    }

    /// <summary>Waves that run on over the rim; <paramref name="change"/> says what is different at a pixel.</summary>
    private static Picture Waves(int size, Func<int, int, int>? change = null, byte alpha = 255)
    {
        byte[] pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                byte grey = (byte)Math.Round(100 + 8 * Math.Sin(2 * Math.PI * (9 * x + 7 * y) / size) + (change?.Invoke(x, y) ?? 0));
                (pixels[(y * size + x) * 4], pixels[(y * size + x) * 4 + 1], pixels[(y * size + x) * 4 + 2],
                    pixels[(y * size + x) * 4 + 3]) = (grey, grey, grey, alpha);
            }
        return new(size, size, pixels);
    }

    [Fact]
    public void Only_even_pictures_without_an_edge_count()
    {
        Assert.NotNull(Seams.OfEven(Waves(128)));
        Assert.Null(Seams.OfEven(Waves(128, (x, _) => x / 6))); // gets lighter to the right: an edge where it begins anew
        Assert.Null(Seams.OfEven(Waves(128, (_, y) => y / 6)));
        Assert.Null(Seams.OfEven(Waves(128, (x, y) => x is >= 48 and < 64 && y is >= 48 and < 64 ? 40 : 0))); // a stone
        Assert.Null(Seams.OfEven(Waves(128, alpha: 200)));
        Assert.Null(Seams.OfEven(new(128, 128, [.. Enumerable.Repeat((byte)255, 128 * 128 * 4)]))); // one colour
        Assert.Null(Seams.OfEven(Waves(8)));
    }

    [Fact]
    public void Pictures_that_dont_fit_each_other_are_two_families()
    {
        Seams one = new(Waves(128)), dark = new(Waves(128, (_, _) => -40)), large = new(Waves(256));
        Assert.True(one.Fits(one) && dark.Fits(dark));
        Assert.False(one.Fits(dark) || dark.Fits(one) || one.Fits(large));
    }

    /// <summary>Over the whole rim it is hardly more than nothing, and yet a straight edge is seen where the patch ends.</summary>
    [Fact]
    public void A_patch_that_is_cut_off_at_the_rim_doesnt_fit()
    {
        Seams one = new(Waves(256)), cut = new(Reddish(208)), inside = new(Reddish(160));
        Assert.True(one.Fits(inside) && inside.Fits(one));
        Assert.False(cut.Fits(one));

        static Picture Reddish(int left)
        {
            var picture = Waves(256);
            for (int y = 96; y < 128; y++)
                for (int x = left; x < left + 48; x++)
                    picture.Pixels[(y * 256 + x) * 4 + 2] += 18;
            return picture;
        }
    }

    [Fact]
    public void Alike_ones_lie_together()
    {
        // a client with nothing but these: two greens and a red, each dark and light, in one folder and one more in another
        (string Name, uint Colour)[] all = [("z/f1", 0x808080), ("a/f5", 0x902020), ("a/f1", 0x40A040), ("a/f2", 0x501010),
            ("a/f3", 0x205020), ("a/f4", 0x707070)];
        for (int i = 0; i < all.Length; i++)
            tiny.Write($"{Folder}{all[i].Name}.tga", TinyClient.Tga(16, 16, all[i].Colour | 0xFF000000));
        tiny.Write("ani/ty.json",
            AniTable.Write(all.Select((a, i) => ($"Puzzle{i}", (IReadOnlyList<string>)[$"{Folder}{a.Name}.tga"])), TableForm.Json));
        var items = Gather(tiny.Open()).Items.Where(i => i.Group is "a" or "z");
        Assert.Equal(["f4", "f2", "f5", "f3", "f1", "f1"], Names(items));
    }

    [Fact]
    public void Every_word_is_looked_for_in_one_path()
    {
        TextureItem item =
            new("mud 08", "dcity", [$"{Folder}dcity/element/mud/pic008.dds", $"{Folder}dcity/link/brick/pic117.dds"], 128, 128, 0);
        foreach (string text in (string[])["", "  ", "mud", "MUD 08", "mud\\pic", "brick 117", "dcity"])
            Assert.True(TextureLibrary.Has(item, text), text);
        foreach (string text in (string[])["sand", "mud 117", "mud sand"])
            Assert.False(TextureLibrary.Has(item, text), text);
        foreach (var known in Gather(tiny.Open()).Items)
            Assert.True(TextureLibrary.Has(known, known.Name));
    }

    [Fact]
    public void What_a_map_uses_comes_by_how_much()
    {
        var client = tiny.Open();
        var textures = Gather(client);
        Assert.Equal(["mud 00"], Names(textures.On(State(client, "mud"), Base(client, "mud", 128))));
        var blend = Base(client, "blend", 256);
        Assert.Equal(["grass", "earth", "road"], textures.On(State(client, "blend"), blend).Select(i => i.Group));
        Assert.Empty(textures.On(State(client, "plain"), Base(client, "plain", 256)));
        Assert.Empty(textures.On(State(client, "blend"), null));
    }

    [Fact]
    public void Paint_counts_too_but_not_what_was_rubbed_out()
    {
        var client = tiny.Open();
        var textures = Gather(client);
        var ground = Base(client, "mud", 128);
        TextureItem Of(string group) => textures.Items.Single(i => i.Group == group);
        PaintSource Source(string group) => new(PaintKind.Texture, Of(group).Paths);
        var paint = GroundPaint.None(ground.Stamp) with { Sources = [Source("earth"), PaintSource.Hole, Source("road"),
            new(PaintKind.Texture, [$"{Folder}odm/0123456789abcdef.dds"])] };
        PaintTile Tile(int source) => new([new(source, PaintPlane.Full)]);
        paint = paint.WithTiles([.. Enumerable.Range(0, 3)
            .SelectMany(row => Enumerable.Range(0, 4).Select(column => (column, row, (PaintTile?)Tile(column == 0 ? 1 : 2)))),
            (0, 0, Tile(3))]);
        var state = State(client, "mud") with { Paint = paint };
        // 12 tiles of ground, 9 of road; earth is only in the list
        Assert.Equal(["mud", "road"], textures.On(state, ground).Select(i => i.Group));
        Assert.Equal([(1, 2.0), (2, 9.0), (3, 1.0)], TextureLibrary.PaintedWith(paint)
            .Select(p => (paint.Sources.IndexOf(p.Source), p.Tiles)));

        var blend = Base(client, "blend", 256);
        var corners = (GroundPaint.None(blend.Stamp) with { Sources = [Source("mud")] })
            .WithCorners([(1, 1, GroundPaint.FirstSource), (2, 1, GroundPaint.HoleCorner)]);
        Assert.Equal(["grass", "earth", "road", "mud"], textures.On(State(client, "blend") with { Paint = corners }, blend)
            .Select(i => i.Group));
    }
}
