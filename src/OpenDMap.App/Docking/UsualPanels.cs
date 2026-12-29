namespace OpenDMap.App;

internal enum Workspace { Paint, Objects, Cells }

/// <summary>The layout a workspace begins with.</summary>
internal static class UsualPanels
{
    /// <summary>At the bottom there is room for one, two or three rows of pictures with the heads between them.</summary>
    public const double SideWidth = 308, LowBottomHeight = 136, BottomHeight = 252, TallBottomHeight = 376;
    /// <summary>In a window that is lower inside than this, not everything fits below each other.</summary>
    private const double Full = 780, Tall = 1200;

    /// <param name="height">Of the inside of the window.</param>
    public static PanelLayout For(Workspace workspace, double height)
    {
        bool full = height >= Full, objects = workspace == Workspace.Objects;
        var front = objects ? PanelKind.Library : PanelKind.Textures;
        PanelGroup[] layers = full ? [Alone(PanelKind.Layers, true), Alone(PanelKind.History, true)]
            : [new([PanelKind.Layers, PanelKind.History], PanelKind.Layers)];
        return new([],
            [new([Alone(PanelKind.SmallMap, full), Alone(PanelKind.Properties, objects), .. layers], SideWidth)],
            [new([new([PanelKind.Textures, PanelKind.Library, PanelKind.Maps], front, workspace != Workspace.Cells)],
                height >= Tall ? TallBottomHeight : full ? BottomHeight : LowBottomHeight)],
            []);

        static PanelGroup Alone(PanelKind kind, bool open) => new([kind], kind, open);
    }
}
