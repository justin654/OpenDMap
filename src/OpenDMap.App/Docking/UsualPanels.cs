namespace OpenDMap.App;

internal enum Workspace { Paint, Objects, Cells }

/// <summary>The layout a workspace begins with.</summary>
internal static class UsualPanels
{
    public const double SideWidth = 308, BottomHeight = 252;
    /// <summary>In a window that is lower inside than this, not everything fits below each other.</summary>
    private const double Full = 780, LowBottomHeight = 150;

    /// <param name="height">Of the inside of the window.</param>
    public static PanelLayout For(Workspace workspace, double height)
    {
        bool full = height >= Full, objects = workspace == Workspace.Objects;
        var front = objects ? PanelKind.Library : PanelKind.Textures;
        return new([],
            [new([Alone(PanelKind.SmallMap, full), Alone(PanelKind.Properties, objects), Alone(PanelKind.Layers, true)], SideWidth)],
            [new([new([PanelKind.Textures, PanelKind.Library, PanelKind.Maps], front, workspace != Workspace.Cells)],
                full ? BottomHeight : LowBottomHeight)],
            []);

        static PanelGroup Alone(PanelKind kind, bool open) => new([kind], kind, open);
    }
}
