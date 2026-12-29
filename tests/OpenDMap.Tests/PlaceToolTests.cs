using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

public class PlaceToolTests : ToolTestBase
{
    [Fact]
    public void It_puts_down_one_after_another()
    {
        var editor = Editor();
        int before = editor.State.Objects.Length;
        var tool = new PlaceTool(editor) { Thing = TinyClient.Picture("Tree", 0, 0) };
        tool.Move(At(4, 5));
        Assert.Equal([TinyClient.Picture("Tree", 4, 5)], tool.Preview.Ghosts);
        Drag(tool, At(4, 5));
        Assert.Equal(TinyClient.Picture("Tree", 4, 5), editor.State.Objects[0].Thing);
        Assert.Equal([editor.State.Objects[0].Id], editor.Selection);
        tool.Move(At(6, 5));
        Assert.Equal([TinyClient.Picture("Tree", 6, 5)], tool.Preview.Ghosts);
        Drag(tool, At(6, 5), At(7, 5)); // it goes where the button is let go, where its ghost is
        Assert.Equal(TinyClient.Picture("Tree", 7, 5), editor.State.Objects[0].Thing);
        Assert.Equal(before + 2, editor.State.Objects.Length);
        Assert.Equal("Place Tree", editor.UndoName);
        Assert.Equal(2, Steps(editor));
        Assert.Empty(editor.Selection);
    }

    [Fact]
    public void Exits_and_scenes_stand_on_cells_and_effects_right_at_the_mouse()
    {
        var editor = Editor();
        var tool = new PlaceTool(editor);
        var point = At(4, 5, right: 7, down: 3);
        var (x, y) = ((int)point.X, (int)point.Y);
        foreach (var (thing, placed) in ((MapThing, MapThing)[])
        [
            (new Exit(0, 0, 9), new Exit(4, 5, 9)),
            (new SceneObject { File = new(260, "a") }, new SceneObject { File = new(260, "a"), X = 4, Y = 5 }),
            (new EffectObject { Name = new(64, "fire") }, new EffectObject { Name = new(64, "fire"), X = x, Y = y }.FitTo(1006)),
            (new SoundObject { File = new(260, "a.wav"), Range = 800 },
                new SoundObject { File = new(260, "a.wav"), Range = 800, X = x, Y = y }),
        ])
        {
            tool.Thing = thing;
            Drag(tool, point);
            Assert.Equal(placed, editor.State.Find(Assert.Single(editor.Selection))!.Thing);
        }
    }

    [Fact]
    public void The_right_button_stops()
    {
        var editor = Editor();
        var start = editor.State;
        var tool = new PlaceTool(editor) { Thing = new Exit(0, 0, 1) };
        tool.Move(At(4, 5));
        Drag(tool, At(4, 5, rightButton: true));
        Assert.Null(tool.Thing);
        Assert.Equal(ToolPreview.None, tool.Preview);
        Drag(tool, At(4, 5), At(5, 5));
        Assert.Same(start, editor.State);
    }

    [Fact]
    public void Cancel_finish_and_another_thing_put_nothing_down()
    {
        var editor = Editor();
        var start = editor.State;
        var tool = new PlaceTool(editor) { Thing = new Exit(0, 0, 1) };
        foreach (var end in (Action[])[tool.Cancel, tool.Finish, () => tool.Thing = new Exit(0, 0, 2)])
        {
            tool.Down(At(4, 5));
            Assert.True(tool.Active);
            end();
            Assert.Equal((false, ToolPreview.None), (tool.Active, tool.Preview));
            tool.Up(At(4, 5));
        }
        Assert.Same(start, editor.State);
        Assert.NotNull(tool.Thing); // Esc ends the click, not the tool
    }

    [Fact]
    public void What_the_map_cannot_hold_is_refused_with_a_reason()
    {
        var editor = Editor(1004);
        var start = editor.State;
        var tool = new PlaceTool(editor) { Thing = TinyClient.Picture("Leaf", 0, 0) with { OnGround = true } };
        var refused = new List<string>();
        tool.Refused += refused.Add;
        Drag(tool, At(4, 5));
        Assert.Equal(["This map's file format (1004) can't hold lying pictures."], refused);
        Assert.Same(start, editor.State);
        Assert.Null(editor.UndoName);
        Assert.False(tool.Active);
    }

    /// <summary>The ghosts must still be there when the map changes, or the thing would vanish until it is drawn.</summary>
    [Fact]
    public void The_map_changes_before_the_ghost_goes()
    {
        var editor = Editor();
        var tool = new PlaceTool(editor) { Thing = new Exit(0, 0, 1) };
        tool.Move(At(4, 5));
        int seen = -1;
        editor.Changed += () => seen = seen < 0 ? tool.Preview.Ghosts.Length : seen;
        Drag(tool, At(4, 5));
        Assert.Equal(1, seen);
    }
}
