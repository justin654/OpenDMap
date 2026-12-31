using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace OpenDMap.App;

/// <summary>
/// A number with its name, and mostly a slider. The name can be dragged too, and a double click on it brings the usual number.
/// </summary>
public sealed class NumberRow : StackPanel
{
    /// <summary>How far the mouse has to go before it drags, and how far for each step.</summary>
    private const double Slack = 3, Stride = 2;

    private readonly TextBlock name = new() { Classes = { "dim" } };
    private readonly Border grip = new()
    {
        Classes = { "scrub" }, Background = Brushes.Transparent, Padding = new(0, 4),
        Cursor = new(StandardCursorType.SizeWestEast), VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly Slider? slider;
    private IPointer? held;
    private double from;
    private decimal? before;
    private bool dragged, twice;

    /// <param name="icon">Stands there in place of the name.</param>
    public NumberRow(string text, NumberBox box, bool withSlider, Geometry? icon = null)
    {
        Box = box;
        Orientation = Orientation.Horizontal;
        Spacing = 8;
        Text = text;
        ToolTip.SetShowOnDisabled(this, true);
        box.VerticalAlignment = VerticalAlignment.Center;
        box.TextAlignment = TextAlignment.Right;
        box.Entered += () => Entered?.Invoke();
        if (icon is null)
            AutomationProperties.SetLabeledBy(box, name);
        else
            AutomationProperties.SetName(box, text);
        grip.Child = icon is null ? name : new Icon { Data = icon };
        Children.Add(grip);
        if (withSlider)
            Children.Add(slider = SliderFor(box));
        Children.Add(box);
        grip.PointerPressed += Grab;
        grip.PointerMoved += Drag;
        grip.PointerCaptureLost += (_, _) => LetGo();
    }

    public NumberBox Box { get; }
    /// <summary>The name or the slider is being dragged.</summary>
    public bool IsHeld => held is not null || slider?.Classes.Contains(":pressed") == true;
    /// <summary>So that rows below each other stand in line.</summary>
    public double NameWidth { set => name.Width = value; }
    /// <summary>Null while the box is empty.</summary>
    public int? Value { get => (int?)Box.Value; set => Box.Value = value; }
    public string? Text { get => name.Text; set => name.Text = value; }
    /// <summary>What a double click on the name brings.</summary>
    public int? Usual { get; set; }
    /// <summary>The slider may have to give way to other things. Without one this changes nothing.</summary>
    public bool ShowSlider { set => slider?.IsVisible = value; }

    /// <summary>The number is done, so the keys are for the map again.</summary>
    public event Action? Entered;

    private Slider SliderFor(NumberBox box)
    {
        var line = new Slider
        {
            Minimum = (double)box.Minimum, Maximum = (double)box.Maximum, Value = (double)box.Minimum, TickFrequency = 1,
            IsSnapToTickEnabled = true, Width = 92, Focusable = false, VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAccessibilityView(line, AccessibilityView.Raw); // the box says the same
        box.ValueChanged += (_, _) => line.Value = (double?)box.Value ?? line.Value;
        line.ValueChanged += (_, e) => box.Value = (decimal)e.NewValue;
        line.AddHandler(PointerReleasedEvent, (_, _) => Entered?.Invoke(), handledEventsToo: true);
        return line;
    }

    private void Grab(object? sender, PointerPressedEventArgs e)
    {
        if (!e.Properties.IsLeftButtonPressed)
            return;
        twice = e.ClickCount == 2 && !dragged;
        dragged = false;
        from = e.GetPosition(this).X;
        before = Box.Value;
        held = e.Pointer;
        held.Capture(grip);
        TopLevel.GetTopLevel(this)?.AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
    }

    private void Drag(object? sender, PointerEventArgs e)
    {
        double way = e.GetPosition(this).X - from;
        if (held is null || !dragged && Math.Abs(way) < Slack)
            return;
        dragged = true;
        int steps = (int)(way / Stride);
        from += steps * Stride;
        int by = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? steps * 10 : steps;
        Box.Value = Math.Clamp((Box.Value ?? before ?? Box.Minimum) + by, Box.Minimum, Box.Maximum);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;
        e.Handled = true;
        Box.Value = before;
        twice = false;
        held?.Capture(null);
    }

    private void LetGo()
    {
        held = null;
        TopLevel.GetTopLevel(this)?.RemoveHandler(KeyDownEvent, OnKey);
        if (twice && !dragged && Usual is { } usual)
            Box.Value = usual;
        Entered?.Invoke();
    }
}
