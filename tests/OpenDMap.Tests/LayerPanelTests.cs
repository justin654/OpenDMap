using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using static OpenDMap.Tests.Hand;
using static OpenDMap.Tests.LayerHelpers;

namespace OpenDMap.Tests;

/// <summary>The panel Layers by itself, above all what it does with backgrounds.</summary>
public sealed class LayerPanelTests
{
    /// <summary>The panel in a column of 250 on a map of its own, and what the window does with its events.</summary>
    private sealed class PanelFixture : IDisposable
    {
        public readonly TinyClient Tiny = TinyClient.WithGrounds(TinyKind.Json);
        public readonly LayeredFiles Files;
        public readonly Thumbnails Pictures;
        public readonly MapEditor Editor;
        public readonly LayerPanel Panel;
        public readonly ShownLayers Shown = new() { On = MapLayers.Pictures | MapLayers.Exits };
        public readonly Window Window;
        public readonly List<string> Told = [];

        public PanelFixture(MapState map, int height = 560)
        {
            Files = new(Tiny.Open(), new Dictionary<string, byte[]>());
            foreach (string name in (string[])["a", "b", "c"])
                Tiny.Write($"map/puzzle/{name}.pul", TinyClient.Ground("ani/sky.ani", 4, 3, _ => 0));
            Pictures = new(Files);
            Editor = new(map);
            Panel = new() { Shown = Shown, Files = Files, Pictures = Pictures, PieceSize = 128, Map = map };
            Editor.Changed += () => Panel.Map = Editor.State;
            Panel.AddWanted += () => Do("add", s => LayerEdits.Add(s, "map/puzzle/sky.pul"));
            Panel.ChangeWanted += item => Do("change", s => LayerEdits.Change(s, item, "map/puzzle/sky.pul"));
            Panel.DeleteWanted += item => Do("delete", s => LayerEdits.Delete(s, item));
            Panel.MoveWanted += (layer, by) => Do($"move {by}", s => LayerEdits.Move(s, layer, by));
            Panel.SpeedChanged += (layer, across, down) => Do($"speed {across} {down}", s => LayerEdits.SetSpeed(s, layer, across, down));
            Panel.RollChanged += (item, across, down) =>
            {
                var ground = (PieceGround)Files.ReadGround(((BackgroundObject)Editor.State.Find(item)!.Thing).File.Value)!;
                var (path, file) = LayerEdits.WithRoll(ground, across, down);
                Files.Add(new Dictionary<string, byte[]> { [path] = file });
                Do($"roll {across} {down}", s => LayerEdits.Change(s, item, path));
            };
            Panel.Entered += () => Told.Add("entered");
            Panel.ToolWanted += (tool, water) => Told.Add(water ? "Water" : $"{tool}");
            DockPanel.SetDock(Panel.HeadTools, Dock.Top);
            Window = new() { Width = 250, Height = height, Content = new DockPanel { Children = { Panel.HeadTools, Panel } } };
            Window.Show();
            Window.UpdateLayout();
        }

        private void Do(string what, Func<MapState, MapState> edit)
        {
            Told.Add(what);
            Editor.Apply(what, edit);
        }

        public LayerRow[] Rows => [.. Window.GetVisualDescendants().OfType<LayerRow>()];
        public LayerRow Row(string name) => Rows.Single(r => r.Text == name);
        public CheckBox Eye(string name) => Row(name).Eye;
        public ScrollViewer List => Panel.Children.OfType<ScrollViewer>().Single();
        public NumericUpDown Box(string name) => Named<NumericUpDown>(Window, name);
        public NumberRow Number(string name) => Box(name).FindAncestorOfType<NumberRow>()!;
        public bool Can(string button) => Named<Button>(Window, button).IsEnabled;
        public string? Tip(string name) => ToolTip.GetTip(Named<Control>(Window, name)) as string;
        /// <summary>What stands in the list below the ground types, from its top; [ ] around the row that is lit.</summary>
        public string Lines
        {
            get
            {
                Window.UpdateLayout();
                return string.Join(", ", Rows.Skip(7).Select(r => r.IsLit ? $"[{r.Text}]" : r.Text));
            }
        }
        public Point At(LayerRow row, double down = 0.5) => row.TranslatePoint(new(100, row.Bounds.Height * down), Window)!.Value;
        public void Click(string button) => Hand.Click(Window, Named<Button>(Window, button));
        public void Pick(string name) => Hand.Click(Window, Row(name).GetVisualDescendants().OfType<TextBlock>().First());
        public void Type(string box, string text) => Hand.Type(Window, Box(box).GetVisualDescendants().OfType<TextBox>().Single(), text);

        public void Dispose()
        {
            Window.Close();
            Pictures.Dispose();
            Tiny.Dispose();
        }
    }

    [Fact]
    public Task The_list_shows_what_lies_over_what() => Headless.Run(() =>
    {
        using var b = new PanelFixture(Map(1006, 0, 1, 3));
        Assert.Equal("Standing objects, Lying objects, c, Water, Ground, b, a", b.Lines);
        Headless.Shoot(b.Window, "backgrounds");
        b.Panel.Map = Map(1004, 0);
        Assert.Equal("Standing objects, Lying objects, Water, Ground, a", b.Lines);
        b.Panel.Map = null;
        Assert.Equal("Standing objects, Lying objects, Water, Ground", b.Lines);
        Assert.Equal(("No map open", "No background chosen"), (b.Tip("AddBackground"), b.Tip("DeleteBackground")));
        Assert.False(b.Can("AddBackground") || b.Can("DeleteBackground"));
        Assert.All(b.Panel.Acts(), act => Assert.Equal("No background chosen", act.WhyNot()));
        Assert.All(b.Rows, row => Assert.Null(row.Number));
        b.Panel.Map = Map(1004);
        Assert.Equal((true, "Add background  Ctrl+B", false),
            (b.Can("AddBackground"), b.Tip("AddBackground"), b.Can("DeleteBackground")));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Backgrounds_are_added_moved_and_taken_away() => Headless.Run(() =>
    {
        using var b = new PanelFixture(Map(1006));
        b.Click("AddBackground");
        Assert.Equal("Standing objects, Lying objects, Water, Ground, [sky]", b.Lines); // the new one is chosen
        Assert.Equal((false, "Behind all"), (b.Can("BackgroundDown"), b.Tip("BackgroundDown")));
        b.Click("BackgroundUp");
        b.Click("BackgroundUp");
        Assert.Equal("Standing objects, [sky], Lying objects, Water, Ground", b.Lines);
        b.Click("BackgroundUp");
        Assert.Equal("[sky], Standing objects, Lying objects, Water, Ground", b.Lines);
        Assert.Equal((false, "In front of all"), (b.Can("BackgroundUp"), b.Tip("BackgroundUp")));
        b.Click("BackgroundDown");
        b.Editor.Undo();
        Assert.Equal("[sky], Standing objects, Lying objects, Water, Ground", b.Lines);
        b.Click("DeleteBackground");
        Assert.Equal("Standing objects, Lying objects, Water, Ground", b.Lines);
        b.Editor.Undo();
        Assert.Equal("[sky], Standing objects, Lying objects, Water, Ground", b.Lines);
        Assert.Equal(["add", "move 1", "move 1", "move 1", "move -1", "delete"], b.Told);
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_keys_of_the_list() => Headless.Run(() =>
    {
        using var b = new PanelFixture(Map(1004, 0, 1, 3));
        Assert.Equal("Standing objects, Lying objects, c, Water, Ground, b, a", b.Lines);
        b.Pick("c");
        Press(b.Window, Key.Down); // over the ground
        Assert.Equal("Standing objects, Lying objects, c, Water, Ground, [b], a", b.Lines);
        Press(b.Window, Key.Up, RawInputModifiers.Alt);
        Assert.Equal("Standing objects, Lying objects, c, [b], Water, Ground, a", b.Lines);
        Press(b.Window, Key.Up, RawInputModifiers.Alt); // the keys are still with the list
        Assert.Equal("Standing objects, Lying objects, [b], c, Water, Ground, a", b.Lines);
        Press(b.Window, Key.Down, RawInputModifiers.Alt);
        Press(b.Window, Key.Delete);
        Assert.Equal("Standing objects, Lying objects, c, Water, Ground, [a]", b.Lines); // the one that came to its place
        Press(b.Window, Key.Down, RawInputModifiers.Alt); // it is the last
        Assert.Equal(["move 1", "move 1", "move -1", "delete"], b.Told);
        Press(b.Window, Key.Delete);
        Press(b.Window, Key.Delete);
        Assert.Equal("Standing objects, Lying objects, Water, Ground", b.Lines);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_layer_with_several_has_one_frame_and_one_speed() => Headless.Run(async () =>
    {
        using var b = new PanelFixture(Map(1004, [Layer(1004, 0, Back("a"), Back("b"), Fire(1004), Back("c")),
            Layer(1004, 1, Back("sky"))]));
        Assert.Equal("Standing objects, Lying objects, Water, Ground, sky, c, b, a", b.Lines); // within a layer the last one is in front
        b.Pick("b");
        Headless.Shoot(b.Window, "backgrounds-several");
        b.Click("BackgroundUp");
        Assert.Equal("Standing objects, Lying objects, Water, Ground, c, [b], a, sky", b.Lines);
        b.Type("SpeedDown", "20");
        await Until(() => b.Told.Contains("speed 30 20"), "the speed");
        b.Click("DeleteBackground");
        Assert.Equal("Standing objects, Lying objects, Water, Ground, c, [a], sky", b.Lines);
        Assert.Equal((2, 30, 20),
            (b.Editor.State.Layers.Length, b.Editor.State.Layers[1].Info.MoveRateX, b.Editor.State.Layers[1].Info.MoveRateY));
    });

    [Fact]
    public Task Numbers_are_told_once_after_a_pause() => Headless.Run(async () =>
    {
        using var b = new PanelFixture(Map(1004, 0, 1));
        b.Pick("b");
        Assert.Equal((31m, 100m, 0m), (b.Box("SpeedAcross").Value, b.Box("SpeedDown").Value, b.Box("DriftAcross").Value));
        b.Type("SpeedAcross", "145");
        Assert.Empty(b.Told);
        await Until(() => b.Told.Count > 0, "the speed");
        Assert.Equal(["speed 145 100"], b.Told);

        // at once with Enter, with the next click and with the other pair of numbers; at most 200
        b.Type("SpeedAcross", "999");
        Press(b.Window, Key.Enter);
        Assert.Equal(["speed 200 100", "entered"], b.Told[1..]);
        b.Type("SpeedDown", "50");
        b.Pick("a");
        Assert.Equal("speed 200 50", b.Told[^1]);
        // the one chosen before
        Assert.Equal((200, 50), (b.Editor.State.Layers[1].Info.MoveRateX, b.Editor.State.Layers[1].Info.MoveRateY));
        Assert.Equal((30m, "Standing objects, Lying objects, Water, Ground, b, [a]"), (b.Box("SpeedAcross").Value, b.Lines));
        b.Type("SpeedDown", "60");
        b.Type("DriftDown", "-70");
        Assert.Equal("speed 30 60", b.Told[^1]);
        b.Click("BackgroundUp");
        Assert.Equal(["roll 0 -70", "move 1"], b.Told[^2..]);
        Assert.Equal("Standing objects, Lying objects, Water, Ground, [sky], b", b.Lines); // by its table

        // left empty, the number that counts comes back
        int told = b.Told.Count;
        b.Type("SpeedAcross", "");
        b.Pick("sky");
        Assert.Equal((told, 30m), (b.Told.Count, b.Box("SpeedAcross").Value));

        // Undo meanwhile: what was waiting belonged to a map that is gone
        b.Type("SpeedAcross", "77");
        b.Editor.Undo();
        Assert.Equal(30m, b.Box("SpeedAcross").Value);
        await Task.Delay(600, Stop);
        Assert.Equal(told, b.Told.Count);

        // before a save, and with the tab
        b.Type("SpeedAcross", "66");
        b.Panel.Finish();
        b.Panel.Finish();
        Assert.Equal((told + 1, "speed 66 60"), (b.Told.Count, b.Told[^1]));
        b.Type("SpeedAcross", "88");
        b.Window.Content = null;
        Assert.Equal("speed 88 60", b.Told[^1]);
    });

    [Fact]
    public Task Holding_a_button_of_a_number_is_one_step() => Headless.Run(async () =>
    {
        using var b = new PanelFixture(Map(1004, 0));
        b.Pick("a");
        Hand.Click(b.Window, b.Box("DriftAcross"));
        for (int i = 0; i < 30; i++)
            Press(b.Window, Key.Up);
        Assert.Empty(b.Told);
        await Until(() => b.Told.Count > 0, "the movement");
        Assert.Equal(["roll 30 0"], b.Told);
        Assert.Single(b.Files.Added);
        b.Editor.Undo();
        Assert.Equal((0m, null), (b.Box("DriftAcross").Value, b.Editor.UndoName));
    });

    [Fact]
    public Task A_number_that_is_dragged_waits_for_the_button() => Headless.Run(async () =>
    {
        using var b = new PanelFixture(Map(1004, 0));
        b.Pick("a");
        b.Window.UpdateLayout();
        var name = b.Number("SpeedAcross").Children[0].TranslatePoint(new(10, 10), b.Window)!.Value;
        b.Window.MouseDown(name, MouseButton.Left);
        for (int i = 1; i <= 20; i++)
            b.Window.MouseMove(name + new Point(i, 0), RawInputModifiers.LeftMouseButton);
        Assert.NotEqual(30m, b.Box("SpeedAcross").Value);
        await Task.Delay(700, Stop); // a rest, longer than the pause that ends typing
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(b.Told);
        Press(b.Window, Key.Escape);
        b.Window.MouseUp(name + new Point(20, 0), MouseButton.Left);
        await Task.Delay(700, Stop);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((30m, null), (b.Box("SpeedAcross").Value, b.Editor.UndoName));
        Assert.Equal(["entered"], b.Told);
    });

    [Fact]
    public Task Only_what_can_move_has_numbers_for_it() => Headless.Run(() =>
    {
        using var b =
            new PanelFixture(Map(1004, [Layer(1004, 0, Back("sky")) with { MoveRateX = 0, MoveRateY = 250 }, Layer(1004, 1, Back("gone")),
            Layer(1004, 2, Back("broken"))]));
        b.Tiny.Write("map/puzzle/broken.pul", [1, 2, 3]);
        Assert.Equal("Standing objects, Lying objects, Water, Ground, broken, gone, sky", b.Lines);
        b.Pick("broken");
        Assert.Equal((("Missing", false), ("Speed across", true), 100m), (Off("DriftAcross"), Off("SpeedAcross"), b.Box("SpeedDown").Value));
        b.Pick("gone");
        Assert.Equal(("Missing", false), Off("DriftDown"));
        b.Pick("sky");
        Assert.Equal("0/250 %", b.Row("sky").Number);
        Assert.Equal((20m, ("Speed is 0", false)), (b.Box("DriftAcross").Value, Off("DriftAcross")));
        Assert.Equal((-10m, ("Drift down", true)), (b.Box("DriftDown").Value, Off("DriftDown")));
        Assert.Equal(250m, b.Box("SpeedDown").Value); // more than one can set, but the file has it
        Assert.Empty(b.Told);
        return Task.CompletedTask;

        (string? Why, bool Works) Off(string box) => (ToolTip.GetTip(b.Number(box)) as string, b.Box(box).IsEffectivelyEnabled);
    });

    [Theory, InlineData(250, 560), InlineData(220, 560), InlineData(220, 230)]
    public Task Nothing_is_cut_off(int width, int height) => Headless.Run(() =>
    {
        using var b = new PanelFixture(Map(1006,
            [.. Enumerable.Range(0, 9).Select(i => Layer(1006, i, Back("abc"[i % 3].ToString())))]), height);
        b.Window.Width = width;
        b.Window.UpdateLayout();
        Hand.Click(b.Window, b.Rows[^1]); // it is still in view when the foot has come
        b.Type("DriftDown", "-500");
        Headless.Shoot(b.Window, $"layers-{width}x{height}");
        string[] names = ["AddBackground", "DeleteBackground", "BackgroundUp", "BackgroundDown", "ChangeBackground", "SpeedAcross",
            "SpeedDown", "DriftAcross", "DriftDown"];
        Rect[] places = [.. names.Select(n => Place(Named<Control>(b.Window, n))), Place(b.List)];
        Assert.All(places, p => Assert.True(p.X >= 0 && p.Right <= width && p.Bottom <= height && p.Height > 20, p.ToString()));
        Assert.All(places, p => Assert.All(places.Where(o => o != p), o => Assert.False(o.Intersects(p), $"{o} {p}")));
        foreach (string name in names[4..]) // the text has all the room it wants
        {
            var text = Named<Control>(b.Window, name).GetVisualDescendants().OfType<Control>().First(c => c is TextBlock or TextPresenter);
            var layout = text is TextBlock block ? block.TextLayout : ((TextPresenter)text).TextLayout;
            Assert.True(layout.WidthIncludingTrailingWhitespace <= text.Bounds.Width + 0.5, name);
        }
        Assert.True(places[^1].Contains(Place(b.Rows[^1])), "the chosen row");
        return Task.CompletedTask;

        Rect Place(Control c) => new(c.TranslatePoint(new(), b.Window)!.Value, c.Bounds.Size);
    });

    [Fact]
    public Task A_drag_to_any_place_is_one_step() => Headless.Run(() =>
    {
        // from the back: a, b, ground, lying, c, standing, d
        using var b = new PanelFixture(Map(1006, 0, 1, 4, 6));
        const string before = "d, Standing objects, c, Lying objects, Water, Ground, b, a";
        Assert.Equal(before, b.Lines);
        string[] rest = before.Split(", ")[..^1];
        for (int place = 0; place < rest.Length; place++)
        {
            if (rest[place] == "Ground")
                continue; // nothing comes between it and its water
            Drag("a", b.At(b.Row(rest[place]), 0.2));
            Assert.Equal(string.Join(", ", (string[])[.. rest[..place], "[a]", .. rest[place..]]), b.Lines);
            Assert.StartsWith("move", b.Editor.UndoName);
            b.Editor.Undo();
            Assert.Equal((before, (string?)null), (b.Lines.Replace("[a]", "a"), b.Editor.UndoName));
        }
        Drag("d", b.At(b.Row("a"), 0.9));
        Assert.Equal("Standing objects, c, Lying objects, Water, Ground, b, a, [d]", b.Lines);
        b.Editor.Undo();

        // beside its own place nothing changes, and Esc ends it
        int told = b.Told.Count;
        Drag("a", b.At(b.Row("a"), 0.9));
        Drag("a", b.At(b.Row("b"), 0.8));
        Drag("a", b.At(b.Row("a"), 0.6)); // no more than a click that shook
        Hold("a", b.At(b.Row("d")));
        Assert.True(Line(b).IsVisible);
        Headless.Shoot(b.Window, "layers-drag");
        Press(b.Window, Key.Escape);
        Assert.False(Line(b).IsVisible);
        b.Window.MouseUp(b.At(b.Row("d")), MouseButton.Left);
        Assert.Equal((told, before.Replace(", a", ", [a]")), (b.Told.Count, b.Lines));
        return Task.CompletedTask;

        void Hold(string name, Point to)
        {
            var from = b.At(b.Row(name));
            b.Window.MouseMove(from);
            b.Window.MouseDown(from, MouseButton.Left);
            b.Window.MouseMove(from + (to - from) / 2, RawInputModifiers.LeftMouseButton);
            b.Window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        }
        void Drag(string name, Point to)
        {
            Hold(name, to);
            b.Window.MouseUp(to, MouseButton.Left);
        }
    });

    private static Border Line(PanelFixture b) => (Border)((Panel)b.Rows[0].Parent!.Parent!).Children[1];

    [Fact]
    public Task Below_1006_nothing_comes_between_standing_and_lying_objects() => Headless.Run(() =>
    {
        using var b = new PanelFixture(Map(1004, 0));
        Assert.Equal("Standing objects, Lying objects, Water, Ground, a", b.Lines);
        var from = b.At(b.Row("a"));
        b.Window.MouseDown(from, MouseButton.Left);
        List<double> lines = [];
        for (double y = b.At(b.Row("Standing objects"), 0).Y; y < b.At(b.Row("a"), 1).Y; y += 2)
        {
            b.Window.MouseMove(new(from.X, y), RawInputModifiers.LeftMouseButton);
            if (Line(b) is { IsVisible: true } line)
                lines.Add(line.Margin.Top + 1);
        }
        Assert.Equal([b.Row("Standing objects").Bounds.Top, b.Row("Water").Bounds.Top], lines.Distinct());
        var to = b.At(b.Row("Standing objects"), 0.1);
        b.Window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        b.Window.MouseUp(to, MouseButton.Left);
        Assert.Equal("[a], Standing objects, Lying objects, Water, Ground", b.Lines);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_drag_scrolls_to_what_is_out_of_view() => Headless.Run(async () =>
    {
        using var b = new PanelFixture(Map(1006, 0, 1, 2), height: 260);
        b.Pick("a");
        Assert.True(b.List.Offset.Y > 100);
        var (from, to) = (b.At(b.Row("a")), b.List.TranslatePoint(new(100, 4), b.Window)!.Value);
        b.Window.MouseMove(from);
        b.Window.MouseDown(from, MouseButton.Left);
        b.Window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        await Until(() => b.List.Offset.Y == 0, "the top of the list");
        b.Window.MouseUp(to, MouseButton.Left);
        Assert.Equal("[a], Standing objects, Lying objects, Water, Ground, c, b", b.Lines);
        Assert.Single(b.Told);
        var seen = new Rect(b.List.TranslatePoint(new(), b.Window)!.Value, b.List.Bounds.Size);
        Assert.True(seen.Contains(b.At(b.Row("a"))), "the row that was dragged");
    });

    [Fact]
    public Task Each_background_has_an_eye() => Headless.Run(() =>
    {
        using var b = new PanelFixture(Map(1004, 0, 1, 2));
        Hand.Click(b.Window, b.Eye("b"));
        Assert.Equal((true, false, true), (b.Eye("a").IsChecked, b.Eye("b").IsChecked, b.Eye("c").IsChecked));
        Assert.Single(b.Shown.Hidden);
        Assert.Equal((0, false), (b.Told.Count, b.Row("b").IsLit)); // that didn't choose it
        b.Shown.Switch(MapLayers.Backgrounds);
        Assert.All("abc", c => Assert.False(b.Eye($"{c}").IsChecked));
        b.Shown.Switch(MapLayers.Backgrounds);
        Assert.Equal((true, false), (b.Eye("a").IsChecked, b.Eye("b").IsChecked));
        b.Shown.Switch(MapLayers.Backgrounds);
        Hand.Click(b.Window, b.Eye("c")); // only this one now
        Assert.Equal((false, false, true), (b.Eye("a").IsChecked, b.Eye("b").IsChecked, b.Eye("c").IsChecked));
        Headless.Shoot(b.Window, "layers-eyes");
        Hand.Click(b.Window, b.Eye("Ground"));
        Assert.False(b.Shown.On.HasFlag(MapLayers.Ground));
        Assert.Empty(b.Told);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Only_rows_that_a_click_would_light_take_one() => Headless.Run(() =>
    {
        using var b = new PanelFixture(Map(1006, 0));
        foreach (var row in b.Rows)
        {
            b.Window.MouseMove(b.At(row));
            bool light = ReferenceEquals(row.Background, Colours.Hover);
            Hand.Click(b.Window, row);
            Assert.Equal(row.Text is "Water" or "Ground" or "Blocked" or "Heights" or "Ground types" or "a", light);
        }
        Assert.Equal(["Blocked", "Heights", "GroundTypes", "Water", "Paint"], b.Told);
        Assert.True(b.Row("a").IsLit);
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_right_button_has_what_the_foot_has() => Headless.Run(() =>
    {
        using var b = new PanelFixture(Map(1006, 0, 1));
        var at = b.At(b.Row("a"));
        b.Window.MouseMove(at);
        b.Window.MouseDown(at, MouseButton.Right);
        b.Window.MouseUp(at, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        Assert.True(b.Row("a").IsLit);
        var entries = b.Window.GetVisualDescendants().OfType<MenuItem>().ToArray();
        Assert.Equal(["Change background…", "Move background up", "Move background down", "Delete background"],
            entries.Select(e => e.Header));
        Assert.Equal([true, true, false, true], entries.Select(e => e.IsEnabled));
        Headless.Shoot(b.Window, "layers-menu");
        Hand.Click(b.Window, entries[1]);
        Assert.Equal("Standing objects, Lying objects, Water, Ground, [a], b", b.Lines);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Names_come_with_the_library() => Headless.Run(async () =>
    {
        using var b = new PanelFixture(Map(1004, 0));
        b.Tiny.Write("map/puzzle/a.pul", TinyClient.Ground("ani/fog.ani", 4, 3, _ => 0));
        b.Tiny.WriteMap("mud", Map(1004, 0).ToFile(), twin: false);
        b.Pick("a");
        b.Type("DriftDown", "5");
        b.Panel.Finish();
        var row = b.Rows[^1];
        Assert.Equal("fog", row.Text); // by its table
        b.Panel.Library = await Task.Run(() => Library.Gather(b.Tiny.Open(), null, Stop), Stop);
        Assert.Same(row, b.Rows[^1]);
        Assert.Equal(("a", true), (row.Text, row.IsLit)); // by the one it was made from
    });
}
