using System.Collections.Immutable;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

public enum ToolKind { View, Select, Place, Paint, Blocked, Heights, GroundTypes }

/// <summary>
/// What the mouse and the keys do to one open map. Only one thing goes on at a time: whoever starts something else calls
/// <see cref="Finish"/> first, and all commands here do.
/// </summary>
public sealed class MapTools
{
    private readonly MapEditor editor;
    private readonly HitTester hits;
    /// <summary>Open from the first arrow key down to the last one up, so that a long hold is one step.</summary>
    private EditGroup? arrows;

    public ToolKind Kind { get; private set; }
    public SelectTool Select { get; }
    public PlaceTool Place { get; }
    public PaintTool Paint { get; }
    public CellTool Cells { get; }
    /// <summary>Null while the mouse moves the view.</summary>
    public Tool? Current =>
        Kind switch { ToolKind.View => null, ToolKind.Select => Select, ToolKind.Place => Place, ToolKind.Paint => Paint, _ => Cells };
    /// <summary>The other tools don't show the selection, and it may be far out of sight.</summary>
    public bool ForThings => Kind is ToolKind.Select or ToolKind.Place;
    /// <summary>Whether slow work is running: the mouse and the arrow keys change nothing until it is done.</summary>
    public Func<bool> Wait { get; set; } = () => false;
    /// <summary>What to say if there is nothing to paint with yet.</summary>
    public string NoTexture { get; set; } = "";
    /// <summary>A mouse action is going on.</summary>
    public bool Active => Current?.Active == true;
    public ToolPreview Preview => Current?.Preview ?? ToolPreview.None;

    public event Action? PreviewChanged;
    /// <summary>Why something can't be done, in words for the user.</summary>
    public event Action<string>? Refused;
    /// <summary>The mouse is about to change the map.</summary>
    public event Action? Beginning;
    /// <summary>The right button ended placing.</summary>
    public event Action? Stopped;

    public MapTools(MapEditor editor, HitTester hits)
    {
        this.editor = editor;
        this.hits = hits;
        Select = new(editor, hits);
        Place = new(editor);
        Paint = new(editor);
        Cells = new(editor);
        foreach (var tool in (ReadOnlySpan<Tool>)[Select, Place, Paint, Cells])
        {
            tool.PreviewChanged += () => PreviewChanged?.Invoke();
            tool.Refused += reason => Refused?.Invoke(reason);
        }
    }

    public void Choose(ToolKind kind)
    {
        Finish();
        Kind = kind;
        if (kind != ToolKind.Place || Place.Thing is Exit) // an exit has a button of its own
        {
            Place.Thing = null;
            Place.Preset = null;
        }
        if (kind >= ToolKind.Blocked)
            Cells.Field = kind switch
            {
                ToolKind.Blocked => CellField.Blocked,
                ToolKind.Heights => CellField.Height,
                _ => CellField.GroundType,
            };
        PreviewChanged?.Invoke(); // the frame around the selection comes and goes with the tool
    }

    public void Hold(MapThing thing)
    {
        Choose(ToolKind.Place);
        // older maps can't hold lying pictures; there they stand
        Place.Thing = thing is CoverObject { OnGround: true } picture && editor.State.Version < 1006
            ? picture with { OnGround = false } : thing;
        Place.Own = OwnPictures.Of(editor.State.Own, thing);
    }

    public void HoldPreset(Preset preset)
    {
        Choose(ToolKind.Place);
        Place.Preset = preset;
        Place.Blocks = preset.Blocks;
        Place.OwnThings = [.. preset.AllObjects().Select(t => OwnPictures.Of(editor.State.Own, t)).OfType<OwnThing>().Distinct()];
    }

    /// <summary>Ends a mouse action or a push with the arrow keys. A brush stroke and the push are kept, the rest is cancelled.</summary>
    public void Finish()
    {
        EndArrows();
        Current?.Finish();
    }

    public void Down(ToolPoint at)
    {
        if (WhyNotDown(at) is { } reason)
        {
            Refused?.Invoke(reason);
            return;
        }
        EndArrows();
        Beginning?.Invoke();
        Current?.Down(at);
        if (Kind == ToolKind.Place && at.Right && Place.Thing is null && Place.Preset is null)
            Stopped?.Invoke();
    }

    private string? WhyNotDown(ToolPoint at) => Wait() ? ActList.StillBusy
        : at.Right ? null
        : Kind == ToolKind.Place && Place.Thing is null && Place.Preset is null ? "Choose something to place"
        : Kind == ToolKind.Paint && !at.Alt && Paint is { Erase: false, Shape: not PaintShape.Stamp, Source: null, SourceName: "" } ? NoTexture : null;

    /// <summary>The mouse left the map. The outline under it goes, but a drag or multi-click spline goes on.</summary>
    public void Leave()
    {
        if (!Active)
            Current?.Leave();
    }

    /// <summary>What is selected and still on the map.</summary>
    public IEnumerable<Placed> Selected() => SelectedIn(editor);

    public static IEnumerable<Placed> SelectedIn(MapEditor editor)
    {
        var (state, ids) = (editor.State, editor.Selection);
        return ids.IsEmpty ? [] : state.Exits.Concat(state.PlacedSpawns).Concat(state.Lying).Concat(state.Objects)
            .Concat(state.Layers.SelectMany(l => l.Items)).Where(p => ids.Contains(p.Id));
    }

    /// <summary>One press of an arrow key, or its repeat while it is held.</summary>
    public void Push(int x, int y, bool pixels)
    {
        if (Active)
            return;
        if (Wait())
        {
            Refused?.Invoke(ActList.StillBusy);
            return;
        }
        arrows ??= editor.Begin(StepName.Of("Move", Selected().Select(p => p.Thing)));
        var ids = editor.Selection;
        arrows.Apply(s => pixels ? ObjectEdits.Nudge(s, ids, x, y) : ObjectEdits.Move(s, ids, x, y));
    }

    public void EndArrows()
    {
        var ended = arrows;
        arrows = null;
        ended?.Commit();
    }

    public void Undo()
    {
        Finish();
        editor.Undo();
    }

    public void Redo()
    {
        Finish();
        editor.Redo();
    }

    public void Delete()
    {
        Finish();
        if (editor.Apply(StepName.Of("Delete", Selected().Select(p => p.Thing)), s => ObjectEdits.Delete(s, editor.Selection)))
            editor.Selection = [];
    }

    /// <summary>Everything that is shown.</summary>
    public void SelectAll()
    {
        Finish();
        editor.Selection = [.. hits.In(double.NegativeInfinity, double.NegativeInfinity, double.PositiveInfinity, double.PositiveInfinity)];
    }

    /// <summary>Null if nothing is selected.</summary>
    /// <param name="files">Those of the map, so that the copy can go to another one. Null if it stays here.</param>
    public Clip? Copy(GameFiles? files = null)
    {
        Finish();
        return ObjectEdits.ToClip(editor.State, editor.Selection, files) is { Things.IsEmpty: false } clip ? clip : null;
    }

    /// <summary>Puts the first thing on this cell and selects them all. False, with the reason told, if the map can't hold them.</summary>
    public bool Paste(Clip clip, int x, int y, string what = "Paste")
    {
        Finish();
        var things = clip.Things.Select(t => t.Thing);
        var shifted = things.Select(t => ObjectEdits.Shifted(t, x - clip.X, y - clip.Y));
        if ((ObjectEdits.WhyNot(editor.State, things) ?? ObjectEdits.Outside(editor.State, shifted)) is { } reason)
        {
            Refused?.Invoke(reason);
            return false;
        }
        ImmutableArray<int> ids = [];
        editor.Apply(StepName.Of(what, things), s => ObjectEdits.Paste(s, clip, x, y, out ids));
        editor.Selection = [.. ids];
        return true;
    }

    /// <summary>A copy of the selection one cell beside it.</summary>
    public bool Duplicate() => Copy() is { } clip && Paste(clip, clip.X + 1, clip.Y, "Duplicate");
}
