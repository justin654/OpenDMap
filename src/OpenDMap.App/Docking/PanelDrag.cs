using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering;

namespace OpenDMap.App;

/// <summary>Moves panels to another place. It lies over all of them, has the mouse meanwhile, and marks where they will land.</summary>
internal sealed class PanelDrag : Control, ICustomHitTest
{
    private static readonly Cursor Moving = new(StandardCursorType.DragMove), Nowhere = new(StandardCursorType.No);

    private readonly PanelArea area;
    private IPointer? pointer;
    private ImmutableArray<PanelKind> panels = [];
    private Control? header;
    private DropSpot? spot;

    public PanelDrag(PanelArea area) => (this.area, ZIndex) = (area, 2);

    public bool Active => pointer is not null;

    bool ICustomHitTest.HitTest(Point point) => Active;

    /// <param name="header">What was grabbed.</param>
    public void Begin(ImmutableArray<PanelKind> panels, Control header, PointerEventArgs e)
    {
        Cancel();
        (this.panels, this.header, pointer) = (panels, header, e.Pointer);
        header.Opacity = 0.5;
        pointer.Capture(this);
        Follow(e);
    }

    /// <summary>Everything stays where it was. Gives false if nothing was being dragged.</summary>
    public bool Cancel()
    {
        if (pointer is not { } held)
            return false;
        pointer = null;
        header!.Opacity = 1;
        spot = null;
        InvalidateVisual();
        held.Capture(null);
        return true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!Active)
            return;
        Follow(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) // another button is still down
            Drop();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!Active)
            return;
        Follow(e);
        Drop();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        Cancel();
    }

    public override void Render(DrawingContext context)
    {
        if (spot is not { } to)
            return;
        context.DrawRectangle(Colours.Landing, new Pen(Colours.Accent, 2), to.Mark.Deflate(1));
        context.FillRectangle(Colours.Accent, to.Bar);
    }

    private void Follow(PointerEventArgs e)
    {
        var window = TopLevel.GetTopLevel(this)!;
        var at = e.GetPosition(this);
        // the tools at the left and the status line count as the edge beside them, for that is where one ends up in a hurry
        var to = at.Y >= 0 && new Rect(window.ClientSize).Contains(e.GetPosition(window))
            ? DropSpots.At(area, panels, new(Math.Max(0, at.X), Math.Min(at.Y, Bounds.Height - 1))) : null;
        Cursor = to is null ? Nowhere : Moving;
        if (to == spot)
            return;
        spot = to;
        InvalidateVisual();
    }

    private void Drop()
    {
        var (moved, to) = (panels, spot?.Drop);
        Cancel(); // first, for afterwards the header may be gone
        if (to is { } place)
            area.Change(layout => layout.Move(moved, place));
    }
}
