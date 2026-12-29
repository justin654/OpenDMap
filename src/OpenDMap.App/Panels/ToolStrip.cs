using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace OpenDMap.App;

/// <summary>A row with the options of a tool. The values are kept in the settings, so they stay from map to map.</summary>
public abstract class ToolStrip : StackPanel
{
    /// <summary>The strip is being filled; nobody typed anything.</summary>
    private bool filling;

    protected ToolStrip()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 14;
    }

    public Settings Settings { get; set; } = new();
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

    protected static StackPanel Group(params Control[] parts)
    {
        var group = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        group.Children.AddRange(parts);
        return group;
    }

    protected NumberBox Number(string name, int least, int most)
    {
        var box = new NumberBox(name) { Minimum = least, Maximum = most, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetShowOnDisabled(box, true);
        box.ValueChanged += (_, _) => ReadSettings();
        box.Entered += () => Entered?.Invoke();
        box.Stepped += () => Entered?.Invoke();
        box.AddHandler(LostFocusEvent, (_, _) =>
        {
            if (box.Value is null)
                Fill(); // left empty: the last number counts on
        });
        return box;
    }

    protected CheckBox Tick(string name, string text)
    {
        var box = new CheckBox { Name = name, Content = text, VerticalAlignment = VerticalAlignment.Center };
        box.IsCheckedChanged += (_, _) => ReadSettings();
        return box;
    }

    protected static StackPanel Named(TextBlock name, NumberBox box)
    {
        name.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLabeledBy(box, name);
        return new() { Orientation = Orientation.Horizontal, Spacing = 6, Children = { name, box } };
    }

    protected static StackPanel Named(string name, NumberBox box) => Named(new TextBlock { Text = name }, box);
}
