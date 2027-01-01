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
        // the release of an arrow key won't come here any more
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
        if (!window.Area.IsDragging)
            return;
        if (e.Key == Key.Escape)
            window.Area.CancelDrag();
        e.Handled = true;
    }

    /// <summary>Gives true if it did something, or if nothing else may happen now.</summary>
    public bool Down(KeyEventArgs e)
    {
        if (window.MenuBar.IsOpen)
            return false;
        bool typing = Within<TextBox>(e.Source),
            listed = Within<ListBox>(e.Source) || Within<ComboBox>(e.Source) || Within<TileGrid>(e.Source);
        bool dragging = window.Open?.Tools.Active == true;
        if (e.Key == Key.Escape)
        {
            Escape(typing);
            return true;
        }
        if (!typing && window.Open is { } map && DownOnMap(map, e, dragging, listed))
            return true;
        var act = acts.Find(e, dragging, typing, listed);
        if (act is not null)
            acts.Use(act);
        return act is not null || dragging;

        static bool Within<T>(object? source) where T : Control => (source as Visual)?.FindAncestorOfType<T>(true) is not null;
    }

    public void Up(KeyEventArgs e)
    {
        var tools = window.Open?.Tools;
        if (e.Key == Key.Space)
            window.View.SpaceHeld = false;
        else if (ModifierOf(e.Key) is { } modifier)
        {
            window.View.MoveTool(e.KeyModifiers & ~modifier);
            // or Windows waits for the letter of a menu
            e.Handled |= modifier == KeyModifiers.Alt && AltIsTaken;
        }
        else if (arrowsHeld.Remove(e.Key) && arrowsHeld.Count == 0)
            tools?.EndArrows();
    }

    public void ReleaseArrows()
    {
        arrowsHeld.Clear();
        window.Open?.Tools.EndArrows();
    }

    private static KeyModifiers? ModifierOf(Key key) => key switch
    {
        Key.LeftShift or Key.RightShift => KeyModifiers.Shift,
        Key.LeftCtrl or Key.RightCtrl => KeyModifiers.Control,
        Key.LeftAlt or Key.RightAlt => KeyModifiers.Alt,
        _ => null,
    };

    private bool DownOnMap(OpenMap map, KeyEventArgs e, bool dragging, bool listed)
    {
        var keys = e.KeyModifiers;
        bool paints = map.Tools.Kind >= ToolKind.Paint;
        if (ModifierOf(e.Key) is { } modifier && (dragging || paints))
        {
            window.View.MoveTool(keys | modifier);
            return true;
        }
        if (dragging)
            return false;
        bool scatters = map.Tools is { Kind: ToolKind.Place, Place.IsScattering: true };
        if ((paints || scatters) && BracketOf(e) is var by and not 0)
        {
            if (scatters)
                window.PlaceOptions.ChangeScatterSize(by);
            else if (map.Tools.Kind != ToolKind.Paint)
                window.CellOptions.ChangeSize(by);
            else if (keys.HasFlag(KeyModifiers.Shift))
                window.PaintOptions.ChangeSoft(by);
            else
                window.PaintOptions.ChangeSize(by);
            return true;
        }
        if (listed)
            return false;
        if (!keys.HasFlag(KeyModifiers.Alt) && e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            Arrow(map, e.Key, keys.HasFlag(KeyModifiers.Shift), keys.HasFlag(KeyModifiers.Control));
            return true;
        }
        if (e.Key == Key.Enter && map.Tools is { Kind: ToolKind.Place, Place.HasPathInProgress: true })
            return map.Tools.Place.FinishPath();
        if (e.Key == Key.Enter && map.Tools is { Kind: ToolKind.Paint, Paint.HasSplineInProgress: true })
            return map.Tools.Paint.CommitSpline(closed: keys.HasFlag(KeyModifiers.Shift));
        if (e.Key is Key.Back or Key.Delete && map.Tools is { Kind: ToolKind.Paint, Paint.HasSplineInProgress: true })
            return map.Tools.Paint.RemoveLastSplineNode();
        if (e.Key != Key.Space || e.Source is Button or TabItem)
            return false;
        return window.View.SpaceHeld = true;
    }

    /// <summary>-1 for [, 1 for ], 0 for all else. On many keyboards they need AltGr, which counts as Ctrl and Alt.</summary>
    private static int BracketOf(KeyEventArgs e) => (e.KeySymbol, e.Key) switch
    {
        ("[", _) => -1,
        ("]", _) => 1,
        _ when e.KeyModifiers.HasFlag(KeyModifiers.Control) => 0,
        (_, Key.OemOpenBrackets) => -1,
        (_, Key.OemCloseBrackets) => 1,
        _ => 0,
    };

    /// <summary>Moves the selection along the grid, or the view if nothing is selected or the tool isn't for that.</summary>
    private void Arrow(OpenMap map, Key key, bool shift, bool ctrl)
    {
        var (x, y) = key switch { Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), _ => (0, 1) };
        if (!map.Tools.ForThings || !map.Tools.Selected().Any())
        {
            window.View.ScrollBy(x, y);
            return;
        }
        arrowsHeld.Add(key);
        int far = shift ? 10 : 1;
        map.Tools.Push(x * far, y * far, ctrl);
    }

    /// <summary>
    /// Ends one thing at a time: slow work, a mouse action, typing, placing, the stamp in the hand, the selection, and
    /// last the background that is chosen.
    /// </summary>
    private void Escape(bool typing)
    {
        var tools = window.Open?.Tools;
        if (window.Slow.Runs)
            window.Slow.Stop();
        else if (tools?.Active == true)
            tools.Current!.Cancel();
        else if (typing || window.History.IsKeyboardFocusWithin)
            window.View.Focus();
        else if (tools is { Kind: ToolKind.Place, Place.HasPathInProgress: true })
            tools.Place.CancelPath();
        else if (tools?.Kind == ToolKind.Place)
            window.ToolChoice.Choose(ToolKind.Select);
        else if (tools is { Kind: ToolKind.Paint, Paint.HasSplineInProgress: true })
            tools.Paint.ClearSpline();
        else if (tools is { Kind: ToolKind.Paint, Paint: { Shape: PaintShape.Stamp, Pick: not null } stamp })
            stamp.Cancel();
        else if (window.Open is { } map)
        {
            window.Finish();
            if (!map.Editor.Selection.IsEmpty)
                map.Editor.Selection = [];
            else if (window.Extras.HasJumpOverlay)
                window.Extras.ClearJumpReach();
            else if (window.LayerPanel.LetGo())
                window.View.Focus();
        }
    }
}
