using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace OpenDMap.App;

/// <summary>The colours of the window and the dialogs.</summary>
internal static class Colours
{
    /// <summary>Between two areas.</summary>
    public static readonly IImmutableSolidColorBrush Line = Of(0x141414);
    /// <summary>The place of the map while none is open.</summary>
    public static readonly IImmutableSolidColorBrush Canvas = Of(0x1B1B1B);
    /// <summary>What lies deeper: fields, lists, small pictures, the status line.</summary>
    public static readonly IImmutableSolidColorBrush Well = Of(0x1F1F1F);
    public static readonly IImmutableSolidColorBrush Panel = Of(0x262626);
    /// <summary>What lies higher: options, open menus, tips.</summary>
    public static readonly IImmutableSolidColorBrush Raised = Of(0x2E2E2E);

    public static readonly IImmutableSolidColorBrush Hover = Of(0x333333);
    public static readonly IImmutableSolidColorBrush Button = Of(0x383838);
    public static readonly IImmutableSolidColorBrush ButtonHover = Of(0x434343);
    /// <summary>The chosen tool or row.</summary>
    public static readonly IImmutableSolidColorBrush Chosen = Of(0x505050);
    /// <summary>Around buttons, fields, open menus and things that belong together.</summary>
    public static readonly IImmutableSolidColorBrush Edge = Of(0x4A4A4A);
    /// <summary>The line of a slider, the thumb of a scroll bar.</summary>
    public static readonly IImmutableSolidColorBrush Track = Of(0x5A5A5A);
    /// <summary>Around an empty check box.</summary>
    public static readonly IImmutableSolidColorBrush Mark = Of(0x7C7C7C);
    public static readonly IImmutableSolidColorBrush Thumb = Of(0xD0D0D0);

    public static readonly IImmutableSolidColorBrush TextOff = Of(0x757575);
    /// <summary>Labels and counts. Too dark for text on buttons and on what is chosen.</summary>
    public static readonly IImmutableSolidColorBrush TextDim = Of(0x9E9E9E);
    /// <summary>Tabs and icons at rest.</summary>
    public static readonly IImmutableSolidColorBrush TextSoft = Of(0xB5B5B5);
    public static readonly IImmutableSolidColorBrush Text = Of(0xDCDCDC);
    public static readonly IImmutableSolidColorBrush White = Of(0xFFFFFF);
    public static readonly IImmutableSolidColorBrush Error = Of(0xEE8A80);

    public static readonly IImmutableSolidColorBrush Accent = Of(0xD9973B);
    public static readonly IImmutableSolidColorBrush AccentHover = Of(0xE5A74F);
    public static readonly IImmutableSolidColorBrush AccentPressed = Of(0xC48630);
    public static readonly IImmutableSolidColorBrush OnAccent = Of(0x1A1206);
    /// <summary>Over the place where a panel will land.</summary>
    public static readonly IImmutableSolidColorBrush Landing = new ImmutableSolidColorBrush(Accent.Color, 0.25);
    /// <summary>Around the control that has the keyboard.</summary>
    public static readonly IImmutableSolidColorBrush Focus = Of(0xE6E6E6);

    private static ImmutableSolidColorBrush Of(uint colour) => new(0xFF000000 | colour);
}
