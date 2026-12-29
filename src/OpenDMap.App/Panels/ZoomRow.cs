using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace OpenDMap.App;

/// <summary>The zoom of the map: a slider between two buttons, and the number in percent.</summary>
internal sealed class ZoomRow : Grid
{
    /// <summary>So close to the true size the slider catches.</summary>
    private const double Catch = 0.03;

    // each step to the right makes the map larger by the same factor
    private readonly Slider slider = new()
    {
        Name = "ZoomSlider", Minimum = Math.Log(MapView.MinZoom), Maximum = Math.Log(MapView.MaxZoom), Focusable = false,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBox box = new() { Name = "ZoomBox", Classes = { "part" }, Width = 50, TextAlignment = TextAlignment.Right };
    /// <summary>Kept while the slider is held, for far out the middle of the view is rounded to many map pixels.</summary>
    private (double X, double Y) middle;
    private bool showing;

    public ZoomRow()
    {
        ColumnDefinitions = new("Auto,*,Auto,Auto");
        ColumnSpacing = 4;
        Children.AddRange([Out, slider, In, box]);
        for (int i = 0; i < Children.Count; i++)
            SetColumn(Children[i], i);
        AutomationProperties.SetName(box, "Zoom");
        AutomationProperties.SetAccessibilityView(slider, AccessibilityView.Raw); // the box says the same
        slider.AddHandler(PointerPressedEvent, (_, _) => middle = View!.Middle, RoutingStrategies.Tunnel);
        slider.AddHandler(PointerReleasedEvent, (_, _) => View!.Focus(), handledEventsToo: true);
        slider.ValueChanged += (_, e) =>
        {
            if (!showing)
                View!.CenterOn(middle.X, middle.Y, Math.Exp(e.NewValue) is var zoom && Math.Abs(zoom - 1) <= Catch ? 1 : zoom);
        };
        box.LostFocus += (_, _) => Show();
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            e.Handled = true;
            if (double.TryParse(box.Text?.Replace("%", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out double percent)
                && percent > 0)
                View!.CenterOn(View.Middle.X, View.Middle.Y, percent / 100);
            View!.Focus();
        };
    }

    public Button Out { get; } = LayerPanel.IconButton("OutButton", "Zoom out", Icons.ZoomOut);
    public Button In { get; } = LayerPanel.IconButton("InButton", "Zoom in", Icons.ZoomIn);

    public MapView? View
    {
        get;
        set
        {
            field = value;
            value!.ViewChanged += Show;
            Show();
        }
    }

    public static string TextOf(double zoom) => (zoom * 100).ToString(zoom >= 0.1 ? "0" : "0.0", CultureInfo.InvariantCulture) + "%";

    private void Show()
    {
        bool open = View!.Map is not null;
        slider.IsEnabled = box.IsEnabled = open;
        showing = true;
        slider.Value = Math.Log(View.Zoom);
        showing = false;
        if (!box.IsFocused)
            box.Text = open ? TextOf(View.Zoom) : "";
    }
}
