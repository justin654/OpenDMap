using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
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
    public Task Each_exit_gets_a_number_of_its_own() => WindowFixture.On("plain", (b, _) =>
    {
        int before = b.State.Exits.Length;
        var number = b.Get<NumericUpDown>("ExitNumber");
        int first = Enumerable.Range(0, 99).Except(b.State.Exits.Select(e => ((Exit)e.Thing).Number)).First();
        b.Key(Key.X);
        Assert.True(number.IsEffectivelyVisible);
        Assert.Equal(first, number.Value);
        b.Click(b.At(6, 13));
        b.Click(b.At(8, 13));
        Hand.Type(b.Window, number.GetVisualDescendants().OfType<TextBox>().Single(), "40");
        b.Key(Key.Enter);
        Assert.True(b.View.IsFocused);
        b.Click(b.At(10, 13));
        Assert.Equal(41, number.Value);
        b.Click(b.At(12, 13));
        int[] numbers = [.. b.State.Exits.Skip(before).Select(e => ((Exit)e.Thing).Number)];
        Assert.Equal([first, 40, 41], [numbers[0], .. numbers[2..]]);
        Assert.Equal(b.State.Exits.Length, b.State.Exits.Select(e => ((Exit)e.Thing).Number).Distinct().Count());
        b.Window.ToolChoice.Place(b.State.Objects[0].Thing);
        Assert.False(number.IsEffectivelyVisible);
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_ground_type_has_its_colour() => WindowFixture.On("plain", (b, _) =>
    {
        var colour = b.Get<Border>("TypeColour");
        b.Key(Key.H);
        b.Press("HeightsButton");
        Assert.False(colour.IsEffectivelyVisible);
        b.Press("GroundTypesButton");
        Assert.True(colour.IsEffectivelyVisible);
        var before = colour.Background;
        b.Get<NumericUpDown>("ValueBox").Value = 5;
        Assert.NotEqual(before, colour.Background);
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

        await Until(() => b.Get<LibraryPanel>("Things").Library is not null, "the library");
        b.Window.Workspaces.Reveal(PanelKind.Library, open: true);
        b.Editor.Selection = [b.Thing(5, 5).Id];
        b.Window.UpdateLayout();
        Assert.Equal(["Tree"], Browser.Chosen(b.Get<LibraryPanel>("Things"))); // one sees which it is
        b.Editor.Selection = [];
        Assert.Empty(Browser.Chosen(b.Get<LibraryPanel>("Things")));

        b.Key(Key.H);
        b.Press("MoveWhole");
        Assert.NotEqual(1, b.View.Zoom);
        b.Press("MoveTrueSize");
        Assert.Equal(1, b.View.Zoom);
    });
}
