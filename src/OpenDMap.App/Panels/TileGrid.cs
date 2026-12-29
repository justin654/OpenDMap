using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace OpenDMap.App;

/// <summary>Things to choose from as pictures with their names, by mouse and keys. They are known by their numbers.</summary>
internal sealed class TileGrid : ScrollViewer
{
    public const double LeastSide = 56, MostSide = 160, UsualSide = 88;
    private const double Edge = 8;

    private readonly TileSheet sheet;
    /// <summary>The tile that the arrow keys go on from, and whether they are what brought it there.</summary>
    private (int Number, bool ByKeys) at = (-1, false);
    /// <summary>The tile the left button went down on, and where.</summary>
    private (int Number, Point At)? pressed;
    private int? keep;

    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    /// <param name="full">The pictures cover their whole place, as textures do. Else they are shown whole.</param>
    /// <param name="isChosen">Whether it is what the tool has in the hand.</param>
    public TileGrid(bool full, Func<int, TileLook> look, Func<int, bool> isChosen)
    {
        sheet = new(full)
        {
            Look = look, Side = UsualSide, Margin = new(12, Edge),
            Mark = tile => tile.Mark(isChosen(tile.Number), IsKeyboardFocusWithin && at == (tile.Number, true)),
        };
        sheet.Moved += first => keep = first;
        LayoutUpdated += (_, _) =>
        {
            if (keep is not { } first)
                return;
            keep = null;
            Offset = new(0, sheet.PlaceOf(first).Y + Edge);
        };
        Focusable = true;
        FocusAdorner = null;
        Content = sheet;
        ScrollChanged += (_, _) => sheet.View = (Offset.Y - Edge, Viewport.Height);
        Tapped += (_, e) =>
        {
            if (TileAt(e.Source) is not { } tile)
                return;
            at = (tile.Number, false);
            Chosen?.Invoke(at.Number);
            Mark();
        };
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        GotFocus += (_, _) => Mark();
        LostFocus += (_, _) => Mark();
        ContextRequested += (_, e) =>
        {
            if ((TileAt(e.Source) ?? sheet.Tiles.FirstOrDefault(t => t.Number == at.Number)) is { } tile)
                e.Handled = MenuWanted?.Invoke(tile, tile.Number) == true;
        };
    }

    /// <summary>About how wide a picture is; they are made to fill the width.</summary>
    public double Side { get => sheet.Side; set => sheet.Side = value; }

    public event Action<int>? Chosen;
    /// <summary>The mouse begins to drag it out of the grid.</summary>
    public event Action<int, PointerEventArgs>? Dragged;
    /// <summary>The right button was clicked on it. The answer is whether a menu was shown.</summary>
    public event Func<Control, int, bool>? MenuWanted;

    /// <summary>Other things, or the same that look different now. It stays scrolled where it is.</summary>
    public void Show(int count)
    {
        at = (-1, false);
        pressed = null;
        sheet.Show(count);
    }

    /// <summary>Something else is chosen now.</summary>
    public void Mark()
    {
        foreach (var tile in sheet.Tiles)
            sheet.Mark(tile);
    }

    /// <summary>Gives the keys to a tile.</summary>
    public void GoTo(int number)
    {
        at = (Math.Clamp(number, 0, Math.Max(0, sheet.Count - 1)), true);
        ScrollTo(at.Number);
        Mark();
    }

    public void ScrollTo(int number)
    {
        UpdateLayout(); // after a change it doesn't know yet how high it is
        var place = sheet.PlaceOf(number);
        double most = place.Y, least = place.Bottom + 2 * Edge - Viewport.Height;
        Offset = new(0, Math.Max(0, Math.Min(most, Math.Max(least, Offset.Y))));
    }

    /// <summary>As a click on the tile that has the keys.</summary>
    public void Choose()
    {
        if (at.Number >= 0 && at.Number < sheet.Count)
            Chosen?.Invoke(at.Number);
    }

    private Tile? TileAt(object? source) =>
        (source as Visual)?.FindAncestorOfType<Tile>(true) is { } tile && sheet.Tiles.Contains(tile) ? tile : null;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        pressed = e.Properties.IsLeftButtonPressed && TileAt(e.Source) is { } tile ? (tile.Number, e.GetPosition(this)) : null;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (pressed is not var (number, from) || !e.Properties.IsLeftButtonPressed || Point.Distance(from, e.GetPosition(this)) < 5)
            return;
        pressed = null;
        Dragged?.Invoke(number, e);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || sheet.Count == 0)
            return;
        switch (e.Key)
        {
            case Key.Enter: Choose(); break;
            case Key.Left: GoTo(at.Number - 1); break;
            case Key.Right: GoTo(at.Number + 1); break;
            case Key.Home: GoTo(0); break;
            case Key.End: GoTo(int.MaxValue); break;
            case Key.Up: GoToLine(-1); break;
            case Key.Down: GoToLine(1); break;
            default: return;
        }
        e.Handled = true;
    }

    private void GoToLine(int by)
    {
        int line = at.Number / sheet.Columns + by, last = (sheet.Count - 1) / sheet.Columns;
        if (at.Number < 0)
            GoTo(0);
        else if (line >= 0 && line <= last)
            GoTo(at.Number + by * sheet.Columns);
    }
}
