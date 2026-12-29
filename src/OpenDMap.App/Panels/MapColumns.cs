using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace OpenDMap.App;

/// <summary>Lays out the rows of a list in columns, each filled from top to bottom. Only the columns in view exist.</summary>
internal sealed class MapColumns : VirtualizingPanel
{
    public const double LeastWidth = 220, RowHeight = 24;

    private readonly Dictionary<int, Control> rows = [];
    /// <summary>Hidden until they are needed again: a new one takes longer.</summary>
    private readonly Stack<Control> spare = [];
    private Rect view;
    /// <summary>How many rows a column has.</summary>
    private int high = 1;
    /// <summary>The row that was scrolled to last. It has to stay, for the view gets there only after the next layout.</summary>
    private int wanted = -1;

    private double Wide => WidthIn(view.Width);

    /// <summary>How wide a column is, so that the last one in view isn't cut off.</summary>
    public static double WidthIn(double room) => Math.Max(LeastWidth, room / Math.Max(1, (int)(room / LeastWidth)));

    public MapColumns() => EffectiveViewportChanged += (_, e) =>
    {
        if (view == e.EffectiveViewport)
            return;
        view = e.EffectiveViewport;
        InvalidateMeasure();
    };

    protected override Size MeasureOverride(Size available)
    {
        high = Math.Max(1, (int)(available.Height / RowHeight));
        int first = Math.Max(0, (int)(view.X / Wide)) * high, end = Math.Min(Items.Count, (int)Math.Ceiling(view.Right / Wide) * high);
        foreach (var (index, row) in rows.Where(r => r.Key < first || r.Key >= end).ToList())
            if (index != wanted && !row.IsKeyboardFocusWithin) // or nothing would have the keys
                Remove(index);
        for (int i = first; i < end; i++)
            RowAt(i);
        foreach (var row in rows.Values)
            row.Measure(new(Wide, RowHeight));
        return new((Items.Count + high - 1) / high * Wide, high * RowHeight);
    }

    protected override Size ArrangeOverride(Size final)
    {
        foreach (var (index, row) in rows)
            row.Arrange(PlaceOf(index));
        return final;
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        wanted = -1;
        foreach (int index in rows.Keys.ToList())
            Remove(index);
        InvalidateMeasure();
    }

    protected override Control? ScrollIntoView(int index)
    {
        if (index < 0 || index >= Items.Count)
            return null;
        wanted = index;
        UpdateLayout(); // the list may just have been filled
        var row = RowAt(index);
        row.Measure(new(Wide, RowHeight));
        row.Arrange(PlaceOf(index));
        row.BringIntoView();
        return row;
    }

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        int last = Items.Count - 1, at = from is Control row ? IndexFromContainer(row) : -1;
        int to = direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => last,
            NavigationDirection.Up => at - 1,
            NavigationDirection.Down => at + 1,
            NavigationDirection.Left => at - high,
            NavigationDirection.Right when at / high < last / high => Math.Min(at + high, last), // the last column may be shorter
            _ => -1,
        };
        return ScrollIntoView(to);
    }

    protected override Control? ContainerFromIndex(int index) => rows.GetValueOrDefault(index);
    protected override int IndexFromContainer(Control container) =>
        rows.Where(r => r.Value == container).Select(r => r.Key).DefaultIfEmpty(-1).First();
    protected override IEnumerable<Control> GetRealizedContainers() => rows.Values;

    private Rect PlaceOf(int index) => new(index / high * Wide, index % high * RowHeight, Wide, RowHeight);

    private Control RowAt(int index)
    {
        if (rows.TryGetValue(index, out var there))
            return there;
        var (item, maker) = (Items[index], ItemContainerGenerator!);
        if (!spare.TryPop(out var row))
        {
            maker.NeedsContainer(item, index, out object? key);
            AddInternalChild(row = maker.CreateContainer(item, index, key));
        }
        rows.Add(index, row);
        maker.PrepareItemContainer(row, item, index);
        row.IsVisible = true;
        maker.ItemContainerPrepared(row, item, index);
        return row;
    }

    private void Remove(int index)
    {
        rows.Remove(index, out var row);
        ItemContainerGenerator!.ClearItemContainer(row!);
        row!.IsVisible = false;
        spare.Push(row);
    }
}
