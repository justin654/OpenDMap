using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>The changes of the open map that a button, a key or the menu makes at once.</summary>
internal sealed class Edits(MainWindow window)
{
    /// <summary>What was copied or cut. It outlives the map, so it can be pasted into another one.</summary>
    private Clip? clip;

    public bool HasClip => clip is not null;

    public void Undo()
    {
        window.Finish();
        window.Open?.Tools.Undo();
        LetGoOfHidden(); // undo also brings back the selection of that time
    }

    public void Redo()
    {
        window.Finish();
        window.Open?.Tools.Redo();
        LetGoOfHidden();
    }

    /// <summary>Undoes or redoes until so many steps are done.</summary>
    public void GoTo(int done)
    {
        window.Finish();
        window.Open?.Editor.GoTo(done);
        LetGoOfHidden();
    }

    public void Copy(bool cut)
    {
        if (window.Open is not { } map || map.Tools.Copy(map.Files) is not { } copied)
            return;
        clip = copied;
        window.UpdateActs();
        if (cut)
            map.Tools.Delete();
        window.Hint($"{copied.Things.Length} {(cut ? "cut" : "copied")}");
    }

    public void Paste((double X, double Y) at)
    {
        if (window.Open is not { } map || clip is null)
            return;
        var (x, y) = map.State.Places.CellAt(at.X, at.Y);
        map.Files.Add(clip.Files);
        if (!map.Tools.Paste(clip, x, y))
            return;
        foreach (var thing in clip.Things)
            window.Layers.Show(thing.Thing);
        window.ToolChoice.Choose(ToolKind.Select); // they mostly need to be moved a little
    }

    public void Duplicate()
    {
        if (window.Open is { } map && map.Tools.Duplicate() && !map.Tools.ForThings)
            window.ToolChoice.Choose(ToolKind.Select); // as after pasting
    }

    public void SelectAll()
    {
        if (window.Open is not { } map)
            return;
        if (map.Tools.Kind != ToolKind.Select)
            window.ToolChoice.Choose(ToolKind.Select);
        map.Tools.SelectAll();
    }

    /// <summary>What nobody sees must not be moved or deleted.</summary>
    public void LetGoOfHidden()
    {
        if (window.Open is not { } map)
            return;
        int[] hidden = [.. map.Tools.Selected().Where(p => !window.Layers.Shows(p.Thing)).Select(p => p.Id)];
        if (hidden.Length == 0)
            return;
        window.Keys.ReleaseArrows();
        map.Editor.Selection = map.Editor.Selection.Except(hidden);
    }

    public void PlaceExit((double X, double Y) at)
    {
        if (window.Open is not { } map)
            return;
        window.Finish();
        var (x, y) = map.State.Places.CellAt(at.X, at.Y);
        var exit = new Exit(x, y, ObjectEdits.FreeNumber(map.State, 0));
        if (ObjectEdits.Outside(map.State, [exit]) is { } reason)
        {
            window.Hint(reason);
            return;
        }
        ImmutableArray<int> ids = [];
        map.Editor.Apply(StepName.Of("Place", [exit]), s => ObjectEdits.Add(s, [exit], out ids));
        window.Layers.Show(exit);
        window.ToolChoice.Choose(ToolKind.Select);
        map.Editor.Selection = [.. ids]; // so that its number can be typed
    }

    public void CopyCell((double X, double Y) at)
    {
        if (window.Open is not { } map)
            return;
        var (x, y) = map.State.Places.CellAt(at.X, at.Y);
        if (!map.State.Places.Contains(x, y))
        {
            window.Hint("Outside the map");
            return;
        }
        string text = $"{x}, {y}";
        window.Hint($"Copied {text}");
        if (TopLevel.GetTopLevel(window)?.Clipboard is { } clipboard)
            CopyTextSafe(clipboard, text);
    }

    private async void CopyTextSafe(Avalonia.Input.Platform.IClipboard clipboard, string text)
    {
        try
        {
            await clipboard.SetTextAsync(text);
        }
        catch (Exception)
        {
            window.Hint("Clipboard is busy in another program");
        }
    }

    /// <summary>Blocks the cells where the ground shows nothing.</summary>
    public async Task BlockHoles()
    {
        if (window.Open is not { } map)
            return;
        if (map.Pixels is not { } pixels)
        {
            window.Hint("This map's ground is missing");
            return;
        }
        int? blocked = null;
        await window.Slow.Change(map, "Block where there is no ground", (s, progress, stop) =>
        {
            var after = CellEdits.BlockHoles(s, pixels, progress, stop, out int count);
            blocked = count;
            return after;
        });
        if (blocked is not { } cells)
            return;
        window.Layers.TurnOn(MapLayers.Blocked);
        window.Hint(cells == 0 ? "Nothing to block" : cells == 1 ? "1 cell blocked" : $"{cells:N0} cells blocked");
    }
}
