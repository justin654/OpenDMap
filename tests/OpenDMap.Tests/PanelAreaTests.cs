using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.App;
using static OpenDMap.App.PanelKind;

namespace OpenDMap.Tests;

/// <summary>How the panels share the room.</summary>
public sealed class PanelAreaTests
{
    private const double Head = 28;

    [Theory]
    [InlineData(300, new[] { 1.0, 1, 1 }, new[] { 0.0, 0, 0 }, new[] { 100.0, 100, 100 })]
    [InlineData(300, new[] { 1.0, 1, 1 }, new[] { 200.0, 0, 0 }, new[] { 200.0, 50, 50 })]
    [InlineData(300, new[] { 4.0, 1, 1 }, new[] { 0.0, 60, 40 }, new[] { 192.0, 60, 48 })]
    [InlineData(300, new[] { 1.0, 5 }, new[] { 100.0, 100 }, new[] { 100.0, 200 })]
    [InlineData(100, new[] { 1.0, 5 }, new[] { 100.0, 100 }, new[] { 100.0, 100 })] // more than there is
    public void Nobody_gets_less_than_the_least(double room, double[] weights, double[] least, double[] expected) =>
        Assert.Equal(expected, PanelStack.Share(room, [.. weights.Zip(least)]).Select(got => Math.Round(got, 6)));

    private static PanelArea Area(double properties)
    {
        DockedPanel Panel(PanelKind kind, double height, bool fits, double least) => new()
        {
            Kind = kind, Title = $"{kind}", Fits = fits, Least = least,
            Content = new ScrollViewer { Content = new Border { Height = height } },
        };
        var small = new DockedPanel
        {
            Kind = PanelKind.SmallMap, Title = "Small map", Fits = true, OwnHeight = true, Least = 130,
            Content = new Border { Height = 167 },
        };
        var area = new PanelArea { Middle = new Border() };
        area.Panels.AddRange([small, Panel(Properties, properties, true, 166), Panel(Layers, 264, true, 120),
            Panel(History, 1000, false, 48),
            Panel(Textures, 1000, false, 110), Panel(Library, 1000, false, 110), Panel(Maps, 1000, false, 110)]);
        return area;
    }

    private static Task In(double width, double height, double properties, Action<Window, PanelArea> test) => Headless.Run(() =>
    {
        var area = Area(properties);
        var window = new Window { Width = width, Height = height, Content = area };
        area.Layout = UsualPanels.For(Workspace.Objects, height + 96);
        window.Show();
        window.UpdateLayout();
        test(window, area);
        window.Close();
        return Task.CompletedTask;
    });

    private static PanelGroupView[] Groups(PanelArea area) => [.. area.GetVisualDescendants().OfType<PanelGroupView>()];
    private static double[] Heights(PanelArea area) => 
        [.. Groups(area).Where(g => g.Place.Side == PanelSide.Right).Select(g => g.Bounds.Height)];

    /// <summary>The panels have what the bars of a window leave.</summary>
    [Theory]
    [InlineData(1876, 904, 166, new[] { 195.0, 194, 292, 223 }, 1568, 652)]
    [InlineData(1356, 764, 166, new[] { 195.0, 194, 292, 83 }, 1048, 512)] // all layers without scrolling
    [InlineData(1356, 777, 264, new[] { 158.0, 272, 272, 76 }, 1048, 525)] // the small map gives way first
    [InlineData(1322, 592, 166, new[] { 28.0, 194, 370 }, 1014, 456)]
    [InlineData(1049, 438, 166, new[] { 28.0, 194, 216 }, 741, 302)]
    [InlineData(876, 424, 600, new[] { 28.0, 248, 148 }, 568, 288)]
    public Task Heights_in_windows_of_every_size(double width, double height, double properties, double[] expected, double mapWidth,
        double mapHeight) => In(width, height, properties, (_, area) =>
    {
        Assert.Equal(expected, Heights(area));
        Assert.Equal(new(mapWidth, mapHeight), area.Middle!.Bounds.Size);
    });

    [Fact]
    public Task A_row_scrolls_if_not_even_the_least_fits() => In(1000, 350, 600, (window, area) =>
    {
        area.Layout = area.Layout.SetOpen(area.Layout.Find(PanelKind.SmallMap), true);
        window.UpdateLayout();
        Assert.Equal([158, 194, 148], Heights(area));
        var row = area.GetVisualDescendants().OfType<PanelRowView>().First(r => r.Side == PanelSide.Right);
        Assert.Equal((500, 350), (((ScrollViewer)row.Child!).Extent.Height, row.Bounds.Height));
    });

    [Fact]
    public Task A_panel_grows_with_its_content() => In(1000, 900, 20, (_, area) =>
    {
        Assert.Equal([195, 48, 292, 365], Heights(area));
        var scroll = (ScrollViewer)area.Panels[1].Content!;
        ((Border)scroll.Content!).Height = 200;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([195, 228, 292, 185], Heights(area));
        ((Border)scroll.Content!).Height = 2000;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([158, 518, 148, 76], Heights(area));
        Assert.Equal((2000, 490), (scroll.Extent.Height, scroll.Viewport.Height));
    });

    [Fact]
    public Task Groups_at_the_bottom_stand_side_by_side() => In(1000, 600, 100, (window, area) =>
    {
        ImmutableArray<PanelGroup> groups = [new([Textures], Textures, true, 600), new([Library, Maps], Library, true, 100)];
        area.Layout = area.Layout with { Bottom = [new(groups, 200)] };
        window.UpdateLayout();
        var below = Groups(area).Where(g => g.Place.Side == PanelSide.Bottom).Select(g => g.Bounds).ToArray();
        Assert.Equal([new(0, 0, 552, 200), new(552, 0, 140, 200)], below);
    });

    [Fact]
    public Task Tools_go_below_the_tabs_if_there_is_no_room() => In(1000, 800, 100, (window, area) =>
    {
        var tools = new Border { Width = 150, Height = 24 };
        var layers = area.Panels.Single(p => p.Kind == Layers);
        layers.Tools = tools;
        area.Layout = area.Layout.SetOpen(area.Layout.Find(Layers), true);
        double Top()
        {
            window.UpdateLayout();
            var group = Groups(area).Single(g => g.Front == layers);
            return tools.TranslatePoint(default, group) is { } at && tools.IsAttachedToVisualTree() ? at.Y : -1;
        }
        Assert.InRange(Top(), 0, Head);
        tools.Width = 290;
        Assert.InRange(Top(), Head, 2 * Head);
        area.Layout = area.Layout.SetOpen(area.Layout.Find(Layers), false);
        Assert.Equal(-1, Top());
        layers.ToolsStay = true;
        area.Layout = area.Layout.SetOpen(area.Layout.Find(Layers), false);
        Assert.InRange(Top(), Head, 2 * Head);
    });
}
