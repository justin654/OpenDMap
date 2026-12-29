using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace OpenDMap.App;

/// <summary>The colours of the window and the dialogs.</summary>
internal static class Colours
{
    public static readonly IBrush Accent = new ImmutableSolidColorBrush(0xFFD9973B);
    public static readonly IBrush Panel = new ImmutableSolidColorBrush(0xFF1D2126);
    public static readonly IBrush List = new ImmutableSolidColorBrush(0xFF16191D);
    public static readonly IBrush Bottom = new ImmutableSolidColorBrush(0xFF101215);
    /// <summary>Behind small pictures.</summary>
    public static readonly IBrush Picture = new ImmutableSolidColorBrush(0xFF2A3037);
    /// <summary>Around things that belong together.</summary>
    public static readonly IBrush Group = new ImmutableSolidColorBrush(0xFF59636E);
    public static readonly IBrush Line = new ImmutableSolidColorBrush(0xFF3A4149);
}
