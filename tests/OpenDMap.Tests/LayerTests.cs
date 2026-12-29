using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.LayerHelpers;

namespace OpenDMap.Tests;

/// <summary>Edits of backgrounds.</summary>
public sealed class LayerTests
{
    private static string NameOf(Placed item) => item.Thing is BackgroundObject back
        ? Path.GetFileNameWithoutExtension(back.File.Value.Replace('\\', '/')) : "+";
    private static string Row(MapState s, int row) =>
        row switch { G => "|", L => "lying", S => "standing", _ => string.Concat(s.Layers[row].Items.Select(NameOf)) };
    /// <summary>From back to front, with | for the ground.</summary>
    private static string Order(MapState s) =>
        string.Join(" ", LayerOrder.Of([.. s.Layers.Select(l => l.Info.Index)]).Select(row => Row(s, row)));
    private static string Rows(MapState s) => string.Join(" ", LayerEdits.Rows(s).Select(row => Row(s, row)));
    private static int[] Indexes(MapState s) => [.. s.Layers.Select(l => l.Info.Index)];
    private static int Item(MapState s, string name) => s.Layers.SelectMany(l => l.Items).Single(i => NameOf(i) == name).Id;
    private static int LayerOf(MapState s, string name) => s.Layers.IndexOf(s.Layers.Single(l => l.Items.Any(i => NameOf(i) == name)));
    private static byte[] Bytes(MapState s) => s.ToFile().Write();
    /// <summary>What comes back when the map is written and read again.</summary>
    private static MapState Again(MapState s) => MapState.From(DMapFile.Read(Bytes(s)));

    [Theory]
    [InlineData(1006, new[] { 0, 1 }, "a b | lying standing")]
    [InlineData(1004, new[] { 0, 1 }, "a b | standing")] // it can't hold lying ones
    [InlineData(1004, new[] { 0, 2 }, "a | b standing")]
    [InlineData(1004, new[] { 2 }, "| lying a standing")] // but here something lies over them
    [InlineData(1004, new[] { 5, 6 }, "| standing a b")]
    [InlineData(1006, new[] { 1, 0 }, "b | a lying standing")]
    [InlineData(1004, new int[0], "| standing")]
    public void The_list_has_a_row_for_all_that_can_be_passed(int version, int[] indexes, string rows) =>
        Assert.Equal(rows, Rows(Map(version, indexes)));

    [Theory]
    [InlineData(new int[0], "new | lying standing", new[] { 0 })]
    [InlineData(new[] { 0, 1 }, "a b new | lying standing", new[] { 0, 1, 2 })]
    [InlineData(new[] { 0, 2 }, "a new | b lying standing", new[] { 0, 1, 3 })]
    [InlineData(new[] { 1, 0 }, "b new | a lying standing", new[] { 0, 1, 3 })]
    [InlineData(new[] { 5, 6 }, "new | lying standing a b", new[] { 0, 4, 5 })]
    public void A_new_one_lies_directly_below_the_ground(int[] indexes, string order, int[] numbers)
    {
        foreach (int version in (int[])[1004, 1005, 1006])
        {
            var before = Map(version, indexes);
            var after = LayerEdits.Add(before, "map/puzzle/new.pul");
            Assert.Equal((order, order), (Order(after), Order(Again(after))));
            Assert.Equal(numbers, Indexes(after));
            var added = after.Layers[LayerOf(after, "new")];
            Assert.Equal((4, 30, 30), (added.Info.Kind, added.Info.MoveRateX, added.Info.MoveRateY));
            Assert.Equal(version >= 1005 ? [160, 5, 6] : [], added.Info.Extra);
            // the others keep all but their number
            foreach (var old in before.Layers)
                Assert.Contains(after.Layers, l => l.Items == old.Items && l.Info with { Index = old.Info.Index } == old.Info);
            // and taking it away again gives the file back, if its numbers were the plain ones
            var gone = LayerEdits.Delete(after, Item(after, "new"));
            Assert.Equal(Order(before), Order(gone));
            if (Indexes(before).SequenceEqual(Indexes(gone)))
                Assert.Equal(Bytes(before), Bytes(gone));
        }
    }

    [Fact]
    public void Our_own_files_are_named_as_the_maps_do()
    {
        const string own = "map/puzzle/odm-0123456789abcdef.pul";
        var s = LayerEdits.Add(Map(1004), own);
        Assert.Equal(@"map\puzzle\odm-0123456789abcdef.pul", ((BackgroundObject)s.Layers[0].Items[0].Thing).File.Value);
        s = LayerEdits.Change(LayerEdits.Add(Map(1004), "map/puzzle/a.pul"), 0, own);
        Assert.Equal("map/puzzle/a.pul", ((BackgroundObject)s.Layers[0].Items[0].Thing).File.Value); // nobody has the Id 0
        s = LayerEdits.Change(s, s.Layers[0].Items[0].Id, own);
        Assert.Equal(@"map\puzzle\odm-0123456789abcdef.pul", ((BackgroundObject)s.Layers[0].Items[0].Thing).File.Value);
        Assert.Throws<ArgumentException>(() => LayerEdits.Add(Map(1004), new string('a', 300)));
    }

    [Fact]
    public void Taking_one_away_moves_no_other()
    {
        var s = Map(1006, 0, 2); // without new numbers b would lie over the lying objects then
        var after = LayerEdits.Delete(s, Item(s, "a"));
        Assert.Equal(("| b lying standing", 1), (Order(after), after.Layers[0].Info.Index));
        Assert.Equal("a | lying standing", Order(LayerEdits.Delete(s, Item(s, "b"))));
    }

    [Fact]
    public void Effects_in_a_layer_stay()
    {
        foreach (int version in (int[])[1004, 1006])
        {
            var s = Map(version,
                [Layer(version, 0, Back("a"), Fire(version), Fire(version)), Layer(version, 2, Back("b"), Back("c"), Fire(version))]);
            var fires = s.Layers[0].Items.Skip(1).ToArray();
            var after =
                LayerEdits.Move(LayerEdits.SetSpeed(LayerEdits.Change(LayerEdits.Add(s, "map/puzzle/new.pul"), Item(s, "a"),
                "map/puzzle/z.pul"), 0, 50, 60), 0, 1);
            Assert.Equal("new z++ | bc+", string.Join(" ", Rows(after).Split(' ')[..4]));
            Assert.Equal(fires, after.Layers[1].Items.Skip(1));

            // the layer stays for them, and nothing else gets another number
            Assert.Equal(fires.Select(f => f.Id).Order(), LayerEdits.LeftAlone(s, Item(s, "a")).Order());
            after = LayerEdits.Delete(s, Item(s, "a"));
            Assert.Equal("++ | bc+", string.Join(" ", Order(after).Split(' ')[..3]));
            Assert.Equal((2, s.Layers[1]), (after.Layers.Length, after.Layers[1]));
            Assert.DoesNotContain("++", Rows(after));
            Assert.Equal(Order(after), Order(Again(after)));
            // with them it goes
            after = LayerEdits.Delete(ObjectEdits.Delete(s, LayerEdits.LeftAlone(s, Item(s, "a"))), Item(s, "a"));
            Assert.Equal("| bc+", string.Join(" ", Order(after).Split(' ')[..2]));

            // one of several leaves the effects with the other
            Assert.Empty(LayerEdits.LeftAlone(s, Item(s, "b")));
            Assert.Equal("a++ | c+", string.Join(" ", Rows(LayerEdits.Delete(s, Item(s, "b"))).Split(' ')[..3]));
        }
    }

    [Fact]
    public void A_background_goes_up_and_down_row_by_row()
    {
        var s = Map(1006, 0, 1);
        string[] way = ["a b | lying standing", "b a | lying standing", "b | a lying standing", "b | lying a standing",
            "b | lying standing a"];
        for (int i = 1; i < way.Length; i++)
            Assert.Equal(way[i], Order(s = LayerEdits.Move(s, LayerOf(s, "a"), 1)));
        Assert.Same(s, LayerEdits.Move(s, LayerOf(s, "a"), 1)); // there is nothing above
        for (int i = way.Length - 2; i >= 0; i--)
            Assert.Equal(way[i], Order(s = LayerEdits.Move(s, LayerOf(s, "a"), -1)));
        Assert.Same(s, LayerEdits.Move(s, LayerOf(s, "a"), -1));
        Assert.Equal(Bytes(Map(1006, 0, 1)), Bytes(s));
        Assert.Equal(way[3], Order(LayerEdits.Move(s, 0, 3)));
        Assert.Equal(way[4], Order(LayerEdits.Move(s, 0, 99)));
        Assert.Same(s, LayerEdits.Move(s, 0, 0));
    }

    [Fact]
    public void Where_nothing_can_lie_it_passes_lying_and_standing_objects_at_once()
    {
        var s = Map(1004, 0);
        Assert.Equal("| a lying standing", Order(s = LayerEdits.Move(s, 0, 1)));
        Assert.Equal("| lying standing a", Order(s = LayerEdits.Move(s, 0, 1)));
        Assert.Equal("| a lying standing", Order(s = LayerEdits.Move(s, 0, -1)));
        // with one between them there are two rows
        Assert.Equal("| b lying a standing", Order(LayerEdits.Move(Map(1004, 2, 0), 1, 1)));
        Assert.Equal("| lying a standing b", Order(LayerEdits.Move(Map(1004, 2, 0), 1, 4)));
    }

    [Fact]
    public void Layers_that_are_no_row_are_passed_without_a_click()
    {
        var s = Map(1004, [Layer(1004, 0, Fire(1004)), Layer(1004, 1, Back("a")), Layer(1004, 2, Fire(1004)), Layer(1004, 3, Back("b"))]);
        Assert.Equal("a b | standing", Rows(s));
        Assert.Same(s, LayerEdits.Move(s, 1, -1));
        Assert.Equal("b a | standing", Rows(LayerEdits.Move(s, 1, 1)));
        Assert.Equal("b a | standing", Rows(LayerEdits.Move(s, 3, -1)));
    }

    [Fact]
    public void Any_order_can_be_made_and_nothing_else_changes()
    {
        var random = new Random(5);
        for (int run = 0; run < 500; run++)
        {
            int version = random.Next(2) == 0 ? 1004 : 1006;
            var s = Map(version, [.. Enumerable.Range(0, random.Next(1, 6)).Select(_ => random.Next(9))]);
            string[] Without(MapState map, string name) => [.. Order(map).Split(' ').Where(n => n != name)];
            for (int step = 0; step < 6; step++)
            {
                int layer = random.Next(s.Layers.Length), by = random.Next(2) * 2 - 1;
                string name = NameOf(s.Layers[layer].Items[0]);
                string[] rows = Rows(s).Split(' ');
                var next = LayerEdits.Move(s, layer, by);
                Assert.Equal(Without(s, name), Without(next, name));
                int at = Array.IndexOf(rows, name);
                if (at + by < 0 || at + by >= rows.Length)
                    Assert.Same(s, next);
                else
                {
                    // it passes its neighbour, and not the next one after that
                    string[] order = Order(next).Split(' ');
                    int now = Array.IndexOf(order, name);
                    Assert.Equal(by, Math.Sign(now - Array.IndexOf(order, rows[at + by])));
                    if (at + 2 * by >= 0 && at + 2 * by < rows.Length)
                        Assert.Equal(by, Math.Sign(Array.IndexOf(order, rows[at + 2 * by]) - now));
                }
                Assert.Equal(Order(next), Order(Again(next)));
                s = next;
            }
        }
    }

    [Fact]
    public void Edits_that_change_nothing_give_the_same_map()
    {
        var s = Map(1006, 0, 2);
        int a = Item(s, "a"), fire = s.Objects[^1].Id;
        Assert.Same(s, LayerEdits.SetSpeed(s, 0, 30, 100));
        Assert.Same(s, LayerEdits.Change(s, a, "MAP/puzzle/a.pul"));
        foreach (int nobody in (int[])[-1, 0, fire])
        {
            Assert.Same(s, LayerEdits.Delete(s, nobody));
            Assert.Same(s, LayerEdits.Change(s, nobody, "map/puzzle/b.pul"));
            Assert.Empty(LayerEdits.LeftAlone(s, nobody));
        }
        foreach (int nowhere in (int[])[-1, 2])
        {
            Assert.Same(s, LayerEdits.Move(s, nowhere, 1));
            Assert.Same(s, LayerEdits.SetSpeed(s, nowhere, 1, 1));
        }
        var other = LayerEdits.SetSpeed(LayerEdits.Change(s, a, "map/puzzle/z.pul"), 0, 70, 80);
        Assert.Equal((70, 80, "z", a), (other.Layers[0].Info.MoveRateX, other.Layers[0].Info.MoveRateY, NameOf(other.Layers[0].Items[0]),
            other.Layers[0].Items[0].Id));
        Assert.Same(s.Layers[1], other.Layers[1]);
        Assert.Equal(Bytes(s), Bytes(LayerEdits.SetSpeed(LayerEdits.Change(other, a, @"map\puzzle\a.pul"), 0, 30, 100)));
    }

    [Fact]
    public void Another_movement_is_a_file_of_its_own()
    {
        var still = (PieceGround)GroundFile.Read(TinyClient.Ground("ani/sky.ani", 3, 2, i => (ushort)i));
        var (path, file) = LayerEdits.WithRoll(still, 20, -10);
        Assert.Equal(OwnFiles.Ground(file), path);
        Assert.Equal(TinyClient.Ground("ani/sky.ani", 3, 2, i => (ushort)i, (20, -10)), file);
        var moving = (PieceGround)GroundFile.Read(file);
        Assert.Equal(still.Write(), LayerEdits.WithRoll(moving, 0, 0).File);
        Assert.Equal(path, LayerEdits.WithRoll(moving, 20, -10).Path);
        Assert.NotEqual(path, LayerEdits.WithRoll(moving, 20, -11).Path);
    }

    /// <summary>In real clients nearly all sky backgrounds share one table, so its name says nothing.</summary>
    [Fact]
    public void With_another_movement_a_background_keeps_its_name()
    {
        using var tiny = Skies();
        // the same table, but other pieces than those of the rest
        tiny.Write("map/puzzle/near.pul", TinyClient.Ground("ani/sky.ani", 4, 3, i => (ushort)(i % 2), (3, 3)));
        using var client = tiny.Open();
        var library = Library.Gather(client, null, Stop);
        var added = new Dictionary<string, byte[]>();
        string? Name(string file, int across, int down, Library? known)
        {
            var (path, made) = LayerEdits.WithRoll((PieceGround)client.ReadGround(file)!, across, down);
            added[path] = made;
            return LayerEdits.NameOf(Map(1004), path, p => (PieceGround)GroundFile.Read(added[p]), known);
        }
        Assert.Equal("near", Name("map/puzzle/near.pul", 5, 5, library));
        Assert.Equal("near", Name("map/puzzle/near.pul", 0, 0, library)); // that is a file of the other kind
        Assert.Equal("clouds", Name("map/puzzle/clouds.pul", 5, 5, library)); // two maps have it, one the others that are the same
        Assert.Equal("sky", Name("map/puzzle/near.pul", 5, 5, null)); // the table, until the maps have been read
        tiny.Write("map/puzzle/new.pul", TinyClient.Ground("ani/sky.ani", 1, 1, _ => 0));
        client.Refresh();
        Assert.Equal("sky", Name("map/puzzle/new.pul", 5, 5, library)); // on no map
        Assert.Null(LayerEdits.NameOf(Map(1004), "map/puzzle/near.pul", _ => null, library));
    }
}
