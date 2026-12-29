using System.Collections.Immutable;

namespace OpenDMap.Editing;

/// <summary>Edits that become one step. Dispose without <see cref="Commit"/> takes them back.</summary>
public sealed class EditGroup : IDisposable
{
    private readonly MapEditor editor;
    internal string Name { get; }
    internal bool Yields { get; }
    internal MapState Before { get; }
    internal ImmutableHashSet<int> SelectionBefore { get; }

    internal EditGroup(MapEditor editor, string name, bool yields)
    {
        this.editor = editor;
        (Name, Yields) = (name, yields);
        Before = editor.State;
        SelectionBefore = editor.Selection;
    }

    /// <summary>False once it is committed or taken back, which another edit may have done if this one yields.</summary>
    public bool IsOpen => editor.IsOpen(this);
    public void Apply(Func<MapState, MapState> edit) => editor.ApplyIn(this, edit);
    public void Commit() => editor.Commit(this);
    public void Dispose() => editor.Cancel(this);
}
