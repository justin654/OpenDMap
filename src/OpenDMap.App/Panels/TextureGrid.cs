using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using OpenDMap.Editing;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>Something to paint with. Without a source it is the original. <paramref name="Own"/> is set if it was imported.</summary>
internal sealed record TextureEntry(string Name, PaintSource? Source, TextureItem? Item = null, OwnThing? Own = null)
{
    public static readonly TextureEntry Empty = new("Empty", PaintSource.Hole), Original = new("Original", null);
}

/// <summary>Textures under one heading; the first ones have none.</summary>
internal sealed record TexturePart(string? Head, TextureEntry[] Entries);

/// <summary>Textures as squares, as many side by side as fit. The squares are chosen, not the lines they stand in.</summary>
internal sealed class TextureGrid : ListBox
{
    /// <summary>A heading, or squares with the number of the first among all squares.</summary>
    private sealed record Line(string? Head, ImmutableArray<TextureEntry> Entries, int First)
    {
        public bool Has(int number) => number >= First && number < First + Entries.Length;
    }

    /// <summary>A square is about this large: they fill the width.</summary>
    private const int Usual = 64, Gap = 3;

    private readonly Func<TextureEntry, bool> isMarked;
    private int columns, side;
    /// <summary>The square the arrow keys are on.</summary>
    private int at = -1;

    protected override Type StyleKeyOverride => typeof(ListBox);

    /// <param name="isMarked">Whether it is painted with now.</param>
    public TextureGrid(Func<TextureEntry, bool> isMarked)
    {
        this.isMarked = isMarked;
        Background = Brushes.Transparent;
        Focusable = true;
        ItemTemplate = new FuncDataTemplate<Line>((_, _) => new Row(this), true);
        StyleLines();
        Tapped += (_, e) =>
        {
            if (SquareOf(e.Source) is not { Entry: { } entry } square)
                return;
            at = square.Number;
            Chosen?.Invoke(entry);
        };
        AddHandler(KeyDownEvent, OnListKey, RoutingStrategies.Tunnel);
        GotFocus += (_, _) => Mark();
        LostFocus += (_, _) => Mark();
        ContextRequested += (_, e) =>
        {
            var square = SquareOf(e.Source) ?? Squares().FirstOrDefault(s => s.Number == at);
            if (square?.Entry is { Own: not null } entry)
                e.Handled = MenuWanted?.Invoke(square, entry) == true;
        };
    }

    public TexturePart[] Parts { get; private set; } = [];
    public Thumbnails? Pictures { get; set; }
    /// <summary>There is no room for a line, a heading and another line.</summary>
    public bool IsLow => Bounds.Height < 160;
    public bool AtTop => Scroll is not { Offset.Y: > 0 };

    public event Action<TextureEntry>? Chosen;
    /// <summary>The right button was clicked on something imported. The answer is whether a menu was shown.</summary>
    public event Func<Control, TextureEntry, bool>? MenuWanted;

    private void StyleLines()
    {
        Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(PaddingProperty, new Thickness(0)), new Setter(MinHeightProperty, 0.0), new Setter(FocusableProperty, false),
            },
        });
        foreach (string state in (string[])[":selected", ":pointerover", ":pressed"])
            Styles.Add(new Style(x => x.OfType<ListBoxItem>().Class(state).Template().OfType<ContentPresenter>())
            {
                Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent) },
            });
    }

    /// <summary>If nothing is new, the list stays scrolled where it is.</summary>
    /// <param name="again">Also if the same squares are shown: their pictures come from elsewhere now.</param>
    public void Show(TexturePart[] parts, bool again)
    {
        double width = Bounds.Width + Gap;
        int fit = Math.Max(1, (int)Math.Round(width / (Usual + Gap))), size = Math.Max(16, (int)(width / fit) - Gap);
        if (!again && (fit, size) == (columns, side) && parts.Length == Parts.Length
            && parts.Zip(Parts).All(p => p.First.Head == p.Second.Head && p.First.Entries.SequenceEqual(p.Second.Entries)))
            return;
        Parts = parts;
        columns = fit;
        side = size;
        at = -1;
        var lines = new List<Line>();
        int first = 0;
        foreach (var (head, entries) in parts)
        {
            if (head is not null)
                lines.Add(new(head, [], first));
            foreach (var some in entries.Chunk(columns))
            {
                lines.Add(new(null, [.. some], first));
                first += some.Length;
            }
        }
        ItemsSource = lines;
    }

    /// <summary>Moves the frames of the chosen square and of the one the keys are on.</summary>
    public void Mark()
    {
        foreach (var square in Squares())
            square.Mark();
    }

    /// <summary>Gives the keys to a square, counted from the first one.</summary>
    public void GoTo(int number)
    {
        at = Math.Clamp(number, 0, Parts.Sum(p => p.Entries.Length) - 1);
        int line = Items.OfType<Line>().ToList().FindIndex(l => l.Has(at));
        ScrollIntoView(line == 1 ? 0 : line);
        Mark();
    }

    /// <summary>As a click on the square the keys are on.</summary>
    public void Choose()
    {
        if (Parts.SelectMany(p => p.Entries).ElementAtOrDefault(at) is { } entry)
            Chosen?.Invoke(entry);
    }

    private IEnumerable<Square> Squares() => this.GetVisualDescendants().OfType<Square>();
    private static Square? SquareOf(object? source) => (source as Visual)?.FindAncestorOfType<Square>(true);

    private void OnListKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
            return;
        switch (e.Key)
        {
            case Key.Enter: Choose(); break;
            case Key.Left: GoTo(at - 1); break;
            case Key.Right: GoTo(at + 1); break;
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
        Line[] lines = [.. Items.OfType<Line>().Where(l => l.Head is null)];
        int line = Array.FindIndex(lines, l => l.Has(at));
        if (line < 0)
            GoTo(0);
        else if (lines.ElementAtOrDefault(line + by) is { } next)
            GoTo(next.First + Math.Min(at - lines[line].First, next.Entries.Length - 1));
    }

    /// <summary>One line. The list uses it again for other lines when it is scrolled.</summary>
    private sealed class Row : StackPanel
    {
        private readonly TextureGrid grid;
        private readonly TextBlock head = new() { Classes = { "head" }, Margin = new(0, 8, 0, 3),
            TextTrimming = TextTrimming.CharacterEllipsis };

        public Row(TextureGrid grid)
        {
            this.grid = grid;
            Orientation = Orientation.Horizontal;
            Spacing = Gap;
            Children.Add(head);
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            var line = DataContext as Line;
            head.Text = line?.Head;
            head.IsVisible = line?.Head is not null;
            Margin = new(0, 0, 0, line?.Head is null ? Gap : 0);
            var entries = line?.Entries ?? [];
            while (Children.Count <= entries.Length)
                Children.Add(new Square(grid));
            for (int i = 1; i < Children.Count; i++)
                ((Square)Children[i]).Show(i <= entries.Length ? entries[i - 1] : null, line?.First + i - 1 ?? -1);
        }
    }

    private sealed class Square : Panel
    {
        private readonly TextureGrid grid;
        private readonly ThumbnailBox picture = new(Usual, true);
        private readonly TextBlock word = new() { HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center };
        // the dark line keeps the frame visible on a texture of the same colour
        private readonly Border chosen = new() { BorderThickness = new(3), CornerRadius = new(3), BorderBrush = Colours.Accent,
            Child = new Border { BorderThickness = new(1), BorderBrush = Brushes.Black } };
        private readonly Border cursor = new() { BorderThickness = new(1), CornerRadius = new(3), BorderBrush = Brushes.White };

        public TextureEntry? Entry { get; private set; }
        public int Number { get; private set; }

        public Square(TextureGrid grid)
        {
            this.grid = grid;
            Children.AddRange([picture, word, chosen, cursor]);
        }

        public void Show(TextureEntry? entry, int number)
        {
            Width = Height = picture.Width = picture.Height = grid.side;
            Entry = entry;
            Number = number;
            IsVisible = entry is not null;
            ToolTip.SetTip(this, entry?.Name);
            word.Text = entry == TextureEntry.Empty || entry == TextureEntry.Original ? entry.Name : null;
            picture.Behind = entry?.Item?.Colour;
            string? path = entry?.Source is { Kind: not PaintKind.Empty } source ? source.Paths[0] : null;
            picture.Show(path is not null && grid.Pictures is { } pictures ? stop => pictures.GetPicture(path, stop) : null);
            Mark();
        }

        public void Mark()
        {
            chosen.IsVisible = Entry is not null && grid.isMarked(Entry);
            cursor.IsVisible = Number == grid.at && grid.IsKeyboardFocusWithin;
        }
    }
}
