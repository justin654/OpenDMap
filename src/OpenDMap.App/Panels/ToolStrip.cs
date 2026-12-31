using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace OpenDMap.App;

/// <summary>A row with the options of a tool. The values are kept in the settings, so they stay from map to map.</summary>
public abstract class ToolStrip : StackPanel
{
    /// <summary>What a double click brings back.</summary>
    protected static readonly Settings Usual = new();

    /// <summary>The strip is being filled; nobody typed anything.</summary>
    private bool filling;

    protected ToolStrip()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 10;
    }

    public Settings Settings { get; set; } = new();
    /// <summary>How wide the strip may be.</summary>
    public double Room
    {
        get;
        set
        {
            field = value;
            Fit();
        }
    } = double.PositiveInfinity;
    /// <summary>The user chose something else.</summary>
    public event Action? Changed;
    /// <summary>A number is done: the keys are for the map again.</summary>
    public event Action? Entered;

    /// <summary>Shows the values and gives them to the tool.</summary>
    protected void Fill()
    {
        filling = true;
        ShowValues();
        filling = false;
        Fit();
    }

    /// <summary>Where there is no room for all sliders, those at the right go first. The numbers stay.</summary>
    private void Fit()
    {
        FitMore(Room);
        NumberRow[] rows = [.. Children.OfType<NumberRow>().Where(r => r.IsVisible)];
        foreach (var row in rows)
            row.ShowSlider = true;
        for (int i = rows.Length - 1; i >= 0 && Wanted() > Room; i--)
            rows[i].ShowSlider = false;
    }

    protected virtual void FitMore(double room) { }

    private double Wanted()
    {
        double width = -Spacing;
        foreach (var part in Children.Where(c => c.IsVisible))
        {
            part.Measure(Size.Infinity);
            width += part.DesiredSize.Width + Spacing;
        }
        return width;
    }

    protected abstract void ShowValues();
    /// <summary>Takes over what is in the boxes; one that was left empty changes nothing.</summary>
    protected abstract void ReadValues();

    protected void RaiseChanged()
    {
        Fill();
        Changed?.Invoke();
    }

    private void ReadSettings()
    {
        if (filling)
            return;
        ReadValues();
        Changed?.Invoke();
    }

    protected static ToggleButton Toggle(string name, string text) => new() { Name = name, Content = text, Classes = { "tool" } };
    protected static ToggleButton Toggle(string name, Geometry icon) =>
        new() { Name = name, Content = new Icon { Data = icon }, Classes = { "tool", "icon" } };

    /// <summary>Buttons side by side on one ground.</summary>
    protected static Border Segments(params IEnumerable<ToggleButton> buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.AddRange(buttons);
        return new() { Classes = { "segments" }, Child = row };
    }

    protected NumberRow Number(string name, string text, int least, int most, double width = 44, bool slider = true)
    {
        var box = new NumberBox(name, width) { Minimum = least, Maximum = most };
        box.ValueChanged += (_, _) => ReadSettings();
        box.AddHandler(LostFocusEvent, (_, _) =>
        {
            if (box.Value is null)
                Fill(); // left empty: the last number counts on
        });
        var row = new NumberRow(text, box, slider);
        row.Entered += () => Entered?.Invoke();
        return row;
    }

    protected CheckBox Tick(string name, string text)
    {
        var box = new CheckBox { Name = name, Content = text, VerticalAlignment = VerticalAlignment.Center };
        box.IsCheckedChanged += (_, _) =>
        {
            if (filling)
                return;
            ReadSettings();
            Fit(); // it may show or hide a number
        };
        return box;
    }
}
