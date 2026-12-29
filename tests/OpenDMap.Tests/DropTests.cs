using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.Tests;

/// <summary>A tree is dragged from 5, 5 to 10, 5; the scene comes late, too late or never.</summary>
public sealed class DropTests : LiveMap
{
    private readonly MapState before, after;
    private readonly int tree;
    private readonly ToolPreview drag;
    private readonly FrameMaker maker;

    public DropTests()
    {
        before = Objects(State(), TinyClient.Picture("Tree", 5, 5), TinyClient.Picture("Bush", 2, 12));
        tree = before.Objects[0].Id;
        after = Move(before, tree, 5, 0);
        drag = ToolPreview.None with { Ghosts = [after.Objects[0].Thing], Hidden = [tree] };
        maker = new(MapScene.Build(before, client, 256));
        maker.Make(before, [], drag);
    }

    private MapScene SceneOf(MapState state) => MapScene.Build(state, client, 256, maker.Scene);
    private void Holds(int ghosts, MapState state)
    {
        var frame = maker.Make(state, [], ToolPreview.None);
        Assert.Equal((ghosts, ghosts, ghosts), (frame.Ghosts.Length, frame.Preview.Ghosts.Length, frame.Preview.Hidden.Count));
    }

    [Fact]
    public void Ghosts_stay_until_the_scene_is_there()
    {
        // the edit comes first, while the tool still shows its ghosts: they are not drawn twice
        Assert.Single(maker.Make(after, [], drag).Ghosts);
        Holds(1, after);
        Holds(1, SetCell(after, 1, 1, new(1, 0, 0)));
        maker.Arrived(SceneOf(after));
        Holds(0, after);
        Assert.True(maker.Scene.FitsObjectsOf(after));
    }

    [Fact]
    public void Drop_then_undo()
    {
        Holds(1, after);
        Holds(0, before);
        maker.Arrived(SceneOf(after)); // overtaken by the undo
        Holds(0, before);
        Assert.True(maker.Scene.FitsObjectsOf(before));
        Holds(0, after); // redo: nothing was dropped now
        maker.Arrived(SceneOf(after));
        Assert.True(maker.Scene.FitsObjectsOf(after));
    }

    [Fact]
    public void Drop_then_another_edit()
    {
        Holds(1, after);
        var next = Move(after, tree, 1, 0);
        Holds(1, next);
        // a scene from before the drop changes nothing
        maker.Arrived(SceneOf(before with { Exits = [] }));
        Holds(1, next);
        // that of the drop shows the tree itself, though a newer one is on its way
        maker.Arrived(SceneOf(after));
        Holds(0, next);
        maker.Arrived(SceneOf(next));
        Holds(0, next);
    }

    /// <summary>While an arrow key is held the scene never catches up; the tree must move all the same.</summary>
    [Fact]
    public void A_scene_from_after_the_drop_is_enough()
    {
        Holds(1, after);
        MapState second = Move(after, tree, 1, 0), third = Move(second, tree, 1, 0);
        Holds(1, second);
        Holds(1, third);
        maker.Arrived(SceneOf(second));
        Holds(0, third);
    }

    /// <summary>The next thing hovers over the map while the last one is undone or deleted: that drops nothing.</summary>
    [Fact]
    public void An_undo_under_a_hovering_ghost()
    {
        var placed = before with { Objects = [New(TinyClient.Picture("Tree", 3, 3)), .. before.Objects] };
        ToolPreview Hover(int x) => ToolPreview.None with { Ghosts = [TinyClient.Picture("Tree", x, 6)] };
        maker.Make(before, [], ToolPreview.None);
        maker.Make(before, [], ToolPreview.None with { Ghosts = [placed.Objects[0].Thing] });
        Assert.Single(maker.Make(placed, [], ToolPreview.None).Ghosts); // a real drop
        maker.Arrived(SceneOf(placed));
        maker.Make(placed, [], Hover(6));
        Assert.Single(maker.Make(before, [], Hover(6)).Ghosts); // undone
        Assert.Single(maker.Make(before, [], Hover(9)).Ghosts); // and moved on, before the scene without the tree is there
    }

    /// <summary>Below 1005 an effect is put on the map in another form than its ghost has.</summary>
    [Fact]
    public void A_dropped_effect_is_held_too()
    {
        var effect = new EffectObject { Name = new(64, "fire"), X = 99, Y = 200 }.FitTo(1006);
        maker.Make(before, [], ToolPreview.None);
        maker.Make(before, [], ToolPreview.None with { Ghosts = [effect] });
        var after = ObjectEdits.Add(before, [effect], out _);
        Assert.NotEqual(effect, after.Objects[^1].Thing);
        Assert.Single(maker.Make(after, [], ToolPreview.None).Preview.Ghosts);
    }

    [Fact]
    public void A_failed_rebuild()
    {
        Holds(1, after);
        maker.GiveUp();
        Holds(0, after);
        Assert.True(maker.Scene.FitsObjectsOf(before)); // the old scene stays
    }

    [Fact]
    public void Two_drops_one_after_the_other()
    {
        Holds(1, after);
        int bush = before.Objects[1].Id;
        var both = Move(after, bush, 3, 0);
        maker.Make(after, [], ToolPreview.None with { Ghosts = [both.Objects[1].Thing], Hidden = [bush] });
        Holds(2, both);
        maker.Arrived(SceneOf(after)); // only the first one
        Holds(2, both);
        maker.Arrived(SceneOf(both));
        Holds(0, both);
        // the same thing dragged twice is not shown twice
        maker.Make(both, [], drag);
        var twice = Move(both, tree, 0, 3);
        maker.Make(twice, [], drag with { Ghosts = [twice.Objects[0].Thing] });
        var again = Move(twice, tree, 0, 1);
        Holds(1, again);
    }

    /// <summary>Exits aren't in the scene, so they are at their new place at once.</summary>
    [Fact]
    public void A_dropped_exit_needs_no_ghost()
    {
        maker.Make(before, [], ToolPreview.None with { Ghosts = [new Exit(9, 9, 1)], Hidden = [before.Exits[0].Id] });
        Holds(0, before with { Exits = [before.Exits[0] with { Thing = new Exit(9, 9, 1) }] });
    }
}
