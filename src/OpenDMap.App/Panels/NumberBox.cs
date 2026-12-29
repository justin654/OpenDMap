using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace OpenDMap.App;

/// <summary>A box for a whole number.</summary>
public sealed class NumberBox : NumericUpDown
{
    protected override Type StyleKeyOverride => typeof(NumericUpDown);

    public NumberBox(string name, double width = 110)
    {
        Name = name;
        Width = width;
        MinWidth = 0;
        ShowButtonSpinner = false;
        FormatString = "0";
        ParsingNumberStyle = NumberStyles.Integer;
        ClipValueToMinMax = true;
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter)
                Entered?.Invoke();
        }, handledEventsToo: true);
    }

    /// <summary>Stands behind the number.</summary>
    public string Unit
    {
        set => InnerRightContent = new TextBlock { Classes = { "dim" }, Text = value, Margin = new(0, 0, 6, 2),
            VerticalAlignment = VerticalAlignment.Center };
    }

    /// <summary>Enter was pressed.</summary>
    public event Action? Entered;
}
