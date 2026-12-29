using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;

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

    /// <summary>Enter was pressed.</summary>
    public event Action? Entered;
}
