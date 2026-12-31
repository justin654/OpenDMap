using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>How something looks in a <see cref="TileGrid"/>.</summary>
internal sealed record TileLook(string Name, string Tip)
{
    /// <summary>In place of a picture, and then there is no name below.</summary>
    public string? Word { get; init; }
    /// <summary>In place of a picture, for what can't be seen.</summary>
    public Geometry? Sign { get; init; }
    /// <summary>It is one line: the sign, the name, and this at the right.</summary>
    public string? Beside { get; init; }
    /// <summary>Asks for the picture, with its longer side at most so many pixels.</summary>
    public Func<int, CancellationToken, Task<Thumbnail?>>? Picture { get; init; }
    /// <summary>The colour that is seen until the picture is there.</summary>
    public uint? Behind { get; init; }
}

/// <summary>A picture with its name below. When the grid is scrolled it is used again for something else.</summary>
internal sealed class Tile : Panel
{
    public const double NameHeight = 19;

    private readonly ThumbnailBox picture;
    private readonly TextBlock word = new() { HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center };
    private readonly Icon sign = new();
    private readonly TextBlock beside = new() { Classes = { "dim", "figures" }, FontSize = 11,
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) };
    private readonly TextBlock name = new() { Classes = { "dim" }, FontSize = 11, Height = NameHeight - 4,
        VerticalAlignment = VerticalAlignment.Bottom, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Border frame = new() { Classes = { "frame" } };

    /// <param name="full">The pictures cover the whole place, as textures do.</param>
    public Tile(bool full)
    {
        picture = new(full: full);
        picture.Changed += LayOut;
        Background = Brushes.Transparent; // so that a click on the name counts too
        Children.AddRange([picture, word, sign, name, beside, frame]);
    }

    /// <summary>Which one of the grid it shows; -1 for none.</summary>
    public int Number { get; private set; } = -1;
    public TileLook? Look { get; private set; }
    /// <summary>How large the picture is that was asked for.</summary>
    public int Pixels { get; private set; }

    public void Show(int number, TileLook look, int pixels)
    {
        bool same = look.Name == Look?.Name && number == Number;
        (Number, Look, Pixels, IsVisible) = (number, look, pixels, true);
        ToolTip.SetTip(this, look.Tip);
        word.Text = look.Word;
        sign.Data = look.Sign;
        name.Text = look.Word is null ? look.Name : null;
        beside.Text = look.Beside;
        LayOut();
        picture.Behind = look.Behind;
        picture.Show(look.Picture is { } ask ? stop => ask(pixels, stop) : null, keep: same);
    }

    public void Clear()
    {
        (Number, Look, IsVisible) = (-1, null, false);
        picture.Show(null);
    }

    /// <param name="chosen">It has the orange frame.</param>
    /// <param name="hasKeys">The arrow keys are on it.</param>
    public void Mark(bool chosen, bool hasKeys)
    {
        Classes.Set("chosen", chosen);
        Classes.Set("keys", hasKeys);
    }

    public bool ShowsName
    {
        private get;
        set
        {
            if (field == value)
                return;
            field = value;
            LayOut();
        }
    }

    private void LayOut()
    {
        bool row = Look?.Beside is not null;
        double below = ShowsName && !row ? NameHeight : 0;
        name.IsVisible = ShowsName || row;
        name.VerticalAlignment = row ? VerticalAlignment.Center : VerticalAlignment.Bottom;
        name.Margin = row ? new(28, 0, 40, 0) : default;
        picture.Margin = word.Margin = new(0, 0, 0, below);
        picture.IsVisible = !row;

        bool cornerBadge = !row && picture.HasPicture && Look?.Sign is not null;
        sign.Side = row ? 16 : cornerBadge ? 13 : 28;
        sign.Opacity = cornerBadge ? 0.68 : 1.0;
        sign.HorizontalAlignment = row ? HorizontalAlignment.Left : cornerBadge ? HorizontalAlignment.Right : HorizontalAlignment.Center;
        sign.VerticalAlignment = cornerBadge ? VerticalAlignment.Top : VerticalAlignment.Center;
        sign.Margin = row ? new(6, 0, 0, below) : cornerBadge ? new(0, 4, 4, 0) : new(0, 0, 0, below);
        frame.Margin = row ? default : new(-3, -3, -3, below - 3);
    }
}
