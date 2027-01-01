using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using OpenDMap.Editing;

namespace OpenDMap.App;

/// <summary>Finds the act for a key. Held keys, arrows and brackets go to the map and its tool.</summary>
internal sealed class WindowKeys
{
    private static readonly Dictionary<Key, KeyModifiers> Modifiers = new()
    {
        [Key.LeftShift] = KeyModifiers.Shift, [Key.RightShift] = KeyModifiers.Shift,
        [Key.LeftCtrl] = KeyModifiers.Control, [Key.RightCtrl] = KeyModifiers.Control,
        [Key.LeftAlt] = KeyModifiers.Alt, [Key.RightAlt] = KeyModifiers.Alt,
    };
    private static readonly Dictionary<Key, (int X, int Y)> Arrows = new()
    {
        [Key.Left] = (-1, 0), [Key.Right] = (1, 0), [Key.Up] = (0, -1), [Key.Down] = (0, 1),
    };

    private readonly MainWindow window;
    private readonly ActList acts;
    private readonly HashSet<Key> arrowsHeld = [];

    /// <summary>With these tools Alt takes a texture or a value.</summary>
    private bool AltIsTaken => window.Open?.Tools.Kind >= ToolKind.Paint;

    public WindowKeys(MainWindow window, ActList acts)
    {
        this.window = window;
        this.acts = acts;
        window.MenuBar.AltIsTaken = () => AltIsTaken;
        window.AddHandler(InputElement.KeyDownEvent, HoldBack, RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.LostFocusEvent, (_, _) => ReleaseArrows());
        window.Deactivated += (_, _) =>
        {
            window.Area.CancelDrag();
            window.View.SpaceHeld = false;
            ReleaseArrows();
            window.Open?.Tools.Finish();
        };
    }

    /// <summary>While a panel or an edge is dragged there is only Esc, also in lists and fields.</summary>
    private void HoldBack(object? sender, KeyEventArgs e)
    {
        if (!window.Area.IsDragging) return;
        if (e.Key == Key.Escape) window.Area.CancelDrag();
        e.Handled = true;
    }

    /// <summary>Gives true if it did something, or if nothing else may happen now.</summary>
    public bool Down(KeyEventArgs e)
    {
        if (window.MenuBar.IsOpen) return false;
        bool typing = Within<TextBox>(e.Source),
            listed = Within<ListBox>(e.Source) || Within<ComboBox>(e.Source) || Within<TileGrid>(e.Source),
            dragging = window.Open?.Tools.Active == true;
        if (e.Key == Key.Escape) { Escape(typing); return true; }
        if (!typing && window.Open is { } map && DownOnMap(map, e, dragging, listed)) return true;
        if (acts.Find(e, dragging, typing, listed) is { } act) { acts.Use(act); return true; }
        return dragging;

        static bool Within<T>(object? source) where T : Control => (source as Visual)?.FindAncestorOfType<T>(true) is not null;
    }

    public void Up(KeyEventArgs e)
    {
        if (e.Key == Key.Space) window.View.SpaceHeld = false;
        else if (Modifiers.TryGetValue(e.Key, out var modifier))
        {
            window.View.MoveTool(e.KeyModifiers & ~modifier);
            e.Handled |= modifier == KeyModifiers.Alt && AltIsTaken; // or Windows waits for the letter of a menu
        }
        else if (arrowsHeld.Remove(e.Key) && arrowsHeld.Count == 0) window.Open?.Tools.EndArrows();
    }

    public void ReleaseArrows() { arrowsHeld.Clear(); window.Open?.Tools.EndArrows(); }

    private bool DownOnMap(OpenMap map, KeyEventArgs e, bool dragging, bool listed)
    {
        var keys = e.KeyModifiers;
        bool paints = map.Tools.Kind >= ToolKind.Paint;
        if (Modifiers.TryGetValue(e.Key, out var modifier) && (dragging || paints))
        {
            window.View.MoveTool(keys | modifier);
            return true;
        }
        if (dragging || TryBracket(map, e, paints, keys)) return !dragging;
        if (listed) return false;
        if (!keys.HasFlag(KeyModifiers.Alt) && Arrows.TryGetValue(e.Key, out var step))
        {
            Arrow(map, e.Key, step, keys.HasFlag(KeyModifiers.Shift), keys.HasFlag(KeyModifiers.Control));
            return true;
        }
        return HandleMapAction(map, e, keys);
    }

    private bool TryBracket(OpenMap map, KeyEventArgs e, bool paints, KeyModifiers keys)
    {
        bool scatters = map.Tools is { Kind: ToolKind.Place, Place.IsScattering: true };
        int by = paints || scatters ? BracketOf(e) : 0;
        if (by == 0) return false;
        Action<int> resize = scatters ? window.PlaceOptions.ChangeScatterSize
            : map.Tools.Kind != ToolKind.Paint ? window.CellOptions.ChangeSize
            : keys.HasFlag(KeyModifiers.Shift) ? window.PaintOptions.ChangeSoft : window.PaintOptions.ChangeSize;
        resize(by);
        return true;
    }

    private bool HandleMapAction(OpenMap map, KeyEventArgs e, KeyModifiers keys) => (e.Key, map.Tools) switch
    {
        (Key.Enter, { Kind: ToolKind.Place, Place.HasPathInProgress: true } t) => t.Place.FinishPath(),
        (Key.Enter, { Kind: ToolKind.Paint, Paint.HasSplineInProgress: true } t) => t.Paint.CommitSpline(keys.HasFlag(KeyModifiers.Shift)),
        (Key.Back or Key.Delete, { Kind: ToolKind.Paint, Paint.HasSplineInProgress: true } t) => t.Paint.RemoveLastSplineNode(),
        (Key.Space, _) when e.Source is not (Button or TabItem) => window.View.SpaceHeld = true,
        _ => false,
    };

    /// <summary>-1 for [, 1 for ], 0 for all else. On many keyboards they need AltGr, which counts as Ctrl and Alt.</summary>
    private static int BracketOf(KeyEventArgs e) => (e.KeySymbol, e.Key) switch
    {
        ("[", _) => -1, ("]", _) => 1,
        _ when e.KeyModifiers.HasFlag(KeyModifiers.Control) => 0,
        (_, Key.OemOpenBrackets) => -1, (_, Key.OemCloseBrackets) => 1,
        _ => 0,
    };

    /// <summary>Moves the selection along the grid, or the view if nothing is selected or the tool isn't for that.</summary>
    private void Arrow(OpenMap map, Key key, (int X, int Y) step, bool shift, bool ctrl)
    {
        if (!map.Tools.ForThings || !map.Tools.Selected().Any()) { window.View.ScrollBy(step.X, step.Y); return; }
        arrowsHeld.Add(key);
        int far = shift ? 10 : 1;
        map.Tools.Push(step.X * far, step.Y * far, ctrl);
    }

    /// <summary>Ends one thing at a time: slow work, a mouse action, typing, placing, the stamp, the selection, the background.</summary>
    private void Escape(bool typing)
    {
        if (window.Slow.Runs) { window.Slow.Stop(); return; }
        if (window.Open?.Tools is { Active: true } active) { active.Current!.Cancel(); return; }
        if (typing || window.History.IsKeyboardFocusWithin) { window.View.Focus(); return; }
        if (window.Open is not { } map || CancelTool(map.Tools)) return;
        window.Finish();
        if (!map.Editor.Selection.IsEmpty) map.Editor.Selection = [];
        else if (window.Extras.HasJumpOverlay) window.Extras.ClearJumpReach();
        else if (window.LayerPanel.LetGo()) window.View.Focus();
    }

    private bool CancelTool(MapTools tools)
    {
        if (tools is { Kind: ToolKind.Place, Place.HasPathInProgress: true }) tools.Place.CancelPath();
        else if (tools.Kind == ToolKind.Place) window.ToolChoice.Choose(ToolKind.Select);
        else if (tools is { Kind: ToolKind.Paint, Paint.HasSplineInProgress: true }) tools.Paint.ClearSpline();
        else if (tools is { Kind: ToolKind.Paint, Paint: { Shape: PaintShape.Stamp, Pick: not null } stamp }) stamp.Cancel();
        else return false;
        return true;
    }
}
