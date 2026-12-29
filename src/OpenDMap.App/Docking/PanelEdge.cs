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
    private (IPointer Pointer, Point From)? held;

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
    public event Action? Ended;

    public void LetGo() => held?.Pointer.Capture(null);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        e.Handled = true;
        e.Pointer.Capture(this);
        held = (e.Pointer, e.GetPosition(null));
        Began?.Invoke();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (held is var (_, from))
            Moved?.Invoke(sideways ? e.GetPosition(null).X - from.X : e.GetPosition(null).Y - from.Y);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        LetGo();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (held is null)
            return;
        held = null;
        Ended?.Invoke();
    }
}
