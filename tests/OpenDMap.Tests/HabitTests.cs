using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>What people do without thinking. Each of these went wrong once.</summary>
public sealed class HabitTests
{
    private static bool Within(WindowFixture b, string control, string around)
    {
        var (inner, outer) = (b.Get<Control>(control), b.Get<Control>(around));
        var at = inner.TranslatePoint(default, outer)!.Value;
        return inner.IsEffectivelyVisible && at.X >= -0.5 && at.X + inner.Bounds.Width <= outer.Bounds.Width + 0.5;
    }

    [Fact]
    public Task The_frame_is_out_of_the_way_while_cells_are_painted() => WindowFixture.On("plain", (b, _) =>
    {
        b.Key(Key.V);
        b.Click(b.At(5, 5, TinyClient.TreeMiddle));
        Assert.Single(b.Map.Frame.Selection);
        foreach (var tool in new[] { Key.B, Key.G })
        {
            b.Key(tool);
            Assert.Empty(b.Map.Frame.Selection);
        }
        b.Key(Key.V);
        Assert.Single(b.Map.Frame.Selection);
        return Task.CompletedTask;
    });

    [Theory, InlineData(Key.H), InlineData(Key.B)]
    public Task Keys_leave_a_selection_alone_that_the_tool_is_not_for(Key tool) => WindowFixture.On("plain", (b, _) =>
    {
        b.Key(Key.V);
        b.Click(b.At(5, 5, TinyClient.TreeMiddle));
        b.Key(tool);
        var (before, middle) = (b.State, b.View.Middle);
        b.Key(Key.Right);
        Assert.NotEqual(middle, b.View.Middle);
        b.Key(Key.Delete);
        b.Key(Key.X, Ctrl);
        b.Key(Key.D, Ctrl);
        Assert.Same(before, b.State);
        Assert.Equal("Choose Select first", b.Hint);
        b.Key(Key.V);
        b.Key(Key.Right);
        Assert.NotNull(b.Thing(6, 5));
        return Task.CompletedTask;
    });

    [Fact]
    public Task What_is_hidden_is_not_selected() => WindowFixture.On("plain", (b, _) =>
    {
        b.Key(Key.A, Ctrl);
        int all = b.Editor.Selection.Count;
        b.Get<CheckBox>("StandingBox").IsChecked = false;
        Assert.Equal(all - 3, b.Editor.Selection.Count);
        b.Get<CheckBox>("StandingBox").IsChecked = true;
        b.Editor.Selection = [b.Thing(5, 5).Id];
        b.Key(Key.Delete);
        b.Get<CheckBox>("StandingBox").IsChecked = false;
        b.Key(Key.Z, Ctrl);
        Assert.NotNull(b.Thing(5, 5));
        Assert.Empty(b.Editor.Selection);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_right_click_keeps_the_tool() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Click(b.At(5, 5, TinyClient.TreeMiddle), MouseButton.Right);
        await Until(() => b.Entries.Length == 5, "the menu");
        Assert.Equal(ToolKind.View, b.Map.Tools.Kind);
        Hand.Click(b.Window, b.Entries[3]);
        await Until(() => b.Editor.UndoName == "Delete", "the tree to go");
        Assert.Equal(ToolKind.View, b.Map.Tools.Kind);
        await Until(() => b.Entries.Length == 0, "the menu to go");
        await b.Settled();
        b.Click(b.At(8, 6, TinyClient.TreeMiddle), MouseButton.Right);
        await Until(() => b.Entries.Length == 5, "the menu");
        Hand.Click(b.Window, b.Entries[2]);
        await Until(() => b.Editor.UndoName == "Duplicate", "the copy");
        Assert.Equal(ToolKind.Select, b.Map.Tools.Kind); // to put it right
    });

    [Fact]
    public Task Enter_in_a_field_gives_the_keys_back_to_the_map() => WindowFixture.On("plain", (b, _) =>
    {
        b.Key(Key.V);
        b.Click(b.At(5, 5, TinyClient.TreeMiddle));
        b.Window.UpdateLayout();
        Hand.Type(b.Window, b.Field(0), "nothing");
        b.Key(Key.Enter);
        Assert.True(b.Field(0).IsFocused); // it can't be, so it is still to be put right
        Hand.Type(b.Window, b.Field(0), "7, 7");
        b.Key(Key.Enter);
        Assert.NotNull(b.Thing(7, 7));
        Assert.True(b.View.IsFocused);
        b.Key(Key.Z, Ctrl);
        Assert.NotNull(b.Thing(5, 5));
        b.Key(Key.Y, Ctrl);
        Assert.NotNull(b.Thing(7, 7));
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_map_is_found_with_the_keyboard_alone() => Headless.Run(async () =>
    {
        using var client = new TinyClient(TinyKind.Json);
        using var b = new WindowFixture(null);
        await b.Ready();
        b.Answers.Client = client.Folder;
        b.Press("OpenButton");
        var (search, list) = (b.Get<TextBox>("SearchBox"), b.Get<ListBox>("MapList"));
        await Until(() => list.ItemCount == 3, "the maps");
        await b.Ready();
        Assert.True(search.IsFocused);
        b.Window.KeyTextInput("a"); // cave and plain
        Assert.Equal(2, list.ItemCount);
        b.Key(Key.Down);
        await Until(() => b.View.Map is not null, "the first map");
        await b.Ready();
        Assert.True(list.ContainerFromIndex(0)!.IsFocused);
        string first = b.Map.Project.Info.Name;
        b.Key(Key.Down);
        await Until(() => b.View.Map?.Project.Info.Name is { } name && name != first, "the second map");
        await b.Ready();

        // the box takes letters while a map is on its way, and keeps the keys when it is there
        Hand.Type(b.Window, search, "");
        b.PickMap(first);
        Hand.Click(b.Window, search);
        b.Window.KeyTextInput("ol");
        await Until(() => b.View.Map?.Project.Info.Name == first, "the first map again");
        b.Window.KeyTextInput("d");
        Assert.Equal("old", search.Text);
        b.Key(Key.Enter);
        await Until(() => b.View.Map?.Project.Info.Name == "old", "the last map");
    });

    [Fact]
    public Task What_is_typed_next_replaces_what_was_there() => WindowFixture.On("plain", async (b, _) =>
    {
        foreach (string text in (string[])["5, 5", "9, 9"])
        {
            b.Key(Key.G, Ctrl);
            b.Window.KeyTextInput(text);
            b.Key(Key.Enter);
        }
        Assert.Equal(b.State.Places.CellMiddle(9, 9), b.View.Middle);
        Hand.Click(b.Window, b.Get<TextBox>("GoBox")); // the same with the mouse
        b.Window.KeyTextInput("5, 5");
        b.Key(Key.Enter);
        Assert.Equal(b.State.Places.CellMiddle(5, 5), b.View.Middle);
        foreach (string text in (string[])["cave", "old"])
        {
            b.Key(Key.F, Ctrl);
            b.Window.KeyTextInput(text);
        }
        Assert.Equal("old", b.Get<TextBox>("SearchBox").Text);
        b.Press("PlaceButton");
        var panel = b.Get<LibraryPanel>("Things");
        await Until(() => panel.Library is not null, "the library");
        b.Window.UpdateLayout();
        foreach (string text in (string[])["tree", "bush"])
        {
            b.Key(Key.F, Ctrl);
            b.Window.KeyTextInput(text);
        }
        Assert.Equal("bush", panel.GetVisualDescendants().OfType<TextBox>().First().Text);
    });

    [Fact]
    public Task Numbers_out_of_range_become_the_nearest() => WindowFixture.On("plain", (b, _) =>
    {
        b.Key(Key.E);
        b.Window.UpdateLayout();
        TextBox Box(string name) => b.Get<NumericUpDown>(name).GetVisualDescendants().OfType<TextBox>().Single();
        b.Type("SizeBox", "99");
        b.Key(Key.Enter);
        Assert.Equal((50, "50", 50), ((int)b.Get<NumericUpDown>("SizeBox").Value!, Box("SizeBox").Text, b.Map.Tools.Cells.Size));
        b.Type("SizeBox", "1");
        b.Key(Key.Enter);
        b.Type("ValueBox", "99999");
        b.Click(b.At(10, 12));
        Assert.Equal((short.MaxValue, "32767"), (b.State.Cells[10, 12].Height, Box("ValueBox").Text));
        b.Type("ValueBox", "12");
        b.Key(Key.Enter);
        foreach (string name in (string[])["ValueBox", "SizeBox"])
        {
            b.Type(name, "");
            b.Key(Key.Enter);
        }
        Assert.Equal(("12", "1"), (Box("ValueBox").Text, Box("SizeBox").Text));
        b.Click(b.At(11, 12));
        Assert.Equal(12, b.State.Cells[11, 12].Height);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Exits_stay_on_the_map() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Press("WholeButton");
        var outside = b.View.TranslatePoint(new(6, 6), b.Window)!.Value;
        b.Key(Key.X);
        var before = b.State;
        b.Click(outside);
        Assert.Same(before, b.State);
        Assert.Equal("Exits can't lie outside the map", b.Hint);
        b.Key(Key.V);
        b.Editor.Selection = [b.State.Exits[0].Id];
        b.Key(Key.C, Ctrl);
        b.Move(outside);
        b.Key(Key.V, Ctrl);
        Assert.Same(before, b.State);
        Assert.Equal("Exits can't lie outside the map", b.Hint);
        b.Drag(b.At(3, 3), outside, keys: Ctrl);
        Assert.Same(before, b.State);
        b.Press("PlaceButton");
        await b.Pick("Tree"); // a picture may show at the edge
        b.Click(outside);
        Assert.NotSame(before, b.State);
    });

    [Fact]
    public Task Things_are_dragged_from_the_library() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Press("PlaceButton");
        var panel = b.Get<LibraryPanel>("Things");
        await Until(() => panel.Library is not null, "the library");
        b.Window.UpdateLayout();
        var list = panel.GetVisualDescendants().OfType<ListBox>().Single();
        var row = list.ContainerFromItem(list.Items.OfType<LibraryItem>().Single(i => i.Name == "Bush"))!;
        var from = row.TranslatePoint(new(60, 20), b.Window)!.Value;
        var before = b.State;

        b.Drag(from, from + new Point(0, 9)); // not onto the map
        Assert.Same(before, b.State);
        Assert.Empty(b.Map.Frame.Ghosts);

        b.Down(from);
        b.Window.MouseMove(from + new Point(30, 0), RawInputModifiers.LeftMouseButton);
        b.Window.MouseMove(b.At(9, 12), RawInputModifiers.LeftMouseButton);
        Assert.Single(b.Map.Frame.Ghosts);
        b.Picture("habit-drag");
        b.Up(b.At(9, 12));
        Assert.Equal([b.Thing(9, 12).Id], b.Editor.Selection);
        Assert.Equal(before.Objects.Length + 1, b.State.Objects.Length);
        Assert.Equal(ToolKind.Select, b.Map.Tools.Kind);
        b.Key(Key.Right);
        Assert.NotNull(b.Thing(10, 12));
    });

    [Fact]
    public Task The_grid_of_an_empty_map_goes_with_it() => WindowFixture.On("plain", async (b, _) =>
    {
        var grid = b.Get<CheckBox>("GridBox");
        b.Answers.OnNewMap = (_, _) => new NewMap("fresh", 10000, 30, 30, 256, null, 1004);
        b.Answers.Choice = 1;
        await b.Menu("New map…");
        await Until(() => b.View.Map?.Project.Info.Name == "fresh" && grid.IsChecked == true, "the new map");
        await b.Ready();
        await b.Open("cave");
        Assert.False(grid.IsChecked);
        b.Key(Key.R, Shift); // now the user wants it
        await b.Menu("New map…");
        await Until(() => b.View.Map?.Project.Info.Name == "fresh", "the new map");
        await b.Ready();
        await b.Open("cave");
        Assert.True(grid.IsChecked);
    });

    [Fact]
    public Task Everything_fits_into_a_narrow_window() => WindowFixture.On("plain", async (b, _) =>
    {
        string[] always = ["MoveButton", "SelectButton", "PlaceButton", "PaintButton", "BlockedButton", "HeightsButton",
            "GroundTypesButton", "UndoButton", "RedoButton", "SaveButton", "InstallButton", "MenuButton"];
        b.Size(1400);
        Assert.All([.. always, "CheckButton", "ExportButton"], n => Assert.True(Within(b, n, "Toolbar"), n));
        b.Press("MenuButton");
        await Until(() => b.Entries.Length > 0, "the menu");
        Assert.DoesNotContain(b.Entries, e => (string)e.Header! == "Check");
        b.Key(Key.Escape);
        await Until(() => b.Entries.Length == 0, "the menu to go");

        b.Size(b.Window.MinWidth);
        Assert.Equal(920, b.Window.ClientSize.Width);
        Assert.All(always, n => Assert.True(Within(b, n, "Toolbar"), n));
        double end = b.Get<Control>("RedoButton").TranslatePoint(new(b.Get<Control>("RedoButton").Bounds.Width, 0), b.Window)!.Value.X;
        Assert.True(end <= b.Get<Control>("SaveButton").TranslatePoint(default, b.Window)!.Value.X, "the buttons lie over each other");
        b.Key(Key.E);
        b.Move(b.At(10, 10));
        b.Picture("habit-narrow");
        await b.Menu("Check");
        Assert.Contains("check", b.Answers.Asked);
        await b.Menu("Export…");
        await Until(() => b.Answers.Asked.Contains("export"), "the export");
    });

    [Fact]
    public Task The_bar_after_an_install_keeps_its_buttons() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Size(920);
        var columns = b.Get<Grid>("Parts").ColumnDefinitions;
        (columns[0].Width, columns[2].Width) = (new(340), new(250));
        b.Answers.OnInstall = (_, _, _) => InstallResult.Installed;
        b.Press("InstallButton");
        await Until(() => b.Get<Border>("Bar").IsVisible, "the bar");
        await b.Ready();
        b.Window.UpdateLayout();
        b.Picture("habit-bar");
        Assert.All((string[])["BarText", "BarButton", "BarClose"], n => Assert.True(Within(b, n, "View"), n));
        b.Press("BarClose");
        Assert.False(b.Get<Border>("Bar").IsVisible);
    });

    [Fact]
    public Task A_failed_autosave_leaves_room_for_the_rest() => Headless.Run(async () =>
    {
        using var client = new TinyClient(TinyKind.Json);
        using var folder = new TestFolder();
        File.WriteAllText(folder.In("autosave"), "in the way");
        using (var b = new WindowFixture(client.Folder, folder.Path, realDialogs: true))
        {
            await b.Open("plain");
            b.Size(920);
            b.Block(1);
            var problem = b.Get<TextBlock>("ProblemText");
            await Until(() => problem.IsVisible, "the problem");
            b.Key(Key.E);
            b.Move(b.At(10, 10));
            b.Window.UpdateLayout();
            b.Picture("habit-autosave");
            Assert.Equal("Autosave failed", problem.Text);
            Assert.NotEmpty(Assert.IsType<string>(ToolTip.GetTip(problem)));
            Assert.All((string[])["ProblemText", "GoBox", "WholeButton", "InButton"], n => Assert.True(Within(b, n, "Toolbar"), n));
            await b.Ready();
        }
    });

    [Fact]
    public Task Words_about_what_was_done_leave_the_cell() => WindowFixture.On("plain", (b, _) =>
    {
        b.Key(Key.V);
        b.Click(b.At(5, 5, TinyClient.TreeMiddle));
        b.Move(b.At(10, 12));
        b.Key(Key.C, Ctrl);
        Assert.Equal("1 copied", b.Hint);
        Assert.StartsWith("10, 12 ", b.Get<TextBlock>("CellText").Text);
        b.Picture("habit-hint");
        b.Key(Key.X, Ctrl);
        Assert.Equal("1 cut", b.Hint);
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_cell_under_a_mouse_that_rests() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Key(Key.V);
        b.Click(b.At(5, 5, TinyClient.TreeMiddle));
        b.Key(Key.C, Ctrl);
        b.Key(Key.Escape);
        await b.Settled();
        var at = b.At(8, 8);
        b.Move(at);
        b.Key(Key.Right); // the view moves
        var inside = b.Window.TranslatePoint(at, b.View)!.Value;
        var (x, y) = b.View.Window.MapAt(inside.X, inside.Y);
        var under = b.State.Places.CellAt(x, y);
        Assert.NotEqual((8, 8), under);
        Assert.StartsWith($"{under.X}, {under.Y} ", b.Get<TextBlock>("CellText").Text);
        b.Key(Key.V, Ctrl);
        Assert.NotNull(b.Thing(under.X, under.Y));
        b.Key(Key.B);
        var outline = b.Map.Tools.Preview.Area;
        b.Key(Key.Left);
        Assert.NotNull(outline);
        Assert.NotEqual(outline, b.Map.Tools.Preview.Area);
    });
}
