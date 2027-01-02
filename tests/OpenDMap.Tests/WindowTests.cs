using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using OpenDMap.App;
using OpenDMap.Editing;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>The window with a real mouse and real keys, on made-up clients.</summary>
public sealed class WindowTests
{
    [Fact]
    public Task A_map_opens_to_look_at_only() => WindowFixture.On("plain", async (b, _) =>
    {
        await b.Settled();
        b.Picture("tiny-open");
        var before = b.State;
        var middle = b.View.Middle;
        b.Drag(b.At(5, 5, TinyClient.TreeMiddle), b.At(9, 5, TinyClient.TreeMiddle));
        Assert.NotEqual(middle, b.View.Middle);
        Assert.Same(before, b.State);
        Assert.Empty(b.Editor.Selection);
        Assert.Equal("plain - OpenDMap", b.Window.Title);
    });

    [Fact]
    public Task Another_map_asks_for_unsaved_work_first() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Block(1);
        var map = b.Map;
        b.Answers.Choice = 2; // cancel
        b.PickMap("cave");
        await b.Ready();
        Assert.Same(map, b.Map);
        Assert.Equal("plain", ((MapItem)b.Get<ListBox>("MapList").SelectedItem!).Name);
        Assert.Equal(["Save the changes to plain?"], b.Answers.Asked);

        b.Answers.Choice = 0; // save, but then no place is picked
        b.PickMap("cave");
        await b.Ready();
        Assert.Same(map, b.Map);
        b.Answers.SavePlace = Path.Combine(b.Folder, "mine");
        b.PickMap("cave");
        await Until(() => b.Map != map);
        await b.Ready();
        Assert.True(MapProject.Open(Path.Combine(b.Folder, "mine.odmap"), () => false).Editor.State.Cells[1, 1].IsBlocked);

        b.Block(1);
        b.Answers.Choice = 1; // don't save
        await b.Open("plain");
        Assert.False(b.State.Cells[1, 1].IsBlocked);
        Assert.False(b.Editor.Unsaved);
    });

    [Fact]
    public Task The_last_map_picked_wins() => WindowFixture.On("plain", async (b, _) =>
    {
        var list = b.Get<ListBox>("MapList");
        var before = b.Map;
        foreach (string name in (string[])["cave", "old", "cave", "old"])
            list.SelectedItem = list.Items.OfType<MapItem>().Single(m => m.Name == name);
        // painted while the other one was on its way: it asks after all
        b.Block(1);
        b.Answers.Choice = 1;
        await Until(() => b.Map != before);
        await b.Ready();
        Assert.Equal("old", b.Map.Project.Info.Name);
        Assert.Equal(["Save the changes to plain?"], b.Answers.Asked);
        await Task.Delay(100);
        Assert.Equal("old", b.Map.Project.Info.Name);
    });

    [Fact]
    public Task A_map_that_cannot_be_opened_leaves_the_present_one() => WindowFixture.On("plain", async (b, client) =>
    {
        client.Write("map/map/old.DMap", [1, 2, 3]);
        var before = b.Map;
        var list = b.Get<ListBox>("MapList");
        b.Answers.Choice = 0;
        list.SelectedItem = list.Items.OfType<MapItem>().Single(m => m.Name == "old");
        await b.Ready();
        Assert.Same(before, b.Map);
        Assert.StartsWith("old can't be opened", b.Answers.Asked.Single());
        Assert.Equal("plain", ((MapItem)b.Get<ListBox>("MapList").SelectedItem!).Name);
    });

    [Fact]
    public Task Another_client_asks_too() => WindowFixture.On("plain", async (b, _) =>
    {
        using var other = new TinyClient(TinyKind.Packed);
        b.Block(1);
        (b.Answers.Client, b.Answers.Choice) = (other.Folder, 2);
        await b.Menu("Open a client folder…");
        await b.Ready();
        Assert.True(b.State.Cells[1, 1].IsBlocked);
        b.Answers.Choice = 1;
        await b.Menu("Open a client folder…");
        await Until(() => b.View.Map is null);
        await b.Ready();
        var title = b.Get<TextBlock>("TitleText");
        Assert.Equal((Path.GetFileName(other.Folder), other.Folder), (title.Text, ToolTip.GetTip(title)));
        await b.Open("cave");
        Assert.Equal(1006, b.State.Version);
        Assert.Equal(2, b.State.Lying.Length);
        await b.Close(); // so that the folder can go
    });

    [Fact]
    public Task Projects_need_a_client() => Headless.Run(async () =>
    {
        using var b = new WindowFixture(null);
        await b.Ready();
        b.Picture("empty");
        b.Key(Key.O, Ctrl);
        Assert.Equal("No client folder open", b.Get<TextBlock>("HintText").Text);
        Assert.Empty(b.Answers.Asked);
        Assert.Equal("No map open", ToolTip.GetTip(b.Get<Button>("ExportButton")));
        b.Answers.Client = b.Folder; // not a client
        b.Press("OpenButton");
        await b.Ready();
        Assert.Equal("This folder can't be opened", b.Get<TextBlock>("MessageHead").Text);
    });

    /// <summary>What a button can do a key can do too, and the other way round; what can't be done says why.</summary>
    [Fact]
    public Task Everything_has_a_button_and_a_key() => WindowFixture.On("plain", (b, _) =>
    {
        var acts = b.Window.Acts;
        Assert.All(acts, a => Assert.NotEmpty(a.Keys));
        foreach (var kind in Enum.GetValues<ToolKind>())
        {
            b.Map.Tools.Choose(kind);
            var keys = acts.Where(a => a.WhyNot() != "").SelectMany(a => a.Keys).ToList();
            Assert.Equal(keys.Count, keys.Distinct().Count());
        }
        var known = acts.Select(a => a.Tip()).ToHashSet();
        // the bar speaks of an install, and Installs does the same; the swatch tells what is painted with, the size opens a panel,
        // and the foot of the water has some of its own
        string[] others = ["SizeButton", "BarButton", "BarClose", "Swatch", "CancelWork", "NewWater", "WaterColour", "WaterPicture",
            "WaterStochastic", "TakeWater", "TintBackground"];
        foreach (var button in b.Window.GetLogicalDescendants().OfType<Button>()
            .Where(x => x.Name is { } n && !n.StartsWith("PART_") && !others.Contains(n)))
        {
            string tip = ToolTip.GetTip(button) as string ?? "";
            Assert.True(known.Contains(tip) || !button.IsEnabled, $"{button.Name}: {tip}");
        }
        Assert.All(b.Window.GetLogicalDescendants().OfType<Button>().Where(x => x.GetLogicalDescendants().OfType<Icon>().Any()),
            x => Assert.NotEmpty(AutomationProperties.GetName(x) ?? ""));
        Assert.Equal("Blocked cells", AutomationProperties.GetName(b.Get<Control>("BlockedButton")));
        Assert.Equal("Blocked cells  B", ToolTip.GetTip(b.Get<Control>("BlockedButton")));
        Assert.Equal("Nothing to undo", ToolTip.GetTip(b.Get<Control>("UndoButton")));
        Assert.Equal("Whole map  Home", ToolTip.GetTip(b.Get<Control>("WholeButton")));
        b.Key(Key.Z, Ctrl);
        Assert.Equal("Nothing to undo", b.Get<TextBlock>("HintText").Text);
        b.Key(Key.B);
        b.Click(b.At(3, 12));
        Assert.Equal("Undo Block cells  Ctrl+Z", ToolTip.GetTip(b.Get<Control>("UndoButton")));
        b.Key(Key.G, Ctrl);
        Assert.True(b.Get<TextBox>("GoBox").IsFocused);
        b.Window.KeyTextInput("4, 5");
        b.Key(Key.Enter);
        Assert.Equal(b.State.Places.CellMiddle(4, 5), b.View.Middle);
        b.Key(Key.R, Shift);
        Assert.True(b.Get<CheckBox>("GridBox").IsChecked);
        b.Key(Key.Home);
        b.Key(Key.D0, Ctrl);
        Assert.Equal(1, b.View.Zoom);
        b.Key(Key.OemPlus);
        Assert.Equal(1.25, b.View.Zoom);
        return Task.CompletedTask;
    });

    [Theory, InlineData(1, 1), InlineData(1.25, 1), InlineData(1.5, 2), InlineData(2, 2)]
    public Task Lines_on_the_map_are_as_wide_as_the_screen_needs(double scale, int line) => WindowFixture.On("plain", (b, _) =>
    {
        b.Window.SetRenderScaling(scale);
        Assert.Equal(line, b.View.Window.Line);
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_window_remembers_how_it_was_left() => Headless.Run(async () =>
    {
        using var client = new TinyClient(TinyKind.Json);
        using var folder = new TestFolder();
        using (var b = new WindowFixture(client.Folder, folder.Path))
        {
            await b.Open("plain");
            b.Size(1100, 700);
            var edge = b.View.TranslatePoint(new(b.View.Bounds.Width, 100), b.Window)!.Value;
            b.Drag(edge, edge - new Point(60, 0));
            b.Get<CheckBox>("EffectsBox").IsChecked = true;
            b.Key(Key.E);
            b.Key(Key.D5);
            b.Get<NumericUpDown>("SizeBox").Value = 7;
            b.Type("ValueBox", "33");
            b.Key(Key.X);
            b.Click(b.At(3, 13));
            b.Answers.Choice = 1;
            await b.Close();
        }
        using (var b = new WindowFixture(null, folder.Path)) // it opens the same client by itself
        {
            await b.Open("plain");
            Assert.Equal((1100, 700), (b.Window.Width, b.Window.Height));
            Assert.Equal(368, b.Window.Area.Layout.Right.Single().Size);
            Assert.True(b.Get<CheckBox>("EffectsBox").IsChecked);
            Assert.False(b.Get<CheckBox>("HeightsBox").IsChecked); // only the tool had turned it on
            b.Key(Key.E);
            Assert.True(b.Get<ToggleButton>("RaiseButton").IsChecked);
            Assert.Equal((7m, 33m), (b.Get<NumericUpDown>("SizeBox").Value, b.Get<NumericUpDown>("ValueBox").Value));
            b.Picture("small-window");
        }
    });
}
