using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>Lays out the tiles of a <see cref="TileGrid"/> in lines that fill its width. Only those in view exist.</summary>
internal sealed class TileSheet(bool full) : Panel
{
    private const double Gap = 8, NamedFrom = 72;

    private Size tile;
    /// <summary>The tiles still show what was there before.</summary>
    private bool stale;

    public int Count { get; private set; }
    public int Columns { get; private set; } = 1;
    /// <summary>How a tile looks. It is only asked for those in view.</summary>
    public required Func<int, TileLook> Look { get; init; }
    public required Action<Tile> Mark { get; init; }

    /// <summary>About how wide a tile is.</summary>
    public double Side
    {
        get;
        set
        {
            field = value;
            InvalidateMeasure();
        }
    }

    /// <summary>What can be seen of the sheet, from where on and how high.</summary>
    public (double Top, double Height) View
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            InvalidateMeasure();
        }
    }

    /// <summary>The tiles have other places now. With the one that was first in view.</summary>
    public event Action<int>? Moved;

    /// <summary>Those that show something. None while they wait for being filled anew: their numbers mean other things by now.</summary>
    public IEnumerable<Tile> Tiles => stale ? [] : Children.Cast<Tile>().Where(t => t.Number >= 0);

    public void Show(int count)
    {
        Count = count;
        stale = true;
        InvalidateMeasure();
    }

    public Rect PlaceOf(int number) =>
        new(new Point(number % Columns * (tile.Width + Gap), number / Columns * (tile.Height + Gap)), tile);

    protected override Size MeasureOverride(Size available)
    {
        var (before, columns, first) = (tile, Columns, FirstInView);
        Columns = Math.Max(1, (int)Math.Round((available.Width + Gap) / (Side + Gap)));
        double width = Math.Max(1, (available.Width + Gap) / Columns - Gap);
        bool named = Side >= NamedFrom;
        tile = new(width, Math.Round(width * 9 / 11) + (named ? Tile.NameHeight : 0));
        if (before != default && (before, columns) != (tile, Columns) && View.Top > 0)
            Moved?.Invoke(first);
        Fill(named, width * LayoutHelper.GetLayoutScale(this) > Thumbnails.Size ? Thumbnails.Large : Thumbnails.Size);
        foreach (var child in Children)
            child.Measure(tile);
        return new(available.Width, Count == 0 ? 0 : PlaceOf(Count - 1).Bottom);
    }

    protected override Size ArrangeOverride(Size final)
    {
        foreach (var child in Tiles)
            child.Arrange(PlaceOf(child.Number));
        return final;
    }

    private int FirstInView => (int)(Math.Max(0, View.Top) / (tile.Height + Gap)) * Columns;

    private void Fill(bool named, int pixels)
    {
        int first = FirstInView;
        int end = Math.Min(Count, (int)Math.Ceiling(Math.Max(0, View.Top + View.Height) / (tile.Height + Gap)) * Columns);
        var there = Children.Cast<Tile>().Where(t => t.Number >= first && t.Number < end).ToDictionary(t => t.Number);
        var free = new Queue<Tile>(Children.Cast<Tile>().Except(there.Values));
        for (int number = first; number < end; number++)
        {
            if (!there.TryGetValue(number, out var child) && !free.TryDequeue(out child))
                Children.Add(child = new(full));
            child.ShowsName = named;
            if (stale || child.Number != number || child.Pixels < pixels)
                child.Show(number, Look(number), pixels);
            Mark(child);
        }
        foreach (var left in free)
            left.Clear();
        stale = false;
    }
}
