using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using SkiaSharp;

namespace OpenDMap.Tests;

public sealed class SceneTests : LiveMap
{
    private static string Layout(MapScene s) =>
        string.Join("\n", s.Lying.Concat(s.Standing).Select(p => $"{p.Id} {p.Frames[0]} {p.Place} {p.Feet}")
        .Concat(s.Markers.Order(Comparer<Marker>.Create((a, b) => (a.Id, a.X, a.Y).CompareTo((b.Id, b.X, b.Y)))).Select(m => m.ToString()))
        .Concat(s.Missing.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => m.ToString())));

    /// <summary>Some random edit, also with pictures and scenes that aren't there.</summary>
    private static MapState Edit(MapState s, Random random)
    {
        int x = random.Next(-1, 21), y = random.Next(-1, 17), at = random.Next(s.Objects.Length + 1);
        string name = new[] { "Tree", "Bush", "House", "Water", "Gone", "Nowhere" }[random.Next(6)];
        switch (random.Next(8))
        {
            case 0: return s
                with { Objects = s.Objects.Insert(0, New(TinyClient.Picture(name, x, y) with { BaseWidth = random.Next(4) })) };
            case 1: return s with { Objects = s.Objects.Insert(at, New(TinyClient.House(x, y))) };
            case 2: return s
                with { Objects = s.Objects.Add(New(new SceneObject { File = new(260, "map/scene/gone.scene"), X = x, Y = y })) };
            case 3 when s.Version == 1006: return s
                with { Lying = s.Lying.Add(New(TinyClient.Picture("Leaf", x, y) with { OnGround = true })) };
            case 4 when at < s.Objects.Length: return s with { Objects = s.Objects.RemoveAt(at) };
            case 5: return SetCell(s, Math.Clamp(x, 0, 19), Math.Clamp(y, 0, 15),
                new((ushort)random.Next(2), (ushort)random.Next(9), (short)random.Next(-40, 90)));
            case 6: return s with { Exits = [New(new Exit(x, y, 7))] };
            default: return s.Objects.IsEmpty ? s : Move(s, s.Objects[at % s.Objects.Length].Id, random.Next(-3, 4), random.Next(-3, 4));
        }
    }

    [Theory, InlineData(1004, false), InlineData(1006, false), InlineData(1006, true)]
    public void After_any_edit_the_picture_is_the_same_as_one_made_from_nothing(int version, bool sorts)
    {
        var random = new Random(version);
        var state = State(version, sorts);
        MapScene? scene = null;
        using var pictures = new PictureStore(client) { Wait = true };
        using var painter = new MapPainter(pictures); // one painter all the time, as in the window
        for (int i = 0; i < 60; i++)
        {
            state = Edit(state, random);
            scene = scene?.FitsObjectsOf(state) == true ? scene : MapScene.Build(state, client, 256, scene);
            var fresh = MapScene.Build(state, client, 256);
            Assert.Equal(Layout(fresh), Layout(scene));
            // the colours of heights remember what was there before, so they are left out
            Assert.True(Draw(painter, Still(scene, state), All & ~MapLayers.Heights).AsSpan()
                .SequenceEqual(Draw(Still(fresh), All & ~MapLayers.Heights)), $"after edit {i}");
        }
        Assert.NotEmpty(scene!.Missing);
    }

    [Fact]
    public void What_stayed_the_same_is_taken_over()
    {
        var files = new FailingFiles(client);
        var state = State();
        var first = MapScene.Build(state, files, 256);
        int reads = files.Reads;
        var second = MapScene.Build(Move(state, state.Objects[0].Id, 1, 0), files, 256, first);
        Assert.Equal(reads, files.Reads);
        Assert.Same(first.Ground, second.Ground);
        Assert.Same(first.SceneCells, second.SceneCells);
        Assert.Equal(1, second.Standing.Count(s => !first.Standing.Any(old => ReferenceEquals(old, s))));
    }

    /// <summary>An earlier scene of other files, or of a map of another size, must not lend anything.</summary>
    [Fact]
    public void Nothing_is_taken_over_from_another_map()
    {
        var first = MapScene.Build(State(), client, 256);
        var other = MapState.From(TinyClient.Map(1004, 30, 40)) with { Objects = first.State.Objects };
        Assert.Equal(Layout(MapScene.Build(other, client, 256)), Layout(MapScene.Build(other, client, 256, first)));
        var files = new FailingFiles(client);
        Assert.NotSame(first.Ground, MapScene.Build(first.State, files, 256, first).Ground);
    }

    [Fact]
    public void Only_objects_make_a_new_scene_necessary()
    {
        var state = State();
        var scene = MapScene.Build(state, client, 256);
        Assert.True(scene.FitsObjectsOf(SetCell(state, 1, 1, new(1, 0, 0)) with { Exits = [] }));
        Assert.False(scene.FitsObjectsOf(state with { Objects = state.Objects.RemoveAt(0) }));
        Assert.False(scene.FitsObjectsOf(state with { SortsLying = true }));
    }

    [Theory, InlineData("ani/test.ani"), InlineData("plain.pul"), InlineData("house.scene")]
    public void A_locked_file_counts_as_missing_and_is_tried_again(string name)
    {
        foreach (var error in new Exception[] { new IOException("in use"), new UnauthorizedAccessException("not allowed"),
            new GameFileException("broken") })
        {
            var files = new FailingFiles(client) { Fail = path => path.EndsWith(name) ? error : null };
            var broken = MapScene.Build(State(), files, 256);
            Assert.Contains(error.Message, broken.Missing.Keys);
            if (!name.EndsWith(".pul"))
                Assert.Contains(broken.Markers, m => m.Kind == MapLayers.Standing); // a sign where the house should be
            files.Fail = _ => null;
            var again = MapScene.Build(broken.State, files, 256, broken);
            Assert.Equal(Layout(MapScene.Build(broken.State, client, 256)), Layout(again));
            Assert.NotNull(again.Ground);
            Assert.Equal(["data/red.tga", "data/green.tga"], again.GroundPictures);
            Assert.True(again.SceneCells.At(12, 9) is { Blocked: 1 });
        }
    }

    [Fact]
    public void Ghosts_get_sprites_without_being_on_the_map()
    {
        var scene = MapScene.Build(State(), client, 256);
        var sprites = scene.SpritesFor([new Exit(1, 1, 1), TinyClient.Picture("Tree", 9, 9), TinyClient.House(3, 3),
            TinyClient.Picture("Gone", 1, 1), TinyClient.Picture("Leaf", 12, 12) with { OnGround = true }]);
        Assert.Equal([4, 2, 1], sprites.Select(s => s.Id)); // the lying one first, then from back to front
        Assert.Empty(scene.Missing);
        Assert.Equal(new(3, 3), (sprites[1].Feet.Right, sprites[1].Feet.Bottom));
    }

    [Fact]
    public void A_scene_moved_away_gives_back_the_cells_of_the_one_below()
    {
        tiny.Write("map/scene/low.scene", TinyClient.Scene("ani/test.ani", "House", 3, 2, new(0, 2, 7)));
        client.Refresh();
        var low = new SceneObject { File = new(260, "map/scene/low.scene"), X = 12, Y = 9 };
        var state = Objects(State(), low, TinyClient.House(12, 9));
        var scene = MapScene.Build(state, client, 256);
        using var pictures = new PictureStore(client) { Wait = true };
        using var painter = new MapPainter(pictures);
        Assert.NotEqual(SKColors.Black, At(Draw(painter, Still(scene), MapLayers.Blocked), 11, 8));
        var moved = MapScene.Build(Move(state, state.Objects[1].Id, -6, 0), client, 256, scene);
        Assert.Equal(new SceneCell(0, 2, 7), moved.SceneCells.At(12, 9));
        var blocked = Draw(painter, Still(moved), MapLayers.Blocked);
        Assert.Equal(SKColors.Black, At(blocked, 11, 8));
        Assert.NotEqual(SKColors.Black, At(blocked, 5, 8));
        Assert.Equal(Draw(Still(moved), MapLayers.GroundTypes), Draw(painter, Still(moved), MapLayers.GroundTypes));
    }
}
