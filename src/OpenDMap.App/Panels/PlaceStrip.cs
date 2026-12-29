using Avalonia.Controls;
using Avalonia.Layout;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>What the next click on the map places.</summary>
public sealed class PlaceStrip : StackPanel
{
    private readonly ThumbnailBox picture = new(28);
    private readonly TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly NumberRow number = new("Number", new("ExitNumber", 72) { Minimum = 0, Maximum = int.MaxValue }, withSlider: false)
        { Margin = new(8, 0, 0, 0) };
    private (LibraryItem? Item, Thumbnails? From) shown;
    private bool filling;

    public PlaceStrip()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 8;
        Children.AddRange([picture, name, number]);
        number.Box.ValueChanged += (_, _) =>
        {
            if (!filling && number.Value is { } typed)
                NumberChanged?.Invoke(typed);
        };
        number.Entered += () => Entered?.Invoke();
    }

    /// <summary>Of the exit in the hand.</summary>
    public event Action<int>? NumberChanged;
    /// <summary>The number is done: the keys are for the map again.</summary>
    public event Action? Entered;

    public void Show(MapThing thing, Thumbnails? pictures)
    {
        var item = LibraryItem.Of(thing);
        name.Text = item?.Title;
        picture.IsVisible = thing is not Exit;
        number.IsVisible = thing is Exit;
        filling = true;
        number.Value = (thing as Exit)?.Number;
        filling = false;
        if (shown == (item, pictures))
            return;
        shown = (item, pictures);
        picture.Show(pictures, item);
    }
}
