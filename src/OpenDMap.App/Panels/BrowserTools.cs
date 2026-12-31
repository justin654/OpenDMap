using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace OpenDMap.App;

/// <summary>In the header of a panel with pictures: searching in them, how large they are, and importing.</summary>
internal sealed class BrowserTools : Panel
{
    private const double SearchWidth = 210;

    private readonly Icon less = new() { Data = Icons.SmallPicture, Side = 14 }, more = new() { Data = Icons.SmallPicture, Side = 18 };
    private readonly StackPanel others;

    public BrowserTools()
    {
        MinWidth = 278;
        Margin = new(12, 0, 6, 0);
        AutomationProperties.SetName(Size, "Picture size");
        ToolTip.SetTip(Size, "Picture size");
        others = new() { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new(8, 0, 0, 0),
            Children = { less, Size, more, Import } };
        MapPicker.WithClear(Search);
        Children.AddRange([Search, others]);
    }

    public TextBox Search { get; } = new() { PlaceholderText = "Find", Classes = { "low" }, MinWidth = 0 };

    public Slider Size { get; } = new()
    {
        Minimum = TileGrid.LeastSide, Maximum = TileGrid.MostSide, Value = TileGrid.UsualSide, TickFrequency = 1,
        IsSnapToTickEnabled = true, Width = 92, Focusable = false, VerticalAlignment = VerticalAlignment.Center,
    };

    public ImportButton Import { get; } = new();

    /// <summary>How wide the panel is.</summary>
    public double Room
    {
        set
        {
            less.IsVisible = more.IsVisible = value >= 300;
            MinWidth = Math.Min(value - 18, 278);
        }
    }

    /// <summary>The search box gives way, the others keep their size.</summary>
    protected override Size MeasureOverride(Size available)
    {
        others.Measure(available);
        double left = Math.Max(0, Math.Min(SearchWidth, available.Width - others.DesiredSize.Width));
        Search.Measure(new(left, available.Height));
        return new(left + others.DesiredSize.Width, Math.Max(Search.DesiredSize.Height, others.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        double left = Math.Max(0, final.Width - others.DesiredSize.Width);
        Search.Arrange(new(0, 0, left, final.Height));
        others.Arrange(new(left, 0, others.DesiredSize.Width, final.Height));
        return final;
    }
}
