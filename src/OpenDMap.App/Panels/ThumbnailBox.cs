using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using OpenDMap.Editing;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>A square with the small picture of a thing, which comes in a moment later.</summary>
internal sealed class ThumbnailBox : Border
{
    private readonly Image image = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    private CancellationTokenSource stop = new();

    /// <param name="full">The picture covers the whole square, as a texture does, and what doesn't fit is cut off.</param>
    public ThumbnailBox(double size, bool full = false)
    {
        Width = size;
        Height = size;
        Padding = new(full ? 0 : 2);
        Background = Colours.Picture;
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
    public uint? Behind { set => Background = value is { } colour ? new SolidColorBrush(colour) : Colours.Picture; }

    public void Show(Thumbnails? from, LibraryItem? item) => Show(from is null || item is null ? null : stop => from.Get(item, stop));

    /// <summary>The picture that is wanted now.</summary>
    public async void Show(Func<CancellationToken, Task<Thumbnail?>>? ask)
    {
        stop.Cancel(); // what was asked for before has scrolled past
        stop = new();
        var mine = stop;
        (image.Source as Bitmap)?.Dispose();
        image.Source = null;
        if (ask is null)
            return;
        try
        {
            if (await ask(mine.Token) is { } picture && !mine.IsCancellationRequested)
                image.Source = Bitmaps.Of(picture.Pixels, picture.Width, picture.Height, AlphaFormat.Premul);
        }
        catch (OperationCanceledException)
        {
            // another one is wanted by now, or the client was closed
        }
    }
}
