using OpenDMap.Editing;

namespace OpenDMap.Tests;

/// <summary>Mouse points on a map of 20 x 16 cells.</summary>
public abstract class ToolTestBase
{
    protected static MapEditor Editor(int version = 1006) => new(MapState.From(TinyClient.Map(version)));

    /// <summary>The middle of a cell, and so many pixels beside it.</summary>
    protected static ToolPoint At(int x, int y, double right = 0, double down = 0, bool rightButton = false, bool shift = false,
        bool ctrl = false, bool alt = false)
    {
        var (middleX, middleY) = new MapGeometry(20, 16).CellMiddle(x, y);
        return new(middleX + right, middleY + down, rightButton, shift, ctrl, alt);
    }

    protected static void Drag(Tool tool, params ToolPoint[] points)
    {
        tool.Down(points[0]);
        foreach (var point in points[1..])
            tool.Move(point);
        tool.Up(points[^1]);
    }

    /// <summary>Undoes everything and counts.</summary>
    protected static int Steps(MapEditor editor)
    {
        int steps = 0;
        for (; editor.UndoName is not null; steps++)
            editor.Undo();
        return steps;
    }
}
