using System.Collections.Immutable;
using System.Text;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.Tests;

public class ObjectEditTests
{
    private static MapState State(int version = 1006, bool sortsLying = false, int width = 20, int height = 16) =>
        MapState.From(TinyClient.Map(version, width, height), null, sortsLying);
    private static EffectObject Effect(int x, int y) => new() { Name = new(64, "fire"), X = x, Y = y };
    private static SoundObject Sound(int x, int y) => new() { File = new(260, "sound/water.wav"), X = x, Y = y, Range = 9, Volume = 8 };
    private static ImmutableArray<int> Ids(ImmutableArray<Placed> list) => [.. list.Select(p => p.Id)];

    /// <summary>With a layer that holds a background and an effect.</summary>
    private static MapState Layered()
    {
        var s = State();
        Placed back = new(Placed.NewId(), new BackgroundObject { File = new(260, "map/puzzle/plain.pul") }),
            fire = new(Placed.NewId(), Effect(100, 100).FitTo(1006));
        return s with { Layers = [new(new(0, 4, 30, 30, [160, 5, 6], []), [back, fire])] };
    }

    [Theory, InlineData(false), InlineData(true)]
    public void New_things_go_to_their_place_in_the_lists(bool sortsLying)
    {
        var s = State(1006, sortsLying);
        var next = ObjectEdits.Add(s,
            [TinyClient.Picture("Tree", 1, 1), TinyClient.Leaf(1, 1), TinyClient.House(2, 2), new Exit(4, 4, 7),
            TinyClient.Picture("Bush", 1, 1), TinyClient.Leaf(1, 1), Effect(5, 6), Sound(7, 8)], out var ids);
        Assert.Equal(8, ids.Distinct().Count());
        Assert.Equal([ids[0], ids[4], .. Ids(s.Objects), ids[2], ids[6], ids[7]], Ids(next.Objects));
        Assert.Equal(sortsLying ? [ids[1], ids[5], .. Ids(s.Lying)] : [.. Ids(s.Lying), ids[1], ids[5]], Ids(next.Lying));
        Assert.Equal([.. Ids(s.Exits), ids[3]], Ids(next.Exits));
        Assert.Equal(next.ToFile().Write(), DMapFile.Read(next.ToFile().Write()).Write());
    }

    [Fact]
    public void Lists_that_get_nothing_stay_the_same_object()
    {
        var s = State();
        var next = ObjectEdits.Add(s, [new Exit(1, 2, 3)], out _);
        Assert.True(next.Objects == s.Objects && next.Lying == s.Lying && next.Layers == s.Layers);
        next = ObjectEdits.Add(s, [TinyClient.House(1, 1)], out _);
        Assert.True(next.Exits == s.Exits && next.Lying == s.Lying);
        Assert.Same(s, ObjectEdits.Add(s, [], out var none));
        Assert.Empty(none);
        var empty = s with { Exits = [], Lying = [], Objects = [], Layers = [] };
        Assert.Same(empty, ObjectEdits.Add(empty, [], out _));
    }

    [Theory, InlineData(1004), InlineData(1005), InlineData(1006)]
    public void New_things_are_fitted_to_the_map(int version)
    {
        var s = State(version);
        var turned = Effect(1, 1) with { Turned = true, Turn = new(1, 2, 3, 4, 5, 6) };
        var next = ObjectEdits.Add(s, [Effect(1, 1), turned, TinyClient.Picture("Tree", 1, 1) with { Extra = 5 }], out var ids);
        Assert.Equal(version < 1005 ? null : EffectTurn.None, ((EffectObject)next.Find(ids[0])!.Thing).Turn);
        Assert.Equal(version < 1005 ? null : turned.Turn, ((EffectObject)next.Find(ids[1])!.Thing).Turn);
        Assert.Equal(version < 1005 ? 0 : 5, ((CoverObject)next.Find(ids[2])!.Thing).Extra);
        DMapFile.Read(next.ToFile().Write());
    }

    [Theory, InlineData(1004), InlineData(1005)]
    public void Lying_pictures_are_refused_by_older_maps(int version)
    {
        var s = State(version);
        MapThing[] things = [TinyClient.Picture("Tree", 1, 1), TinyClient.Leaf(2, 2)];
        string text = $"This map's file format ({version}) can't hold lying pictures.";
        Assert.Equal(text, ObjectEdits.WhyNot(s, things));
        Assert.Equal(text, Assert.Throws<InvalidOperationException>(() => ObjectEdits.Add(s, things, out _)).Message);
        Assert.Null(ObjectEdits.WhyNot(s, things[..1]));
        Assert.Null(ObjectEdits.WhyNot(State(1006), things));
        Assert.NotNull(ObjectEdits.WhyNot(State(1006), [new BackgroundObject()]));

        var from = State(1006);
        var clip = ObjectEdits.ToClip(from, Ids(from.Objects).Concat(Ids(from.Lying)).ToImmutableHashSet());
        var editor = new MapEditor(s);
        Assert.Equal(text, ObjectEdits.WhyNot(s, clip.Things.Select(t => t.Thing)));
        Assert.Throws<InvalidOperationException>(() => editor.Apply("Paste", now => ObjectEdits.Paste(now, clip, 5, 5, out _)));
        Assert.Same(s, editor.State);
        Assert.Null(editor.UndoName);
    }

    /// <summary>What is drawn last is on top.</summary>
    [Theory, InlineData(false, false), InlineData(false, true), InlineData(true, false), InlineData(true, true)]
    public void A_new_picture_is_on_top_of_its_twin(bool lying, bool sortsLying)
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var client = tiny.Open();
        var s = State(1006, sortsLying);
        var old = lying ? s.Lying[1] : s.Objects[1];
        Placed Top(MapState state) =>
            state.Find((lying ? MapScene.Build(state, client, 256).Lying : MapScene.Build(state, client, 256).Standing)
            .Last(sprite => state.Find(sprite.Id)!.Thing.Equals(old.Thing)).Id)!;

        var added = ObjectEdits.Add(s, [old.Thing], out var ids);
        Assert.Equal(ids[0], Top(added).Id);
        var copied = ObjectEdits.Copy(s, ImmutableHashSet.Create(old.Id), 0, 0, out ids);
        Assert.Equal(ids[0], Top(copied).Id);

        // cut and pasted in place, the lower one of two twins comes up
        var clip = ObjectEdits.ToClip(added, ImmutableHashSet.Create(old.Id));
        var pasted = ObjectEdits.Paste(ObjectEdits.Delete(added, ImmutableHashSet.Create(old.Id)), clip, clip.X, clip.Y, out ids);
        Assert.Equal(ids[0], Top(pasted).Id);
        Assert.Equal(old.Thing, pasted.Find(ids[0])!.Thing);
        Assert.Null(pasted.Find(old.Id));
    }

    [Fact]
    public void A_mixed_selection_moves_together()
    {
        var s = ObjectEdits.Add(State(1004), [TinyClient.Picture("Bush", 5, 6), TinyClient.House(5, 6), new Exit(5, 6, 1),
            Effect(640, 192), Sound(641, 193)], out var ids);
        var moved = ObjectEdits.Move(s, ids.ToImmutableHashSet(), 3, -2);
        var things = ids.Select(i => moved.Find(i)!.Thing).ToArray();
        Assert.Equal(TinyClient.Picture("Bush", 8, 4), things[0]);
        Assert.Equal(TinyClient.House(8, 4), things[1]);
        Assert.Equal(new Exit(8, 4, 1), things[2]);
        var (fromX, fromY) = s.Places.CellMiddle(5, 6);
        var (toX, toY) = s.Places.CellMiddle(8, 4);
        Assert.Equal(Effect(640 + toX - fromX, 192 + toY - fromY), things[3]);
        Assert.Equal(Sound(641 + toX - fromX, 193 + toY - fromY), things[4]);
        Assert.Equal(Ids(s.Objects), Ids(moved.Objects));
        Assert.All(s.Objects.Where(p => !ids.Contains(p.Id)), p => Assert.Same(p, moved.Find(p.Id)));
        Assert.Equal(s.ToFile().Write(), ObjectEdits.Move(moved, ids.ToImmutableHashSet(), -3, 2).ToFile().Write());
    }

    /// <summary>
    /// 7878's newbie map: below 1005, and turned effects without numbers. What the file had stays when it is moved, but not when it
    /// is copied.
    /// </summary>
    [Fact]
    public void Moving_does_not_change_what_kind_of_effect_it_is()
    {
        var odd = new Placed(Placed.NewId(), Effect(100, 100) with { Turned = true });
        var s = State(1004) with { Objects = [odd] };
        var ids = ImmutableHashSet.Create(odd.Id);
        Assert.Equal(Effect(132, 116) with { Turned = true }, ObjectEdits.Move(s, ids, 1, 0).Objects[0].Thing);
        Assert.Equal(Effect(132, 116), ObjectEdits.Copy(s, ids, 1, 0, out var copies).Find(copies[0])!.Thing);
    }

    [Fact]
    public void Nudging_moves_pixels()
    {
        var s = ObjectEdits.Add(State(1004),
            [TinyClient.Picture("Bush", 5, 6), Effect(640, 192), TinyClient.House(5, 6), new Exit(5, 6, 1)], out var ids);
        var nudged = ObjectEdits.Nudge(s, ids.ToImmutableHashSet(), 1, -2);
        var (before, after) = ((CoverObject)s.Find(ids[0])!.Thing, (CoverObject)nudged.Find(ids[0])!.Thing);
        Assert.Equal((5, 6), (after.X, after.Y));
        PixelRect from = s.Places.Place(before, (32, 32)), to = s.Places.Place(after, (32, 32));
        Assert.Equal((from.Left + 1, from.Top - 2), (to.Left, to.Top));
        Assert.Equal(Effect(641, 190), nudged.Find(ids[1])!.Thing);
        Assert.Same(s.Find(ids[2]), nudged.Find(ids[2]));
        Assert.True(s.Exits == nudged.Exits);
        Assert.Same(s, ObjectEdits.Nudge(s, ImmutableHashSet.Create(ids[2], ids[3]), 5, 5));
    }

    [Fact]
    public void Ids_that_are_not_on_the_map_are_skipped()
    {
        var s = State();
        var gone = ImmutableHashSet.Create(s.Objects[0].Id, 0, -5);
        s = ObjectEdits.Delete(s, gone);
        Assert.Same(s, ObjectEdits.Delete(s, gone));
        Assert.Same(s, ObjectEdits.Move(s, gone, 1, 1));
        Assert.Same(s, ObjectEdits.Nudge(s, gone, 1, 1));
        Assert.Same(s, ObjectEdits.Copy(s, gone, 1, 1, out var copies));
        Assert.Empty(copies);
        Assert.Same(s, ObjectEdits.Replace(s, 0, new Exit(1, 1, 1)));
        Assert.Empty(ObjectEdits.ToClip(s, gone).Things);
        Assert.Same(s, ObjectEdits.Paste(s, ObjectEdits.ToClip(s, gone), 5, 5, out _));
        var leaf = s.Lying[0].Id;
        Assert.Equal(1, s.Lying.Length - ObjectEdits.Delete(s, gone.Add(leaf)).Lying.Length);
    }

    [Fact]
    public void A_move_by_nothing_changes_nothing()
    {
        var s = Layered();
        var all = ObjectEdits.Those(s, Enumerable.Range(1, s.Layers[0].Items[1].Id).ToHashSet()).Select(p => p.Id).ToHashSet();
        Assert.Equal(1 + 2 + s.Objects.Length + 2, all.Count);
        Assert.Same(s, ObjectEdits.Move(s, all, 0, 0));
        Assert.Same(s, ObjectEdits.Nudge(s, all, 0, 0));
    }

    [Fact]
    public void Deleting_takes_only_these()
    {
        var s = Layered();
        int[] ids = [s.Exits[0].Id, s.Lying[1].Id, s.Objects[1].Id, s.Layers[0].Items[1].Id];
        var next = ObjectEdits.Delete(s, ids.ToImmutableHashSet());
        Assert.All(ids, id => Assert.Null(next.Find(id)));
        Assert.Equal((0, 1, s.Objects.Length - 1, 1),
            (next.Exits.Length, next.Lying.Length, next.Objects.Length, next.Layers[0].Items.Length));
        Assert.True(ObjectEdits.Delete(s, ImmutableHashSet.Create(ids[2])).Layers == s.Layers);
    }

    [Fact]
    public void Things_in_layers_move()
    {
        var s = Layered();
        var moved = ObjectEdits.Move(s, ImmutableHashSet.Create(s.Layers[0].Items[1].Id), 1, 1);
        Assert.Equal(132, ((EffectObject)moved.Layers[0].Items[1].Thing).Y);
        Assert.Same(s.Layers[0].Items[0], moved.Layers[0].Items[0]);
        Assert.True(moved.Objects == s.Objects);
    }

    [Fact]
    public void Copies_are_new_things_beside_the_old_ones()
    {
        var s = State();
        ImmutableHashSet<int> ids = [s.Objects[1].Id, s.Objects[0].Id, s.Exits[0].Id];
        var next = ObjectEdits.Copy(s, ids, 1, 0, out var copies);
        Assert.Empty(copies.Intersect(ids));
        Assert.Equal([new Exit(4, 3, 1), TinyClient.Picture("Tree", 6, 5), TinyClient.Picture("Tree", 9, 6)],
            copies.Select(i => next.Find(i)!.Thing));
        Assert.Equal([copies[1], copies[2], .. Ids(s.Objects)], Ids(next.Objects));
        Assert.All(ids, id => Assert.Same(s.Find(id), next.Find(id)));
    }

    /// <summary>The left edge, from where effects and sounds count, is elsewhere on a wider map.</summary>
    [Fact]
    public void Pasted_into_another_map_everything_keeps_its_distance()
    {
        var from = State(1004) with { Exits = [], Objects = [] };
        var (middleX, middleY) = from.Places.CellMiddle(5, 6);
        from = ObjectEdits.Add(from, [TinyClient.Picture("Bush", 5, 6), Effect(middleX + 3, middleY - 7), Sound(middleX, middleY)],
            out var ids);
        var clip = ObjectEdits.ToClip(from, ids.ToImmutableHashSet());
        Assert.Equal((5, 6), (clip.X, clip.Y));
        var to = State(1006, false, 50, 33);
        var next = ObjectEdits.Paste(to, clip, 30, 20, out var pasted);
        var (newX, newY) = to.Places.CellMiddle(30, 20);
        Assert.Equal(TinyClient.Picture("Bush", 30, 20), next.Find(pasted[0])!.Thing);
        Assert.Equal(Effect(newX + 3, newY - 7).FitTo(1006), next.Find(pasted[1])!.Thing);
        Assert.Equal(Sound(newX, newY), next.Find(pasted[2])!.Thing);
    }

    [Fact]
    public void An_effect_alone_is_pasted_by_its_cell()
    {
        var s = State(1004) with { Exits = [], Objects = [] };
        var (x, y) = s.Places.CellMiddle(5, 6);
        s = ObjectEdits.Add(s, [Effect(x + 5, y + 3)], out var ids);
        var clip = ObjectEdits.ToClip(s, ids.ToImmutableHashSet());
        Assert.Equal((5, 6), (clip.X, clip.Y));
        (x, y) = s.Places.CellMiddle(9, 1);
        Assert.Equal(Effect(x + 5, y + 3), ObjectEdits.Paste(s, clip, 9, 1, out var pasted).Find(pasted[0])!.Thing);
    }

    [Fact]
    public void Replacing_keeps_the_id_and_the_place_in_the_list()
    {
        var s = State();
        var old = s.Objects[1];
        var tree = (CoverObject)old.Thing;
        var next = ObjectEdits.Replace(s, old.Id, tree with { FrameInterval = 50 });
        Assert.Equal(new Placed(old.Id, tree with { FrameInterval = 50 }), next.Objects[1]);
        // leaving a field without a change is no step
        Assert.Same(s, ObjectEdits.Replace(s, old.Id, tree with { FrameInterval = tree.FrameInterval }));
        Assert.Throws<ArgumentException>(() => ObjectEdits.Replace(s, old.Id, new Exit(1, 1, 1)));
        // that belongs in another list
        Assert.Throws<ArgumentException>(() => ObjectEdits.Replace(s, old.Id, tree with { OnGround = true }));
    }

    /// <summary>Needs both the edits and PictureLooks. Checked as a client would read it: from the written file, by position.</summary>
    [Fact]
    public void What_other_data_says_stays_with_its_picture()
    {
        var map = TinyClient.Map(1006);
        var data = Encoding.ASCII.GetBytes(string.Join("\r\n",
            "[Header]", "SenceLayerAmount=0", "TerrainLayerAmount=1", "InteractiveLayerAmount=1", "",
            "[TerrainLayer0]", "Alpha=255", "MapObjAmount=1", "MapObjIndex0=1", "Alpha0=11", "",
            "[InteractiveLayer0]", "Alpha=255", "MapObjAmount=2", "MapObjIndex0=0", "Alpha0=20", "MapObjIndex1=1", "Alpha1=21", "", ""));
        var s = MapState.From(map, data);
        Assert.True(s.Looks!.Understood);
        Placed leaf = s.Lying[1], first = s.Objects[0], second = s.Objects[1];

        s = ObjectEdits.Delete(s, ImmutableHashSet.Create(first.Id));
        s = ObjectEdits.Copy(s, ImmutableHashSet.Create(leaf.Id, second.Id), 1, 1, out var copies);
        var clip = ObjectEdits.ToClip(s, ImmutableHashSet.Create(second.Id));
        s = ObjectEdits.Paste(ObjectEdits.Delete(s, ImmutableHashSet.Create(second.Id)), clip, 2, 2, out var cut);
        s = ObjectEdits.Move(s, copies.ToImmutableHashSet(), 1, 0);

        var read = PictureLooks.Read(s.OtherData(null)!, s.Lying, s.Objects);
        string? Alpha(int id) => read.Of(id)?.Entries.SelectMany(e => e.Values).Single(v => v.Key == "Alpha").Value;
        Assert.Equal(["11", "11", "21", "21"], ((int[])[leaf.Id, copies[0], copies[1], cut[0]]).Select(Alpha));
        Assert.All(s.Lying.Concat(s.Objects).Where(p => p.Id != leaf.Id && !copies.Contains(p.Id) && p.Id != cut[0]),
            p => Assert.Null(read.Of(p.Id)));

        var other = ObjectEdits.Paste(MapState.From(map), clip, 2, 2, out var pasted); // a map without .OtherData never gets one
        Assert.Null(other.Looks);
        Assert.Single(pasted);
    }
}
