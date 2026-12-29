using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

public class UndoTests
{
    private static MapEditor Editor(int width = 20, int height = 16) => new(MapState.From(TinyClient.Map(1006, width, height)));

    private static MapState Block(MapState s, int x, int y, ushort value = 1)
    {
        var writer = s.Cells.Edit();
        writer[x, y] = writer[x, y] with { Blocked = value };
        return s with { Cells = writer.Done() };
    }

    private static MapState Place(MapState s, int x, int y) =>
        s with { Objects = [new Placed(Placed.NewId(), TinyClient.Picture("Bush", x, y)), .. s.Objects] };

    [Fact]
    public void A_thousand_random_edits_go_back_and_forth()
    {
        var editor = new MapEditor(MapState.From(TinyClient.Map(1006, 150, 90))) { UndoSteps = 2000 };
        var random = new Random(20261);
        var files = new List<byte[]> { editor.State.ToFile().Write() };
        while (files.Count <= 1000)
            if (editor.Apply("Edit", s => Random(s, random)))
                files.Add(editor.State.ToFile().Write());
        for (int i = 999; i >= 0; i--)
        {
            editor.Undo();
            Assert.Equal(files[i], editor.State.ToFile().Write());
        }
        Assert.Null(editor.UndoName);
        Assert.False(editor.Unsaved);
        for (int i = 0; i < 1000; i++)
            editor.Redo();
        Assert.Null(editor.RedoName);
        Assert.Equal(files[^1], editor.State.ToFile().Write());
    }

    private static MapState Random(MapState s, Random random)
    {
        int x = random.Next(s.Cells.Width), y = random.Next(s.Cells.Height), at = random.Next(Math.Max(1, s.Objects.Length));
        switch (random.Next(5))
        {
            case 0: return Place(s, x, y);
            case 1 when s.Objects.Length > 0: return s with { Objects = s.Objects.RemoveAt(at) };
            case 2 when s.Objects.Length > 0
                && s.Objects[at] is { Thing: CoverObject cover } placed: return s
                with { Objects = s.Objects.SetItem(at, placed with { Thing = cover with { X = x, Y = y } }) };
            case 3: return s with { Exits = s.Exits.Add(new(Placed.NewId(), new Exit(x, y, random.Next(9)))) };
            default: return Block(s, x, y, (ushort)random.Next(6));
        }
    }

    [Fact]
    public void An_edit_that_changes_nothing_is_no_step()
    {
        var editor = Editor();
        int changes = 0;
        editor.Changed += () => changes++;
        Assert.False(editor.Apply("Free", s => Block(s, 1, 1, 0)));
        Assert.Equal((0, null, false), (changes, editor.UndoName, editor.Unsaved));
        Assert.True(editor.Apply("Block", s => Block(s, 1, 1)));
        Assert.Equal((1, "Block", true), (changes, editor.UndoName, editor.Unsaved));
    }

    [Fact]
    public void An_old_state_never_changes()
    {
        var editor = Editor();
        var old = editor.State;
        byte[] file = old.ToFile().Write();
        editor.Apply("Block", s => Block(s, 1, 1));
        editor.Apply("Place", s => Place(s, 2, 2));
        Assert.Equal(file, old.ToFile().Write());
        editor.Undo();
        editor.Undo();
        Assert.Same(old, editor.State);
    }

    [Fact]
    public void Undoing_back_to_the_saved_state_is_saved()
    {
        var editor = Editor();
        editor.Apply("One", s => Block(s, 1, 1));
        editor.MarkSaved(editor.State);
        Assert.False(editor.Unsaved);
        editor.Undo();
        Assert.True(editor.Unsaved);
        editor.Redo();
        Assert.False(editor.Unsaved);
        editor.Undo();
        editor.Apply("One again", s => Block(s, 1, 1));
        Assert.True(editor.Unsaved);
        Assert.Null(editor.RedoName);
        Assert.True(new MapEditor(editor.State, saved: false).Unsaved);
    }

    [Fact]
    public void Placed_undone_and_placed_again_it_has_another_id()
    {
        var editor = Editor();
        editor.Apply("Place", s => Place(s, 2, 2));
        int first = editor.State.Objects[0].Id;
        editor.Undo();
        Assert.Null(editor.State.Find(first));
        editor.Apply("Place", s => Place(s, 2, 2));
        Assert.NotEqual(first, editor.State.Objects[0].Id);
        Assert.Null(editor.State.Find(first));
    }

    [Fact]
    public void A_group_is_one_step()
    {
        var editor = Editor();
        var start = editor.State;
        using (var stroke = editor.Begin("Brush"))
        {
            Assert.True(editor.Busy);
            for (int x = 0; x < 9; x++)
                stroke.Apply(s => Block(s, x, 3));
            stroke.Commit();
        }
        Assert.False(editor.Busy);
        Assert.Equal("Brush", editor.UndoName);
        editor.Undo();
        Assert.Same(start, editor.State);
        Assert.Null(editor.UndoName);
        editor.Redo();
        Assert.Equal(9, editor.State.Cells.ToArray().Count(c => c.IsBlocked));
    }

    [Fact]
    public void A_cancelled_group_leaves_nothing()
    {
        var editor = Editor();
        editor.Apply("Before", s => Block(s, 9, 9));
        editor.Undo();
        var start = editor.State;
        editor.Selection = [5];
        using (var stroke = editor.Begin("Brush"))
        {
            stroke.Apply(s => Block(s, 1, 1));
            editor.Selection = [];
        }
        Assert.Same(start, editor.State);
        Assert.Equal([5], editor.Selection);
        Assert.False(editor.Busy);
        Assert.Equal((null, "Before"), (editor.UndoName, editor.RedoName)); // what was undone can still come back
        using (var empty = editor.Begin("Nothing"))
            empty.Commit();
        Assert.Equal((null, "Before"), (editor.UndoName, editor.RedoName));
    }

    [Fact]
    public void While_a_group_is_open_nothing_else_works()
    {
        var editor = Editor();
        editor.Apply("One", s => Block(s, 1, 1));
        editor.Apply("Two", s => Block(s, 2, 1));
        editor.Undo();
        var state = editor.State;
        using var group = editor.Begin("Group");
        editor.Undo();
        editor.Redo();
        Assert.Same(state, editor.State);
        Assert.Throws<InvalidOperationException>(() => editor.Begin("Other"));
        Assert.Throws<InvalidOperationException>(() => editor.Apply("Other", s => s));
        group.Commit();
        Assert.Throws<InvalidOperationException>(group.Commit);
        Assert.Throws<InvalidOperationException>(() => group.Apply(s => s));
    }

    [Fact]
    public void A_group_that_yields_ends_with_the_next_edit()
    {
        var editor = Editor();
        var group = editor.Begin("Slider", yields: true);
        group.Apply(s => Block(s, 1, 1));
        Assert.True(group.IsOpen);
        editor.Apply("Other", s => Block(s, 2, 1));
        Assert.False(group.IsOpen);
        Assert.Equal((2, "Other"), (editor.Done, editor.UndoName));
        editor.Undo();
        Assert.Equal("Slider", editor.UndoName);
    }

    [Fact]
    public void An_edit_that_fails_changes_nothing()
    {
        var editor = Editor();
        var start = editor.State;
        Assert.Throws<ArgumentOutOfRangeException>(() => editor.Apply("Bad", s => Block(s, 99, 99)));
        using (var group = editor.Begin("Bad"))
        {
            group.Apply(s => Block(s, 1, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => group.Apply(s => Block(s, 99, 99)));
        }
        Assert.Same(start, editor.State);
        Assert.Null(editor.UndoName);
    }

    [Fact]
    public void The_selection_comes_back_with_undo_but_is_no_step()
    {
        var editor = Editor();
        int changes = 0;
        editor.Changed += () => changes++;
        editor.Selection = [1, 2];
        editor.Selection = [2, 1];
        Assert.Equal((1, null), (changes, editor.UndoName));
        editor.Apply("Place", s => Place(s, 2, 2));
        editor.Selection = [3];
        editor.Undo();
        Assert.Equal([1, 2], editor.Selection.Order());
        editor.Redo();
        Assert.Equal([3], editor.Selection);
        Assert.Equal(5, changes); // selected, placed, selected, undone, redone
    }

    [Fact]
    public void The_oldest_steps_go_when_there_are_too_many()
    {
        var editor = new MapEditor(Editor().State) { UndoSteps = 3 };
        for (int i = 0; i < 5; i++)
            editor.Apply($"Step {i}", s => Block(s, i, 0));
        for (int i = 4; i > 1; i--)
        {
            Assert.Equal($"Step {i}", editor.UndoName);
            editor.Undo();
        }
        Assert.Null(editor.UndoName);
        Assert.Equal(2, editor.State.Cells.ToArray().Count(c => c.IsBlocked));
    }

    [Fact]
    public void The_oldest_steps_go_when_they_take_too_much_memory()
    {
        // each step touches one square of 24 KB
        var editor = new MapEditor(Editor().State) { UndoBudget = 2 * 24576 };
        for (int i = 0; i < 4; i++)
            editor.Apply($"Step {i}", s => Block(s, i, 0));
        editor.Undo();
        editor.Undo();
        Assert.Null(editor.UndoName);
        editor.Apply("New", s => Block(s, 9, 0)); // the undone steps no longer count
        editor.Apply("Newer", s => Block(s, 8, 0));
        editor.Undo();
        Assert.Equal("New", editor.UndoName);

        var small = new MapEditor(Editor().State) { UndoBudget = 1 };
        small.Apply("Step 0", s => Block(s, 0, 0));
        small.Apply("Step 1", s => Block(s, 1, 0));
        Assert.Equal("Step 1", small.UndoName); // the last one always stays
        small.Undo();
        Assert.Null(small.UndoName);
    }

    /// <summary>A thing that was moved is a new one of about 100 bytes, not only a place in a list.</summary>
    [Fact]
    public void Moved_things_count_as_memory()
    {
        const int Things = 1000;
        var start = ObjectEdits.Add(Editor().State, Enumerable.Range(0, Things)
            .Select(i => TinyClient.Picture("Bush", i % 20, i % 16)), out var ids);
        int StepsKept(Func<MapState, MapState> edit)
        {
            var editor = new MapEditor(start) { UndoBudget = 1 << 20 };
            for (int i = 0; i < 200; i++)
                Assert.True(editor.Apply("Edit", edit));
            int kept = 0;
            for (; editor.UndoName is not null; kept++)
                editor.Undo();
            return kept;
        }
        Assert.InRange(StepsKept(s => ObjectEdits.Move(s, ids.ToHashSet(), 1, 0)), 8, 12);
        // where most of the list stays, only its places count, also for something new at the front
        Assert.InRange(StepsKept(s => ObjectEdits.Move(s, new HashSet<int> { ids[5] }, 1, 0)), 100, 135);
        Assert.InRange(StepsKept(s => ObjectEdits.Move(s, new HashSet<int> { ids[0], ids[^1] }, 1, 0)), 100, 135);
        Assert.InRange(StepsKept(s => ObjectEdits.Add(s, [TinyClient.Picture("Bush", 1, 1)], out _)), 95, 135);
    }

    [Fact]
    public void OtherData_counts_as_memory()
    {
        var start = MapState.From(TinyClient.Map(1006), System.Text.Encoding.ASCII.GetBytes(TinyClient.LooksText()));
        var moved = ObjectEdits.Move(start, new HashSet<int> { start.Objects[0].Id }, 1, 0);
        Assert.Same(start.Looks, moved.Looks);
        var gone = ObjectEdits.Delete(start, new HashSet<int> { start.Objects[0].Id });
        Assert.InRange(gone.Looks!.Cost(start.Looks!), 1, 100);
        var pasted = ObjectEdits.Copy(start, new HashSet<int> { start.Objects[0].Id }, 1, 0, out _);
        Assert.InRange(pasted.Looks!.Cost(start.Looks!), 200, 300); // in two sections

        // there would be room for two steps without it
        var editor = new MapEditor(start) { UndoBudget = 2 * MapEditor.Cost(start.Objects, pasted.Objects) + 50 };
        for (int i = 0; i < 2; i++)
            editor.Apply("Copy", s => ObjectEdits.Copy(s, new HashSet<int> { start.Objects[0].Id }, 1, 0, out _));
        editor.Undo();
        Assert.Null(editor.UndoName);
    }

    [Fact]
    public void It_goes_to_any_step_at_once()
    {
        var editor = Editor();
        var states = new List<MapState> { editor.State };
        for (int i = 0; i < 4; i++)
        {
            editor.Selection = [i];
            editor.Apply($"Step {i}", s => Block(s, i, 0));
            states.Add(editor.State);
        }
        int changes = 0;
        editor.Changed += () => changes++;
        Assert.Equal(["Step 0", "Step 1", "Step 2", "Step 3"], editor.StepNames);
        foreach (int to in (int[])[1, 3, 0, 4, 2])
        {
            editor.GoTo(to);
            Assert.Same(states[to], editor.State);
            Assert.Equal(to, editor.Done);
            Assert.Equal((to > 0 ? $"Step {to - 1}" : null, to < 4 ? $"Step {to}" : null), (editor.UndoName, editor.RedoName));
        }
        Assert.Equal(5, changes); // once for each way, however long
        Assert.Equal([2], editor.Selection);

        // nothing for where it is already, for what isn't there, and while a stroke goes on
        editor.GoTo(2);
        editor.GoTo(-1);
        editor.GoTo(5);
        using (editor.Begin("Stroke"))
            editor.GoTo(0);
        Assert.Equal((5, 2), (changes, editor.Done));
        Assert.Equal(4, editor.StepNames.Count);

        editor.Apply("New", s => Block(s, 9, 9));
        Assert.Equal(["Step 0", "Step 1", "New"], editor.StepNames);
    }

    [Fact]
    public void States_are_all_that_undo_and_redo_come_to()
    {
        var editor = Editor();
        Assert.Same(editor.State, Assert.Single(editor.States));
        var seen = new List<MapState> { editor.State };
        for (int i = 0; i < 3; i++)
        {
            editor.Apply("Step", s => Block(s, i, 0));
            seen.Add(editor.State);
        }
        editor.GoTo(1);
        Assert.True(editor.States.SequenceEqual(seen, ReferenceEqualityComparer.Instance));
        editor.Apply("Other", s => Block(s, 9, 9)); // the last two are gone for good
        Assert.True(editor.States.SequenceEqual([seen[0], seen[1], editor.State], ReferenceEqualityComparer.Instance));
        using var stroke = editor.Begin("Stroke");
        stroke.Apply(s => Block(s, 8, 8));
        Assert.Contains(editor.State, editor.States);
    }

    [Fact]
    public void Paint_counts_by_what_is_new()
    {
        using var fixture = new PaintFixture("mud");
        var paint = fixture.With(PaintFixture.Road, PaintFixture.Earth);
        // 40 dabs on one place: each step has one new row of 4 tiles and one or two new planes
        long most = 0;
        GroundPaint Dab(GroundPaint on, int i) => new PaintStroke(on, fixture.Pixels, i % 2, 80, 60, 50, false)
            .To(380 + i % 3, 380);
        for (int i = 0; i < 6; i++)
            most = Math.Max(most, (paint = Dab(paint, i)).Tile(1, 1)!.Parts.Sum(p => p.Weight.Bytes));
        var editor = new MapEditor(PaintEdits.SetPaint(fixture.State, paint)) { UndoBudget = 10 * (most + 200) };
        for (int i = 6; i < 40; i++)
            Assert.True(editor.Apply("Paint", s => PaintEdits.SetPaint(s, Dab(s.Paint!, i))));
        Assert.InRange(editor.StepNames.Count, 8, 14);

        // full tiles have no planes, so a whole ground of them costs next to nothing
        var full = new MapEditor(fixture.State) { UndoBudget = 12_000 };
        for (int i = 0; i < 8; i++)
            full.Apply("Fill",
                s => PaintEdits.SetPaint(s, PaintEdits.Area(s.Paint ?? fixture.With(PaintFixture.Road, PaintFixture.Earth), fixture.Pixels,
                s.Places, new(-99, -99, 99, 99), i % 2, 0, 100, false, default)));
        Assert.Equal(8, full.StepNames.Count);
    }
}
