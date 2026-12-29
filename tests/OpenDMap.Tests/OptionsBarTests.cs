using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>The rail with the tools and the bar with the options of the one in hand.</summary>
public sealed class OptionsBarTests
{
    private static readonly string[] Parts = ["ViewOptions", "ThingOptions", "PlaceOptions", "PaintOptions", "CellOptions"];

    private static string Shown(WindowFixture b) => string.Join(" ", Parts.Where(p => b.Get<Control>(p).IsVisible));

    /// <summary>The names of the tools that are lit.</summary>
    private static string Lit(WindowFixture b) => string.Join(" ", b.Get<Border>("Rail").GetLogicalDescendants().OfType<ToggleButton>()
        .Where(t => t.IsChecked == true).Select(AutomationProperties.GetName));

    [Fact]
    public Task Each_tool_has_its_own_bar() => WindowFixture.On("plain", (b, _) =>
    {
        (Key Key, string Name, string Bar)[] tools = [(Key.H, "Move view", "ViewOptions"), (Key.V, "Select", "ThingOptions"),
            (Key.P, "Place", ""), (Key.T, "Paint", "PaintOptions"), (Key.B, "Blocked cells", "CellOptions"),
            (Key.E, "Heights", "CellOptions"), (Key.G, "Ground types", "CellOptions"), (Key.X, "Place an exit", "PlaceOptions")];
        var icons = new HashSet<object?>();
        var starts = new HashSet<double>();
        foreach (var (key, name, bar) in tools)
        {
            b.Key(key);
            b.Window.UpdateLayout();
            Assert.Equal((name, bar), (Lit(b), Shown(b)));
            Assert.True(icons.Add(b.Get<Icon>("ToolIcon").Data), name);
            if (bar.Length > 0)
                starts.Add(b.Get<Control>(bar).TranslatePoint(default, b.Window)!.Value.X);
            b.Picture("bar-" + key);
        }
        Assert.Single(starts);
        b.Key(Key.P);
        Assert.Equal(("Place", ""), (Lit(b), Shown(b)));
        Assert.Equal("Pick something in the library", b.Said);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Without_a_map_the_bar_is_empty() => Headless.Run(() =>
    {
        using var b = new WindowFixture(null);
        Assert.Equal(("", ""), (Lit(b), Shown(b)));
        Assert.Null(b.Get<Icon>("ToolIcon").Data);
        foreach (string button in (string[])["UndoButton", "RedoButton"])
        {
            Assert.False(b.Get<Button>(button).IsEnabled);
            Assert.Equal("No map open", ToolTip.GetTip(b.Get<Button>(button)));
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_bar_shows_what_is_placed_and_how_much_is_selected() => WindowFixture.On("plain", async (b, _) =>
    {
        var tree = b.State.Objects[0].Thing;
        b.Window.ToolChoice.Place(tree);
        var place = b.Get<PlaceStrip>("PlaceOptions");
        await Until(() => place.GetVisualDescendants().OfType<Image>().Any(i => i.Source is not null), "the small picture");
        Assert.Equal(("Place", "PlaceOptions"), (Lit(b), Shown(b)));
        Assert.Contains("Tree", place.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        b.Picture("bar-thing");

        b.Key(Key.V);
        Assert.Equal("0 selected", b.Get<TextBlock>("SelectedText").Text);
        double all = b.Get<Control>("AllButton").TranslatePoint(default, b.Window)!.Value.X;
        b.Press("AllButton");
        b.Window.UpdateLayout();
        Assert.Equal($"{b.Editor.Selection.Count} selected", b.Get<TextBlock>("SelectedText").Text);
        Assert.Equal(all, b.Get<Control>("AllButton").TranslatePoint(default, b.Window)!.Value.X);

        b.Key(Key.H);
        b.Press("MoveWhole");
        Assert.NotEqual(1, b.View.Zoom);
        b.Press("MoveTrueSize");
        Assert.Equal(1, b.View.Zoom);
    });
}
