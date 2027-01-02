using System.Collections.Concurrent;
using System.Collections.Immutable;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

public sealed class CheckTests : IDisposable
{
    private readonly TinyClient tiny = new(TinyKind.Json);
    private readonly GameClient client;

    public CheckTests() => client = tiny.Open();
    public void Dispose() => tiny.Dispose();

    private static MapState Plain(int width = 20, int height = 16) => MapState.From(TinyClient.Map(1004, width, height));
    /// <summary>The map as if its project was opened again: the same content, other Ids.</summary>
    private static MapState Again(MapState state) => MapState.From(state.ToFile());
    private static MapState With(MapState state, params MapThing[] things) =>
        state with { Objects = [.. things.Select(t => new Placed(Placed.NewId(), t)), .. state.Objects] };
    private static MapState Exits(MapState state, params (int X, int Y)[] cells) =>
        state with { Exits = [.. cells.Select(c => new Placed(Placed.NewId(), new Exit(c.X, c.Y, 1)))] };

    private static MapState Cells(MapState state, params (int X, int Y, ushort Blocked, short Height)[] cells)
    {
        var writer = state.Cells.Edit();
        foreach (var (x, y, blocked, height) in cells)
            writer[x, y] = new(blocked, 0, height);
        return state with { Cells = writer.Done() };
    }

    private IReadOnlyList<Finding> Run(MapState state, MapState? original = null) => MapChecks.Run(state, original, client, null, Stop);

    /// <summary>The one finding there is.</summary>
    private Finding One(MapState state, Severity severity, params string[] words)
    {
        var found = Assert.Single(Run(state));
        Assert.Equal(severity, found.Severity);
        Assert.All(words, w => Assert.Contains(w, found.Text));
        Assert.False(found.WasThere);
        return found;
    }

    [Theory, InlineData(1004), InlineData(1005), InlineData(1006)]
    public void A_good_map_has_nothing_to_report(int version) => Assert.Empty(Run(MapState.From(TinyClient.Map(version))));

    [Fact]
    public void A_ground_that_is_missing_or_broken()
    {
        tiny.Write("map/puzzle/broken.pul", "PUZZLE"u8.ToArray());
        var lost = One(Plain() with { Ground = new(260, "map/puzzle/no.pul") }, Severity.Problem, "ground", "map/puzzle/no.pul", "missing");
        Assert.Equal((null, null), (lost.Cell, lost.Id));
        client.Refresh();
        One(Plain() with { Ground = new(260, "map/puzzle/broken.pul") }, Severity.Problem, "ground", "broken.pul", "can't be read");
    }

    [Fact]
    public void A_ground_the_project_brings_is_there()
    {
        var state = Plain() with { Ground = new(260, "map/puzzle/new.pul") };
        var files = new LayeredFiles(client,
            ImmutableDictionary<string, byte[]>.Empty.Add("map/puzzle/new.pul", tiny.Read("map/puzzle/plain.pul")));
        Assert.Empty(MapChecks.Run(state, null, files, null, Stop));
        Assert.Single(Run(state));
    }

    [Fact]
    public void A_scene_that_is_missing_broken_or_locked()
    {
        tiny.Write("map/scene/broken.scene", [1, 0, 0, 0, 9]);
        tiny.Write("map/scene/locked.scene", TinyClient.Scene("ani/test.ani", "House", 1, 1, default));
        client.Refresh();
        SceneObject At(string file) => new() { File = new(260, file), X = 7, Y = 8 };
        var state = With(Plain(), At("map/scene/no.scene"));
        var found = One(state, Severity.Problem, "map/scene/no.scene", "missing");
        Assert.Equal(((7, 8), state.Objects[0].Id), (found.Cell, found.Id));
        One(With(Plain(), At("map/scene/broken.scene")), Severity.Problem, "broken.scene", "can't be read");
        using (new FileStream(tiny.PathOf("map/scene/locked.scene"), FileMode.Open, FileAccess.Read, FileShare.None))
            One(With(Plain(), At("map/scene/locked.scene")), Severity.Problem, "locked.scene", "can't be read");
        Assert.Empty(Run(With(Plain(), At("map/scene/locked.scene"))));
    }

    [Fact]
    public void A_picture_nobody_will_see()
    {
        var tree = TinyClient.Picture("Tree", 2, 3);
        var state = With(Plain(), tree with { Key = new(128, "Palm") });
        var found = One(state, Severity.Problem, "Palm", "ani/test.ani");
        Assert.Equal(((2, 3), state.Objects[0].Id), (found.Cell, found.Id));
        // in the table, but its file is not there
        One(With(Plain(), tree with { Key = new(128, "Gone") }), Severity.Problem, "Gone", "data/gone.tga");
        One(With(Plain(), tree with { Ani = new(260, "ani/no.ani") }), Severity.Problem, "Tree", "ani/no.ani");
        One(With(Plain(), tree with { Key = new(128) }), Severity.Problem, "no name");
        var lying = MapState.From(TinyClient.Map(1006));
        One(lying with { Lying = lying.Lying.Add(new(Placed.NewId(), tree with { OnGround = true, Key = new(128, "Gone") })) },
            Severity.Problem, "Gone");

        tiny.Write("map/scene/gone.scene", TinyClient.Scene("ani/test.ani", "Gone", 1, 1, default));
        client.Refresh();
        One(With(Plain(), new SceneObject { File = new(260, "map/scene/gone.scene"), X = 4, Y = 4 }), Severity.Problem,
            "map/scene/gone.scene", "Gone");
    }

    /// <summary>It is there, but the map shows only the sign of a missing one.</summary>
    [Fact]
    public void A_broken_picture()
    {
        tiny.Write("data/tree.tga", new byte[5]);
        client.Refresh();
        One(With(Plain(), TinyClient.Picture("Tree", 2, 3)), Severity.Problem, "Tree", "can't be read", "data/tree.tga");
    }

    [Fact]
    public void A_locked_picture_table_is_a_finding_too()
    {
        using var held = new FileStream(tiny.PathOf("ani/test.json"), FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Contains(Run(Plain()), f => f.Text.Contains("Tree") && f.Text.Contains("can't be read"));
    }

    [Fact]
    public void A_background_that_is_missing()
    {
        var back = new Placed(Placed.NewId(), new BackgroundObject { File = new(260, "map/puzzle/sky.pul") });
        var found = One(Plain() with { Layers = [new(new(1, 4, 30, 30, [], []), [back])] }, Severity.Problem, "background",
            "map/puzzle/sky.pul");
        Assert.Equal((null, back.Id), (found.Cell, found.Id));
    }

    [Fact]
    public void A_missing_sound_is_a_hint()
    {
        var found = One(With(Plain(), new SoundObject { File = new(260, "sound/no.wav"), X = 640, Y = 16 }), Severity.Hint,
            "sound/no.wav", "missing");
        Assert.Equal((0, 0), found.Cell);
    }

    [Fact]
    public void An_effect_is_only_unknown_to_a_library()
    {
        var state = With(Plain(), new EffectObject { Name = new(64, "nosuch"), X = 640, Y = 256 });
        Assert.Empty(Run(state));
        var library = Library.Gather(client, null, Stop);
        var found = MapChecks.Run(state, null, client, library, Stop);
        Assert.Equal((Severity.Hint, state.Objects[0].Id), Assert.Single(found, f => f.Text.Contains("nosuch")) is var f
            ? (f.Severity, f.Id!.Value) : default);
        Assert.Equal(!library.KnowsEffect("fire"), found.Any(f => f.Text.Contains("fire")));
    }

    [Fact]
    public void Exits_outside_the_map()
    {
        Assert.Empty(Run(Exits(Plain(), (0, 0), (19, 0), (0, 15), (19, 15))));
        foreach (var cell in ((int, int)[])[(-1, 0), (0, -1), (20, 15), (19, 16)])
            Assert.Equal(cell, One(Exits(Plain(), cell), Severity.Problem, "exit", "outside").Cell);
    }

    [Fact]
    public void Exits_on_blocked_cells_as_the_game_sees_them()
    {
        var state = Exits(Plain(), (3, 3));
        Assert.Equal((3, 3), One(Cells(state, (3, 3, 5, 0)), Severity.Problem, "exit", "blocked").Cell);
        Assert.Empty(Run(Cells(state, (3, 3, 4, 0)))); // 0x04 surface flag alone is walkable in Conquer.exe
        One(Exits(Plain(), (12, 9)), Severity.Problem, "exit", "building"); // the house blocks 10..12, 8..9
        Assert.Empty(Run(Exits(Plain(), (13, 9), (12, 10), (9, 9))));

        tiny.Write("map/scene/bridge.scene", TinyClient.Scene("ani/test.ani", "House", 1, 1, new(0, 0, 0)));
        client.Refresh();
        Assert.Empty(Run(With(Cells(state, (3, 3, 1, 0)), new SceneObject { File = new(260, "map/scene/bridge.scene"), X = 3, Y = 3 })));
    }

    [Theory]
    [InlineData(20, 5, 1, 1, true), InlineData(19, 5, 1, 1, false), InlineData(-1, 5, 1, 1, true), InlineData(5, 16, 1, 1, true),
        InlineData(5, -1, 1, 1, true)]
    // its base runs backwards
    [InlineData(21, 5, 2, 1, true), InlineData(21, 5, 3, 1, false), InlineData(5, 18, 1, 3, true), InlineData(5, 18, 1, 4, false)]
    [InlineData(20, 5, 0, 0, true), InlineData(19, 5, 0, 0, false)]
    public void Pictures_outside_the_map(int x, int y, int width, int height, bool outside)
    {
        var state = With(Plain(), TinyClient.Picture("Tree", x, y) with { BaseWidth = width, BaseHeight = height });
        if (outside)
            Assert.Equal((x, y), One(state, Severity.Hint, "Tree", "outside").Cell);
        else
            Assert.Empty(Run(state));
    }

    [Fact]
    public void Scenes_outside_the_map()
    {
        Assert.Empty(Run(With(Plain(), TinyClient.House(21, 16)))); // covers 19..21, 15..16
        One(With(Plain(), TinyClient.House(22, 16)), Severity.Hint, "house.scene", "outside");
        One(With(Plain(), TinyClient.House(21, 17)), Severity.Hint, "house.scene", "outside");
        One(With(Plain(), TinyClient.House(-1, 5)), Severity.Hint, "house.scene", "outside");
    }

    [Theory, InlineData(0, 0, false), InlineData(1279, 511, false), InlineData(1280, 511, true), InlineData(1279, 512, true),
        InlineData(-1, 0, true), InlineData(0, -1, true)]
    public void Effects_and_sounds_outside_the_map(int x, int y, bool outside)
    {
        foreach (MapThing thing in (MapThing[])[new EffectObject { Name = new(64, "fire"), X = x, Y = y },
            new SoundObject { File = new(260, "sound/water.wav"), X = x, Y = y }])
            if (outside)
                One(With(Plain(), thing), Severity.Hint, "outside");
            else
                Assert.Empty(Run(With(Plain(), thing)));
    }

    [Fact]
    public void Only_more_than_a_slope_is_a_jump()
    {
        Assert.Empty(Run(Cells(Plain(), (5, 5, 0, 32), (15, 3, 0, -32))));
        var found = One(Cells(Plain(), (5, 5, 0, 33)), Severity.Hint, "33");
        Assert.Contains(found.Cell, ((int, int)?[])[(5, 5), (4, 5), (6, 5), (5, 4), (5, 6)]);
        One(Cells(Plain(), (5, 5, 0, -33)), Severity.Hint, "33");
        One(Cells(Plain(), (5, 5, 0, short.MinValue), (5, 6, 0, short.MaxValue)), Severity.Hint, "65535");
        Assert.Empty(Run(Cells(Plain(), (5, 5, 1, 500)))); // nobody walks on a blocked cell
    }

    [Fact]
    public void Jumps_that_touch_are_one_finding_with_the_largest()
    {
        var found = One(Cells(Plain(), (5, 3, 0, 50), (6, 3, 0, 60), (7, 3, 0, 90), (8, 3, 0, 60)), Severity.Hint, "up to 90");
        Assert.Equal(3, found.Cell!.Value.Y + (found.Cell.Value.Y == 2 ? 1 : 0)); // either side of the largest step
        Assert.Equal(7, found.Cell.Value.X);
        Assert.Equal(2, Run(Cells(Plain(), (5, 3, 0, 50), (15, 3, 0, 60))).Count);
    }

    [Theory, InlineData(63, 5, 64, 5), InlineData(5, 63, 5, 64)]
    public void Jumps_between_two_squares_of_the_grid(int x, int y, int x2, int y2)
    {
        var walls = Enumerable.Range(0, 70).SelectMany(i => Enumerable.Range(0, 70).Select(j => (i, j, (ushort)1, (short)0)))
            .Where(c => (c.i, c.j) != (x, y) && (c.i, c.j) != (x2, y2));
        One(Cells(Plain(70, 70), [.. walls, (x2, y2, 0, 40)]) with { Exits = [] }, Severity.Hint, "by 40 ", "2 cells");
    }

    [Fact]
    public void Jumps_go_by_what_scenes_lay_over_the_map()
    {
        tiny.Write("map/scene/bridge.scene", TinyClient.Scene("ani/test.ani", "House", 2, 2, new(0, 0, 100)));
        client.Refresh();
        var bridge = new SceneObject { File = new(260, "map/scene/bridge.scene"), X = 6, Y = 6 };
        One(With(Plain(), bridge), Severity.Hint, "up to 100");
        // the house blocks them
        Assert.Empty(Run(With(Cells(Plain(), (5, 5, 0, 900), (6, 5, 0, 900), (5, 6, 0, 900), (6, 6, 0, 900)),
            bridge with { File = new(260, "map/scene/house.scene"), X = 6, Y = 6 })));
    }

    [Fact]
    public void What_the_original_had_is_marked()
    {
        var bad = Cells(With(Exits(Plain(), (3, 3), (50, 3)), TinyClient.Picture("Gone", 2, 2), TinyClient.Picture("Tree", 40, 2),
            new SoundObject { File = new(260, "sound/no.wav") }),
            (3, 3, 1, 0), (6, 12, 0, 70)) with { Ground = new(260, "map/puzzle/no.pul") };
        var all = Run(bad, Again(bad));
        Assert.Equal(7, all.Count);
        Assert.All(all, f => Assert.True(f.WasThere, f.Text));
        Assert.All(Run(bad, Plain()), f => Assert.False(f.WasThere, f.Text));
        Assert.Empty(Run(Plain(), bad));
    }

    [Fact]
    public void The_same_mistake_in_another_place_is_new()
    {
        var original = With(Exits(Plain(), (50, 3)), TinyClient.Picture("Gone", 2, 2));
        var found = Run(With(original with { Exits = [.. original.Exits, .. Exits(original, (50, 4)).Exits] },
            TinyClient.Picture("Gone", 3, 2)), Again(original));
        Assert.Equal([(2, 2), (50, 3)], found.Where(f => f.WasThere).Select(f => f.Cell!.Value).Order());
        Assert.Equal([(3, 2), (50, 4)], found.Where(f => !f.WasThere).Select(f => f.Cell!.Value).Order());
    }

    [Fact]
    public void A_twin_of_an_old_mistake_is_new()
    {
        var original = With(Plain(), TinyClient.Picture("Tree", 30, 2));
        var found = Run(With(original, TinyClient.Picture("Tree", 30, 2)), Again(original));
        Assert.Equal((1, 1), (found.Count(f => f.WasThere), found.Count(f => !f.WasThere)));
    }

    [Fact]
    public void An_exit_the_user_blocked_is_new()
    {
        var original = Plain();
        Assert.False(Assert.Single(Run(Cells(original, (3, 3, 1, 0)), original)).WasThere);
    }

    [Fact]
    public void A_new_jump_beside_an_old_cliff_is_not_hidden_by_it()
    {
        var original = Cells(Plain(), (5, 3, 0, 100));
        var found = Run(Cells(original, (6, 3, 0, 40)), original);
        Assert.Contains(found, f => f is { WasThere: true } && f.Text.Contains("100"));
        Assert.Contains(found, f => f is { WasThere: false } && f.Text.Contains("40"));
        Assert.All(Run(Cells(original, (5, 3, 0, 101)), original), f => Assert.False(f.WasThere)); // higher than it was
        Assert.All(Run(Cells(original, (5, 3, 0, 90)), original), f => Assert.True(f.WasThere)); // lower than it was
        Assert.All(Run(Cells(original, (5, 2, 1, 0)), original), f => Assert.True(f.WasThere)); // a part of it is blocked now
    }

    [Fact]
    public void A_file_missing_many_times_is_one_finding_and_new_uses_are_apart()
    {
        SoundObject Sound(int x) => new() { File = new(260, "sound/no.wav"), X = x, Y = 100 };
        var original = With(Plain(), Sound(100), Sound(200), Sound(300));
        var one = Assert.Single(Run(original));
        Assert.EndsWith("(3 times)", one.Text);
        Assert.Equal(original.Objects[0].Id, one.Id);
        var found = Run(With(original, Sound(400), Sound(500)), Again(original));
        Assert.Equal([(false, true), (true, true)],
            found.Select(f => (f.WasThere, f.Text.EndsWith(f.WasThere ? "(3 times)" : "(2 times)"))).Order());
        // these are about the things
        Assert.Equal(2, Run(With(Plain(), TinyClient.Picture("Tree", 30, 2), TinyClient.Picture("Tree", 30, 2))).Count);
    }

    [Fact]
    public void Problems_come_before_hints()
    {
        var found =
            Run(Cells(With(Exits(Plain(), (50, 3)), new SoundObject { File = new(260, "sound/no.wav") }, TinyClient.Picture("Gone", 2, 2)),
            (6, 12, 0, 70)));
        Assert.Equal([Severity.Problem, Severity.Problem, Severity.Hint, Severity.Hint], found.Select(f => f.Severity));
    }

    [Theory, InlineData(int.MaxValue), InlineData(int.MinValue)]
    public void Impossible_places_do_no_harm(int far)
    {
        var picture = TinyClient.Picture("Tree", far, far);
        var found = Run(With(Exits(Plain(), (far, far)), picture, picture with { BaseWidth = far, BaseHeight = far },
            new SceneObject { File = new(260, "map/scene/house.scene"), X = far, Y = far },
            new EffectObject { Name = new(64, "fire"), X = far, Y = far }));
        Assert.Contains(found, f => f.Text.Contains("exit"));
    }

    [Fact]
    public void It_can_be_stopped() =>
        Assert.ThrowsAny<OperationCanceledException>(() => MapChecks.Run(Plain(), null, client, null, new CancellationToken(true)));

    /// <summary>
    /// How often each rule speaks up on the listed maps of real clients, and that all of it is known when the map is opened again.
    /// </summary>
    [Theory(SkipTestWithoutData = true), MemberData(nameof(RealClientTests.Clients), MemberType = typeof(RealClientTests))]
    public void Real_maps_are_not_flooded(string folder)
    {
        using var real = GameClient.Open(folder);
        var counts = new ConcurrentBag<(string Map, int Problems, int Hints)>();
        var strange = new ConcurrentBag<string>();
        var backgrounds = new ConcurrentBag<string>();
        Parallel.ForEach(real.Maps.DistinctBy(m => GameText.PathKey(m.File)), entry =>
        {
            string file = GameText.PathKey(entry.File);
            if (real.ReadMap(file) is not { } map)
                return;
            var state = MapState.From(map);
            var found = MapChecks.Run(state, Again(state), real, null, Stop,
                new(Guid.Empty, ProjectKind.Change, file, file, entry.Id, entry.PieceSize));
            counts.Add((file, found.Count(f => f.Severity == Severity.Problem), found.Count(f => f.Severity == Severity.Hint)));
            foreach (var f in found.Where(f => !f.WasThere))
                strange.Add($"{file}: {f.Text}");
            foreach (var f in found.Where(f => f.Text.StartsWith("The background") && f.Severity == Severity.Hint
                || f.Text.EndsWith("of another size.")))
                backgrounds.Add($"{file}: {f.Text}");
        });
        TestContext.Current.TestOutputHelper?.WriteLine($"{counts.Count} maps, {counts.Sum(c => c.Problems)} problems, "
            + $"{counts.Sum(c => c.Hints)} hints; most: "
            + string.Join(", ", counts.OrderByDescending(c => c.Problems + c.Hints).Take(5)));
        TestContext.Current.TestOutputHelper?.WriteLine(string.Join("\n", backgrounds.Order()));
        Assert.Empty(strange);
        Assert.All(counts, c => Assert.InRange(c.Problems + c.Hints, 0, 100));
    }
}
