using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using OpenDMap.Editing;

namespace OpenDMap.App;

/// <summary>The line at the bottom: what the tool does or a message in its place, the cell under the mouse, and the zoom.</summary>
internal sealed class StatusLine
{
    private readonly MapView view;
    private readonly TextBox goBox;
    private readonly TextBlock tool, hint, cell, zoom;
    private readonly DispatcherTimer passing = new() { Interval = TimeSpan.FromSeconds(6) };

    public StatusLine(MapView view, TextBox goBox, TextBlock tool, TextBlock hint, TextBlock cell, TextBlock zoom)
    {
        (this.view, this.goBox, this.tool, this.hint, this.cell, this.zoom) = (view, goBox, tool, hint, cell, zoom);
        passing.Tick += (_, _) => Hint(null);
        view.Pointed += ShowCell;
        view.ViewChanged += ShowZoom;
        goBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || view.Map is not { } map)
                return;
            e.Handled = true;
            GoToCell(map);
        };
    }

    /// <summary>What the mouse does with the tool.</summary>
    public string Tool { set => tool.Text = value; }

    /// <summary>A few words in place of the tool's, for a moment or until the next ones. Null brings the tool's back.</summary>
    public void Hint(string? text, bool stay = false)
    {
        passing.Stop();
        if (text is not null && !stay)
            passing.Start();
        hint.Text = text;
        ToolTip.SetTip(hint, text); // it may not fit
        hint.IsVisible = text is not null;
        tool.IsVisible = text is null;
    }

    /// <summary>Takes a passing message away early: after an edit it is out of date.</summary>
    public void EndHint()
    {
        if (passing.IsEnabled)
            Hint(null);
    }

    public void ShowZoom()
    {
        double percent = view.Zoom * 100;
        zoom.Text = view.Map is null ? "" : percent >= 10 ? $"{percent:0}%" : $"{percent:0.0}%";
    }

    public void ShowCell()
    {
        cell.Text = view.Map is { } map && view.Mouse is var (x, y)
            && map.State.Places.CellAt(x, y) is var at && map.State.Places.Contains(at.X, at.Y) ? About(map, at.X, at.Y) : "";
    }

    private static string About(OpenMap map, int x, int y)
    {
        var (seen, fromScene) = SceneGrid.Seen(map.State.Cells, map.Scene.SceneCells, x, y);
        var own = map.State.Cells[x, y];
        // a cell tool changes the map's own values, and here nothing else shows that
        return fromScene && map.Tools.Kind >= ToolKind.Blocked
            ? $"{x}, {y}    map: {Values(own.Blocked, own.Height, own.GroundType, ", ")}"
                + $"    building: {Values(seen.Blocked, seen.Height, seen.GroundType, ", ")}"
            : $"{x}, {y}    {Values(seen.Blocked, seen.Height, seen.GroundType, "    ")}{(fromScene ? "    building" : "")}";

        static string Values(int blocked, int height, int type, string between) =>
            $"{(blocked != 0 ? "blocked" : "free")}{between}height {height}{between}type {type}";
    }

    private void GoToCell(OpenMap map)
    {
        string[] parts = (goBox.Text ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !int.TryParse(parts[0], out int x) || !int.TryParse(parts[1], out int y)
            || !map.State.Places.Contains(x, y))
        {
            Hint($"0, 0 to {map.State.Cells.Width - 1}, {map.State.Cells.Height - 1}");
            return;
        }
        view.LookAtCell(x, y);
        goBox.Text = ""; // the next cell is typed anew
        view.Focus();
    }
}
