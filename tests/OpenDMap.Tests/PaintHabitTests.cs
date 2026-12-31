using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using static OpenDMap.Tests.Hand;
using static OpenDMap.Tests.PaintWindow;

namespace OpenDMap.Tests;

/// <summary>What the hands expect while they paint, in the real window.</summary>
public sealed class PaintHabitTests
{

    private static Task ImportSand(WindowFixture b) => Import(b, "Texture", Picture(b, "sand", 64, 64, (_, _) => 0xFFDDCC88));

    [Theory]
    [InlineData(Key.T, "PaintSize")]
    [InlineData(Key.B, "SizeBox")]
    public Task A_slider_and_a_dragged_name_leave_the_keys_to_the_map(Key tool, string box) => With("mud", (b, _) =>
    {
        b.Key(tool);
        b.Click(b.At(6, 14));
        string? painted = b.Editor.UndoName;
        Assert.NotNull(painted);
        b.Window.UpdateLayout();
        var number = b.Get<NumericUpDown>(box);
        var row = (NumberRow)number.Parent!;
        var (name, slider) = (row.GetVisualDescendants().OfType<TextBlock>().First(), row.Children.OfType<Slider>().Single());
        b.Type(box, "30"); // the keys are in the box until something else is clicked
        Hand.Click(b.Window, slider);
        Assert.InRange((int)number.Value!, 20, 25);
        Assert.True(b.View.IsFocused);
        Hand.Click(b.Window, number);
        var at = name.TranslatePoint(new(5, 10), b.Window)!.Value;
        decimal before = number.Value!.Value;
        b.Drag(at, at + new Point(8, 0));
        Assert.Equal(before + 4, number.Value);
        Assert.True(b.View.IsFocused);
        b.Key(Key.D2);
        Assert.Equal(before + 4, number.Value);
        b.Key(Key.Z, Ctrl);
        Assert.Null(b.Editor.UndoName);
        b.KeyDown(Key.Space);
        Assert.True(b.View.SpaceHeld);
        b.KeyUp(Key.Space);

        b.Key(Key.D1);
        Hand.Click(b.Window, number.GetVisualDescendants().OfType<TextBox>().Single()); // here somebody types
        Assert.True(number.IsKeyboardFocusWithin);
        return Task.CompletedTask;
    });

    [Fact]
    public Task What_a_tool_changes_shows_again_when_it_changes_it() => With("mud", (b, _) =>
    {
        foreach (var (tool, box) in ((Key, string)[])[(Key.T, "GroundBox"), (Key.B, "BlockedBox"), (Key.E, "HeightsBox"),
            (Key.G, "GroundTypesBox")])
        {
            b.Key(tool);
            var layer = b.Get<CheckBox>(box);
            Assert.True(layer.IsChecked);
            layer.IsChecked = false;
            b.Move(b.At(8, 12));
            Assert.False(layer.IsChecked);
            b.Click(b.At(8, 12));
            Assert.True(layer.IsChecked);
        }
        return Task.CompletedTask;
    });

    [Theory, InlineData("mud", "blend"), InlineData("blend", "mud")]
    public Task An_imported_texture_goes_to_the_next_map(string from, string to) => With(from, async (b, _) =>
    {
        await ImportSand(b);
        b.Pickers.Over = true; // don't save
        b.Reveal(PanelKind.Maps);
        await b.Open(to);
        Assert.Equal((ToolKind.Paint, "sand"), (b.Map.Tools.Kind, Tool(b).SourceName));
        Assert.True(b.InFront(PanelKind.Maps));
        Assert.Empty(b.State.Own);
        b.Click(b.At(6, 14));
        Assert.Equal("Paint sand", b.Editor.UndoName);
        Assert.Equal(Tool(b).Source, Shows(b, 6, 14));
        Assert.Equal("sand", b.State.Own.Single().Name);
        Assert.Empty(OwnFiles.Needed(b.State, b.Map.Files).Missing);
        b.Key(Key.Z, Ctrl);
        Assert.Empty(b.State.Own);
    });

    [Theory, InlineData(Key.D1), InlineData(Key.D2), InlineData(Key.D3)]
    public Task An_import_that_was_undone_comes_back_with_what_it_paints(Key shape) => With("blend", async (b, _) =>
    {
        await ImportSand(b);
        b.Key(Key.Z, Ctrl);
        Assert.Empty(b.State.Own);
        b.Key(shape);
        b.Click(b.At(6, 14));
        await Idle(b);
        Assert.EndsWith(" sand", b.Editor.UndoName);
        Assert.Equal("sand", b.State.Own.Single().Name);
        Assert.Equal("sand", b.Get<TexturePanel>("Textures").NameOf(Tool(b).Source));
    });

    [Fact]
    public Task An_object_and_a_stamp_come_back_too() => With("mud", async (b, _) =>
    {
        string file = Picture(b, "bush", 32, 32, (_, _) => 0xFF228833);
        await Import(b, "Object", file);
        b.Key(Key.Z, Ctrl);
        b.Click(b.At(6, 14));
        Assert.Equal((OwnKind.Object, "bush"), (b.State.Own.Single().Kind, b.State.Own.Single().Name));
        await Import(b, "Stamp", file);
        b.Key(Key.Z, Ctrl);
        Assert.Single(b.State.Own);
        b.Click(b.At(8, 14));
        Assert.Equal("Stamp", b.Editor.UndoName);
        Assert.Equal([OwnKind.Object, OwnKind.Picture], b.State.Own.Select(t => t.Kind));
    });

    [Fact]
    public Task The_same_picture_is_there_only_once() => With("mud", async (b, _) =>
    {
        await ImportSand(b);
        var first = b.State;
        await ImportSand(b);
        Assert.Same(first, b.State);
        Assert.Equal("sand", Tool(b).SourceName);
    });

    [Fact]
    public Task Before_all_textures_are_known_the_ground_gives_one() => With("mud", (b, _) =>
    {
        var textures = b.Get<TexturePanel>("Textures").Textures!;
        b.Window.Painting.Textures = null;
        b.Key(Key.T);
        string path = Assert.Single(Tool(b).Source!.Paths);
        var family = textures.On(b.State, b.Map.Ground)[0];
        Assert.Contains(path, family.Paths);
        b.Click(b.At(6, 14));
        Assert.StartsWith("Paint ", b.Editor.UndoName);
        b.Window.Painting.Textures = textures;
        Assert.Equal((family.Paths, family.Name), (Tool(b).Source!.Paths, Tool(b).SourceName));

        // a ground without any
        b.Window.Painting.Textures = null;
        (Tool(b).Source, Tool(b).SourceName) = (null, "");
        b.Click(b.At(8, 14));
        Assert.Equal("Still reading the textures", b.Said);
        b.Window.Painting.Textures = textures;
        b.Click(b.At(8, 14));
        Assert.StartsWith("Paint ", b.Editor.UndoName);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_stamp_without_a_drag_or_a_tick() => With("mud", (b, _) =>
    {
        b.Key(Key.T);
        b.Key(Key.D4);
        b.Click(b.At(6, 6));
        Assert.Null(Tool(b).Pick);
        b.Drag(b.At(4, 4), b.At(9, 9));
        var pick = Tool(b).Pick;
        Assert.NotNull(pick);
        b.Click(b.At(6, 6), keys: Alt);
        Assert.Same(pick, Tool(b).Pick);
        foreach (var key in (Key[])[Key.D5, Key.D6, Key.D7])
            b.Key(key);
        b.Click(b.At(6, 14));
        Assert.Equal("Nothing ticked", b.Said);
        Assert.Null(b.Editor.UndoName);
        b.Key(Key.D5);
        b.Click(b.At(6, 14));
        Assert.Equal("Stamp", b.Editor.UndoName);
        return Task.CompletedTask;
    });

    [Fact]
    public Task What_was_painted_with_comes_first() => With("blend", async (b, _) =>
    {
        b.Key(Key.T);
        foreach (string name in (string[])["road000", "grass000"])
        {
            string? before = First(b);
            await b.Texture(name);
            b.Click(b.At(6, 14));
            Assert.Equal(before, First(b)); // the next one is where it was
            b.Key(Key.V);
            b.Key(Key.T);
            Assert.Equal(name, First(b));
        }
    });

    [Fact]
    public Task The_search_in_the_header_has_the_keys_while_one_types() => With("blend", (b, _) =>
    {
        b.Key(Key.T);
        var panel = b.Get<TexturePanel>("Textures");
        foreach (string text in (string[])["road", "gra"])
        {
            b.Key(Key.F, Ctrl);
            b.Window.KeyTextInput(text);
        }
        b.Window.UpdateLayout();
        Assert.Equal(["Empty", "Original", "Water", "grass000"], Browser.Names(panel));
        b.Window.Workspaces.Reveal(PanelKind.Library, open: false); // the program doesn't take it away
        Assert.True(b.InFront(PanelKind.Textures));
        Hand.Click(b.Window, panel.Tools.Search);
        b.Key(Key.B);
        Assert.Equal(ToolKind.Paint, b.Map.Tools.Kind);
        b.Key(Key.Escape);
        b.Key(Key.B);
        Assert.Equal(ToolKind.Blocked, b.Map.Tools.Kind);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_scrolled_list_waits_with_what_was_used() => With("blend", async (b, _) =>
    {
        b.Key(Key.T);
        await b.Texture("grass000");
        b.Click(b.At(6, 14));
        await b.Texture("road000");
        b.Get<TexturePanel>("Textures").TileSize = 160; // so that there is something to scroll
        b.Size(620, 760);
        var list = Browser.Grid(b.Get<TexturePanel>("Textures"));
        list.Offset = new(0, 10);
        b.Window.UpdateLayout();
        Assert.Equal(10, list.Offset.Y);
        b.Click(b.At(6, 14));
        Assert.Equal(10, list.Offset.Y);
        list.Offset = default;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        b.Window.UpdateLayout();
        Assert.Equal("road000", First(b));
    });

    private static string? First(WindowFixture b)
    {
        var panel = b.Get<TexturePanel>("Textures");
        Browser.Grid(panel).Offset = default;
        Dispatcher.UIThread.RunJobs();
        b.Window.UpdateLayout();
        return Browser.Names(panel)[3]; // behind Empty, Original and Water
    }

    [Fact]
    public Task Wide_sides_give_way_in_a_small_window() => With("mud", (b, _) =>
    {
        b.Size(1700);
        b.WideSides();
        b.Size(920, 520);
        foreach (string name in (string[])["ExportButton", "InstallButton", "MenuBar", "ZoomText", "SavedText"])
            Assert.True(b.Get<Control>(name).TranslatePoint(new(b.Get<Control>(name).Bounds.Width, 0), b.Window)!.Value.X <= 920, name);
        Assert.True(b.View.Bounds.Width >= 300);
        b.Picture("wide-sides");
        b.Size(1700);
        Assert.Equal(1700 - 44 - 2 * 600, b.View.Bounds.Width);
        return Task.CompletedTask;
    });
}
