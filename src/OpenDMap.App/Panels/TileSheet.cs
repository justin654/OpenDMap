using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>Shows the tiles of a <see cref="TileGrid"/>, and the heads of their parts. Only the tiles in view exist.</summary>
internal sealed class TileSheet(bool full) : Panel
{
    /// <summary>A line of which less than this would be seen at the bottom isn't shown.</summary>
    private const double NamedFrom = 72, Sliver = 24;

    private readonly List<Tile> tiles = [];
    private readonly List<TextBlock> heads = [];
    private IReadOnlyList<TilePart> parts = [];
    /// <summary>The tiles still show what was there before.</summary>
    private bool stale;

    public TileLines Lines { get; private set; } = new([], 1, new(1, 1));
    public int Count { get; private set; }
    /// <summary>How a tile looks. It is only asked for those in view.</summary>
    public required Func<int, TileLook> Look { get; init; }
    public required Action<Tile> Mark { get; init; }

    /// <summary>How wide a tile with a picture is.</summary>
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
    public IEnumerable<Tile> Tiles => stale ? [] : tiles.Where(t => t.Number >= 0);

    public void Show(IReadOnlyList<TilePart> now)
    {
        parts = now;
        Count = now.Sum(p => p.Count);
        stale = true;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size available)
    {
        var before = Lines;
        bool named = Side >= NamedFrom;
        Lines = new(parts, available.Width, new(Side, Math.Round(Side * 9 / 11) + (named ? Tile.NameHeight : 0)));
        if (!stale && View.Top > 0 && before.Count > 0 && (before.Tile, before.Height) != (Lines.Tile, Lines.Height))
            Moved?.Invoke(before.Between(View.Top, View.Top + View.Height).First);
        Fill(named, Lines.Tile.Width * LayoutHelper.GetLayoutScale(this) > Thumbnails.Size ? Thumbnails.Large : Thumbnails.Size);
        foreach (var tile in Tiles)
            tile.Measure(Lines.PlaceOf(tile.Number).Size);
        ShowHeads();
        return new(available.Width, Lines.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        foreach (var tile in Tiles)
            tile.Arrange(Lines.PlaceOf(tile.Number));
        foreach (var (head, (_, top)) in heads.Zip(Lines.Heads))
            head.Arrange(new(0, top, final.Width, TileLines.HeadHeight));
        return final;
    }

    private void Fill(bool named, int pixels)
    {
        double height = View.Height > Lines.Tile.Height ? View.Height - Sliver : View.Height;
        var (first, end) = Lines.Between(View.Top, View.Top + height);
        var there = tiles.Where(t => t.Number >= first && t.Number < end).ToDictionary(t => t.Number);
        var free = new Queue<Tile>(tiles.Except(there.Values));
        for (int number = first; number < end; number++)
        {
            if (!there.TryGetValue(number, out var tile) && !free.TryDequeue(out tile))
            {
                tiles.Add(tile = new(full));
                Children.Add(tile);
            }
            tile.ShowsName = named;
            if (stale || tile.Number != number || tile.Pixels < pixels)
                tile.Show(number, Look(number), pixels);
            Mark(tile);
        }
        foreach (var left in free)
            left.Clear();
        stale = false;
    }

    private void ShowHeads()
    {
        string[] names = [.. Lines.Heads.Select(h => h.Name)];
        while (heads.Count < names.Length)
        {
            heads.Add(new() { FontSize = 11, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                Classes = { "dim" } });
            Children.Add(heads[^1]);
        }
        foreach (var (i, head) in heads.Index())
        {
            head.IsVisible = i < names.Length;
            head.Text = i < names.Length ? names[i] : null;
            head.Measure(Size.Infinity);
        }
    }
}
