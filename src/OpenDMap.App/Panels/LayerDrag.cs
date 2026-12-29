using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace OpenDMap.App;

/// <summary>Drags a background to another place among the rows. A line shows where it will lie; until then nothing changes.</summary>
internal sealed class LayerDrag
{
    /// <summary>A press becomes a drag only after so many units, since a hand shakes a little.</summary>
    private const double Shake = 5;
    /// <summary>So close to the upper or lower edge of the list it scrolls.</summary>
    private const double NearEdge = 16;

    private readonly ScrollViewer list;
    private readonly Panel rows;
    private readonly Control line;
    private readonly DispatcherTimer scrolling = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private LayerRow? held;
    private TopLevel? window;
    private Point from, at;
    private int by;

    /// <param name="line">Lies over the rows, and its margin says where.</param>
    public LayerDrag(ScrollViewer list, Panel rows, Control line)
    {
        (this.list, this.rows, this.line) = (list, rows, line);
        line.IsVisible = false;
        scrolling.Tick += (_, _) => Scroll();
    }

    /// <summary>The layer, and by how many places up.</summary>
    public event Action<int, int>? Dropped;

    public void Watch(LayerRow row)
    {
        row.PointerMoved += OnMoved;
        row.PointerReleased += OnReleased;
        row.PointerCaptureLost += (_, _) => End();
    }

    /// <summary>The row may go on to be dragged.</summary>
    public void Press(LayerRow row, PointerPressedEventArgs e)
    {
        End();
        e.Pointer.Capture(row);
        held = row;
        from = e.GetPosition(null); // the rows themselves may move when one is chosen
    }

    public void End()
    {
        held = null;
        by = 0;
        scrolling.Stop();
        line.IsVisible = false;
        window?.RemoveHandler(InputElement.KeyDownEvent, OnKey);
        window = null;
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (held is null || window is null && Point.Distance(from, e.GetPosition(null)) < Shake)
            return;
        if (window is null)
        {
            window = TopLevel.GetTopLevel(held);
            window?.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
            scrolling.Start();
        }
        at = e.GetPosition(list);
        ShowLine();
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        var (row, places) = (held, by);
        End();
        if (row?.Layer is { } layer && places != 0)
            Dropped?.Invoke(layer, places);
    }

    /// <summary>There is only Esc while it goes on.</summary>
    private void OnKey(object? sender, KeyEventArgs e)
    {
        e.Handled = true;
        if (e.Key == Key.Escape)
            End();
    }

    private void Scroll()
    {
        int way = at.Y < NearEdge ? -1 : at.Y > list.Bounds.Height - NearEdge ? 1 : 0;
        if (way == 0)
            return;
        list.Offset = list.Offset.WithY(Math.Clamp(list.Offset.Y + way * held!.Bounds.Height, 0,
            Math.Max(0, list.Extent.Height - list.Viewport.Height)));
        list.UpdateLayout();
        ShowLine();
    }

    /// <summary>At the nearest place that changes something. Beside its own place there is no line.</summary>
    private void ShowLine()
    {
        var layers = rows.Children.OfType<LayerRow>().Where(r => r.Layer is not null).GroupBy(r => r.Layer).ToList();
        int own = layers.FindIndex(l => l.Key == held!.Layer);
        double y = list.TranslatePoint(at, rows)!.Value.Y;
        double[] places = [.. layers.Select(l => l.First().Bounds.Top), layers[^1].Last().Bounds.Bottom];
        int place = Enumerable.Range(0, places.Length).MinBy(i => Math.Abs(places[i] - y));
        by = place <= own ? own - place : own + 1 - place;
        line.IsVisible = by != 0;
        line.Margin = new(0, places[place] - 1, 0, 0);
    }
}
