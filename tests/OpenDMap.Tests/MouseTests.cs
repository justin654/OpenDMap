using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>The mouse on the map: selecting, dragging, placing and painting cells.</summary>
public sealed class MouseTests
{
    [Fact]
    public Task The_mouse_selects_drags_and_copies() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Press("SelectButton");
        var tree = b.Thing(5, 5);
        b.Click(b.At(5, 5, TinyClient.TreeMiddle));
        Assert.Equal([tree.Id], b.Editor.Selection);
        b.Picture("tiny-selected");

        // a shaking hand drags nothing, also from far away, where few pixels are many cells
        b.View.CenterOn(b.View.Middle.X, b.View.Middle.Y, 0.1);
        var at = b.At(5, 5, TinyClient.TreeMiddle);
        b.Drag(at, at + new Point(0, 3));
        Assert.Null(b.Editor.UndoName);
        b.View.CenterOn(b.View.Middle.X, b.View.Middle.Y, 1);

        b.Drag(b.At(5, 5, TinyClient.TreeMiddle), b.At(7, 9, TinyClient.TreeMiddle));
        Assert.Equal("Move Tree", b.Editor.UndoName);
        Assert.Equal(tree.Id, b.Thing(7, 9).Id);
        Assert.Equal("plain * - OpenDMap", b.Window.Title);
        await b.Settled();

        int count = b.State.Objects.Length;
        b.Drag(b.At(7, 9, TinyClient.TreeMiddle), b.At(10, 9, TinyClient.TreeMiddle), keys: Ctrl);
        Assert.Equal(count + 1, b.State.Objects.Length);
        Assert.Equal([b.Thing(10, 9).Id], b.Editor.Selection);
        await b.Settled();

        b.Click(b.At(7, 9, TinyClient.TreeMiddle), keys: Shift);
        Assert.Equal(2, b.Editor.Selection.Count);
        b.Click(b.At(14, 3));
        Assert.Empty(b.Editor.Selection);
        b.Drag(b.At(2, 13), b.At(13, 2));
        Assert.True(b.Editor.Selection.IsEmpty); // a box without height
        b.Drag(b.At(8, 0), b.At(12, 15));
        Assert.NotEmpty(b.Editor.Selection);
    });

    [Fact]
    public Task The_menu_copies_deletes_and_finds_more() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Press("SelectButton");
        await Until(() => b.Get<LibraryPanel>("Things").Library is not null);
        b.Click(b.At(5, 5, TinyClient.TreeMiddle), MouseButton.Right);
        await Until(() => b.Entries.Length == 10);
        b.Picture("tiny-menu");
        Assert.Equal(["Cut", "Copy", "Duplicate", "Delete", "Flip horizontal", "Rotate 90°", "Transform…",
            "More of this", "Make preset…", "Make scene…"],
            b.Entries.Select(e => (string)e.Header!));
        Click(b.Window, b.Entry("More of this"));
        await Until(() => b.Map.Tools.Kind == ToolKind.Place);
        Assert.Equal("Tree", Assert.IsType<CoverObject>(b.Map.Tools.Place.Thing).Key.Value);
        Assert.True(b.InFront(PanelKind.Library));
        b.Window.UpdateLayout();
        Assert.Equal(["Tree"], Browser.Chosen(b.Get<LibraryPanel>("Things")));
        await Task.Delay(100);
        b.Picture("tiny-more");
        b.Click(b.At(15, 12));
        Assert.Equal("Place Tree", b.Editor.UndoName);

        b.Click(b.At(15, 13), MouseButton.Right); // stops, without a menu
        Assert.Equal(ToolKind.Select, b.Map.Tools.Kind);
        await Task.Delay(50);
        Assert.Empty(b.Entries);
        b.Click(b.At(5, 5, TinyClient.TreeMiddle), MouseButton.Right);
        await Until(() => b.Entries.Length == 10);
        Click(b.Window, b.Entries[3]);
        await Until(() => b.Editor.UndoName == "Delete Tree");
        Assert.DoesNotContain(b.State.Objects, p => p.Thing is CoverObject { X: 5, Y: 5 });

        // on empty ground there are other things to do, right there
        b.Editor.Selection = [b.Thing(8, 6).Id];
        b.Key(Key.C, Ctrl);
        b.Click(b.At(3, 13), MouseButton.Right);
        await Until(() => b.Entries.Length == 7);
        b.Picture("tiny-menu-ground");
        Assert.Equal(["Paste here", "Paint with this", "Place an exit here", "Select all", "Copy cell 3, 13",
            "Test jump reach here", "Add server spawn here…"],
            b.Entries.Select(e => (string)e.Header!));
        Click(b.Window, b.Entries[0]);
        await Until(() => b.Editor.UndoName == "Paste Tree");
        Assert.Equal([b.Thing(3, 13).Id], b.Editor.Selection);
        await b.Settled();

        // while only looking, a right click takes the thing under it, and a drag moves the view
        b.Key(Key.Escape);
        b.Key(Key.H);
        b.Click(b.At(3, 13, TinyClient.TreeMiddle), MouseButton.Right);
        await Until(() => b.Entries.Length == 10);
        Assert.Equal([b.Thing(3, 13).Id], b.Editor.Selection);
        b.Key(Key.Escape);
        await Until(() => b.Entries.Length == 0);
        Assert.Equal(ToolKind.View, b.Map.Tools.Kind);
        var middle = b.View.Middle;
        b.Drag(b.At(3, 13), b.At(5, 13), MouseButton.Right);
        await Task.Delay(50);
        Assert.Empty(b.Entries);
        Assert.NotEqual(middle, b.View.Middle);
        b.Click(b.At(6, 14), MouseButton.Right);
        await Until(() => b.Entries.Length == 7);
        Click(b.Window, b.Entries[2]);
        await Until(() => b.State.Exits.Length == 2);
        Assert.Equal(new Exit(6, 14, 0), b.State.Exits[^1].Thing);
    });

    [Fact]
    public Task Things_are_placed_from_the_library() => WindowFixture.On("plain", async (b, _) =>
    {
        var panel = b.Get<LibraryPanel>("Things");
        await Until(() => panel.Library is not null);
        b.Press("PlaceButton");
        b.Click(b.At(2, 2));
        Assert.Null(b.Editor.UndoName);
        Assert.Equal("Choose something to place", b.Said);
        await Task.Delay(100);
        b.Picture("tiny-library");
        await b.Pick("Leaf");
        Assert.Equal("Leaf", (b.Map.Tools.Place.Thing as CoverObject)?.Key.Value);
        b.Move(b.At(2, 2));
        Assert.Single(b.Map.Frame.Ghosts);
        b.Picture("tiny-ghost");
        b.Click(b.At(2, 2));
        b.Click(b.At(14, 3)); // it keeps going
        // the leaf lies in the cave, but this map can only hold standing pictures
        Assert.All([b.Thing(2, 2), b.Thing(14, 3)], p => Assert.False(((CoverObject)p.Thing).OnGround));
        b.Key(Key.Z, Ctrl);
        Assert.Equal("Place Leaf", b.Editor.UndoName);
        b.Key(Key.Escape);
        Assert.Equal(ToolKind.Select, b.Map.Tools.Kind);

        // used last, so it comes first
        Assert.Equal("Leaf", Browser.Names(panel)[0]);

        b.Key(Key.X); // an exit
        b.Click(b.At(16, 10));
        Assert.Equal(new Exit(16, 10, 0), b.State.Exits[^1].Thing);
        Assert.True(b.InFront(PanelKind.Properties));
        b.Picture("tiny-exit");
    });

    /// <summary>Typed, set, raised and taken from the map.</summary>
    private static void Heights(WindowFixture b)
    {
        b.Key(Key.E);
        Assert.False(b.Get<CheckBox>("BlockedBox").IsChecked);
        Assert.True(b.Get<CheckBox>("HeightsBox").IsChecked);
        b.Type("ValueBox", "12");
        b.Press("AreaButton");
        b.Drag(b.At(1, 11), b.At(4, 14));
        Assert.Equal(12, b.State.Cells[2, 12].Height);
        b.Press("RaiseButton");
        b.Type("ValueBox", "5");
        b.Drag(b.At(1, 11), b.At(2, 12));
        b.Drag(b.At(1, 11), b.At(1, 11) + new Point(6, 0), MouseButton.Right);
        Assert.Equal((12, 17), (b.State.Cells[1, 11].Height, b.State.Cells[2, 12].Height));
        b.Click(b.At(2, 12), keys: Alt);
        Assert.Equal(17, b.Get<NumericUpDown>("ValueBox").Value);
        Assert.True(b.Get<ToggleButton>("SetButton").IsChecked);
        b.Picture("tiny-heights");
        b.Drag(b.At(8, 14), b.At(9, 15));
        Assert.Equal(17, b.State.Cells[9, 15].Height);
    }

    [Fact]
    public Task Cell_tools_paint_and_show_what_they_change() => WindowFixture.On("plain", async (b, _) =>
    {
        int Blocked() => b.State.Cells.ToArray().Count(c => c.IsBlocked);
        var overlay = b.Get<CheckBox>("BlockedBox");
        b.Press("BlockedButton");
        Assert.True(overlay.IsChecked);
        b.Drag(b.At(2, 12), b.At(8, 12));
        Assert.Equal(7, Blocked());
        Assert.Equal("Block cells", b.Editor.UndoName);
        b.Picture("tiny-blocked");
        b.Drag(b.At(2, 12), b.At(4, 12), MouseButton.Right);
        Assert.Equal(4, Blocked());
        b.Key(Key.Z, Ctrl);
        b.Key(Key.Z, Ctrl);
        Assert.Equal(0, Blocked());

        b.Key(Key.D2);
        Assert.True(b.Get<ToggleButton>("AreaButton").IsChecked);
        b.Drag(b.At(1, 11), b.At(4, 14));
        Assert.Equal(16, Blocked());
        b.Key(Key.D3);
        b.Click(b.At(10, 10));
        Assert.Equal(320, Blocked());
        b.Key(Key.D1);
        b.Key(Key.OemCloseBrackets);
        b.Key(Key.OemCloseBrackets);
        b.Click(b.At(10, 13), MouseButton.Right);
        Assert.Equal(320 - 9, Blocked());

        Heights(b);

        // over the house its own cells count, and only the status line shows what the tool does there
        b.Click(b.At(12, 9));
        Assert.Equal("12, 9\u2007    map: height 17, type 0, blocked    building: height 40, type 5, blocked",
            b.Get<TextBlock>("CellText").Text);
        b.Picture("tiny-covered");
        b.Key(Key.H);
        b.Move(b.At(12, 9));
        Assert.Contains("    building", b.Get<TextBlock>("CellText").Text);
        Assert.False(b.Get<CheckBox>("HeightsBox").IsChecked);
        await b.Settled();
    });

    [Fact]
    public Task An_overlay_that_was_on_stays_on() => WindowFixture.On("plain", (b, _) =>
    {
        b.Get<CheckBox>("BlockedBox").IsChecked = true;
        b.Key(Key.B);
        Assert.Equal(ToolKind.Blocked, b.Map.Tools.Kind);
        b.Key(Key.V);
        Assert.True(b.Get<CheckBox>("BlockedBox").IsChecked);
        return Task.CompletedTask;
    });

    [Fact]
    public Task During_a_drag_only_escape_and_the_view_work() => WindowFixture.On("plain", async (b, _) =>
    {
        const RawInputModifiers left = RawInputModifiers.LeftMouseButton;
        b.Press("SelectButton");
        var before = b.State;
        b.Down(b.At(5, 5, TinyClient.TreeMiddle));
        b.Move(b.At(6, 5, TinyClient.TreeMiddle), left);
        b.Move(b.At(8, 5, TinyClient.TreeMiddle), left);
        Assert.Single(b.Map.Frame.Ghosts);
        b.Picture("tiny-drag");
        foreach (var key in (Key[])[Key.Delete, Key.B, Key.X, Key.Left, Key.Down, Key.P])
            b.Key(key, left);
        foreach (var key in (Key[])[Key.Z, Key.V, Key.D, Key.X, Key.A, Key.S, Key.N])
            b.Key(key, left | Ctrl);
        Assert.Same(before, b.State);
        Assert.Equal(ToolKind.Select, b.Map.Tools.Kind);
        Assert.Empty(b.Answers.Asked);

        // the wheel and the middle button move the view, and the drag goes on
        b.Window.MouseWheel(b.At(8, 5, TinyClient.TreeMiddle), new(0, 1), left);
        double zoom = b.View.Zoom;
        Assert.NotEqual(1, zoom);
        var middle = b.View.Middle;
        var at = b.At(8, 5, TinyClient.TreeMiddle);
        b.Down(at, MouseButton.Middle, left);
        b.Move(at + new Point(40, 30), left | RawInputModifiers.MiddleMouseButton);
        b.Up(at + new Point(40, 30), MouseButton.Middle, left);
        Dispatcher.UIThread.RunJobs();
        Assert.NotEqual(middle, b.View.Middle);
        Assert.True(b.Map.Tools.Active);
        b.Move(b.At(9, 5, TinyClient.TreeMiddle), left);
        b.Up(b.At(9, 5, TinyClient.TreeMiddle));
        Assert.IsType<CoverObject>(b.Thing(9, 5).Thing);
        await b.Settled();

        b.Down(b.At(9, 5, TinyClient.TreeMiddle));
        b.Move(b.At(9, 9, TinyClient.TreeMiddle), left);
        b.Key(Key.Escape, left);
        b.Move(b.At(9, 10, TinyClient.TreeMiddle), left);
        b.Up(b.At(9, 10, TinyClient.TreeMiddle));
        Assert.IsType<CoverObject>(b.Thing(9, 5).Thing);
        Assert.Empty(b.Map.Frame.Ghosts);

        // a stroke is given up with Esc and kept when the window loses the mouse
        b.Key(Key.B);
        b.Down(b.At(2, 12));
        b.Move(b.At(5, 12), left);
        b.Key(Key.Escape, left);
        b.Up(b.At(5, 12));
        Assert.False(b.State.Cells[2, 12].IsBlocked);
    });

    [Fact]
    public Task Space_and_the_middle_button_move_the_view_with_every_tool() => WindowFixture.On("plain", (b, _) =>
    {
        b.Press("BlockedButton");
        var (before, middle) = (b.State, b.View.Middle);
        var at = b.At(5, 12);
        b.Move(at);
        b.KeyDown(Key.Space);
        b.Drag(at, at + new Point(50, 20));
        b.KeyUp(Key.Space);
        Assert.NotEqual(middle, b.View.Middle);
        middle = b.View.Middle;
        b.Down(at, MouseButton.Middle);
        b.Move(at + new Point(30, 20), RawInputModifiers.MiddleMouseButton);
        b.Up(at + new Point(30, 20), MouseButton.Middle);
        Assert.NotEqual(middle, b.View.Middle);
        Assert.Same(before, b.State);
        b.Click(at);
        Assert.NotSame(before, b.State);
        return Task.CompletedTask;
    });
}
