namespace OpenDMap.App;

/// <summary>How large the panels and the map between them can be, in units of the window.</summary>
internal static class PanelLimits
{
    public const double LeastSide = 220, MostSide = 600, LeastBottom = 136, LeastMapWidth = 300, LeastMapHeight = 200;
    /// <summary>For each of several groups at the bottom, and for the sides in a window that is too small.</summary>
    public const double LeastBeside = 140;
    /// <summary>More than any window has.</summary>
    public const double Screen = 10_000;
}
