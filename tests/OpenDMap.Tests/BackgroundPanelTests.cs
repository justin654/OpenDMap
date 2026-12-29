using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using static OpenDMap.Tests.Hand;
using static OpenDMap.Tests.LayerHelpers;

namespace OpenDMap.Tests;

/// <summary>The panel with the backgrounds of a map.</summary>
public sealed class BackgroundPanelTests
{
    /// <summary>The panel in a column of 250 on a map of its own, and what the window does with its events.</summary>
    private sealed class PanelFixture : IDisposable
    {
        public readonly TinyClient Tiny = TinyClient.WithGrounds(TinyKind.Json);
        public readonly LayeredFiles Files;
        public readonly Thumbnails Pictures;
        public readonly MapEditor Editor;
        public readonly BackgroundPanel Panel;
        public readonly Window Window;
        public readonly List<string> Told = [];

        public PanelFixture(MapState map, int height = 560)
        {
            Files = new(Tiny.Open(), new Dictionary<string, byte[]>());
            foreach (string name in (string[])["a", "b", "c"])
                Tiny.Write($"map/puzzle/{name}.pul", TinyClient.Ground("ani/sky.ani", 4, 3, _ => 0));
            Pictures = new(Files);
            Editor = new(map);
            Panel = new() { Files = Files, Pictures = Pictures, PieceSize = 128, Map = map };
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
            Window = new() { Width = 250, Height = height, Content = new Border { Classes = { "panel" }, Child = Panel } };
            Window.Show();
            Window.UpdateLayout();
        }

        private void Do(string what, Func<MapState, MapState> edit)
        {
            Told.Add(what);
            Editor.Apply(what, edit);
        }

        public ListBox List => Named<ListBox>(Window, "BackgroundList");
        public NumericUpDown Box(string name) => Named<NumericUpDown>(Window, name);
        public bool Can(string button) => Named<Button>(Window, button).IsEnabled;
        public string? Tip(string name) => ToolTip.GetTip(Named<Control>(Window, name)) as string;
        /// <summary>What stands in the list, from its top; [ ] around the line that is chosen, ( ) around those that can't be.</summary>
        public string Lines
        {
            get
            {
                Window.UpdateLayout();
                return string.Join(", ", List.GetVisualDescendants().OfType<ListBoxItem>()
                    .OrderBy(i => List.IndexFromContainer(i)).Select(i =>
                    i.GetVisualDescendants().OfType<TextBlock>().Single().Text is var text && !i.IsEnabled ? $"({text})" : i.IsSelected
                        ? $"[{text}]" : text));
            }
        }
        public void Click(string button) => Hand.Click(Window, Named<Button>(Window, button));
        public void Pick(string name) => Hand.Click(Window, List.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == name));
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
        Assert.Equal("(Objects and players), (Lying objects), [c], (Ground), b, a", b.Lines);
        Headless.Shoot(b.Window, "backgrounds");
        b.Panel.Map = Map(1004, 0);
        Assert.Equal("(Objects and players), (Ground), [a]", b.Lines);
        b.Panel.Map = null;
        Assert.Equal("", b.Lines);
        Assert.Equal(("No map open", "No background chosen"), (b.Tip("AddBackground"), b.Tip("SpeedAcross")));
        Assert.All((string[])["AddBackground", "ChangeBackground", "DeleteBackground", "BackgroundUp", "BackgroundDown"],
            button => Assert.False(b.Can(button)));
        b.Panel.Map = Map(1004);
        Assert.Equal("(Objects and players), (Ground)", b.Lines);
        Assert.Equal((true, "Add background  Ctrl+B", "No background chosen", null),
            (b.Can("AddBackground"), b.Tip("AddBackground"), b.Tip("BackgroundUp"), b.Box("SpeedAcross").Value));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Backgrounds_are_added_moved_and_taken_away() => Headless.Run(() =>
    {
        using var b = new PanelFixture(Map(1006));
        b.Click("AddBackground");
        Assert.Equal("(Objects and players), (Lying objects), (Ground), [sky]", b.Lines); // the new one is chosen
        Assert.Equal((false, "Behind all"), (b.Can("BackgroundDown"), b.Tip("BackgroundDown")));
        b.Click("BackgroundUp");
        b.Click("BackgroundUp");
        Assert.Equal("(Objects and players), [sky], (Lying objects), (Ground)", b.Lines);
        b.Click("BackgroundUp");
        Assert.Equal("[sky], (Objects and players), (Lying objects), (Ground)", b.Lines);
        Assert.Equal((false, "In front of all"), (b.Can("BackgroundUp"), b.Tip("BackgroundUp")));
        b.Click("BackgroundDown");
        b.Editor.Undo();
        Assert.Equal("[sky], (Objects and players), (Lying objects), (Ground)", b.Lines);
        b.Click("DeleteBackground");
        Assert.Equal("(Objects and players), (Lying objects), (Ground)", b.Lines);
        b.Editor.Undo();
        Assert.Equal("[sky], (Objects and players), (Lying objects), (Ground)", b.Lines);
        Assert.Equal(["add", "move 1", "move 1", "move 1", "move -1", "delete"], b.Told);
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_keys_of_the_list() => Headless.Run(() =>
    {
        using var b = new PanelFixture(Map(1004, 0, 1, 3));
        Assert.Equal("(Objects and players), [c], (Ground), b, a", b.Lines);
        b.Pick("c");
        Press(b.Window, Key.Down); // over the ground, which can't be chosen
        Assert.Equal("(Objects and players), c, (Ground), [b], a", b.Lines);
        Press(b.Window, Key.Up, RawInputModifiers.Alt);
        Assert.Equal("(Objects and players), c, [b], (Ground), a", b.Lines);
        Press(b.Window, Key.Up, RawInputModifiers.Alt); // the keys are still with the list
        Assert.Equal("(Objects and players), [b], c, (Ground), a", b.Lines);
        Press(b.Window, Key.Down, RawInputModifiers.Alt);
        Press(b.Window, Key.Delete);
        Assert.Equal("(Objects and players), c, (Ground), [a]", b.Lines); // the one that came to its place
        Press(b.Window, Key.Down, RawInputModifiers.Alt); // it is the last
        Assert.Equal(["move 1", "move 1", "move -1", "delete"], b.Told);
        Press(b.Window, Key.Delete);
        Press(b.Window, Key.Delete);
        Assert.Equal("(Objects and players), (Ground)", b.Lines);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_layer_with_several_has_one_frame_and_one_speed() => Headless.Run(async () =>
    {
        using var b = new PanelFixture(Map(1004, [Layer(1004, 0, Back("a"), Back("b"), Fire(1004), Back("c")),
            Layer(1004, 1, Back("sky"))]));
        Assert.Equal("(Objects and players), (Ground), [sky], c, b, a", b.Lines); // within a layer the last one is in front
        b.Pick("b");
        Headless.Shoot(b.Window, "backgrounds-several");
        b.Click("BackgroundUp");
        Assert.Equal("(Objects and players), (Ground), c, [b], a, sky", b.Lines);
        b.Type("SpeedDown", "20");
        await Until(() => b.Told.Contains("speed 30 20"), "the speed");
        b.Click("DeleteBackground");
        Assert.Equal("(Objects and players), (Ground), c, [a], sky", b.Lines);
        Assert.Equal((2, 30, 20),
            (b.Editor.State.Layers.Length, b.Editor.State.Layers[1].Info.MoveRateX, b.Editor.State.Layers[1].Info.MoveRateY));
    });

    [Fact]
    public Task Numbers_are_told_once_after_a_pause() => Headless.Run(async () =>
    {
        using var b = new PanelFixture(Map(1004, 0, 1));
        Assert.Equal((31m, 100m, 0m), (b.Box("SpeedAcross").Value, b.Box("SpeedDown").Value, b.Box("MovesAcross").Value));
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
        Assert.Equal((30m, "(Objects and players), (Ground), b, [a]"), (b.Box("SpeedAcross").Value, b.Lines));
        b.Type("SpeedDown", "60");
        b.Type("MovesDown", "-70");
        Assert.Equal("speed 30 60", b.Told[^1]);
        b.Click("BackgroundUp");
        Assert.Equal(["roll 0 -70", "move 1"], b.Told[^2..]);
        Assert.Equal("(Objects and players), (Ground), [sky], b", b.Lines); // by its table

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
        Hand.Click(b.Window, b.Box("MovesAcross"));
        for (int i = 0; i < 30; i++)
            Press(b.Window, Key.Up);
        Assert.Empty(b.Told);
        await Until(() => b.Told.Count > 0, "the movement");
        Assert.Equal(["roll 30 0"], b.Told);
        Assert.Single(b.Files.Added);
        b.Editor.Undo();
        Assert.Equal((0m, null), (b.Box("MovesAcross").Value, b.Editor.UndoName));
    });

    [Fact]
    public Task Only_what_can_move_has_numbers_for_it() => Headless.Run(() =>
    {
        using var b =
            new PanelFixture(Map(1004, [Layer(1004, 0, Back("sky")) with { MoveRateX = 0, MoveRateY = 250 }, Layer(1004, 1, Back("gone")),
            Layer(1004, 2, Back("broken"))]));
        b.Tiny.Write("map/puzzle/broken.pul", [1, 2, 3]);
        Assert.Equal("(Objects and players), (Ground), [broken], gone, sky", b.Lines);
        Assert.Equal(("Missing", null, 100m), (b.Tip("MovesAcross"), b.Tip("SpeedAcross"), b.Box("SpeedDown").Value));
        b.Pick("gone");
        Assert.Equal(("Missing", false), (b.Tip("MovesDown"), b.Box("MovesDown").IsEnabled));
        b.Pick("sky");
        Assert.Equal((20m, "Speed is 0", false), (b.Box("MovesAcross").Value, b.Tip("MovesAcross"), b.Box("MovesAcross").IsEnabled));
        Assert.Equal((-10m, null, true), (b.Box("MovesDown").Value, b.Tip("MovesDown"), b.Box("MovesDown").IsEnabled));
        Assert.Equal(250m, b.Box("SpeedDown").Value); // more than one can set, but the file has it
        Assert.Empty(b.Told);
        return Task.CompletedTask;
    });

    [Theory, InlineData(560), InlineData(230)]
    public Task Nothing_is_cut_off_in_a_column_of_250(int height) => Headless.Run(() =>
    {
        using var b = new PanelFixture(Map(1006,
            [.. Enumerable.Range(0, 9).Select(i => Layer(1006, i, Back("abc"[i % 3].ToString())))]), height);
        Headless.Shoot(b.Window, $"backgrounds-{height}");
        string[] names = ["AddBackground", "ChangeBackground", "BackgroundUp", "BackgroundDown", "DeleteBackground", "SpeedAcross",
            "SpeedDown", "MovesAcross", "MovesDown"];
        Rect[] places = [.. names.Append("BackgroundList").Select(n => Named<Control>(b.Window, n))
            .Select(c => new Rect(c.TranslatePoint(new(), b.Window)!.Value, c.Bounds.Size))];
        Assert.All(places, p => Assert.True(p.X >= 0 && p.Right <= 250 && p.Height > 20, p.ToString()));
        Assert.All(places, p => Assert.All(places.Where(o => o != p), o => Assert.False(o.Intersects(p), $"{o} {p}")));
        foreach (string name in names[..5]) // the text has all the room it wants
        {
            var text = Named<Button>(b.Window, name).GetVisualDescendants().OfType<TextBlock>().Single();
            Assert.True(text.TextLayout.WidthIncludingTrailingWhitespace <= text.Bounds.Width + 0.5, name);
        }
        Assert.True(places[^1].Height >= 90, "room for the list");
        Hand.Click(b.Window, b.Box("MovesDown")); // it can be reached, also in a low window
        return Task.CompletedTask;
    });
}
