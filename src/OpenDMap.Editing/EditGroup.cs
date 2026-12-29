using System.Collections.Immutable;

namespace OpenDMap.Editing;

/// <summary>Edits that become one step. Dispose without <see cref="Commit"/> takes them back.</summary>
public sealed class EditGroup : IDisposable
{
    private readonly MapEditor editor;
    internal string Name { get; }
    internal MapState Before { get; }
    internal ImmutableHashSet<int> SelectionBefore { get; }

    internal EditGroup(MapEditor editor, string name)
    {
        this.editor = editor;
        Name = name;
        Before = editor.State;
        SelectionBefore = editor.Selection;
    }

    public void Apply(Func<MapState, MapState> edit) => editor.ApplyIn(this, edit);
    public void Commit() => editor.Commit(this);
    public void Dispose() => editor.Cancel(this);
}
