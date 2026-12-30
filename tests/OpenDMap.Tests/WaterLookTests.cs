using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using static OpenDMap.Tests.Hand;
using static OpenDMap.Tests.PaintWindow;
using static OpenDMap.Tests.WaterWindowTests;

namespace OpenDMap.Tests;

/// <summary>Several waters on one map, and which of them is in the hand.</summary>
public sealed class WaterLookTests
{
    private static Button[] Swatches(WindowFixture b) => [.. b.Window.GetVisualDescendants().OfType<Button>()
        .Where(one => one.Name?.StartsWith("WaterLook", StringComparison.Ordinal) == true)];
    private static int Looks(WindowFixture b) => Swatches(b).Length;

    private static Button[] Framed(WindowFixture b) => [.. Swatches(b).Where(s => ((Border)s.Content!).BorderBrush == Colours.Accent)];
    private static uint ColourOf(Button swatch) => ((SolidColorBrush)((Border)swatch.Content!).Background!).Color.ToUInt32() & 0xFFFFFF;

    /// <summary>One at (7, 12), and one of another look at (6, 4), which is in the hand.</summary>
    private static async Task<(PaintSource First, PaintSource Second)> TwoPonds(WindowFixture b)
    {
        await Pond(b);
        b.Press("NewWater");
        b.Key(Key.Escape);
        await SecondPond(b);
        return (Shows(b, 7, 12)!, Shows(b, 6, 4)!);
    }

    private static async Task SecondPond(WindowFixture b)
    {
        b.Drag(b.At(4, 4), b.At(8, 4));
        await Idle(b);
    }

    private static void Hex(WindowFixture b, string digits)
    {
        b.Window.UpdateLayout();
        Hand.Type(b.Window, b.Window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "HexBox"), digits);
    }

    /// <summary>All water that hangs together there.</summary>
    private static async Task Drain(WindowFixture b, int x, int y)
    {
        b.Key(Key.D3);
        b.Click(b.At(x, y), MouseButton.Right);
        await Idle(b);
        Assert.Equal("Erase Water", b.Editor.UndoName);
        b.Key(Key.D1);
    }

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
        b.Type("WaterOpacity", "50");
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

    [Fact]
    public Task Undo_of_making_two_waters_alike_gives_the_hand_its_own_back() => WithWater(async (b, _) =>
    {
        var (first, second) = await TwoPonds(b);
        b.Press("WaterColour");
        Hex(b, $"{first.Tint & 0xFFFFFF:X6}");
        b.Key(Key.Escape);
        Assert.Equal((1, first, "Water colour"), (Looks(b), Tool(b).Source, b.Editor.UndoName));
        b.Key(Key.Z, Ctrl);
        Assert.Equal((2, second), (Looks(b), Tool(b).Source));
        b.Key(Key.Y, Ctrl);
        Assert.Equal((1, first), (Looks(b), Tool(b).Source));
        b.Key(Key.Z, Ctrl);
        b.Press("WaterLook0");
        b.Key(Key.Y, Ctrl);
        b.Key(Key.Z, Ctrl);
        Assert.Equal((2, second), (Looks(b), Tool(b).Source)); // the one that was changed
        b.Key(Key.Y, Ctrl);
        await SecondPond(b);
        int done = b.Editor.Done;
        b.Editor.GoTo(done - 2);
        Assert.Equal((2, second), (Looks(b), Tool(b).Source));
        b.Editor.GoTo(done);
        Assert.Equal((1, first), (Looks(b), Tool(b).Source));
    });

    [Fact]
    public Task A_colour_dragged_over_another_waters_leaves_that_ones_swatch() => WithWater(async (b, _) =>
    {
        var (first, second) = await TwoPonds(b);
        uint colour = ColourOf(Swatches(b)[0]);
        b.Press("WaterColour");
        Hex(b, $"{colour:X6}");
        Assert.Equal("WaterLook1", Assert.Single(Framed(b)).Name);
        Hex(b, "A02030");
        Assert.Equal((colour, 0xA02030u), (ColourOf(Swatches(b)[0]), ColourOf(Swatches(b)[1])));
        Assert.Equal("WaterLook1", Assert.Single(Framed(b)).Name);
        b.Key(Key.Escape);
        Assert.Equal((first, 0xA02030u), (Shows(b, 7, 12), Shows(b, 6, 4)!.Tint & 0xFFFFFF));
        Assert.NotEqual(second, Shows(b, 6, 4));
    });

    [Fact]
    public Task A_water_that_is_all_erased_stays_in_the_hand() => WithWater(async (b, _) =>
    {
        var (first, second) = await TwoPonds(b);
        b.Pickers.SavePlace = b.Pickers.Project = Path.Combine(b.Folder, "work.odmap");
        b.Key(Key.S, Ctrl);
        await Until(() => File.Exists(b.Pickers.SavePlace) && !b.Editor.Unsaved, "the project");
        await b.Ready();
        b.Key(Key.O, Ctrl);
        await Until(() => b.Editor.UndoName is null, "the project");
        await b.Ready();
        b.Key(Key.W);
        Assert.Equal(first, Tool(b).Source);
        await Drain(b, 7, 12);
        Assert.Equal((first, second), (Tool(b).Source, Shows(b, 6, 4)));
        await Pond(b);
        Assert.Equal(first, Shows(b, 7, 12));
    });

    [Fact]
    public Task A_jump_over_a_map_without_water_brings_the_hand_along() => WithWater(async (b, _) =>
    {
        await Pond(b);
        var first = Tool(b).Source;
        b.Press("WaterColour");
        Hex(b, "A02030");
        b.Key(Key.Escape);
        var second = Tool(b).Source;
        await Drain(b, 7, 12);
        await Pond(b);
        int done = b.Editor.Done;
        b.Editor.GoTo(0);
        Assert.Equal(first, Tool(b).Source);
        b.Editor.GoTo(done);
        Assert.Equal((second, second), (Shows(b, 7, 12), Tool(b).Source));
    });

    [Fact]
    public Task A_jump_in_the_history_leaves_the_hand_alone() => WithWater(async (b, _) =>
    {
        await Pond(b);
        var (first, done) = (Shows(b, 7, 12), b.Editor.Done);
        await Drain(b, 7, 12);
        Assert.Null(b.State.Paint?.Water);
        b.Press("NewWater");
        b.Key(Key.Escape);
        await SecondPond(b);
        var second = Shows(b, 6, 4);
        b.Editor.GoTo(done);
        Assert.Equal((first, second), (Shows(b, 7, 12), Tool(b).Source));
        Assert.Equal(2, Looks(b));
    });
}
