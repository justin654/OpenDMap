using System.Collections.Immutable;
using System.Text;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>The .OtherData of a map: the size of each picture, by its position in the file.</summary>
public sealed class OtherDataTests(ITestOutputHelper output)
{
    private static MapState WithLooks(string text) => MapState.From(TinyClient.Map(1006), Encoding.ASCII.GetBytes(text));
    private static (int, int)? SizeOf(string table, string name) =>
        name switch { "Leaf" => (64, 32), "Tree" => (64, 96), "Bush" => (32, 32), _ => null };
    private static string Written(MapState state, bool sizes = true) => Encoding.ASCII.GetString(state.OtherData(sizes ? SizeOf : null)!);

    [Theory, InlineData(true), InlineData(false)]
    public void Untouched_it_prints_back_the_same(bool interfaces)
    {
        string text = TinyClient.LooksText(interfaces);
        var state = WithLooks(text);
        Assert.True(state.Looks!.Understood);
        Assert.Equal(text, Written(state));
        Assert.Equal(text, Written(state, false));
        Assert.Equal(["TerrainLayer0", "TerrainLayerPicSize0"], state.Looks.Of(state.Lying[1].Id)!.Entries.Select(e => e.Section));
        Assert.Equal([("Alpha", "200"), ("Red", "17")], state.Looks.Of(state.Lying[1].Id)!.Entries[0].Values);
        Assert.Null(state.Looks.Of(state.Objects[2].Id));
    }

    [Fact]
    public void Things_removed_before_a_picture_shift_its_position()
    {
        var state = WithLooks(TinyClient.LooksText());
        // the first leaf and the first tree go; the tree's own colour goes with it
        var gone = state with { Lying = state.Lying.RemoveAt(0), Objects = state.Objects.RemoveAt(0) };
        string text = Written(gone);
        Assert.Contains("[TerrainLayer0]\r\nAlpha=255\r\nPuzzleRed=9\r\nMapObjAmount=1\r\nMapObjIndex0=0\r\nAlpha0=200\r\nRed0=17\r\n\r\n",
            text);
        Assert.Contains("[InteractiveLayer0]\r\nAlpha=255\r\nPuzzleRed=9\r\nMapObjAmount=0\r\n\r\n", text);
        Assert.Contains("[InteractiveLayerPicSize0]\r\nMapObjAmount=1\r\nMapObjIndex0=0\r\nWidth0=64\r\nHeight0=96\r\n"
            + "ZFInterface0=0\r\n\r\n", text);
        // with or without telling it which are gone
        var told = gone with { Looks = gone.Looks!.Remove(new HashSet<int> { state.Lying[0].Id, state.Objects[0].Id }) };
        Assert.Equal(text, Written(told));
        Assert.Null(told.Looks!.Of(state.Objects[0].Id));
        Assert.NotNull(state.Looks!.Of(state.Objects[0].Id));
        Assert.Same(told.Looks, told.Looks.Remove(new HashSet<int> { state.Objects[0].Id, -1 }));
        // read again it says the same about the same pictures
        var again = MapState.From(told.ToFile(), told.OtherData(SizeOf));
        Assert.Equal(told.Looks.Of(state.Lying[1].Id)!.Entries[0].Values, again.Looks!.Of(again.Lying[0].Id)!.Entries[0].Values);
    }

    [Fact]
    public void New_pictures_get_their_sizes()
    {
        var state = WithLooks(TinyClient.LooksText());
        Placed bush = new(Placed.NewId(), TinyClient.Picture("Bush", 1, 1)),
            unknown = new(Placed.NewId(), TinyClient.Picture("None", 1, 1)),
            leaf = new(Placed.NewId(), TinyClient.Picture("Leaf", 1, 1) with { OnGround = true }),
                sound = new(Placed.NewId(), new SoundObject());
        var more = state with { Lying = state.Lying.Add(leaf), Objects = [bush, sound, unknown, .. state.Objects] };
        string text = Written(more);
        Assert.EndsWith("""
            [TerrainLayerPicSize0]
            MapObjAmount=3
            MapObjIndex0=1
            Width0=64
            Height0=32
            ZFInterface0=0
            MapObjIndex1=0
            Width1=64
            Height1=32
            ZFInterface1=0
            MapObjIndex2=2
            Width2=64
            Height2=32
            ZFInterface2=0

            [InteractiveLayerPicSize0]
            MapObjAmount=4
            MapObjIndex0=0
            Width0=32
            Height0=32
            ZFInterface0=0
            MapObjIndex1=2
            Width1=0
            Height1=0
            ZFInterface1=0
            MapObjIndex2=3
            Width2=64
            Height2=96
            ZFInterface2=0
            MapObjIndex3=4
            Width3=64
            Height3=96
            ZFInterface3=0


            """.ReplaceLineEndings("\r\n"), text);
        Assert.Contains("[InteractiveLayer0]\r\nAlpha=255\r\nPuzzleRed=9\r\nMapObjAmount=1\r\nMapObjIndex0=3\r\n", text);
        Assert.DoesNotContain("ZFInterface", Written(more with { Looks = WithLooks(TinyClient.LooksText(false)).Looks }));
        // saving a project leaves the sizes for later, and they still come then
        var saved = MapState.From(more.ToFile(), more.OtherData(null));
        Assert.True(saved.Looks!.Understood);
        Assert.Equal(text, Written(saved));
    }

    [Fact]
    public void A_copied_look_stays_with_the_copy()
    {
        var state = WithLooks(TinyClient.LooksText());
        var look = state.Looks!.Of(state.Lying[1].Id)!;
        Placed copy = new(Placed.NewId(), state.Lying[1].Thing);
        var more = state with { Lying = state.Lying.Insert(0, copy), Looks = state.Looks.With([(copy.Id, look)]) };
        Assert.Equivalent(look, more.Looks.Of(copy.Id));
        var again = MapState.From(more.ToFile(), more.OtherData(SizeOf));
        Assert.Equal([2, 1, 2], again.Lying.Select(p => again.Looks!.Of(p.Id)!.Entries.Length));
        // cut and pasted: gone from the first, there for the second; and again for the same Id is no second entry
        var cut = more with { Lying = more.Lying.RemoveAt(2), Looks = more.Looks.Remove(new HashSet<int> { state.Lying[1].Id })
            .With([(copy.Id, look)]) };
        Assert.Equal([2, 1], cut.Lying.Select(p => cut.Looks!.Of(p.Id)!.Entries.Length));
        // into a map whose file lacks the sections, or has them with other keys
        var poor = WithLooks("[Header]\r\nA=1\r\n\r\n");
        Assert.Same(poor.Looks, poor.Looks!.With([(copy.Id, look)]));
        var other = WithLooks(TinyClient.LooksText(false));
        Assert.Equal(["Width", "Height"], other.Looks!.With([(copy.Id, look)]).Of(copy.Id)!.Entries[1].Values.Select(v => v.Key));
    }

    [Theory]
    [InlineData("[Header]\nA=1\n\n")] // other line ends
    [InlineData("[Header]\r\nA=1\r\n")] // no empty line at the end
    [InlineData("[TerrainLayer0]\r\nMapObjAmount=1\r\nMapObjIndex0=9\r\n\r\n")] // no such picture
    [InlineData("[TerrainLayer0]\r\nMapObjAmount=2\r\nMapObjIndex0=1\r\n\r\n")] // wrong count
    [InlineData("[TerrainLayer1]\r\nMapObjAmount=0\r\n\r\n")] // which pictures?
    [InlineData("[TerrainLayer0]\r\nMapObjAmount=1\r\nMapObjIndex1=0\r\n\r\n")]
    [InlineData("[TerrainLayer0]\r\nMapObjAmount=1\r\nMapObjIndex0=01\r\n\r\n")]
    [InlineData("[TerrainLayer0]\r\nMapObjAmount=1\r\nMapObjIndex0=1\r\nAlpha=3\r\n\r\n")]
    [InlineData("nonsense")]
    [InlineData("\r\n")]
    [InlineData("[")]
    public void An_unknown_kind_is_kept_as_it_is(string text)
    {
        var state = WithLooks(text);
        Assert.False(state.Looks!.Understood);
        Assert.Equal(text, Written(state));
        Assert.Null(state.Looks.Of(state.Lying[0].Id));
        Assert.Same(state.Looks, state.Looks.Remove(new HashSet<int> { state.Lying[0].Id }));
        Assert.Same(state.Looks, state.Looks.With([(1, new([]))]));
    }

    /// <summary>Copying many things looks them up in one pass. It must give what one by one gives.</summary>
    [Fact]
    public void Many_at_once_is_the_same_as_one_by_one()
    {
        foreach (string text in (string[])[TinyClient.LooksText(), TinyClient.LooksText(false),
            "[InteractiveLayer0]\r\nMapObjAmount=0\r\n\r\n[TerrainLayerPicSize0]\r\nMapObjAmount=0\r\n\r\n"])
        {
            var from = WithLooks(TinyClient.LooksText());
            int[] ids = [.. from.Lying.Concat(from.Objects).Select(p => p.Id)];
            var found = from.Looks!.Of(ids.ToHashSet());
            Assert.Equal(4, found.Count); // two leaves and two trees; nothing about the house
            Assert.All(ids, id => Assert.Equal(from.Looks.Of(id)?.Entries.Select(e => (e.Section, string.Join(",", e.Values))),
                found.GetValueOrDefault(id)?.Entries.Select(e => (e.Section, string.Join(",", e.Values)))));

            var to = WithLooks(text);
            // two that are there already and two that are new
            var things = found.Values.Zip([to.Lying[0].Id, 1_000_001, to.Objects[1].Id, 1_000_002], (look, id) => (id, look)).ToArray();
            Placed[] lying = [.. to.Lying, new(1_000_001, TinyClient.Picture("Leaf", 1, 1) with { OnGround = true })],
                objects = [new(1_000_002, TinyClient.Picture("Tree", 1, 1)), .. to.Objects];
            var single = to.Looks!;
            foreach (var (id, look) in things)
                single = single.With([(id, look)]);
            byte[] all = to.Looks!.With(things).Write(lying, objects, SizeOf);
            Assert.Equal(Encoding.ASCII.GetString(single.Write(lying, objects, SizeOf)), Encoding.ASCII.GetString(all));
            Assert.NotSame(to.Looks, to.Looks.With(things));
        }
    }

    [Fact]
    public void Positions_shift_with_anything_that_is_added_or_removed()
    {
        var things = WithLooks("").Objects;
        Placed again = new(Placed.NewId(), things[0].Thing);
        Assert.True(PictureLooks.SamePositions(things, things));
        Assert.True(PictureLooks.SamePositions(things, things.SetItem(0, new(1, (CoverObject)things[0].Thing with { X = 9 }))));
        Assert.True(PictureLooks.SamePositions(things, MapState.From(TinyClient.Map(1006)).Objects));
        var effectFirst = things.Insert(0, things[3]).RemoveAt(4);
        Assert.False(PictureLooks.SamePositions(things, effectFirst));
        Assert.False(PictureLooks.SamePositions(effectFirst, effectFirst.RemoveAt(0)));
        Assert.False(PictureLooks.SamePositions(things, things.Add(again)));
        Assert.False(PictureLooks.SamePositions(things, things.SetItem(0, new(1, TinyClient.Picture("Bush", 5, 5)))));
    }

    [Theory(SkipTestWithoutData = true), MemberData(nameof(RealClientTests.Clients), MemberType = typeof(RealClientTests))]
    public void Real_OtherData_comes_back_and_lists_every_picture(string folder)
    {
        using var client = GameClient.Open(folder);
        int files = 0, listed = 0, sizes = 0, sameSize = 0, unknown = 0, onlySizes = 0, asOurs = 0;
        var failed = new List<string>();
        Parallel.ForEach(client.Loose.In("map/map").Where(f => f.EndsWith(".OtherData", StringComparison.OrdinalIgnoreCase)), file =>
        {
            string name = Path.GetFileName(file);
            byte[] data = File.ReadAllBytes(file);
            if (client.ReadMap("map/map/" + Path.ChangeExtension(name, ".7z")) is not { } map)
            {
                lock (failed)
                    failed.Add($"{name}: no map");
                return;
            }
            var state = MapState.From(map, data);
            int same = 0, all = 0, lost = 0;
            (int, int)? SizeOf(string table, string key) => client.Frames(table, key) is [var first, ..] ? client.SizeOf(first) : null;
            string text = Encoding.ASCII.GetString(data);
            if (!text.Contains("Alpha")) // most have no colours: then they are what we write for a map that comes without one
            {
                Interlocked.Increment(ref onlySizes);
                string ours = Encoding.ASCII.GetString(PictureLooks.OnlySizes(state.Lying, state.Objects, SizeOf));
                if (ours == System.Text.RegularExpressions.Regex.Replace(text, "ZFInterface[0-9]+=0\r\n", ""))
                    Interlocked.Increment(ref asOurs);
            }
            var pictures = state.Lying.Concat(state.Objects).Where(p => p.Thing is CoverObject).ToList();
            foreach (var picture in pictures)
                if (state.Looks!.Of(picture.Id)?.Entries.FirstOrDefault(e => e.Section.Contains("PicSize")) is { Section: not null } entry)
                {
                    all++;
                    var thing = (CoverObject)picture.Thing;
                    string has = $"{entry.Values.First(v => v.Key == "Width").Value} x {entry.Values.First(v => v.Key == "Height").Value}";
                    var (width, height) = SizeOf(thing.Ani.Value, thing.Key.Value) is var (w, h) ? (w, h) : (0, 0);
                    if (has == $"{width} x {height}")
                        same++;
                    else if (width == 0)
                        lost++;
                }
            lock (failed)
            {
                files++;
                (listed, sizes, sameSize, unknown) = (listed + (all == pictures.Count ? 1 : 0), sizes + all,
                    sameSize + same, unknown + lost);
                if (!state.Looks!.Understood || !state.OtherData(null)!.AsSpan().SequenceEqual(data) || all == pictures.Count
                    && !state.OtherData(SizeOf)!.AsSpan().SequenceEqual(data))
                    failed.Add($"{name}: {(state.Looks.Understood ? "came back different" : "not understood")}");
            }
        });
        output.WriteLine($"{files} .OtherData files, {listed} with a size for every picture; of {sizes} sizes {sameSize} are the "
            + $"picture's, {unknown} are of pictures we can't find; {onlySizes} without colours, {asOurs} of them as we would write them");
        output.WriteLine(string.Join("\n", failed.Order().Take(30)));
        Assert.Empty(failed);
    }
}
