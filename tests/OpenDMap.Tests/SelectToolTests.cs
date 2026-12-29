using System.Collections.Immutable;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

public class SelectToolTests : ToolTestBase
{
    /// <summary>Answers with what is at a cell. The box takes all things whose cell's middle is in it.</summary>
    private sealed class Hits(MapEditor editor) : IHitTest
    {
        public Dictionary<(int, int), int[]> Cells { get; } = [];
        public IReadOnlyList<int> At(double x, double y) => Cells.GetValueOrDefault(editor.State.Places.CellAt(x, y), []);
        public IReadOnlyList<int> In(double left, double top, double right, double bottom) => [.. Cells.Where(c =>
        {
            var (x, y) = editor.State.Places.CellMiddle(c.Key.Item1, c.Key.Item2);
            return x >= left && x < right && y >= top && y < bottom;
        }).SelectMany(c => c.Value)];
    }

    private readonly MapEditor editor = Editor();
    private readonly Hits hits;
    private readonly SelectTool tool;
    /// <summary>On cells 5, 5 and 8, 6: two trees; the effect lies under the second one.</summary>
    private readonly int one, two, effect;

    public SelectToolTests()
    {
        (one, two, effect) = (editor.State.Objects[0].Id, editor.State.Objects[1].Id, editor.State.Objects[3].Id);
        hits = new(editor) { Cells = { [(5, 5)] = [one], [(8, 6)] = [two, effect] } };
        tool = new(editor, hits);
    }

    private void Selected(params int[] ids) => Assert.Equal(ids.Order(), editor.Selection.Order());

    [Fact]
    public void A_click_selects_and_the_same_spot_again_takes_the_next_below()
    {
        Drag(tool, At(5, 5));
        Selected(one);
        Drag(tool, At(8, 6));
        Selected(two);
        Drag(tool, At(8, 6, right: 2));
        Selected(effect);
        Drag(tool, At(8, 6, right: 2));
        Selected(two);
        Drag(tool, At(8, 6, right: 12)); // another spot
        Selected(two);
        Drag(tool, At(5, 5));
        Drag(tool, At(5, 5));
        Selected(one);
        Drag(tool, At(1, 1));
        Selected();
        Assert.Null(editor.UndoName);
    }

    [Fact]
    public void Shift_adds_and_takes_away()
    {
        Drag(tool, At(5, 5));
        Drag(tool, At(8, 6, shift: true));
        Selected(one, two);
        Drag(tool, At(1, 1, shift: true)); // a slip beside it loses nothing
        Selected(one, two);
        Drag(tool, At(5, 5, shift: true));
        Selected(two);
    }

    [Fact]
    public void A_box_selects_what_is_in_it()
    {
        var a = At(5, 5, right: -200, down: -20);
        var b = At(8, 6, right: 200, down: 20);
        tool.Down(b);
        tool.Move(a);
        Assert.Equal((a.X, a.Y, b.X, b.Y), tool.Preview.Box);
        Selected();
        tool.Up(a);
        Selected(one, two, effect);
        Assert.Equal(ToolPreview.None, tool.Preview);
        Drag(tool, At(5, 5, right: -200, down: -20), At(5, 5, right: 20, down: 5));
        Selected(one);
        Drag(tool, At(8, 6, right: 100, down: 10, shift: true), At(8, 6, right: -5, down: -5, shift: true));
        Selected(one, two, effect);
        Drag(tool, At(1, 1), At(1, 2));
        Selected();
        Assert.Null(editor.UndoName);
    }

    [Fact]
    public void Dragging_shows_ghosts_and_moves_in_one_step()
    {
        var start = editor.State;
        editor.Selection = [one, effect];
        tool.Down(At(5, 5));
        tool.Move(At(6, 5));
        tool.Move(At(7, 5));
        Assert.Same(start, editor.State);
        Assert.Equal(editor.Selection, tool.Preview.Hidden);
        var fire = (EffectObject)start.Find(effect)!.Thing;
        MapThing[] moved = [TinyClient.Picture("Tree", 7, 5), fire with { X = fire.X + 64, Y = fire.Y + 32 }];
        Assert.Equal(moved, tool.Preview.Ghosts);
        tool.Up(At(7, 5));
        Assert.Equal(moved, ((int[])[one, effect]).Select(i => editor.State.Find(i)!.Thing));
        Assert.Equal((ToolPreview.None, false, "Move 2 things"), (tool.Preview, tool.Active, editor.UndoName));
        Selected(one, effect);
        Assert.Equal(1, Steps(editor));
        Assert.Same(start, editor.State);
    }

    [Fact]
    public void Dragging_something_that_is_not_selected_selects_it()
    {
        editor.Selection = [one];
        Drag(tool, At(8, 6), At(8, 7));
        Selected(two);
        Assert.Equal(TinyClient.Picture("Tree", 8, 7), editor.State.Find(two)!.Thing);
        Assert.Equal(TinyClient.Picture("Tree", 5, 5), editor.State.Find(one)!.Thing);
        editor.Undo();
        Drag(tool, At(5, 5, shift: true), At(6, 5, shift: true));
        Selected(one, two);
        Assert.Equal(TinyClient.Picture("Tree", 9, 6), editor.State.Find(two)!.Thing);
    }

    [Fact]
    public void What_lies_below_can_be_dragged_once_it_is_selected()
    {
        editor.Selection = [effect];
        Drag(tool, At(8, 6), At(9, 6));
        Assert.Equal(TinyClient.Picture("Tree", 8, 6), editor.State.Find(two)!.Thing);
        Selected(effect);
    }

    [Fact]
    public void Ctrl_drags_a_copy()
    {
        var start = editor.State;
        tool.Down(At(5, 5, ctrl: true));
        tool.Move(At(6, 5));
        Assert.Equal([one], tool.Preview.Hidden);
        tool.Move(At(6, 5, ctrl: true)); // the key counts as it is now
        Assert.Empty(tool.Preview.Hidden);
        tool.Up(At(6, 5, ctrl: true));
        int copy = Assert.Single(editor.Selection);
        Assert.NotEqual(one, copy);
        Assert.Equal(TinyClient.Picture("Tree", 6, 5), editor.State.Find(copy)!.Thing);
        Assert.Same(start.Find(one), editor.State.Find(one));
        Assert.Equal("Copy Tree", editor.UndoName);
        editor.Undo();
        Selected(one);
        editor.Redo();
        Selected(copy);
    }

    [Fact]
    public void Dragged_back_to_where_it_was_nothing_changes()
    {
        var start = editor.State;
        foreach (bool ctrl in (bool[])[false, true])
            Drag(tool, At(5, 5, ctrl: ctrl), At(9, 5, ctrl: ctrl), At(5, 5, ctrl: ctrl));
        Assert.Same(start, editor.State);
        Assert.Null(editor.UndoName);
        Selected(one);
    }

    [Fact]
    public void A_shaking_hand_moves_nothing()
    {
        var start = editor.State;
        Drag(tool, At(8, 6), At(8, 6, right: 10, down: 5), At(8, 6, right: -10));
        Assert.Same(start, editor.State);
        Selected(two);
    }

    [Fact]
    public void Cancel_and_finish_bring_back_the_old_selection()
    {
        var start = editor.State;
        editor.Selection = [one];
        foreach (var end in (Action[])[tool.Cancel, tool.Finish])
            foreach (var from in (ToolPoint[])[At(8, 6), At(1, 1)])
            {
                tool.Down(from);
                tool.Move(At(12, 12));
                Assert.True(tool.Active);
                end();
                Assert.Equal((false, ToolPreview.None), (tool.Active, tool.Preview));
                tool.Move(At(13, 12));
                tool.Up(At(13, 12));
                Selected(one);
            }
        Assert.Same(start, editor.State);
        tool.Cancel(); // with nothing going on the selection is left alone
        Selected(one);
    }

    [Fact]
    public void The_right_button_selects_what_the_menu_is_about()
    {
        editor.Selection = [one, effect];
        Drag(tool, At(8, 6, rightButton: true), At(12, 12, rightButton: true));
        Selected(one, effect); // the effect is under the mouse and selected
        editor.Selection = [one];
        Drag(tool, At(8, 6, rightButton: true));
        Selected(two);
        Drag(tool, At(1, 1, rightButton: true));
        Selected();
        Assert.Null(editor.UndoName);
        Assert.False(tool.Active);
    }

    [Fact]
    public void A_copy_the_map_cannot_hold_is_refused_whole()
    {
        // a file below 1006 with a lying picture among its objects
        var odd = new Placed(Placed.NewId(), TinyClient.Picture("Leaf", 5, 5) with { OnGround = true });
        var old = Editor(1004);
        old = new(old.State with { Objects = old.State.Objects.Add(odd) });
        int tree = old.State.Objects[0].Id;
        var start = old.State;
        old.Selection = [tree, odd.Id];
        var copier = new SelectTool(old, new Hits(old) { Cells = { [(5, 5)] = [tree] } });
        var refused = new List<string>();
        copier.Refused += refused.Add;
        Drag(copier, At(5, 5, ctrl: true), At(7, 5, ctrl: true));
        Assert.Equal(["This map's file format (1004) can't hold lying pictures."], refused);
        Assert.Same(start, old.State);
        Assert.Equal(ToolPreview.None, copier.Preview);
        Assert.Equal(new[] { tree, odd.Id }.Order(), old.Selection.Order());
    }

    /// <summary>The ghosts must still be there when the map changes, or the things would vanish until they are drawn again.</summary>
    [Fact]
    public void The_map_changes_before_the_ghosts_go()
    {
        var start = editor.State;
        int ghosts = -1;
        editor.Changed += () => ghosts = editor.State != start && ghosts < 0 ? tool.Preview.Ghosts.Length : ghosts;
        Drag(tool, At(5, 5), At(7, 5));
        Assert.Equal(1, ghosts);
    }
}
