using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.Hand;
using static OpenDMap.Tests.PanelHand;

namespace OpenDMap.Tests;

/// <summary>The panel Properties in the window: lines with a box for each number, and what it says about the map.</summary>
public sealed class PropertyPanelTests
{
    private static void Select(WindowFixture b, params IEnumerable<Placed> things) => b.Editor.Selection = [.. things.Select(t => t.Id)];

    [Fact]
    public Task Two_numbers_are_one_step() => WindowFixture.On("plain", (b, _) =>
    {
        b.Key(Key.V);
        Select(b, b.Thing(5, 5));
        Type(b.Window, b.Field("Cell"), "9");
        b.Key(Key.Tab);
        Assert.True(b.Field("Cell", 1).IsFocused);
        Assert.Null(b.Editor.UndoName); // the line isn't done yet
        b.Window.KeyTextInput("7");
        b.Key(Key.Tab);
        Assert.True(b.Field("Stands on").IsFocused);
        Assert.NotNull(b.Thing(9, 7));
        Assert.Equal(["Move Tree"], b.Editor.StepNames);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_mistake_keeps_what_was_typed() => WindowFixture.On("plain", (b, _) =>
    {
        b.Key(Key.V);
        Select(b, b.Thing(5, 5));
        Type(b.Window, b.Field("Cell", 1), "8");
        Type(b.Window, b.Field("Cell"), "600");
        Click(b.Window, b.Field("Stands on"));
        Assert.Equal(("600", "8"), (b.Field("Cell").Text, b.Field("Cell", 1).Text));
        Assert.All((TextBox[])[b.Field("Cell"), b.Field("Cell", 1)], f => Assert.True(DataValidationErrors.GetHasErrors(f)));
        string said = $"0, 0 to {b.State.Cells.Width - 1}, {b.State.Cells.Height - 1}";
        Assert.Single(Read(b.Window).Split('\n'), said);
        Assert.Null(b.Editor.UndoName);
        b.Picture("properties-wrong");
        Type(b.Window, b.Field("Cell"), "6");
        b.Key(Key.Enter);
        Assert.NotNull(b.Thing(6, 8));
        Assert.DoesNotContain(said, Read(b.Window));
        // an empty box is a mistake too, where all have the same number
        Type(b.Window, b.Field("Cell"), "");
        b.Key(Key.Enter);
        Assert.True(DataValidationErrors.GetHasErrors(b.Field("Cell")));
        b.Key(Key.Escape);
        Assert.Equal("6", b.Field("Cell").Text);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Where_things_differ_each_keeps_its_own() => WindowFixture.On("plain", (b, _) =>
    {
        b.Key(Key.V);
        Placed[] two = [b.Thing(5, 5), b.Thing(8, 6)];
        b.Editor.Apply("Fine position", s => ObjectEdits.Nudge(s, new HashSet<int> { two[0].Id }, 3, 0));
        Select(b, two);
        Assert.Equal(("", "–"), (b.Field("Fine position").Text, b.Field("Fine position").PlaceholderText));
        Type(b.Window, b.Field("Fine position", 1), "-50");
        b.Key(Key.Enter);
        var now = two.Select(t => (CoverObject)b.State.Find(t.Id)!.Thing).ToArray();
        Assert.All(now, c => Assert.Equal(50, c.OffsetY));
        Assert.Equal(3, Math.Abs(now[0].OffsetX - now[1].OffsetX));
        return Task.CompletedTask;
    });

    /// <summary>Real maps have pictures that stand on more cells than one would type.</summary>
    [Fact]
    public Task What_a_thing_has_itself_is_never_a_mistake() => WindowFixture.On("plain", (b, _) =>
    {
        b.Key(Key.V);
        Placed[] two = [b.Thing(5, 5), b.Thing(8, 6)];
        b.Editor.Apply("Wide", s => ObjectEdits.Replace(s, two[0].Id, (CoverObject)two[0].Thing with { BaseWidth = 1200 }));
        Select(b, two);
        Type(b.Window, b.Field("Time per picture"), "250");
        b.Key(Key.Enter);
        Type(b.Window, b.Field("Stands on", 1), "3");
        b.Key(Key.Enter);
        var now = two.Select(t => (CoverObject)b.State.Find(t.Id)!.Thing).ToArray();
        Assert.All(now, c => Assert.Equal((250, 3), ((int)c.FrameInterval, c.BaseHeight)));
        Assert.Equal((1200, 1), (now[0].BaseWidth, now[1].BaseWidth));
        Type(b.Window, b.Field("Stands on"), "1201");
        b.Key(Key.Enter);
        Assert.True(DataValidationErrors.GetHasErrors(b.Field("Stands on")));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Nothing_below_it_moves_with_the_selection() => WindowFixture.On("cave", (b, _) =>
    {
        b.Key(Key.V);
        double Layers() => Place(b, Group(b, PanelKind.Layers)).Y;
        double before = Layers();
        Assert.Equal(28 + 166, Group(b, PanelKind.Properties).Bounds.Height);
        foreach (var things in (Placed[][])[[b.State.Objects[0]], [b.State.Objects.Single(p => p.Thing is EffectObject)],
            [b.State.Exits[0]], [.. b.State.Objects.Where(p => p.Thing is CoverObject)], [.. b.State.Objects, .. b.State.Exits]])
        {
            Select(b, things);
            Assert.Equal(before, Layers());
        }
        b.Picture("properties-many");
        return Task.CompletedTask;
    });

    [Fact]
    public Task Two_exits_each_with_its_number() => WindowFixture.On("plain", (b, _) =>
    {
        int before = b.State.Exits.Length;
        foreach (var (x, number) in ((int, string)[])[(6, "11"), (9, "12")])
        {
            b.Key(Key.X);
            b.Click(b.At(x, 13));
            Type(b.Window, b.Field("Number"), number);
        }
        b.Key(Key.Enter);
        Assert.Equal([new Exit(6, 13, 11), new Exit(9, 13, 12)], b.State.Exits.Skip(before).Select(e => e.Thing));
        return Task.CompletedTask;
    });

    [Fact]
    public Task With_nothing_selected_it_is_about_the_map() => PaintWindow.With("mud", async (b, _) =>
    {
        b.Reveal(PanelKind.Properties);
        await b.Settled();
        string size = $"{b.State.Cells.Width} × {b.State.Cells.Height} cells";
        Assert.Contains($"mud\nSize\n{size}\nNumber\n", Read(b.Window));
        Assert.Contains($"File format\n{b.State.Version}", Read(b.Window));
        Assert.DoesNotContain("painted", Read(b.Window));
        b.Picture("properties-map");
        b.Key(Key.T);
        await b.Texture("road000");
        b.Reveal(PanelKind.Properties);
        b.Click(b.At(5, 5));
        Assert.Contains("Ground\npainted", Read(b.Window));
        b.Key(Key.Z, Ctrl);
        Assert.DoesNotContain("painted", Read(b.Window));
    });

    [Fact]
    public Task Every_box_has_a_name() => WindowFixture.On("cave", (b, _) =>
    {
        Select(b, b.State.Objects.Single(p => p.Thing is EffectObject));
        b.Reveal(PanelKind.Properties);
        b.Window.UpdateLayout();
        Assert.Equal(["Position x", "Position y", "Turn x", "Turn y", "Turn z", "Size x", "Size y", "Size z"],
            b.Fields.Select(AutomationProperties.GetName));
        b.Picture("properties-effect");
        return Task.CompletedTask;
    });
}
