using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.Hand;
using static OpenDMap.Tests.PanelHand;

namespace OpenDMap.Tests;

/// <summary>The panel History in the window.</summary>
public sealed class HistoryTests
{
    private static ListBox Steps(WindowFixture b)
    {
        Dispatcher.UIThread.RunJobs();
        b.Window.UpdateLayout();
        return b.Get<ListBox>("Steps");
    }

    /// <summary>What it says, from the top: the present step in brackets, those that were undone with a ~.</summary>
    private static string Shown(WindowFixture b)
    {
        var list = Steps(b);
        return string.Join(", ", Enumerable.Range(0, list.ItemCount).Select(i => (ListBoxItem)list.ContainerFromIndex(i)!).Select(row =>
        {
            string name = row.GetVisualDescendants().OfType<TextBlock>().Single().Text!;
            return row.IsSelected ? $"[{name}]" : row.GetVisualDescendants().OfType<Grid>().Single().Opacity < 1 ? "~" + name : name;
        }));
    }

    private static bool HasKeys(WindowFixture b) => b.Get<ListBox>("Steps").IsKeyboardFocusWithin;

    [Fact]
    public Task It_lists_what_was_done() => WindowFixture.On("plain", (b, _) =>
    {
        b.Size(1400, 1100);
        Assert.Equal("[Start]", Shown(b));
        b.Key(Key.V);
        b.Drag(b.At(5, 5, TinyClient.TreeMiddle), b.At(7, 9, TinyClient.TreeMiddle));
        b.Key(Key.Right);
        b.Key(Key.X);
        b.Click(b.At(12, 12));
        b.Key(Key.B);
        b.Drag(b.At(2, 8), b.At(2, 12));
        Assert.Equal("Start, Move Tree, Move Tree, Place exit, [Block cells]", Shown(b));
        b.Key(Key.Z, Ctrl);
        b.Key(Key.Z, Ctrl);
        Assert.Equal("Start, Move Tree, [Move Tree], ~Place exit, ~Block cells", Shown(b));
        Assert.False(HasKeys(b));
        b.Picture("history");

        var before = b.State;
        Click(b.Window, Steps(b).ContainerFromIndex(0)!);
        Assert.Equal("[Start], ~Move Tree, ~Move Tree, ~Place exit, ~Block cells", Shown(b));
        Assert.NotNull(b.Thing(5, 5));
        b.Key(Key.Down);
        Assert.Equal("Start, [Move Tree], ~Move Tree, ~Place exit, ~Block cells", Shown(b));
        b.Key(Key.Down);
        Assert.Same(before, b.State);
        b.Key(Key.Up);
        b.Key(Key.Z, Ctrl); // still the key of the window
        Assert.Equal("[Start], ~Move Tree, ~Move Tree, ~Place exit, ~Block cells", Shown(b));
        Assert.True(HasKeys(b));
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_keys_stay_with_the_map() => WindowFixture.On("plain", (b, _) =>
    {
        b.Key(Key.V);
        b.View.Focus();
        b.Click(b.At(5, 5, TinyClient.TreeMiddle));
        for (int i = 0; i < 30; i++)
        {
            b.Block(1 + i % 10);
            Steps(b);
            Assert.True(b.View.IsFocused);
        }
        Fold(b, PanelKind.History);
        Fold(b, PanelKind.History);
        Steps(b);
        Assert.True(b.View.IsFocused);
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_present_step_is_in_view() => WindowFixture.On("plain", (b, _) =>
    {
        b.Size(1400, 860);
        for (int i = 0; i < 40; i++)
            b.Editor.Apply($"Step {i}", s => CellEdits.Set(s, [(i % 10, i / 10)], new(CellField.Blocked, 1)));
        InView(40);
        b.Editor.GoTo(39);
        InView(39);
        InView(40); // one sees what can be done again
        b.Editor.GoTo(3);
        InView(3);
        InView(4);
        Fold(b, PanelKind.History);
        b.Editor.GoTo(40);
        Steps(b);
        Fold(b, PanelKind.History);
        InView(40);
        foreach (string space in (string[])["CellsSpace", "ObjectsSpace", "PaintSpace"])
        {
            b.Press(space); // it is higher or lower there
            InView(40);
        }
        return Task.CompletedTask;

        void InView(int step)
        {
            var list = Steps(b);
            var row = Place(b, list.ContainerFromIndex(step)!);
            Assert.True(Place(b, list).Inflate(1).Contains(row), $"{step}: {row} in {Place(b, list)}");
        }
    });

    [Fact]
    public Task Only_new_steps_make_new_rows() => WindowFixture.On("plain", (b, _) =>
    {
        b.Key(Key.V);
        b.Block(3);
        var rows = Steps(b).ItemsSource;
        var first = Steps(b).ContainerFromIndex(0);
        b.Click(b.At(5, 5, TinyClient.TreeMiddle));
        Assert.Same(rows, Steps(b).ItemsSource);
        b.Key(Key.B);
        b.Down(b.At(2, 8));
        b.Move(b.At(2, 10), RawInputModifiers.LeftMouseButton);
        Assert.Same(rows, Steps(b).ItemsSource); // the stroke isn't done yet
        b.Up(b.At(2, 10));
        Assert.Equal(3, Steps(b).ItemCount);
        Assert.Same(first, Steps(b).ContainerFromIndex(0));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Every_step_has_a_sign_and_says_what_it_did() => WindowFixture.On("cave", async (b, _) =>
    {
        b.Size(1400, 1400);
        b.Key(Key.V);
        b.Editor.Selection = [b.State.Objects.First(p => p.Thing is CoverObject).Id];
        b.Key(Key.D, Ctrl);
        await b.Ready();
        b.Key(Key.Right);
        Type(b.Window, b.Field("Time per picture"), "250");
        b.Key(Key.Enter);
        b.Key(Key.X, Ctrl);
        b.Key(Key.V, Ctrl);
        b.Key(Key.X);
        b.Click(b.At(12, 12));
        foreach (var (button, name) in ((string, string)[])[("BlockedButton", "Block cells"), ("HeightsButton", "Height 10"),
            ("GroundTypesButton", "Ground type ")])
        {
            b.Press(button);
            b.Drag(b.At(2, 8), b.At(2, 12));
            Assert.StartsWith(name, b.Editor.UndoName);
        }
        b.Key(Key.B);
        b.Down(b.At(2, 8), MouseButton.Right);
        b.Up(b.At(2, 8), MouseButton.Right);
        Assert.Equal("Free cells", b.Editor.UndoName);
        var rows = Steps(b).GetVisualDescendants().OfType<ListBoxItem>().ToArray();
        Assert.Equal(b.Editor.StepNames.Count + 1, rows.Length);
        Assert.All(rows, r => Assert.True(r.GetVisualDescendants().OfType<Icon>().Single().Data is not null,
            r.GetVisualDescendants().OfType<TextBlock>().Single().Text));
    });

    [Fact]
    public Task Ctrl_H_goes_into_it() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Block(3);
        b.Block(4);
        await Close(b, PanelKind.History);
        b.Key(Key.H, Ctrl);
        Assert.True(b.InFront(PanelKind.History) && HasKeys(b));
        b.Key(Key.Up);
        Assert.Equal(1, b.Editor.Done);
        b.Key(Key.Escape);
        Assert.True(b.View.IsFocused);
        await Close(b, PanelKind.History);
        b.Click(b.Get<Button>("UndoButton").TranslatePoint(new(8, 8), b.Window)!.Value, MouseButton.Right);
        Assert.True(b.InFront(PanelKind.History) && HasKeys(b));
        await b.Menu("History");
        Assert.False(b.InFront(PanelKind.History)); // as the entries of the other panels do
    });

    /// <summary>With the keys on the map the next arrow would move the selected tree, and all undone steps would be gone.</summary>
    [Theory, InlineData("closed"), InlineData("folded"), InlineData("beside it")]
    public Task The_arrows_go_on_over_a_step_with_a_selection(string properties) => WindowFixture.On("plain", async (b, _) =>
    {
        b.Key(Key.V);
        if (properties == "closed")
            await Close(b, PanelKind.Properties);
        else if (properties == "folded")
            Fold(b, PanelKind.Properties);
        else
            Drop(b, Grip(b, PanelKind.Properties), Tab(b, PanelKind.History).TranslatePoint(new(40, 14), b.Window)!.Value);
        b.Click(b.At(5, 5, TinyClient.TreeMiddle));
        b.Key(Key.Right);
        b.Key(Key.Delete);
        b.Block(3);
        b.Block(4);
        Assert.Equal(4, b.Editor.Done);
        b.Key(Key.H, Ctrl);
        foreach (int done in (int[])[3, 2, 1, 0, 1, 2, 3, 4, 3, 2, 1])
        {
            b.Key(done < b.Editor.Done ? Key.Up : Key.Down);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal((done, 4), (b.Editor.Done, b.Editor.StepNames.Count));
            Assert.True(HasKeys(b));
        }
    });

    [Fact]
    public Task It_waits_while_something_slow_runs() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Block(3);
        b.Block(4);
        b.Key(Key.H, Ctrl);
        var go = new TaskCompletionSource();
        var slow = b.Window.Slow.Change(b.Map, "Slow", (s, _, _) =>
        {
            go.Task.Wait();
            return s;
        });
        Click(b.Window, Steps(b).ContainerFromIndex(0)!);
        b.Key(Key.Up);
        Assert.Equal((2, "Still busy"), (b.Editor.Done, b.Said));
        Assert.Equal("Start, Block, [Block]", Shown(b));
        go.SetResult();
        await slow;
        b.Key(Key.Up);
        Assert.Equal(1, b.Editor.Done);
    });

    [Fact]
    public Task Each_map_has_its_own() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Block(3);
        Assert.Equal(2, Steps(b).ItemCount);
        b.Answers.Choice = 1;
        await b.Open("cave");
        Assert.Equal("[Start]", Shown(b));
    });
}
