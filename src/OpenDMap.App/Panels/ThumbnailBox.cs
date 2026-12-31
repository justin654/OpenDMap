using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using OpenDMap.Editing;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>The small picture of a thing, which comes in a moment later.</summary>
internal sealed class ThumbnailBox : Border
{
    private readonly Image image = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    private CancellationTokenSource stop = new();

    /// <param name="size">How wide and high it is. Without it, as large as there is room.</param>
    /// <param name="full">The picture covers the whole box, as a texture does, and what doesn't fit is cut off.</param>
    public ThumbnailBox(double size = double.NaN, bool full = false)
    {
        Width = size;
        Height = size;
        Padding = new(full ? 0 : 2);
        Background = Colours.Well;
        CornerRadius = new(3);
        Child = image;
        if (full)
        {
            image.Stretch = Stretch.UniformToFill;
            image.StretchDirection = StretchDirection.Both;
            ClipToBounds = true;
        }
    }

    /// <summary>What is seen until the picture comes, or if there is none. Null is the usual dark.</summary>
    public uint? Behind { set => Background = value is { } colour ? new SolidColorBrush(colour) : Colours.Well; }

    public bool HasPicture => image.Source is not null;
    public event Action? Changed;

    public void Show(Thumbnails? from, LibraryItem? item) => Show(from is null || item is null ? null : stop => from.Get(item, stop));

    /// <summary>The picture that is wanted now.</summary>
    /// <param name="keep">The one before stays until it comes, for it is only a better one.</param>
    public async void Show(Func<CancellationToken, Task<Thumbnail?>>? ask, bool keep = false)
    {
        stop.Cancel(); // what was asked for before has scrolled past
        stop = new();
        var mine = stop;
        if (!keep || ask is null)
            Put(null);
        if (ask is null)
            return;
        try
        {
            var picture = await ask(mine.Token);
            if (!mine.IsCancellationRequested)
                Put(picture);
        }
        catch (OperationCanceledException)
        {
            // another one is wanted by now, or the client was closed
        }
    }

    private void Put(Thumbnail? picture)
    {
        bool had = image.Source is not null;
        (image.Source as Bitmap)?.Dispose();
        image.Source = picture is null ? null : Bitmaps.Of(picture.Pixels, picture.Width, picture.Height, AlphaFormat.Premul);
        if (had != (image.Source is not null))
            Changed?.Invoke();
    }
}
