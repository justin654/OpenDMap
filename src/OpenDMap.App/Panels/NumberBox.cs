using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace OpenDMap.App;

/// <summary>A box for a whole number.</summary>
public sealed class NumberBox : NumericUpDown
{
    protected override Type StyleKeyOverride => typeof(NumericUpDown);

    public NumberBox(string name)
    {
        Name = name;
        Width = 110;
        FormatString = "0";
        ParsingNumberStyle = NumberStyles.Integer;
        ClipValueToMinMax = true;
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter)
                Entered?.Invoke();
        }, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<Button>(true) is not null)
                Stepped?.Invoke();
        }, handledEventsToo: true);
    }

    /// <summary>Enter was pressed.</summary>
    public event Action? Entered;
    /// <summary>An arrow was clicked. That puts the focus into the box, though the user isn't typing.</summary>
    public event Action? Stepped;
}
