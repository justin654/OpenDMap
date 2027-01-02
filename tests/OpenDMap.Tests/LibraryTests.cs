using System.Text;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

public sealed class LibraryTests : IDisposable
{
    private readonly TinyClient tiny = new(TinyKind.Packed);
    public void Dispose() => tiny.Dispose();

    private static Library Gather(TinyClient client) => Library.Gather(client.Open(), null, Stop);
    private static string[] Names(IEnumerable<LibraryItem> items) => [.. items.Select(i => i.Name)];

    /// <summary>Makes these the only listed maps, each with these things standing or lying on it.</summary>
    private void Maps(params (MapObject[] Lying, MapObject[] Objects)[] maps)
    {
        for (int i = 0; i < maps.Length; i++)
        {
            var map = TinyClient.Map(1006);
            tiny.WriteMap($"m{i}", new(map.Head, map.Ground, map.Width, map.Height, map.Cells, map.Exits, [.. maps[i].Lying],
                [.. maps[i].Objects.Select(o => o.FitTo(1006))], []), false);
        }
        tiny.Write("ini/GameMap.dat",
            TinyClient.MapDat([.. maps.Select((_, i) => new MapEntry((uint)(2000 + i), $"map/map/m{i}.7z", 256))]));
    }

    /// <summary>
    /// "plain" has two numbers and in Twins two files, but it is one map; "old" only counts where no list says what the client
    /// uses.
    /// </summary>
    [Theory, InlineData(TinyKind.Json, 2), InlineData(TinyKind.Twins, 2), InlineData(TinyKind.Packed, 2), InlineData(TinyKind.NoList, 3)]
    public void Each_map_counts_once(TinyKind kind, int maps)
    {
        using var client = new TinyClient(kind);
        var library = Gather(client);
        Assert.Equal(maps * 2, library.Find("tree").Single().Uses);
        Assert.Equal(maps, library.Find("house", LibraryKind.Scene).Single().Uses);
        Assert.Equal(maps, library.Find("", LibraryKind.Effect).Single().Uses);
        Assert.Equal(maps, library.Find("", LibraryKind.Exit).Single().Uses);
        Assert.Equal(TinyClient.NewestVersion(kind) == 1006 ? 2 : 0, library.Find("leaf").Single().Uses);
    }

    [Fact]
    public void The_exit_comes_first_then_what_is_used_most()
    {
        var all = Gather(tiny).Find("");
        Assert.Equal((LibraryKind.Exit, "Exit"), (all[0].Kind, all[0].Name));
        Assert.Equal("Tree", all[1].Name);
        Assert.Equal(all.Skip(1).Select(i => i.Uses).OrderDescending(), all.Skip(1).Select(i => i.Uses));
        Assert.All(all, item => Assert.Equal(item, LibraryItem.Of(item.Example)! with { Uses = item.Uses }));
    }

    [Fact]
    public void The_example_is_the_most_common_way()
    {
        CoverObject tree = TinyClient.Picture("Tree", 5, 5), low = tree with { X = 1, OffsetY = 80, BaseWidth = 3, FrameInterval = 50 },
            flat = TinyClient.Picture("Bush", 1, 1) with { OnGround = true };
        var sound = new SoundObject { File = new(260, "sound/water.wav"), Range = 500, Volume = 30 };
        Maps(([flat, flat], [tree, tree, TinyClient.Picture("Bush", 1, 1), sound with { Range = 900 }]),
            ([], [low, low with { X = 2 }, sound, sound with { X = 7 }]), ([], [low with { Y = 9 }]));
        var library = Gather(tiny);
        var example = (CoverObject)library.Find("tree").Single().Example;
        Assert.Equal((5, 80, 3, 50), (library.Find("tree").Single().Uses, example.OffsetY, example.BaseWidth, example.FrameInterval));
        Assert.True(((CoverObject)library.Find("bush").Single().Example).OnGround);
        var loud = (SoundObject)library.Find("water", LibraryKind.Sound).Single().Example;
        Assert.Equal((500, 30), (loud.Range, loud.Volume));
    }

    [Fact]
    public void Where_two_ways_are_as_common_every_run_takes_the_one_of_the_first_map()
    {
        Maps([.. Enumerable.Range(0, 12)
            .Select(i => ((MapObject[])[],
            (MapObject[])[TinyClient.Picture("Tree", 5, 5) with { OffsetY = 50 + i },
            TinyClient.Picture("Tree", 5, 5) with { OffsetY = 20 + i }]))]);
        for (int run = 0; run < 10; run++)
            Assert.Equal(50, ((CoverObject)Gather(tiny).Find("tree").Single().Example).OffsetY);
    }

    [Fact]
    public void One_thing_spelled_in_two_ways_is_one_item()
    {
        var tree = TinyClient.Picture("Tree", 5, 5);
        SceneObject house = new() { File = new(260, @"map\Scene\HOUSE.scene") };
        Maps(([], [tree, tree with { Ani = new(260, @"Ani\Test.ani"), Key = new(128, "TREE") }, house]));
        var library = Gather(tiny);
        Assert.Equal(2, library.Find("tree").Single().Uses);
        Assert.Equal(1, library.Find("house", LibraryKind.Scene).Single().Uses);
    }

    /// <summary>Puzzle0 and Puzzle1 are pieces of ground, and the picture of Gone isn't there.</summary>
    [Fact]
    public void Unused_pictures_of_the_same_tables_are_offered()
    {
        tiny.Write("ani/other.ani", "[Never]\r\nFrame0=data/tree.tga\r\n"u8.ToArray()); // no map uses a picture of this table
        var library = Gather(tiny);
        Assert.Equal(["Bush", "House", "Water"], Names(library.Find("", LibraryKind.Picture).Where(i => i.Uses == 0)));
        var bush = (CoverObject)library.Find("bush").Single().Example;
        Assert.Equal((false, 1, 1, 16, 32), (bush.OnGround, bush.BaseWidth, bush.BaseHeight, bush.OffsetX, bush.OffsetY));
        Assert.Empty(library.Find("puzzle"));
    }

    /// <summary>Behind the end of a text there can be left-overs, which go into the map file with it.</summary>
    [Fact]
    public void An_unused_picture_is_the_same_each_time()
    {
        FixedText Table(byte left) => new([.. "ani/test.ani\0"u8, left, .. new byte[246]]);
        CoverObject leaf = TinyClient.Picture("Leaf", 1, 1) with { Ani = Table(1) },
            tree = TinyClient.Picture("Tree", 1, 1) with { Ani = Table(2) };
        Maps(([], [tree]), ([], [leaf]));
        Assert.Equal(Table(1), ((CoverObject)Gather(tiny).Find("bush").Single().Example).Ani);
        Maps(([], [leaf]), ([], [tree]));
        Assert.Equal(Table(1), ((CoverObject)Gather(tiny).Find("bush").Single().Example).Ani);
    }

    [Fact]
    public void Unused_scenes_and_sounds_are_offered()
    {
        tiny.Write("map/scene/tower.scene", tiny.Read("map/scene/house.scene"));
        tiny.Write("map/scene/notes.txt", []);
        tiny.Write("map/scene/\u0e01.scene", []); // a letter that no map can hold
        tiny.Write("sound/wind.wav", []);
        tiny.Write("sound/song.mp3", []);
        tiny.Write("sound/notes.txt", []);
        var library = Gather(tiny);
        Assert.Equal(["map/scene/house.scene", "map/scene/tower.scene"], Names(library.Find("", LibraryKind.Scene)));
        Assert.Equal(["sound/water.wav", "sound/song.mp3", "sound/wind.wav"], Names(library.Find("", LibraryKind.Sound)));
        var wind = (SoundObject)library.Find("wind").Single().Example;
        Assert.Equal((800, 80), (wind.Range, wind.Volume));
    }

    [Fact]
    public void Effects_come_from_both_lists_and_the_maps()
    {
        tiny.Write("ini/3DEffect.json",
            [0xEF, 0xBB, 0xBF, .. """[ { "Name": "smoke", "Delay": 0 }, { "Name": "FIRE" }, { "Name": 5 }, 7, {}, { "Name": "" } ]"""u8]);
        tiny.Write("ini/3DEffect.ini",
            Encoding.ASCII.GetBytes($"[smoke]\r\nAmount=1\r\nFrameInterval=33\r\n\r\n[spark]\r\n[{new string('x', 64)}]\r\n"));
        var library = Gather(tiny);
        Assert.Equal(["fire", "smoke", "spark"], Names(library.Find("", LibraryKind.Effect)));
        Assert.True(library.KnowsEffect("Fire") && library.KnowsEffect("spark"));
        Assert.False(library.KnowsEffect("ice") || library.KnowsEffect("Tree") || library.KnowsEffect(""));
    }

    [Theory, InlineData("not json"), InlineData("{}"), InlineData("")]
    public void A_broken_list_of_effects_is_left_out(string json)
    {
        tiny.Write("ini/3DEffect.json", Encoding.ASCII.GetBytes(json));
        tiny.Write("ini/3DEffect.ini", "[spark]"u8.ToArray());
        Assert.Equal(["fire", "spark"], Names(Gather(tiny).Find("", LibraryKind.Effect)));
    }

    /// <summary>Maps of version 1006 wait for the library, so a file that another program holds must not stop it.</summary>
    [Fact]
    public void Files_in_use_are_skipped()
    {
        tiny.Write("ini/3DEffect.ini", "[spark]"u8.ToArray());
        using (File.Open(tiny.PathOf("ini/3DEffect.ini"), FileMode.Open, FileAccess.Read, FileShare.None))
        using (File.Open(tiny.PathOf("ani/test.ani"), FileMode.Open, FileAccess.Read, FileShare.None))
        using (File.Open(tiny.PathOf("map/map/plain.7z"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var library = Gather(tiny);
            Assert.Equal(["Tree", "Leaf"], Names(library.Find("", LibraryKind.Picture)).OrderDescending());
            Assert.Equal((2, 1006), (library.Find("tree").Single().Uses, library.Facts.NewestVersion));
        }
    }

    [Fact]
    public void Gathering_can_be_stopped_and_tells_how_far_it_is()
    {
        var told = new List<double>();
        Library.Gather(tiny.Open(), new Told(told.Add), Stop);
        Assert.Equal([0.5, 1], told.Order());
        Assert.ThrowsAny<OperationCanceledException>(() => Library.Gather(tiny.Open(), null, new(true)));
        using var stop = new CancellationTokenSource();
        // after the last map
        Assert.ThrowsAny<OperationCanceledException>(() => Library.Gather(tiny.Open(),
            new Told(done => { if (done == 1) stop.Cancel(); }), stop.Token));
    }

    [Fact]
    public void Backgrounds_are_found_with_their_size_and_whether_they_are_slow()
    {
        using var client = TinyClient.WithGrounds(TinyKind.Json);
        Assert.Equal([("map/puzzle/sky.pul", 128, true)], Gather(client).Backgrounds);
        var mud = DMapFile.Read(client.Read(client.FileOf("mud")));
        void Behind(string name, params (string File, int Across, int Down)[] layers) =>
            client.WriteMap(name, new(mud.Head, mud.Ground, mud.Width, mud.Height, mud.Cells, [], [], [],
            [.. layers.Select((l, i) => new MapLayer(i, 4, l.Across, l.Down, [], [new BackgroundObject { File = new(260, l.File) }]))]),
                twin: false);
        client.Write("map/puzzle/cliff.pul", client.Read("map/puzzle/sky.pul"));
        Behind("mud", (@"Map\Puzzle\SKY.pul", 100, 100), ("map/puzzle/cliff.pul", 100, 100), ("map/puzzle/gone.pul", 30, 30));
        Behind("plain", ("map/puzzle/sky.pul", 100, 100), ("map/puzzle/cliff.pul", 100, 100));
        Behind("cave", ("map/puzzle/cliff.pul", 100, 30));
        Assert.Equal([("map/puzzle/cliff.pul", 256, true), ("map/puzzle/sky.pul", 256, false), (@"Map\Puzzle\SKY.pul", 128, false),
            ("map/puzzle/cliff.pul", 128, false)], Gather(client).Backgrounds);
    }

    /// <summary>5016 has no list, so the size is guessed.</summary>
    [Fact]
    public void Backgrounds_without_a_list_have_a_size_too()
    {
        using var client = TinyClient.WithGrounds(TinyKind.NoList);
        Assert.Equal([("map/puzzle/sky.pul", 128, true)], Gather(client).Backgrounds);
    }

    [Theory, InlineData(TinyKind.Json), InlineData(TinyKind.Twins)]
    public void Maps_that_share_a_ground_are_known(TinyKind kind)
    {
        using var client = TinyClient.WithGrounds(kind);
        var library = Gather(client);
        Assert.True(library.OthersStandOn(@"map\Puzzle\plain.pul", "map/map/plain.dmap")); // the cave
        Assert.True(library.OthersStandOn("map/puzzle/mud.pul", "map/map/meadow.dmap")); // a copy or a new map
        Assert.False(library.OthersStandOn("map/puzzle/mud.pul", "MAP/map/mud.7z")); // only the map itself
        Assert.False(library.OthersStandOn("map/puzzle/none.pul", "map/map/plain.dmap"));
    }

    [Fact]
    public void Every_word_must_be_in_the_table_or_the_name()
    {
        var library = Gather(tiny);
        Assert.Equal(["Tree"], Names(library.Find(" TREE  test.ani ")));
        Assert.Equal(["Tree"], Names(library.Find(@"ani\test tr")));
        Assert.Empty(library.Find("tree house"));
        Assert.Equal(["map/scene/house.scene", "House"], Names(library.Find("house")));
        Assert.Equal(["House"], Names(library.Find("house", LibraryKind.Picture)));
        Assert.Equal(library.Find("").Count, library.Find("  ").Count);
    }

    [Fact]
    public void Only_what_is_on_this_map()
    {
        var library = Gather(tiny);
        var map = TinyClient.Map();
        CoverObject tree = TinyClient.Picture("Tree", 1, 1),
            strange = tree with { Ani = new(260, "ani/project.ani"), Key = new(128, "Statue") };
        var state = MapState.From(new(map.Head, map.Ground, map.Width, map.Height, map.Cells, [], [], [strange, tree, tree],
            [new(0, 4, 0, 0, [], [new BackgroundObject()])]));
        var found = library.Find("", null, state);
        Assert.Equal(["Tree", "Statue"], Names(found)); // no exit on it; and what no map of the client has is found too
        Assert.Equal((4, 0), (found[0].Uses, found[1].Uses));
        Assert.Same(strange, found[1].Example);
        Assert.Equal(["Statue"], Names(library.Find("project", LibraryKind.Picture, state)));
        Assert.Equal("Exit", library.Find("", null, MapState.From(map))[0].Name);
    }

    /// <summary>Pairs of leaves that overlap only each other; in the wrong ones the file has the front one first.</summary>
    private static (MapObject[], MapObject[]) Leaves(int right, int wrong) => ([.. Enumerable.Range(0, right + wrong).SelectMany(i =>
    {
        MapObject back = TinyClient.Picture("Leaf", 0, i * 3) with { OnGround = true },
            front = TinyClient.Picture("Leaf", 1, i * 3) with { OnGround = true };
        return i < right ? new[] { back, front } : [front, back];
    })], []);

    private bool Sorts(params (MapObject[], MapObject[])[] maps)
    {
        Maps(maps);
        return Gather(tiny).Facts.SortsLying;
    }

    [Fact]
    public void Just_enough_pairs_and_just_under_the_limit()
    {
        Assert.True(Sorts(Leaves(61, 39)));
        Assert.False(Sorts(Leaves(62, 38)));
        Assert.True(Sorts(Leaves(0, 100)));
        Assert.False(Sorts(Leaves(0, 99))); // too few pairs say nothing
        Assert.False(Sorts(Leaves(0, 0)));
    }

    [Fact]
    public void Most_of_the_five_largest_maps_decide()
    {
        var (good, bad) = (Leaves(120, 0), Leaves(0, 120));
        Assert.False(Sorts(Leaves(0, 200), good, good, good, good)); // one map brought over from another client
        Assert.True(Sorts(Leaves(200, 0), bad, bad, bad, bad));
        Assert.True(Sorts(bad, bad, bad, good, good, Leaves(110, 0), Leaves(110, 0))); // the sixth and seventh don't count
        Assert.True(Sorts(Leaves(99, 0), Leaves(0, 100))); // nor does one with too few pairs
        Assert.False(Sorts(good, bad));
    }

    [Fact]
    public void Unlisted_maps_dont_count()
    {
        Maps(Leaves(0, 150), Leaves(120, 0));
        tiny.Write("ini/GameMap.dat", TinyClient.MapDat([new(2001, "map/map/m1.7z", 256)]));
        Assert.False(Gather(tiny).Facts.SortsLying);
        File.Delete(tiny.PathOf("ini/GameMap.dat")); // without a list all count, and here it is a draw
        tiny.WriteMap("m2", DMapFile.Read(PackedMap.Unpack(tiny.Read("map/map/m0.7z"))), false);
        Assert.True(Gather(tiny).Facts.SortsLying);
    }
}
