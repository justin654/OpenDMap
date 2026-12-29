using System.Collections.Immutable;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>Puts down one thing after another. The right button stops.</summary>
public sealed class PlaceTool(MapEditor editor) : Tool(editor)
{
    public MapThing? Thing
    {
        get;
        set
        {
            field = value;
            Cancel(); // the ghost of the last one goes
        }
    }

    /// <summary>Set if <see cref="Thing"/> is the user's own: it comes along, even if its import was undone.</summary>
    public OwnThing? Own { get; set; }

    public override void Down(ToolPoint at)
    {
        if (Active)
            return;
        if (at.Right)
        {
            Thing = null;
            Own = null;
            return;
        }
        Active = Thing is not null;
        Move(at);
    }

    public override void Move(ToolPoint at)
    {
        if (Thing is null)
            return;
        var thing = Placed(Thing, at);
        if (Preview.Ghosts is not [var ghost] || ghost != thing)
            Show(ToolPreview.None with { Ghosts = [thing] });
    }

    public override void Up(ToolPoint at)
    {
        if (!Active || Thing is null)
            return;
        Active = false;
        Move(at);
        var thing = Placed(Thing, at);
        if (!Allowed([thing]))
            return;
        ImmutableArray<int> ids = [];
        Editor.Apply(StepName.Of("Place", [thing]), s => ObjectEdits.Add(Own is null ? s : OwnPictures.Add(s, Own), [thing], out ids));
        if (thing is Exit exit)
        {
            Thing = exit with { Number = ObjectEdits.FreeNumber(Editor.State, exit.Number) };
            Show(ToolPreview.None); // until the mouse moves, or one number would be drawn over the other
        }
        Editor.Selection = [.. ids]; // so its properties can be changed
    }

    public override void Cancel()
    {
        Active = false;
        Show(ToolPreview.None);
    }

    public override void Finish() => Cancel();

    /// <summary>On the cell under the mouse; effects and sounds go right to the mouse.</summary>
    private MapThing Placed(MapThing thing, ToolPoint at)
    {
        var (x, y) = Editor.State.Places.CellAt(at.X, at.Y);
        int pixelX = (int)Math.Round(at.X), pixelY = (int)Math.Round(at.Y);
        return thing switch
        {
            Exit p => p with { X = x, Y = y },
            SceneObject p => p with { X = x, Y = y },
            CoverObject p => p with { X = x, Y = y },
            EffectObject p => p with { X = pixelX, Y = pixelY },
            SoundObject p => p with { X = pixelX, Y = pixelY },
            _ => thing,
        };
    }
}
