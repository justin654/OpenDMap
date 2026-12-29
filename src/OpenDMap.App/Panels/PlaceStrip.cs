using Avalonia.Controls;
using Avalonia.Layout;
using OpenDMap.Editing;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>What the next click on the map places.</summary>
public sealed class PlaceStrip : StackPanel
{
    private readonly ThumbnailBox picture = new(28);
    private readonly TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center };
    private (LibraryItem? Item, Thumbnails? From) shown;

    public PlaceStrip()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 8;
        Children.AddRange([picture, name]);
    }

    /// <param name="item">Null if nothing is in the hand.</param>
    public void Show(LibraryItem? item, string text, Thumbnails? pictures)
    {
        name.Text = text;
        picture.IsVisible = item is not (null or { Kind: LibraryKind.Exit });
        if (shown == (item, pictures))
            return;
        shown = (item, pictures);
        picture.Show(pictures, item);
    }
}
