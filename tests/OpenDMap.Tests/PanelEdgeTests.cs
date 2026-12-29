using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.App;
using static OpenDMap.Tests.PanelHand;

namespace OpenDMap.Tests;

/// <summary>The edges between the panels and the map, dragged slowly, given up, and in windows that are too small.</summary>
public sealed class PanelEdgeTests
{
    private static Point SideEdge(WindowFixture b) => new(Map(b).Right, 300);
    private static Point BottomEdge(WindowFixture b) => new(300, Map(b).Bottom);

    [Theory, InlineData(true, 1, 1400), InlineData(true, 1, 1401), InlineData(true, 3, 1400), InlineData(false, 1, 860),
        InlineData(false, 1, 861), InlineData(false, 3, 860)]
    public Task The_map_stays_while_an_edge_moves_in_small_steps(bool side, int step, int size) => WindowFixture.On("plain", (b, _) =>
    {
        b.Size(side ? size : 1400, side ? 860 : size);
        b.View.CenterOn(b.View.Middle.X, b.View.Middle.Y);
        var (from, cell) = (side ? SideEdge(b) : BottomEdge(b), b.At(10, 10));
        var by = side ? new Point(-step, 0) : new Point(0, -step);
        b.Down(from);
        for (int i = 1; i <= 30; i++)
        {
            b.Window.MouseMove(from + by * i, RawInputModifiers.LeftMouseButton);
            b.Window.UpdateLayout();
            Assert.Equal(default, b.At(10, 10) - cell);
        }
        b.Up(from + by * 30);
        Assert.Equal(from + by * 30, side ? SideEdge(b) : BottomEdge(b));
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_view_comes_back_from_the_border_of_the_map() => WindowFixture.On("plain", (b, _) =>
    {
        b.View.CenterOn(b.State.Places.PixelWidth, b.State.Places.PixelHeight);
        var middle = b.View.Middle;
        for (int i = 0; i < 3; i++)
        {
            Fold(b, PanelKind.Library);
            Fold(b, PanelKind.Library);
            Assert.Equal(middle, b.View.Middle);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Esc_takes_an_edge_back() => Headless.Run(async () =>
    {
        using var client = new TinyClient(TinyKind.Json);
        using var folder = new TestFolder();
        using var b = new WindowFixture(client.Folder, folder.Path);
        await b.Open("plain");
        b.Editor.Selection = [b.State.Objects[0].Id];
        Dispatcher.UIThread.RunJobs(); // its fields push Layers down
        var between = Tab(b, PanelKind.Layers).TranslatePoint(new(60, 0), b.Window)!.Value;
        foreach (var (from, by) in ((Point, Point)[])[(SideEdge(b), new(-100, 0)), (BottomEdge(b), new(0, -80)), (between, new(0, 40))])
        {
            var (map, properties) = (Map(b), Place(b, Group(b, PanelKind.Properties)));
            Hold(b, from, from + by);
            b.Window.UpdateLayout();
            Assert.NotEqual((map, properties), (Map(b), Place(b, Group(b, PanelKind.Properties))));
            b.Key(Key.Escape);
            b.Window.MouseMove(from + by * 2, RawInputModifiers.LeftMouseButton);
            b.Up(from + by * 2);
            b.Window.UpdateLayout();
            Assert.Equal((map, properties), (Map(b), Place(b, Group(b, PanelKind.Properties))));
            Assert.Single(b.Editor.Selection);
        }
        await b.Close();
        Assert.Empty(PanelFile.Load(folder.In("panels.json")).Kept);
    });

    [Fact]
    public Task An_edge_in_a_small_window_leaves_the_other_side_as_it_was_chosen() => WindowFixture.On("plain", (b, _) =>
    {
        b.Size(1920, 860);
        b.WideSides();
        double Left() => Group(b, PanelKind.Layers).FindAncestorOfType<PanelRowView>()!.Bounds.Width;
        double Right() => Group(b, PanelKind.SmallMap).FindAncestorOfType<PanelRowView>()!.Bounds.Width;
        b.Size(1000, 860);
        Assert.Equal((328, 328), (Left(), Right()));
        var from = new Point(Map(b).Left, 300);
        b.Drag(from, from - new Point(58, 0));
        b.Window.UpdateLayout();
        Assert.Equal((270, 328, 358), (Left(), Right(), Map(b).Width)); // the map gets what the left side gives
        Fold(b, PanelKind.Library);
        Assert.Equal((270, 328), (Left(), Right()));
        b.Size(1920, 860);
        Assert.Equal((270, 600), (Left(), Right()));
        return Task.CompletedTask;
    });
}
