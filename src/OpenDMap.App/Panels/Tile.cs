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
    private readonly Icon sign = new() { Side = 28 };
    private readonly TextBlock name = new() { Classes = { "dim" }, FontSize = 11, Height = NameHeight - 4,
        VerticalAlignment = VerticalAlignment.Bottom, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Border frame = new() { Classes = { "frame" } };

    /// <param name="full">The pictures cover the whole place, as textures do.</param>
    public Tile(bool full)
    {
        picture = new(full: full);
        Background = Brushes.Transparent; // so that a click on the name counts too
        Children.AddRange([picture, word, sign, name, frame]);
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
        set
        {
            name.IsVisible = value;
            picture.Margin = word.Margin = sign.Margin = new(0, 0, 0, value ? NameHeight : 0);
            frame.Margin = new(-3, -3, -3, value ? NameHeight - 3 : -3);
        }
    }
}
