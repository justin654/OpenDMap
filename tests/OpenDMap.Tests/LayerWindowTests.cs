using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using static OpenDMap.Tests.Hand;
using static OpenDMap.Tests.PaintWindow;

namespace OpenDMap.Tests;

/// <summary>What the panel Layers and the rest of the window have to do with each other.</summary>
public sealed class LayerWindowTests
{
    private static LayerRow[] Rows(WindowFixture b)
    {
        b.Window.UpdateLayout();
        return [.. b.Get<LayerPanel>("LayerPanel").GetVisualDescendants().OfType<LayerRow>()];
    }

    private static LayerRow Row(WindowFixture b, string name) => Rows(b).Single(r => r.Text == name);
    private static string? Lit(WindowFixture b) => Rows(b).SingleOrDefault(r => r.IsLit)?.Text;

    [Fact]
    public Task The_row_of_what_the_hand_works_on_is_lit() => With("mud", (b, _) =>
    {
        Assert.Null(Lit(b)); // the map was only just opened
        foreach (var (key, row) in ((Key, string?)[])[(Key.T, "Ground"), (Key.B, "Blocked"), (Key.E, "Heights"), (Key.G, "Ground types"),
            (Key.X, "Exits"), (Key.V, null), (Key.P, null), (Key.H, null)])
        {
            b.Key(key);
            Assert.Equal(row, Lit(b));
        }
        b.Key(Key.V);
        b.Editor.Selection = [b.State.Objects.First(p => p.Thing is CoverObject).Id];
        Assert.Equal("Standing objects", Lit(b));
        b.Editor.Selection = [b.State.Exits[0].Id];
        Assert.Equal("Exits", Lit(b));
        b.Editor.Selection = [b.State.Exits[0].Id, b.State.Objects.First(p => p.Thing is CoverObject).Id];
        Assert.Null(Lit(b));
        b.Editor.Selection = [];
        b.Window.ToolChoice.Place(new SoundObject());
        Assert.Equal("Sounds", Lit(b));
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_click_on_a_row_takes_its_tool() => With("mud", (b, _) =>
    {
        foreach (var (row, tool) in ((string, ToolKind)[])[("Ground", ToolKind.Paint), ("Blocked", ToolKind.Blocked),
            ("Heights", ToolKind.Heights), ("Ground types", ToolKind.GroundTypes)])
        {
            Hand.Click(b.Window, Row(b, row));
            Assert.Equal((tool, row, true), (b.Map.Tools.Kind, Lit(b), b.View.IsFocused));
        }
        foreach (string row in (string[])["Exits", "Effects", "Sounds", "Grid", "Standing objects", "Lying objects"])
        {
            Hand.Click(b.Window, Row(b, row));
            Assert.Equal((ToolKind.GroundTypes, "Ground types"), (b.Map.Tools.Kind, Lit(b)));
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_background_is_let_go() => With("mud", (b, _) =>
    {
        string sky = b.Background().Text!;
        var thing = b.State.Objects.First(p => p.Thing is CoverObject).Id;
        b.Key(Key.T);
        Take();
        Assert.Equal(ToolKind.Paint, b.Map.Tools.Kind); // the tool stays
        b.Click(b.At(5, 14));
        Assert.Equal("Ground", Lit(b));
        Take();
        b.Key(Key.T);
        Assert.Equal("Ground", Lit(b));
        b.Key(Key.V);
        Take();
        b.Editor.Selection = [thing];
        Assert.Equal("Standing objects", Lit(b));

        // both at once, and Esc takes the background last
        Take();
        Assert.NotEmpty(b.Editor.Selection);
        b.Key(Key.Escape);
        Assert.Equal((0, sky), (b.Editor.Selection.Count, Lit(b)));
        b.Key(Key.Escape);
        Assert.Equal((null, true), (Lit(b), b.View.IsFocused));
        Assert.False(b.Get<Button>("DeleteBackground").IsEnabled);

        // the keys of its row are not for what is selected
        b.Editor.Selection = [thing];
        Take();
        b.Key(Key.Delete);
        Assert.Empty(b.State.Layers);
        Assert.NotNull(b.State.Find(thing));
        return Task.CompletedTask;

        void Take()
        {
            Hand.Click(b.Window, b.Background());
            Assert.Equal(sky, Lit(b));
        }
    });

    [Fact]
    public Task Shift_1_hides_all_backgrounds_and_brings_them_back() => With("mud", (b, _) =>
    {
        var row = b.Background();
        b.Key(Key.D1, Shift);
        Assert.Equal((false, MapLayers.None), (row.Eye.IsChecked, b.Window.Layers.On & MapLayers.Backgrounds));
        b.Key(Key.D1, Shift);
        Assert.True(row.Eye.IsChecked);
        Hand.Click(b.Window, row.Eye);
        Assert.False(row.Eye.IsChecked);
        Assert.Equal([row.Item], b.Window.Layers.Hidden);
        Assert.True(b.Window.Layers.On.HasFlag(MapLayers.Backgrounds));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Slow_work_leaves_only_the_eyes_to_click() => With("mud", async (b, _) =>
    {
        using var go = new ManualResetEventSlim();
        var (slow, row, state) = (b.Get<SlowWork>("Slow"), b.Background(), b.State);
        Hand.Click(b.Window, row);
        var work = slow.Change(b.Map, "Slow", (s, _, stop) =>
        {
            go.Wait(stop);
            return s;
        });
        await Until(() => slow.Runs, "the work");
        foreach (var act in (Action[])[() => Hand.Click(b.Window, Row(b, "Blocked")), () => b.Press("DeleteBackground"),
            () => b.Press("BackgroundUp"), () => b.Key(Key.Up, Alt)])
        {
            b.Window.Hint(null);
            row.Focus();
            act();
            Assert.Equal("Still busy", b.Said);
        }
        Assert.Same(state, b.State);
        Hand.Click(b.Window, row.Eye);
        Assert.False(row.Eye.IsChecked);
        go.Set();
        await work;
    });

    [Fact]
    public Task Nothing_is_made_anew_by_the_mouse_or_a_stroke() => With("mud", async (b, _) =>
    {
        var panel = b.Get<LayerPanel>("LayerPanel");
        var before = Rows(b);
        var map = panel.Map;
        b.Key(Key.B);
        b.Down(b.At(4, 4));
        b.Window.MouseMove(b.At(9, 9), RawInputModifiers.LeftMouseButton);
        Assert.NotSame(map, b.State);
        Assert.Same(map, panel.Map); // only with the end of the stroke
        b.Up(b.At(9, 9));
        await b.Ready();
        Assert.Same(b.State, panel.Map);
        Assert.Equal(before, Rows(b));
    });

    [Theory, InlineData(1400, 860), InlineData(1093, 534), InlineData(920, 520)]
    public Task The_chosen_background_can_be_seen(int width, int height) => With("mud", async (b, _) =>
    {
        b.Size(width, height);
        b.Window.Workspaces.Show(height);
        b.Editor.Selection = [b.State.Objects[0].Id];
        Dispatcher.UIThread.RunJobs();
        Hand.Click(b.Window, b.Background());
        Dispatcher.UIThread.RunJobs();
        b.Window.UpdateLayout();
        b.Picture($"layers-chosen-{width}x{height}");
        var seen = Place(b.Get<LayerPanel>("LayerPanel").Children.OfType<ScrollViewer>().Single());
        Assert.True(seen.Contains(Place(b.Background())), $"{seen} {Place(b.Background())}");
        var foot = Place(b.Get<Button>("ChangeBackground"));
        Assert.True(foot.Bottom <= b.Get<Border>("StatusBar").Bounds.Top && foot.Top >= seen.Bottom, $"{foot}");
        await Task.CompletedTask;

        Rect Place(Visual part) => new(part.TranslatePoint(default, b.Window)!.Value, part.Bounds.Size);
    });
}
