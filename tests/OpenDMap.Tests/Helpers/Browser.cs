using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.App;

namespace OpenDMap.Tests;

/// <summary>What a panel with pictures shows, and a hand for it.</summary>
internal static class Browser
{
    public static TileGrid Grid(Visual panel) => panel.GetVisualDescendants().OfType<TileGrid>().Single();

    public static Tile[] Tiles(Visual panel) =>
        [.. Grid(panel).GetVisualDescendants().OfType<Tile>().Where(t => t.IsEffectivelyVisible).OrderBy(t => t.Number)];
    public static string[] Names(Visual panel) => [.. Tiles(panel).Select(t => t.Look!.Name)];
    public static string[] Heads(Visual panel) => [.. Grid(panel).GetVisualDescendants().OfType<TextBlock>()
        .Where(t => t.IsEffectivelyVisible && t.Parent is TileSheet).Select(t => t.Text!)];
    /// <summary>Those with the orange frame.</summary>
    public static string[] Chosen(Visual panel) =>
        [.. Tiles(panel).Where(t => t.Classes.Contains("chosen")).Select(t => t.Look!.Name).Distinct()];

    public static ListBox Groups(Visual panel) => panel.GetVisualDescendants().OfType<ListBox>().Single(l => l.Classes.Contains("groups"));
    public static (string Name, int? Count)[] Counts(Visual panel) =>
        [.. Groups(panel).Items.Cast<TileGroup>().Select(g => (g.Name, g.Count))];

    /// <summary>A click on a group beside the pictures.</summary>
    public static void Choose(Window window, Visual panel, string group)
    {
        window.UpdateLayout();
        var list = Groups(panel);
        var item = list.Items.Cast<TileGroup>().Single(g => g.Name == group);
        list.ScrollIntoView(item);
        window.UpdateLayout();
        Hand.Click(window, list.ContainerFromItem(item)!);
        window.UpdateLayout();
    }

    /// <summary>Scrolls down until the picture with this name can be seen.</summary>
    public static Tile Find(Window window, Visual panel, string name)
    {
        window.UpdateLayout();
        var grid = Grid(panel);
        for (double y = 0; ; y += grid.Viewport.Height / 2)
        {
            grid.Offset = new(0, y);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            if (Tiles(panel).FirstOrDefault(t => t.Look!.Name == name) is { } tile)
                return tile;
            if (y > grid.Extent.Height)
                throw new InvalidOperationException($"There is no picture {name}");
        }
    }
}
