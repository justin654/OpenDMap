using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace OpenDMap.App;

/// <summary>A colour by hue, saturation and lightness, or as six hexadecimal digits.</summary>
internal sealed class ColourPicker : StackPanel
{
    private readonly NumberRow hue = Number("Hue", 359), saturation = Number("Saturation", 100), lightness = Number("Lightness", 100);
    private readonly TextBox digits = new() { Name = "HexBox", Width = 84, MaxLength = 7 };
    private readonly Border sample = new() { Width = 92, Height = 24, CornerRadius = new(3), BorderThickness = new(1),
        BorderBrush = Colours.Edge };
    private uint usual;
    private bool filling;

    public ColourPicker()
    {
        Spacing = 4;
        Margin = new(12, 8);
        AutomationProperties.SetName(digits, "Hex");
        Children.AddRange([hue, saturation, lightness, new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Margin = new(0, 4, 0, 0),
            Children =
            {
                new TextBlock { Classes = { "dim" }, Text = "Hex", Width = NameWidth, VerticalAlignment = VerticalAlignment.Center },
                sample, digits,
            },
        }]);
        foreach (var row in (NumberRow[])[hue, saturation, lightness])
            row.Box.ValueChanged += (_, _) =>
            {
                if (!filling && hue.Value is { } h && saturation.Value is { } s && lightness.Value is { } l)
                    Tell((h, s, l) == PartsOf(usual) ? usual : HslColor.ToRgb(h, s / 100.0, l / 100.0).ToUInt32() & 0xFFFFFF);
            };
        digits.TextChanged += (_, _) =>
        {
            if (!filling && ColourOf(digits.Text) is { } colour && colour != Colour)
            {
                Fill(colour);
                Tell(colour);
            }
        };
        digits.LostFocus += (_, _) => ShowColour();
    }

    private const double NameWidth = 64;

    /// <summary>As 0xRRGGBB.</summary>
    public uint Colour { get; private set; }
    public event Action<uint>? Changed;

    /// <param name="usual">What double clicks on all three names bring.</param>
    public void Show(uint colour, uint usual)
    {
        this.usual = usual;
        (hue.Usual, saturation.Usual, lightness.Usual) = PartsOf(usual);
        Colour = colour;
        Fill(colour);
        ShowColour();
    }

    private void Fill(uint colour)
    {
        filling = true;
        (hue.Value, saturation.Value, lightness.Value) = PartsOf(colour);
        filling = false;
    }

    private void Tell(uint colour)
    {
        Colour = colour;
        ShowColour();
        Changed?.Invoke(colour);
    }

    private void ShowColour()
    {
        filling = true;
        sample.Background = new SolidColorBrush(0xFF000000 | Colour);
        if (ColourOf(digits.Text) != Colour)
            digits.Text = Colour.ToString("X6", CultureInfo.InvariantCulture);
        filling = false;
    }

    private static uint? ColourOf(string? text) => text?.Trim().TrimStart('#') is { Length: 6 } six
        && uint.TryParse(six, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint colour) ? colour : null;

    private static (int? Hue, int? Saturation, int? Lightness) PartsOf(uint colour)
    {
        var parts = Color.FromUInt32(0xFF000000 | colour).ToHsl();
        return ((int)Math.Round(parts.H) % 360, (int)Math.Round(parts.S * 100), (int)Math.Round(parts.L * 100));
    }

    private static NumberRow Number(string name, int most) =>
        new(name, new(name + "Box", 50) { Minimum = 0, Maximum = most }, withSlider: true) { NameWidth = NameWidth };
}
