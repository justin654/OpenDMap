using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using OpenDMap.Editing;

namespace OpenDMap.App;

/// <summary>
/// The line at the bottom: what the tool does or a message in its place, the cell under the mouse, the size of the map, the zoom, and
/// whether the map is saved.
/// </summary>
internal sealed class StatusLine
{
    private readonly MainWindow window;
    private readonly MapView view;
    private readonly DispatcherTimer passing = new() { Interval = TimeSpan.FromSeconds(6) };

    public StatusLine(MainWindow window)
    {
        this.window = window;
        view = window.View;
        passing.Tick += (_, _) => Hint(null);
        view.Pointed += ShowCell;
        view.ViewChanged += ShowZoom;
        window.SizeButton.Click += (_, _) => window.Workspaces.Reveal(PanelKind.Properties, open: true);
        window.GoBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || view.Map is not { } map)
                return;
            e.Handled = true;
            GoToCell(map);
        };
    }

    /// <summary>What the mouse does with the tool.</summary>
    public string Tool
    {
        set
        {
            window.ToolText.Text = value;
            ToolTip.SetTip(window.ToolText, value); // it may not fit
        }
    }

    /// <summary>A few words in place of the tool's, for a moment or until the next ones. Null brings the tool's back.</summary>
    public void Hint(string? text, bool stay = false)
    {
        passing.Stop();
        if (text is not null && !stay)
            passing.Start();
        window.HintText.Text = text;
        ToolTip.SetTip(window.HintText, text);
        window.HintText.IsVisible = text is not null;
        window.ToolText.IsVisible = text is null;
    }

    /// <summary>Takes a passing message away early: after an edit it is out of date.</summary>
    public void EndHint()
    {
        if (passing.IsEnabled)
            Hint(null);
    }

    private void ShowZoom() =>
        window.ZoomText.Text = view.Map is null ? "" : ZoomRow.TextOf(view.Zoom);

    public void ShowMap()
    {
        var map = window.Open;
        window.SizeButton.IsVisible = map is not null;
        window.SizeButton.Content = map is null ? null : $"{map.State.Cells.Width} × {map.State.Cells.Height}";
        window.SavedText.Text = map is null ? "" : map.Editor.Unsaved ? "Not saved" : "Saved";
    }

    public void ShowCell()
    {
        window.CellText.Text = view.Map is { } map && view.Mouse is var (x, y)
            && map.State.Places.CellAt(x, y) is var at && map.State.Places.Contains(at.X, at.Y) ? About(map, at.X, at.Y) : "";
    }

    private static string About(OpenMap map, int x, int y)
    {
        var (seen, fromScene) = SceneGrid.Seen(map.State.Cells, map.Scene.SceneCells, x, y);
        var own = map.State.Cells[x, y];
        // filled up with spaces as wide as a figure, so that what follows stays in its place
        int digits = $"{Math.Max(map.State.Cells.Width, map.State.Cells.Height) - 1}".Length;
        string cell = $"{x}, {y}".PadRight(2 * digits + 2, '\u2007');
        // a cell tool changes the map's own values, and here nothing else shows that
        string span = SpanOf(map);
        return (fromScene && map.Tools.Kind >= ToolKind.Blocked
            ? $"{cell}    map: {Values(own.Blocked, own.Height, own.GroundType, ", ")}"
                + $"    building: {Values(seen.Blocked, seen.Height, seen.GroundType, ", ")}"
            : $"{cell}    {Values(seen.Blocked, seen.Height, seen.GroundType, "    ")}{(fromScene ? "    building" : "")}") + span;

        // the word last, for it is the one that changes its length all the time
        static string Values(int blocked, int height, int type, string between) =>
            $"height {height}{between}type {type}{between}"
            + $"{((blocked & Formats.MapCell.BlockedBit) != 0 ? "blocked" : "free")}"
            + $"{((blocked & Formats.MapCell.SurfaceBit) != 0 ? ", flag" : "")}";
    }

    private static string SpanOf(OpenMap map)
    {
        var preview = map.Tools.Preview;
        if (map.Tools.Active && preview.Area is { } area && (area.Right > area.Left || area.Bottom > area.Top))
            return $"    {area.Right - area.Left + 1} × {area.Bottom - area.Top + 1} cells";
        if (preview.Cells is [var first, .., var last] && first != last)
            return $"    {Distance(first, last)} cells";
        if (preview.Brush is { From: var (fromX, fromY) } brush && map.Ground is { } ground)
        {
            var places = map.State.Places;
            var from = places.CellAt(ground.Place.Left + fromX, ground.Place.Top + fromY);
            var to = places.CellAt(ground.Place.Left + brush.X, ground.Place.Top + brush.Y);
            if (from != to)
                return $"    {Distance(from, to)} cells";
        }
        return "";

        static int Distance((int X, int Y) a, (int X, int Y) b) =>
            (int)Math.Round(Math.Sqrt(((long)a.X - b.X) * (a.X - b.X) + ((long)a.Y - b.Y) * (a.Y - b.Y)));
    }

    private void GoToCell(OpenMap map)
    {
        string[] parts = (window.GoBox.Text ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !int.TryParse(parts[0], out int x) || !int.TryParse(parts[1], out int y)
            || !map.State.Places.Contains(x, y))
        {
            Hint($"0, 0 to {map.State.Cells.Width - 1}, {map.State.Cells.Height - 1}");
            return;
        }
        view.LookAtCell(x, y);
        window.GoBox.Text = ""; // the next cell is typed anew
        view.Focus();
    }
}
