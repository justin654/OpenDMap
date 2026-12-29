using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>Keys, and the properties of what is selected.</summary>
public sealed class KeyTests
{
    [Fact]
    public Task A_held_arrow_key_is_one_step() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Press("SelectButton");
        b.Click(b.At(5, 5, TinyClient.TreeMiddle));
        var start = b.State;
        for (int i = 0; i < 6; i++) // the keyboard repeats
        {
            b.KeyDown(Key.Right);
            await Task.Delay(10);
        }
        Assert.IsType<CoverObject>(b.Thing(11, 5).Thing);
        b.KeyDown(Key.Down); // both held for a while
        b.KeyUp(Key.Right);
        b.KeyDown(Key.Down);
        b.KeyUp(Key.Down);
        Assert.IsType<CoverObject>(b.Thing(11, 7).Thing);
        b.Key(Key.Z, Ctrl);
        Assert.Same(start, b.State);

        b.Key(Key.Left, Shift);
        Assert.IsType<CoverObject>(b.Thing(-5, 5).Thing);
        b.Key(Key.Right, Shift);
        b.Key(Key.Right, Ctrl);
        Assert.Equal(31, ((CoverObject)b.Thing(5, 5).Thing).OffsetX);

        // whatever comes in between ends the step first
        b.KeyDown(Key.Up);
        b.Key(Key.Z, Ctrl);
        Assert.IsType<CoverObject>(b.Thing(5, 5).Thing);
        b.KeyDown(Key.Up);
        b.KeyUp(Key.Up);
        b.KeyDown(Key.Up);
        b.Click(b.At(2, 13)); // a mouse press too
        Assert.False(b.Editor.Busy);
        b.KeyUp(Key.Up);
        b.Click(b.At(8, 6, TinyClient.TreeMiddle));
        b.KeyDown(Key.Up);
        b.Press("BlockedButton");
        Assert.False(b.Editor.Busy);

        b.Editor.Selection = [];
        var (middle, state) = (b.View.Middle, b.State);
        b.Key(Key.Left);
        Assert.True(b.View.Middle.X < middle.X);
        Assert.Same(state, b.State);
        await b.Settled();
    });

    [Fact]
    public Task Copy_cut_paste_and_all() => WindowFixture.On("cave", async (b, _) =>
    {
        b.Key(Key.V);
        b.Key(Key.A, Ctrl); // effects are hidden, so they aren't taken
        Assert.Equal(1 + 2 + 3, b.Editor.Selection.Count);
        b.Picture("tiny-all");
        b.Key(Key.Escape);
        Assert.Empty(b.Editor.Selection);
        b.Click(b.At(5, 5, TinyClient.TreeMiddle));
        b.Key(Key.C, Ctrl);
        b.Move(b.At(14, 12));
        b.Key(Key.V, Ctrl);
        Assert.Equal([b.Thing(14, 12).Id], b.Editor.Selection);
        b.Key(Key.D, Ctrl);
        Assert.Equal([b.Thing(15, 12).Id], b.Editor.Selection);
        b.Key(Key.X, Ctrl);
        Assert.DoesNotContain(b.State.Objects, p => p.Thing is CoverObject { X: 15, Y: 12 });
        await b.Settled();

        // a lying leaf goes into the clip, but not into a map of the older format
        b.Editor.Selection = [b.State.Lying[0].Id];
        b.Key(Key.C, Ctrl);
        b.Answers.Choice = 1;
        await b.Open("plain");
        var before = b.State;
        b.Move(b.At(3, 10));
        b.Key(Key.V, Ctrl);
        Assert.Same(before, b.State);
        Assert.Contains("can't hold lying pictures", b.Get<TextBlock>("HintText").Text);
    });

    [Fact]
    public Task Keys_in_a_text_box_belong_to_it() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Press("SelectButton");
        b.Click(b.At(5, 5, TinyClient.TreeMiddle));
        var before = b.State;
        var go = b.Get<TextBox>("GoBox");
        Click(b.Window, go);
        foreach (var key in (Key[])[Key.B, Key.X, Key.Delete, Key.Left, Key.Down, Key.OemPlus, Key.Home, Key.Space])
            b.Key(key);
        b.Key(Key.V, Ctrl);
        b.Key(Key.Z, Ctrl);
        Assert.Same(before, b.State);
        Assert.Equal(ToolKind.Select, b.Map.Tools.Kind);
        b.Move(b.At(3, 3)); // the mouse passing by doesn't take the keys away
        Assert.True(go.IsFocused);
        b.Key(Key.Escape);
        Assert.True(b.View.IsFocused);
        b.Key(Key.B);
        Assert.Equal(ToolKind.Blocked, b.Map.Tools.Kind);

        // the keys of the list are its own too, at its end as well
        b.Editor.Selection = [b.Thing(5, 5).Id];
        b.Reveal(PanelKind.Library);
        await Until(() => b.Get<LibraryPanel>("Things").Library is not null);
        b.Window.UpdateLayout();
        var list = b.Get<LibraryPanel>("Things").GetVisualDescendants().OfType<ListBox>().Single();
        list.SelectedIndex = list.ItemCount - 1;
        b.Window.UpdateLayout();
        list.ContainerFromIndex(list.ItemCount - 1)!.Focus();
        b.Key(Key.Down);
        b.Key(Key.Delete);
        Assert.Same(before, b.State);
    });

    [Fact]
    public Task Properties_change_with_enter_and_on_leaving() => WindowFixture.On("cave", async (b, _) =>
    {
        b.Press("SelectButton");
        b.Click(b.At(5, 5, TinyClient.TreeMiddle));
        Assert.Equal(("5", "5"), (b.Field("Cell").Text, b.Field("Cell", 1).Text));
        Hand.Type(b.Window, b.Field("Cell"), "6, 7"); // one box takes both
        b.Key(Key.Enter);
        Assert.IsType<CoverObject>(b.Thing(6, 7).Thing);
        Assert.Equal("Cell", b.Editor.UndoName);
        Hand.Type(b.Window, b.Field("Stands on"), "3 x 2");
        Click(b.Window, b.Field("Fine position")); // leaving it is enough
        Assert.Equal((3, 2), (((CoverObject)b.Thing(6, 7).Thing).BaseWidth, ((CoverObject)b.Thing(6, 7).Thing).BaseHeight));

        var before = b.State;
        Hand.Type(b.Window, b.Field("Cell"), "60, 7");
        b.Key(Key.Enter);
        Assert.Same(before, b.State);
        Assert.True(DataValidationErrors.GetHasErrors(b.Field("Cell")) && DataValidationErrors.GetHasErrors(b.Field("Cell", 1)));
        await Task.Delay(100);
        b.Picture("tiny-wrong");
        b.Key(Key.Escape);
        Assert.Equal(("6", "7"), (b.Field("Cell").Text, b.Field("Cell", 1).Text));
        Assert.True(b.View.IsFocused);

        // a click on the map takes what was typed first, then does its own work
        Hand.Type(b.Window, b.Field("Cell"), "6, 8");
        b.Click(b.At(2, 13));
        Assert.IsType<CoverObject>(b.Thing(6, 8).Thing);
        Assert.Empty(b.Editor.Selection);

        // an effect of the newer format can be turned
        b.Editor.Selection = [b.State.Objects.Single(p => p.Thing is EffectObject).Id];
        Assert.Equal(["1", "1", "1"], Enumerable.Range(0, 3).Select(i => b.Field("Size", i).Text));
        Hand.Type(b.Window, b.Field("Turn", 1), "0.5");
        b.Key(Key.S, Ctrl); // a command takes it too; nothing to save into was picked
        await b.Ready();
        Assert.Equal(0.5f, ((EffectObject)b.State.Find(b.Editor.Selection.Single())!.Thing).Turn!.RotateY);

        b.Editor.Selection = [b.State.Exits[0].Id];
        Hand.Type(b.Window, b.Field("Number"), "77");
        b.Key(Key.Enter);
        Assert.Equal(new Exit(3, 3, 77), b.State.Exits[0].Thing);
        b.Key(Key.Escape);
        b.Key(Key.A, Ctrl);
        await Task.Delay(50);
        b.Picture("tiny-several");
    });

    [Fact]
    public Task An_own_object_is_copied_to_another_map() => WindowFixture.On("plain", async (b, _) =>
    {
        var lamp = OwnPictures.Object("lamp", [PictureFiles.Paint(20, 40, (_, _) => 0xFFC08020)], 100);
        b.Map.Files.Add(lamp.Files);
        ImmutableArray<int> ids = [];
        b.Editor.Apply("Import", s => ObjectEdits.Add(OwnPictures.Add(s, lamp.Thing), [lamp.Thing.OnMap() with { X = 8, Y = 8 }], out ids));
        b.Editor.Selection = [.. ids];
        b.Key(Key.C, Ctrl);
        b.Answers.Choice = 1; // don't save
        await b.Open("cave");
        b.Move(b.At(9, 9));
        b.Key(Key.V, Ctrl);
        Assert.Equal([lamp.Thing], b.State.Own);
        await b.Settled();
        Assert.Empty(b.Map.Scene.Missing);
        Assert.Contains(lamp.Thing.Files[0], b.Map.Files.Added.Keys);
    });

    [Fact]
    public Task Several_things_change_at_once() => WindowFixture.On("plain", (b, _) =>
    {
        b.Press("SelectButton");
        b.Editor.Apply("Fine position", s => ObjectEdits.Nudge(s, new HashSet<int> { b.Thing(5, 5).Id }, 3, 0));
        b.Click(b.At(5, 5, TinyClient.TreeMiddle));
        b.Click(b.At(8, 6, TinyClient.TreeMiddle), keys: Shift);
        Assert.Equal(2, b.Editor.Selection.Count);
        b.Window.UpdateLayout();
        Assert.Equal(["1", "1", "", "-96", "100"], b.Fields.Select(f => f.Text)); // not their cells
        Assert.Equal("different", b.Field("Fine position").PlaceholderText);
        b.Picture("tiny-two");
        Click(b.Window, b.Field("Fine position"));
        b.Key(Key.Enter); // left as it was
        Assert.Equal("Fine position", b.Editor.UndoName);
        Hand.Type(b.Window, b.Field("Time per picture"), "250");
        b.Key(Key.Enter);
        CoverObject[] both = [(CoverObject)b.Thing(5, 5).Thing, (CoverObject)b.Thing(8, 6).Thing];
        Assert.All(both, c => Assert.Equal(250u, (uint)c.FrameInterval));
        Assert.Equal("Time per picture", b.Editor.UndoName);
        b.Key(Key.Escape);
        b.Key(Key.Z, Ctrl); // one step
        Assert.Equal(100u, (uint)((CoverObject)b.Thing(8, 6).Thing).FrameInterval);
        b.Click(b.At(12, 9, 16), keys: Shift); // a building has none of these
        b.Window.UpdateLayout();
        Assert.Empty(b.Fields);
        return Task.CompletedTask;
    });
}
