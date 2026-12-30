using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using static OpenDMap.Tests.Hand;
using static OpenDMap.Tests.PaintWindow;

namespace OpenDMap.Tests;

/// <summary>The tool Water, its row in Layers and the numbers below that, in the real window.</summary>
public sealed class WaterWindowTests
{
    private static Task WithWater(Func<WindowFixture, TinyClient, Task> test, byte[]? ground = null) => With("mud", test, tiny =>
    {
        tiny.WithWater();
        if (ground is not null)
            tiny.Write("map/puzzle/mud.pul", ground);
    });

    private static async Task Pond(WindowFixture b)
    {
        b.Key(Key.W);
        b.Drag(b.At(4, 12), b.At(10, 12));
        await Idle(b);
    }

    private static uint Tint(WindowFixture b) => b.State.Paint!.Water!.Sources[0].Tint;
    private static LayerRow Row(WindowFixture b, string name) =>
        b.Window.GetVisualDescendants().OfType<LayerRow>().Single(r => r.Text == name);
    private static bool IsLit(WindowFixture b, string button) => b.Get<ToggleButton>(button).IsChecked == true;
    private static string? Tip(WindowFixture b, string name) => ToolTip.GetTip((Control)b.Get<Control>(name).Parent!) as string;

    /// <summary>Drags a slider and says what the last step was while it was held.</summary>
    private static string? Slide(WindowFixture b, string box, params double[] places)
    {
        b.Window.UpdateLayout();
        var slider = b.Window.GetVisualDescendants().OfType<NumberBox>().Single(n => n.Name == box).FindAncestorOfType<NumberRow>()!
            .GetVisualDescendants().OfType<Slider>().Single();
        Point At(double place) => slider.TranslatePoint(new(8 + (slider.Bounds.Width - 16) * place, slider.Bounds.Height / 2),
            b.Window)!.Value;
        b.Down(At(places[0]));
        foreach (double place in places[1..])
            b.Move(At(place), RawInputModifiers.LeftMouseButton);
        string? meanwhile = b.Editor.UndoName;
        b.Up(At(places[^1]));
        return meanwhile;
    }

    [Fact]
    public Task One_drag_makes_water_with_a_sky_and_blocked_cells() => WithWater(async (b, _) =>
    {
        b.Editor.Apply("Delete background", s => LayerEdits.Delete(s, b.Background().Item));
        Assert.Empty(b.State.Layers);
        var before = b.State;
        await Pond(b);
        Assert.Equal(("Paint Water", "Background added"), (b.Editor.UndoName, b.Hint));
        Assert.Equal(WaterEdits.Flat, Shows(b, 7, 12)); // no map of this client has a picture for it
        Assert.True(b.State.Cells[7, 12].IsBlocked);
        Assert.Single(b.State.Layers);
        Assert.True(b.Get<WaterNumbers>("WaterFoot").IsVisible);
        Assert.Equal((20m, -10m), (b.Get<NumberBox>("WaterDriftAcross").Value, b.Get<NumberBox>("WaterDriftDown").Value));
        b.Key(Key.Z, Ctrl);
        Assert.Same(before, b.State);
        Assert.Equal("No background", b.Get<TextBlock>("WaterStill").Text);
        Assert.False(b.Get<Control>("WaterDriftAcross").IsEffectivelyVisible);

        Assert.True(b.Get<CheckBox>("WaterBlocks").IsEffectivelyEnabled);
        b.Type("PaintStrength", "40");
        b.Key(Key.Enter);
        Assert.False(b.Get<CheckBox>("WaterBlocks").IsEffectivelyEnabled);
        b.Type("PaintStrength", "100");
        b.Key(Key.Enter);
        b.Key(Key.D5);
        Assert.False(b.Get<CheckBox>("WaterBlocks").IsChecked);
        await Pond(b);
        Assert.False(b.State.Cells[7, 12].IsBlocked);
    }, WaterFiles.Whole);

    [Fact]
    public Task Water_and_land_are_two_tools() => WithWater(async (b, _) =>
    {
        b.Key(Key.T);
        await b.Texture("road000");
        Assert.Equal((true, false), (IsLit(b, "PaintButton"), IsLit(b, "WaterButton")));
        Hand.Click(b.Window, Row(b, "Water"));
        Assert.Equal((false, true, "Water"), (IsLit(b, "PaintButton"), IsLit(b, "WaterButton"), Tool(b).SourceName));
        Assert.Equal("Left: paint   Right: erase   Shift: line   Alt: take", b.Said);
        Assert.True(Row(b, "Water").IsLit);
        Assert.False(b.Get<Control>("PaintFine").IsEffectivelyVisible);
        Hand.Click(b.Window, Row(b, "Ground"));
        Assert.Equal((true, false, PaintFixture.Road), (IsLit(b, "PaintButton"), IsLit(b, "WaterButton"), Tool(b).Source));

        await b.Texture("Water");
        Assert.True(IsLit(b, "WaterButton"));
        b.Key(Key.D4); // a stamp has a water of its own
        Assert.False(IsLit(b, "WaterButton"));
        b.Key(Key.W);
        Assert.Equal((true, "Water"), (IsLit(b, "WaterButton"), Tool(b).SourceName));
        b.Key(Key.V);
        b.Key(Key.T);
        Assert.Equal(PaintFixture.Road, Tool(b).Source);
    });

    [Fact]
    public Task The_eye_hides_all_the_water() => WithWater(async (b, _) =>
    {
        await Pond(b);
        await Sees(b, 7, 12, Blue);
        b.Key(Key.V);
        b.Key(Key.D1, Shift);
        await Sees(b, 14, 5, Blue); // the map's own
        b.Key(Key.W, Shift);
        Assert.False(b.Get<CheckBox>("WaterBox").IsChecked);
        await Sees(b, 7, 12, Brown);
        await Sees(b, 14, 5, c => !Blue(c));
        Assert.False(Tool(b).SeesWater);
        b.Key(Key.W); // the tool needs to see it
        Assert.Equal((true, true), (b.Get<CheckBox>("WaterBox").IsChecked == true, Tool(b).SeesWater));
        await Sees(b, 7, 12, Blue);
        b.Key(Key.V);
        Assert.False(b.Get<CheckBox>("WaterBox").IsChecked);
    }, WaterFiles.Lake);

    [Fact]
    public Task A_drag_of_a_number_is_one_step() => WithWater(async (b, _) =>
    {
        await Pond(b);
        var (done, usual) = (b.Editor.Done, Tint(b));
        Assert.Equal("Paint Water", Slide(b, "WaterClear", 0.2, 0.4, 0.6, 0.5));
        await Until(() => b.Editor.Done == done + 1, "the step");
        Assert.Equal("Water clear", b.Editor.UndoName);
        Assert.InRange(Tint(b) >> 24, 255 * 0.45, 255 * 0.6);
        b.Editor.Undo();
        Assert.Equal((usual, 20m), (Tint(b), b.Get<NumberBox>("WaterClear").Value));

        b.Press("WaterColour");
        b.Window.UpdateLayout();
        Slide(b, "HueBox", 0.5, 0.2, 0.0);
        Slide(b, "LightnessBox", 0.3, 0.5);
        b.Key(Key.Escape);
        await Until(() => b.Editor.UndoName == "Water colour", "the colour");
        Assert.Equal((done + 1, 0xCCu), (b.Editor.Done, Tint(b) >> 24));
        await Sees(b, 7, 12, c => c.Red > c.Green + 40);
        b.Editor.Undo();
        Assert.Equal((done, usual), (b.Editor.Done, Tint(b)));
    });

    [Fact]
    public Task A_change_still_in_the_box_is_saved() => WithWater(async (b, _) =>
    {
        await Pond(b);
        b.Pickers.SavePlace = Path.Combine(b.Folder, "work.odmap");
        b.Type("WaterClear", "70");
        b.Key(Key.S, Ctrl);
        await Until(() => File.Exists(b.Pickers.SavePlace) && !b.Editor.Unsaved, "the project");
        await b.Ready();
        Assert.Equal("Water clear", b.Editor.UndoName);
        b.Pickers.Project = b.Pickers.SavePlace;
        uint saved = Tint(b);
        b.Key(Key.O, Ctrl);
        await Until(() => b.Editor.UndoName is null, "the project");
        await b.Ready();
        Assert.Equal((saved, 70m), (Tint(b), b.Get<NumberBox>("WaterClear").Value));
    });

    [Fact]
    public Task Another_edit_ends_the_change() => WithWater(async (b, _) =>
    {
        await Pond(b);
        int done = b.Editor.Done;
        b.Press("WaterColour");
        Slide(b, "HueBox", 0.5, 0.2);
        b.Block(2);
        Assert.Equal((done + 2, "Block"), (b.Editor.Done, b.Editor.UndoName));
        b.Editor.Undo();
        Assert.Equal("Water colour", b.Editor.UndoName);
    });

    [Fact]
    public Task The_look_is_chosen_before_there_is_water() => WithWater(async (b, _) =>
    {
        b.Key(Key.W);
        b.Type("WaterClear", "60");
        b.Key(Key.Enter);
        Assert.Null(b.Editor.UndoName);
        uint alpha = Tool(b).Source!.Tint >> 24;
        Assert.Equal(102u, alpha);
        await Pond(b);
        Assert.Equal(alpha, Tint(b) >> 24);
    });

    [Fact]
    public Task A_new_water_leaves_the_old_one_as_it_is() => WithWater(async (b, _) =>
    {
        await Pond(b);
        uint first = Tint(b);
        int done = b.Editor.Done;
        Assert.Equal(1, Looks(b));
        b.Press("NewWater");
        Assert.Equal((2, done), (Looks(b), b.Editor.Done));
        uint second = Tool(b).Source!.Tint;
        Assert.NotEqual(first, second);
        Slide(b, "HueBox", 0.5, 0.2, 0.0);
        b.Key(Key.Escape);
        Assert.Equal((done, first), (b.Editor.Done, Tint(b)));
        Assert.NotEqual(second, second = Tool(b).Source!.Tint);
        b.Drag(b.At(4, 4), b.At(8, 4));
        await Idle(b);
        Assert.Equal((first, second), (Shows(b, 7, 12)!.Tint, Shows(b, 6, 4)!.Tint));

        b.Press("WaterLook0");
        b.Type("WaterClear", "50");
        b.Key(Key.Enter);
        Assert.Equal((128u, second), (Shows(b, 7, 12)!.Tint >> 24, Shows(b, 6, 4)!.Tint));
        Assert.Equal((2, Shows(b, 7, 12)), (Looks(b), Tool(b).Source));
        b.Key(Key.Z, Ctrl);
        Assert.Equal((first, first), (Tool(b).Source!.Tint, Shows(b, 7, 12)!.Tint));
        b.Press("WaterLook1");
        Assert.Equal(second, Tool(b).Source!.Tint);
        b.Key(Key.Z, Ctrl);
        Assert.Equal((2, second), (Looks(b), Tool(b).Source!.Tint)); // still in the hand
        b.Press("WaterLook0");
        Assert.Equal((1, first), (Looks(b), Tool(b).Source!.Tint));
    });

    private static int Looks(WindowFixture b) => b.Window.GetVisualDescendants().OfType<Button>()
        .Count(one => one.Name?.StartsWith("WaterLook", StringComparison.Ordinal) == true);

    [Fact]
    public Task Water_never_stands_still() => WithWater(async (b, _) =>
    {
        await Pond(b);
        foreach (string box in (string[])["WaterDriftAcross", "WaterDriftDown"])
        {
            b.Type(box, "0");
            b.Key(Key.Enter);
        }
        Assert.Equal("Background drift", b.Editor.UndoName);
        var drift = (b.Get<NumberBox>("WaterDriftAcross").Value, b.Get<NumberBox>("WaterDriftDown").Value);
        Assert.Contains(drift, new (decimal?, decimal?)[] { (0, 1), (0, -1), (1, 0) });
    });

    [Fact]
    public Task Water_with_a_picture_of_your_own() => WithWater(async (b, _) =>
    {
        await Pond(b);
        await Import(b, "Texture", Picture(b, "ripples", 64, 64, (x, y) => (x + y) % 9 < 4 ? 0xFF3060C0 : 0xFF4070D0));
        b.Key(Key.W);
        b.Press("WaterPicture");
        await Until(() => b.Entries.Length > 0, "the pictures");
        var entry = b.Entries.Single(e => ((TextBlock)e.Header!).Text == "ripples");
        Hand.Click(b.Window, entry);
        await Until(() => b.Editor.UndoName == "Water picture", "the picture");
        Assert.Equal(b.State.Own.Single().Files, b.State.Paint!.Water!.Sources[0].Paths);
        Assert.Equal(0xCCu, Tint(b) >> 24);
        Assert.NotNull(OwnPictures.WhyNotDelete(b.State, b.State.Own.Single()));
        await Sees(b, 7, 12, Blue);
    });

    [Fact]
    public Task Before_a_still_background_water_is_solid() => With("mud", async (b, _) =>
    {
        b.Key(Key.W);
        Assert.Equal((255u, 0m, "Stands still"),
            (Tool(b).Source!.Tint >> 24, b.Get<NumberBox>("WaterClear").Value, b.Get<TextBlock>("WaterStill").Text));
        await Pond(b);
        Assert.Equal((255u, 1), (Tint(b) >> 24, b.State.Layers.Length));
    }, tiny =>
    {
        tiny.WithWater();
        tiny.Write("map/puzzle/mud.pul", WaterFiles.Whole);
        tiny.Write("map/puzzle/sky.pul", TinyClient.Ground("ani/sky.ani", 20, 14, _ => 0));
    });

    [Fact]
    public Task The_list_of_pictures_marks_the_one_in_use() => WithWater(async (b, _) =>
    {
        b.Key(Key.W);
        b.Press("WaterPicture");
        await Until(() => b.Entries.Length > 0, "the pictures");
        Assert.Equal("lake 01", ((TextBlock)Assert.Single(b.Entries, e => e.IsChecked).Header!).Text);
    }, WaterFiles.Lake);

    [Fact]
    public Task The_maps_own_water_is_taken() => WithWater(async (b, _) =>
    {
        b.Key(Key.W);
        var cells = b.State.Cells;
        b.Press("TakeWater");
        await Until(() => b.Editor.UndoName == "Take Water", "the water");
        await Idle(b);
        Assert.Equal(WaterFiles.Look, Shows(b, 14, 5));
        Assert.True(b.State.Cells.ToArray().SequenceEqual(cells.ToArray()));
        b.Type("WaterClear", "0");
        b.Key(Key.Enter);
        Assert.Equal(255u, Tint(b) >> 24);
        int done = b.Editor.Done;
        b.Press("TakeWater");
        await Until(() => b.Hint == "Nothing to take", "the hint");
        Assert.Equal(done, b.Editor.Done);
    }, WaterFiles.Lake);

    [Fact]
    public Task A_map_without_water_has_none_to_take() => WithWater(async (b, _) =>
    {
        b.Key(Key.W);
        Assert.False(b.Get<Control>("TakeWater").IsVisible);
        await b.OpenMenu("Map");
        Assert.False(b.Entry("Take map's water").IsEffectivelyEnabled);
    });

    [Theory, InlineData(920, 520), InlineData(1400, 860)]
    public Task Its_bar_and_its_numbers_fit(int width, int height) => WithWater(async (b, _) =>
    {
        b.Size(width, height);
        await Pond(b);
        b.Reveal(PanelKind.Layers);
        b.Window.UpdateLayout();
        b.Picture($"water-{width}");
        var panel = b.Get<LayerPanel>("LayerPanel");
        foreach (string name in (string[])["WaterLook0", "NewWater", "WaterColour", "WaterPicture", "WaterClear", "WaterDriftAcross",
            "WaterDriftDown"])
        {
            var control = b.Get<Control>(name);
            double right = control.TranslatePoint(new(control.Bounds.Width, 0), panel)!.Value.X;
            Assert.True(control.IsEffectivelyVisible && right <= panel.Bounds.Width, name);
        }
        var blocks = b.Get<CheckBox>("WaterBlocks");
        Assert.True(blocks.IsEffectivelyVisible && blocks.TranslatePoint(new(blocks.Bounds.Width, 0), b.Window)!.Value.X <= width);
    }, WaterFiles.Lake);
}
