using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace OpenDMap.App;

/// <summary>Lies between two areas and can be dragged. The keys stay where they are.</summary>
internal sealed class PanelEdge : Border
{
    public const double Wide = 5;

    private readonly bool sideways;
    private Point? from;

    /// <param name="sideways">It is dragged to the left and right, not up and down.</param>
    public PanelEdge(bool sideways)
    {
        this.sideways = sideways;
        Background = Brushes.Transparent; // or the mouse would miss it
        Cursor = new(sideways ? StandardCursorType.SizeWestEast : StandardCursorType.SizeNorthSouth);
        ZIndex = 1;
    }

    public event Action? Began;
    /// <summary>How far it is from where it was when that began.</summary>
    public event Action<double>? Moved;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        e.Handled = true;
        e.Pointer.Capture(this);
        from = e.GetPosition(null);
        Began?.Invoke();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (from is { } start)
            Moved?.Invoke(sideways ? e.GetPosition(null).X - start.X : e.GetPosition(null).Y - start.Y);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        from = null;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        from = null;
    }
}
