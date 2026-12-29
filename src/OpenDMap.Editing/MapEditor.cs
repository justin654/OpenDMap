using System.Collections.Immutable;

namespace OpenDMap.Editing;

/// <summary>
/// The map being edited with its undo list. For one thread, except <see cref="State"/>, <see cref="Unsaved"/> and <see cref="MarkSaved"/>.
/// </summary>
public sealed partial class MapEditor(MapState start, bool saved = true)
{
    private sealed class Step
    {
        public required string Name;
        public required MapState Before, After;
        public required ImmutableHashSet<int> SelectionBefore, SelectionAfter;
        public required long Bytes;
    }

    private readonly List<Step> steps = [];
    /// <summary>Steps before this one are done, the others undone.</summary>
    private int done;
    private long bytes;
    private EditGroup? group;
    private volatile MapState state = start;
    private volatile MapState? savedState = saved ? start : null;
    private ImmutableHashSet<int> selection = [];

    public MapState State => state;

    /// <summary>Some may be gone from the map. Selecting is not a step, but undo and redo bring it back.</summary>
    public ImmutableHashSet<int> Selection
    {
        get => selection;
        set
        {
            if (selection.SetEquals(value))
                return;
            selection = value;
            Changed?.Invoke();
        }
    }

    /// <summary>Not raised by <see cref="MarkSaved"/>.</summary>
    public event Action? Changed;
    public bool Busy => group is not null;

    public long UndoBudget { get; init; } = 256L << 20;
    public int UndoSteps { get; init; } = 500;
    public string? UndoName => done > 0 ? steps[done - 1].Name : null;
    public string? RedoName => done < steps.Count ? steps[done].Name : null;

    /// <summary>The oldest first, with those that were undone.</summary>
    public IReadOnlyList<string> StepNames => [.. steps.Select(s => s.Name)];
    public int Done => done;
    /// <summary>Every state that Undo and Redo can reach, the present one too.</summary>
    public IEnumerable<MapState> States =>
        [.. steps.SelectMany(s => (MapState[])[s.Before, s.After]).Append(state).Distinct<MapState>(ReferenceEqualityComparer.Instance)];

    /// <summary>The newest first.</summary>
    internal IEnumerable<MapState> StatesSoFar => steps.Take(done).Reverse().Select(s => s.Before).Prepend(state);

    /// <summary>False if it changed nothing.</summary>
    public bool Apply(string name, Func<MapState, MapState> edit)
    {
        MakeWay();
        var before = state;
        var after = edit(before);
        if (after.SameAs(before))
            return false;
        state = after;
        AddStep(name, before, selection);
        Changed?.Invoke();
        return true;
    }

    /// <param name="yields">The next edit ends this one and keeps it. Otherwise there must be no other until it is over.</param>
    public EditGroup Begin(string name, bool yields = false)
    {
        MakeWay();
        return group = new(this, name, yields);
    }

    private void MakeWay()
    {
        if (group is { Yields: true } open)
            open.Commit();
        if (Busy)
            throw new InvalidOperationException("Another edit is still going on.");
    }

    private void AddStep(string name, MapState before, ImmutableHashSet<int> selectionBefore)
    {
        foreach (var undone in steps.Skip(done))
            bytes -= undone.Bytes;
        steps.RemoveRange(done, steps.Count - done);
        var step = new Step { Name = name, Before = before, After = state, SelectionBefore = selectionBefore, SelectionAfter = selection,
            Bytes = Cost(before, state) };
        steps.Add(step);
        bytes += step.Bytes;
        int drop = 0;
        for (int left = steps.Count; left > 1 && (left > UndoSteps || bytes > UndoBudget); left--)
            bytes -= steps[drop++].Bytes;
        steps.RemoveRange(0, drop);
        done = steps.Count;
    }

    public void Undo() => GoTo(done - 1);
    public void Redo() => GoTo(done + 1);

    /// <summary>Undoes or redoes with one <see cref="Changed"/>. Does nothing while an edit is going on.</summary>
    public void GoTo(int done)
    {
        if (Busy || done == this.done || done < 0 || done > steps.Count)
            return;
        while (this.done > done)
        {
            var step = steps[--this.done];
            step.SelectionAfter = selection;
            state = step.Before;
            selection = step.SelectionBefore;
        }
        while (this.done < done)
        {
            var step = steps[this.done++];
            state = step.After;
            selection = step.SelectionAfter;
        }
        Changed?.Invoke();
    }

    /// <summary>Undoing back to the saved state makes it false again.</summary>
    public bool Unsaved => savedState is not { } last || !state.SameAs(last);
    public void MarkSaved(MapState saved) => savedState = saved;

    internal bool IsOpen(EditGroup one) => group == one;

    internal void ApplyIn(EditGroup from, Func<MapState, MapState> edit)
    {
        if (group != from)
            throw new InvalidOperationException("This edit is over already.");
        var after = edit(state);
        if (after.SameAs(state))
            return;
        state = after;
        Changed?.Invoke();
    }

    internal void Commit(EditGroup from)
    {
        if (group != from)
            throw new InvalidOperationException("This edit is over already.");
        group = null;
        if (state.SameAs(from.Before))
        {
            state = from.Before;
            return;
        }
        AddStep(from.Name, from.Before, from.SelectionBefore);
        Changed?.Invoke();
    }

    internal void Cancel(EditGroup from)
    {
        if (group != from)
            return;
        group = null;
        bool same = state.SameAs(from.Before) && selection.SetEquals(from.SelectionBefore);
        state = from.Before;
        selection = from.SelectionBefore;
        if (!same)
            Changed?.Invoke();
    }
}
