using System.Collections.Concurrent;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.Tests;

public sealed class ThumbnailTests : IDisposable
{
    private readonly TinyClient tiny = new(TinyKind.Packed);
    public void Dispose() => tiny.Dispose();

    private static LibraryItem Item(string name) => LibraryItem.Of(TinyClient.Picture(name, 7, 3))!;
    private static LibraryItem Scene(string file) => LibraryItem.Of(new SceneObject { File = new(260, file), X = 5, Y = 9 })!;
    /// <summary>As alpha, red, green, blue.</summary>
    private static uint At(Thumbnail picture, int x, int y) => BitConverter.ToUInt32(picture.Pixels, (y * picture.Width + x) * 4);

    [Fact]
    public async Task Pictures_keep_their_shape_without_their_clear_edges()
    {
        using var thumbnails = new Thumbnails(tiny.Open());
        var tree = (await thumbnails.Get(Item("Tree"), Stop))!;
        Assert.Equal((48, 80, 48 * 80 * 4), (tree.Width, tree.Height, tree.Pixels.Length)); // 64 x 96 with 8 clear pixels on each side
        Assert.Equal((0xFF006000, 0xFF006000), (At(tree, 0, 0), At(tree, 47, 79)));
        var house = (await thumbnails.Get(Item("House"), Stop))!;
        Assert.Equal((96, 72, 0xFF808080), (house.Width, house.Height, At(house, 48, 36)));
        var bush = (await thumbnails.Get(Item("Bush"), Stop))!;
        Assert.Equal((32, 32), (bush.Width, bush.Height)); // small ones aren't blown up
    }

    /// <summary>A small thing in the corner of a large clear picture is still seen well, and in its full sharpness.</summary>
    [Fact]
    public async Task A_small_thing_in_a_large_picture_is_shown_large()
    {
        byte[] tga = TinyClient.Tga(1024, 1024, 0);
        int from = tga.Length - 1024 * 1024 * 4;
        for (int y = 600; y < 680; y++)
            for (int x = 40; x < 100; x++)
                BitConverter.TryWriteBytes(tga.AsSpan(from + (y * 1024 + x) * 4), 0xFF00FF00);
        tiny.Write("data/bush.tga", tga);
        using var thumbnails = new Thumbnails(tiny.Open());
        var picture = (await thumbnails.Get(Item("Bush"), Stop))!;
        Assert.InRange(picture.Width, 60, 60 + 32); // found in a small copy, so not to the pixel
        Assert.InRange(picture.Height, 80, 96);
        Assert.Equal(0xFF00FF00, At(picture, picture.Width / 2, picture.Height / 2));
    }

    [Fact]
    public async Task Colours_are_multiplied_by_the_alpha()
    {
        tiny.Write("data/bush.tga", TinyClient.Tga(32, 32, 0x80FF0000));
        using var thumbnails = new Thumbnails(tiny.Open());
        Assert.Equal(0x80800000, At((await thumbnails.Get(Item("Bush"), Stop))!, 16, 16));
    }

    /// <summary>Two leaves, the second one cell in front: 64 x 32 pixels each, moved by 32, 16.</summary>
    [Fact]
    public async Task A_scene_shows_all_its_parts()
    {
        byte[] one = TinyClient.Scene("ani/test.ani", "Leaf", 1, 1, default), two = TinyClient.Scene("ani/test.ani", "Bush", 1, 1, default);
        BitConverter.TryWriteBytes(two.AsSpan(4 + 256 + 64 + 24), 1); // the cell x of the part
        tiny.Write("map/scene/two.scene", [2, 0, 0, 0, .. one[4..], .. two[4..]]);
        using var thumbnails = new Thumbnails(tiny.Open());
        var picture = (await thumbnails.Get(Scene("map/scene/two.scene"), Stop))!;
        Assert.Equal((64, 48), (picture.Width, picture.Height));
        Assert.Equal((0xFFC0A000, 0xFF80FF80, 0u), (At(picture, 10, 10), At(picture, 50, 40), At(picture, 10, 40)));
    }

    [Fact]
    public async Task Effects_sounds_and_exits_have_different_signs()
    {
        using var thumbnails = new Thumbnails(tiny.Open());
        var colours = new HashSet<uint>();
        foreach (MapThing thing in (MapThing[])[new EffectObject { Name = new(64, "fire") },
            new SoundObject { File = new(260, "sound/gone.wav") }, new Exit(1, 1, 1)])
        {
            var sign = (await thumbnails.Get(LibraryItem.Of(thing)!, Stop))!;
            Assert.True(colours.Add(At(sign, sign.Width / 2, sign.Height / 2)));
            Assert.Equal(0u, At(sign, 0, 0));
        }
    }

    [Fact]
    public async Task What_cant_be_shown_gives_nothing()
    {
        tiny.Write("data/bush.tga", tiny.Read("data/bush.tga")[..40]); // its size can be read, its colours can't
        tiny.Write("map/scene/broken.scene", [9, 0, 0, 0]);
        using var thumbnails = new Thumbnails(tiny.Open());
        foreach (var item in (LibraryItem[])[Item("Gone"), Item("Nowhere"), Item("Bush"), Scene("map/scene/broken.scene"),
            Scene("map/scene/gone.scene")])
            Assert.Null(await thumbnails.Get(item, Stop));
    }

    [Fact]
    public async Task A_picture_in_use_is_tried_again()
    {
        using var thumbnails = new Thumbnails(tiny.Open());
        using (File.Open(tiny.PathOf("data/tree.tga"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Null(await thumbnails.Get(Item("Tree"), Stop));
        Assert.NotNull(await thumbnails.Get(Item("Tree"), Stop));
    }

    /// <summary>
    /// The client, but it notes each name that is looked up and can hold the ones that start with "Wait". All are the bush.
    /// </summary>
    private sealed class Watched(GameFiles files) : GameFiles
    {
        public readonly ConcurrentQueue<string> Asked = new();
        public readonly ConcurrentDictionary<string, ManualResetEventSlim> Held = new();
        public readonly SemaphoreSlim Waiting = new(0);
        public override bool Has(string path) => files.Has(path);
        public override byte[]? Read(string path) => files.Read(path);
        public override byte[]? ReadStart(string path, int length) => files.ReadStart(path, length);
        public override string[]? Frames(string table, string key)
        {
            Asked.Enqueue(key);
            if (key.StartsWith("Wait"))
            {
                Waiting.Release();
                Held.GetOrAdd(key, _ => new()).Wait(Long);
            }
            return ["data/bush.tga"];
        }
        public void Release(string key) => Held.GetOrAdd(key, _ => new()).Set();
    }

    [Fact]
    public async Task The_newest_comes_first_with_two_at_work_and_cancelled_ones_never()
    {
        var files = new Watched(tiny.Open());
        using var thumbnails = new Thumbnails(files);
        Task[] held = [thumbnails.Get(Item("Wait1"), Stop), thumbnails.Get(Item("Wait2"), Stop)];
        for (int i = 0; i < 2; i++)
            Assert.True(await files.Waiting.WaitAsync(Long, Stop));
        using var scrolled = new CancellationTokenSource();
        Task<Thumbnail?> a = thumbnails.Get(Item("A"), Stop), b = thumbnails.Get(Item("B"), scrolled.Token),
            c = thumbnails.Get(Item("C"), Stop);
        scrolled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => b); // at once, while both workers are still busy
        Assert.Equal(2, files.Asked.Count);
        files.Release("Wait1");
        await Task.WhenAll(held[0], a, c);
        files.Release("Wait2");
        await held[1];
        Assert.Equal(["C", "A"], files.Asked.Skip(2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => thumbnails.Get(Item("A"), new(true)));
    }

    [Fact]
    public async Task Large_ones_are_sharper_and_kept_beside_the_small()
    {
        using var thumbnails = new Thumbnails(tiny.Open());
        var small = (await thumbnails.Get(Item("House"), Stop))!;
        var large = (await thumbnails.Get(Item("House"), Stop, Thumbnails.Large))!;
        Assert.True(large.Width > small.Width);
        Assert.Same(small, await thumbnails.Get(Item("House"), Stop));
        Assert.Same(large, await thumbnails.Get(Item("House"), Stop, Thumbnails.Large));
        var ground = (await thumbnails.GetPicture("data/house.tga", Stop, Thumbnails.Large))!;
        Assert.InRange(Math.Max(ground.Width, ground.Height), Thumbnails.Size + 1, Thumbnails.Large);
    }

    [Fact]
    public async Task What_a_thousand_small_ones_need_is_remembered()
    {
        tiny.Write("data/bush.tga", TinyClient.Tga(96, 96, 0xFF80FF80));
        var files = new Watched(tiny.Open());
        using var thumbnails = new Thumbnails(files);
        await thumbnails.Get(Item("P0"), Stop);
        await thumbnails.Get(Item("P1"), Stop);
        Assert.Same(await thumbnails.Get(Item("P0"), Stop), await thumbnails.Get(Item("p0"), Stop));
        await Task.WhenAll(Enumerable.Range(2, 999).Select(i => thumbnails.Get(Item($"P{i}"), Stop)));
        Assert.Equal(1001, files.Asked.Count);
        await thumbnails.Get(Item("P0"), Stop); // used after P1, so P1 had to go
        Assert.Equal(1001, files.Asked.Count);
        await thumbnails.Get(Item("P1"), Stop);
        Assert.Equal(1002, files.Asked.Count);
    }

    /// <summary>The client is closed right after, so nothing may read from it any more.</summary>
    [Fact]
    public async Task Dispose_waits_for_what_is_being_made_and_cancels_the_rest()
    {
        var files = new Watched(tiny.Open());
        var thumbnails = new Thumbnails(files);
        Task<Thumbnail?>[] held = [thumbnails.Get(Item("Wait1"), Stop), thumbnails.Get(Item("Wait2"), Stop)];
        for (int i = 0; i < 2; i++)
            Assert.True(await files.Waiting.WaitAsync(Long, Stop));
        var never = thumbnails.Get(Item("A"), Stop);
        var closing = Task.Run(thumbnails.Dispose, Stop);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => never);
        Assert.False(closing.IsCompleted);
        files.Release("Wait1");
        files.Release("Wait2");
        await closing;
        Assert.All(await Task.WhenAll(held), Assert.NotNull);
        Assert.Equal(2, files.Asked.Count);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => thumbnails.Get(Item("A"), Stop));
        thumbnails.Dispose(); // twice does no harm
    }
}
