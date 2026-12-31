using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>The menus at the top of the window.</summary>
public sealed class MenuTests
{
    private static MenuBar Bar(WindowFixture b) => b.Get<MenuBar>("MenuBar");
    private static string[] Texts(WindowFixture b) => [.. b.Entries.Select(e => (string)e.Header!)];
    private static Task Gone(WindowFixture b) => Until(() => b.Entries.Length == 0 && !Bar(b).IsOpen, "the menu to go");

    [Fact]
    public Task Every_act_stands_in_one_menu_with_its_key() => WindowFixture.On("plain", async (b, _) =>
    {
        foreach (var act in b.Window.Acts)
            Assert.Single(Menus.All.SelectMany(m => Menus.LeafEntries(m.Name).Where(e => m.Name == act.Menu && e.TrimEnd('…') == act.Name)));
        b.Size(b.Window.MinWidth, b.Window.MinHeight);
        b.Key(Key.T);
        foreach (var (name, topEntries) in Menus.All)
        {
            await b.OpenMenu(name);
            b.Picture("menu-" + name);
            var seen = new Dictionary<KeyGesture, (string Header, object? Tip, bool Enabled)>();
            CheckOpenEntries(b.Entries);

            foreach (string subName in topEntries.Where(e => Menus.Submenus.ContainsKey((name, e))))
            {
                Hand.Click(b.Window, b.Entry(subName));
                var expectedSub = Menus.Submenus[(name, subName)].Where(s => s != "-").ToHashSet();
                await Until(() => b.Entries.Any(e => expectedSub.Contains((string)e.Header!)), $"submenu {subName}");
                b.Picture($"menu-{name}-{subName.Replace(' ', '-')}");
                CheckOpenEntries(b.Entries);
            }

            foreach (var act in b.Window.Acts.Where(a => a.Menu == name && a.WhyNot() != ""))
            {
                Assert.True(seen.TryGetValue(act.Keys[0], out var info), $"Missing key {act.Keys[0]} in menu {name}");
                Assert.Equal((act.Text, act.WhyNot()), (info.Header.TrimEnd('…'), info.Tip));
                Assert.Equal(act.WhyNot() is null, info.Enabled);
            }
            b.Key(Key.Escape);
            await Gone(b);

            void CheckOpenEntries(MenuItem[] entries)
            {
                Assert.All(entries, e => Assert.True(new Rect(b.Window.ClientSize).Contains(e.Bounds.TransformToAABB(
                    ((Visual)e.GetVisualParent()!).TransformToVisual(b.Window)!.Value)), $"{e.Header} can't be reached"));
                foreach (var e in entries)
                    if (e.InputGesture is { } gesture)
                        seen[gesture] = ((string)e.Header!, ToolTip.GetTip(e), e.IsEffectivelyEnabled);
            }
        }
    });

    [Fact]
    public Task Lines_stand_between_entries_only() => WindowFixture.On("plain", async (b, _) =>
    {
        foreach (var tool in Enum.GetValues<ToolKind>())
        {
            b.Window.ToolChoice.Choose(tool);
            await b.OpenMenu("Tools");
            var shown = Bar(b).Items.OfType<MenuItem>().Single(m => m.IsSubMenuOpen).Items.OfType<Control>().Where(c => c.IsVisible)
                .Select(c => c is Separator).ToArray();
            Assert.False(shown[0] || shown[^1]);
            Assert.DoesNotContain((true, true), shown.Zip(shown.Skip(1)));
            Assert.Equal(tool >= ToolKind.Paint, Texts(b).Contains("Brush"));
            b.Key(Key.Escape);
            await Gone(b);
        }
    });

    [Fact]
    public Task An_open_menu_keeps_the_keys_and_one_escape_closes_it() => WindowFixture.On("plain", async (b, _) =>
    {
        await b.OpenMenu("View");
        b.Key(Key.B);
        b.Move(b.At(10, 10)); // the map mustn't take the keys now
        b.Key(Key.B);
        Assert.Equal(ToolKind.View, b.Map.Tools.Kind);
        b.Key(Key.Escape);
        await Gone(b);
        Assert.True(b.View.IsFocused);
        b.Key(Key.B);
        Assert.Equal(ToolKind.Blocked, b.Map.Tools.Kind);

        await b.OpenMenu("View");
        b.Click(b.At(10, 10));
        await Gone(b);
        Assert.Null(b.Editor.UndoName);
        b.Key(Key.V);
        Assert.Equal(ToolKind.Select, b.Map.Tools.Kind);
    });

    [Theory, InlineData(Key.T, false), InlineData(Key.E, false), InlineData(Key.V, true)]
    public Task Alt_opens_the_bar_unless_the_tool_needs_it(Key tool, bool opens) => WindowFixture.On("plain", async (b, _) =>
    {
        b.Key(tool);
        AltAlone();
        Assert.Equal(opens, Bar(b).IsOpen);
        Assert.Equal(opens, Underlined());
        if (opens)
        {
            b.Key(Key.Escape);
            await Gone(b);
        }
        else // taking a texture or a value from the map
        {
            b.KeyDown(Key.LeftAlt, Alt);
            b.Click(b.At(10, 12), keys: Alt);
            b.KeyUp(Key.LeftAlt);
            Assert.False(Bar(b).IsOpen || Underlined());
        }

        b.KeyDown(Key.LeftAlt, Alt);
        b.Window.KeyPress(Key.F, Alt, PhysicalKey.F, "f");
        b.KeyUp(Key.LeftAlt);
        await Until(() => Texts(b).Contains("New map…"), "the menu File");
        b.Key(Key.Escape);
        await Gone(b);
        Assert.False(Underlined());
        b.Key(Key.G);
        Assert.Equal(ToolKind.GroundTypes, b.Map.Tools.Kind);

        void AltAlone()
        {
            b.KeyDown(Key.LeftAlt, Alt);
            b.KeyUp(Key.LeftAlt);
        }
        bool Underlined() => Bar(b).GetVisualDescendants().OfType<AccessText>().Any(t => t.ShowAccessKey);
    });

    [Fact]
    public Task Entries_say_what_they_do_now() => WindowFixture.On("plain", async (b, _) =>
    {
        await b.OpenMenu("Edit");
        var undo = b.Entries[0];
        Assert.Equal(("Undo", false, "Nothing to undo"), (undo.Header, undo.IsEnabled, ToolTip.GetTip(undo)));
        b.Key(Key.Escape);
        await Gone(b);
        b.Editor.Apply("Place big_tree", s => CellEdits.Set(s, [(1, 1)], new(CellField.Blocked, 1)));
        Assert.Equal("Undo", undo.Header); // an edit doesn't go through the menus
        await b.OpenMenu("Edit");
        Assert.Contains("Undo Place big_tree", b.Entries[0].GetVisualDescendants().OfType<TextBlock>()
            .Select(t => t.TextLayout.TextLines[0].TextRuns.Aggregate("", (all, run) => all + run.Text)));
        Hand.Click(b.Window, undo);
        await Gone(b);
        Assert.False(b.State.Cells[1, 1].IsBlocked);
        Assert.True(b.View.IsFocused);

        foreach (bool on in (bool[])[false, true])
        {
            await b.OpenMenu("View");
            Assert.Equal(on, b.Entry("Grid").IsChecked);
            Hand.Click(b.Window, b.Entry("Grid"));
            await Gone(b);
            Assert.Equal(!on, b.Get<CheckBox>("GridBox").IsChecked);
        }
        b.Key(Key.R, Shift);
        await b.OpenMenu("View");
        Assert.True(b.Entry("Grid").IsChecked);
        b.Key(Key.Escape);
        await Gone(b);
    });

    [Fact]
    public Task Some_entries_give_the_keys_to_a_field() => WindowFixture.On("plain", async (b, _) =>
    {
        await b.Menu("Go to a cell");
        await Gone(b);
        Assert.True(b.Get<TextBox>("GoBox").IsFocused);
        b.Key(Key.Escape);
        await b.Menu("Find");
        await Gone(b);
        Assert.IsType<TextBox>(b.Window.FocusManager!.GetFocusedElement());
    });

    [Fact]
    public Task A_background_waits_for_slow_work() => PaintWindow.With("mud", async (b, _) =>
    {
        b.Editor.Apply("Add background", s => LayerEdits.Add(s, "map/puzzle/mud.pul"));
        b.Editor.Apply("Add background", s => LayerEdits.Add(s, "map/puzzle/mud.pul"));
        var before = b.State;
        await b.OpenMenu("Map");
        Hand.Click(b.Window, b.Entry("Backgrounds"));
        await Until(() => Texts(b).Contains("Move background up"), "the Backgrounds submenu");
        Assert.True(b.Entry("Move background up").IsEnabled);
        b.Key(Key.Escape);
        await Gone(b);

        using var go = new ManualResetEventSlim();
        var work = b.Get<SlowWork>("Slow").Change(b.Map, "Fill", (s, _, stop) =>
        {
            go.Wait(stop);
            return CellEdits.Set(s, [(2, 2)], new(CellField.Blocked, 1));
        });
        await b.OpenMenu("Map");
        Hand.Click(b.Window, b.Entry("Backgrounds"));
        await Until(() => Texts(b).Contains("Move background up"), "the Backgrounds submenu");
        foreach (string text in (string[])["Move background up", "Delete background"])
            Assert.Equal((false, "Still busy"), (b.Entry(text).IsEnabled, ToolTip.GetTip(b.Entry(text))));
        b.Key(Key.Escape);
        await Gone(b);
        Assert.True(b.Get<LayerPanel>("LayerPanel").GetLogicalDescendants().OfType<LayerRow>().Last().Focus());
        b.Key(Key.Up, Alt);
        Assert.Equal("Still busy", b.Hint);
        Assert.Same(before, b.State);
        go.Set();
        Assert.True(await work);
        Assert.True(b.State.Cells[2, 2].IsBlocked);
        await b.Menu("Move background up");
        Assert.Equal("Move background", b.Editor.UndoName);
    });

    [Fact]
    public Task Another_client_is_one_of_the_recent_ones() => WindowFixture.On("plain", async (b, _) =>
    {
        await b.OpenMenu("File");
        Assert.DoesNotContain("Recent clients", Texts(b)); // only the open one is known
        b.Key(Key.Escape);
        using var other = new TinyClient(TinyKind.Packed);
        string first = b.Window.Client!.Files.Root, gone = Path.Combine(b.Folder, "gone_client");
        b.Answers.Client = other.Folder;
        await b.Menu("Open a client folder…");
        await Until(() => b.Window.Client?.Files.Root == other.Folder, "the other client");
        await b.Ready();
        Assert.Equal(Path.GetFileName(other.Folder), b.Get<TextBlock>("TitleText").Text);

        string settings = Path.Combine(b.Folder, "settings.json");
        Assert.Contains(first, Settings.Load(settings).Clients);
        await Recent(first);
        await Until(() => b.Window.Client?.Files.Root == first, "the first client");
        await b.Ready();
        await b.Close();

        var known = Settings.Load(settings);
        known.Opened(gone);
        known.Opened(first);
        using var again = new WindowFixture(null, b.Folder);
        await Until(() => again.Window.Client is not null, "the client");
        await again.Ready();
        await again.OpenMenu("File");
        Hand.Click(again.Window, again.Entry("Recent clients"));
        await Until(() => again.Entries.Any(e => ((string)e.Header!).EndsWith("gone__client")), "the folders");
        again.Picture("menu-recent");
        again.Key(Key.Escape);
        await Gone(again); // both at once
        await again.OpenMenu("File");
        Hand.Click(again.Window, again.Entry("Recent clients"));
        Hand.Click(again.Window, again.Entries.Single(e => ((string)e.Header!).EndsWith("gone__client")));
        await Until(() => again.Get<TextBlock>("MessageHead").Text == "This folder can't be opened", "the answer");
        Assert.Equal(first, again.Window.Client!.Files.Root);

        async Task Recent(string folder)
        {
            await b.OpenMenu("File");
            Hand.Click(b.Window, b.Entry("Recent clients"));
            await Until(() => Texts(b).Contains(folder.Replace("_", "__")), "the folders");
            Hand.Click(b.Window, b.Entry(folder.Replace("_", "__")));
        }
    });

    [Fact]
    public Task Exit_asks_for_unsaved_work() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Block(1);
        b.Answers.Choice = 2;
        await b.Menu("Exit");
        await b.Ready();
        Assert.True(b.Window.IsVisible);
        Assert.Equal(["Save the changes to plain?"], b.Answers.Asked);
        b.Key(Key.Z, Ctrl);
        await b.Menu("Exit");
        await Until(() => !b.Window.IsVisible, "the window to close");
    });

    [Fact]
    public Task The_window_says_what_is_open_and_saved() => WindowFixture.On("plain", async (b, client) =>
    {
        string folder = Path.GetFileName(client.Folder);
        Assert.Equal(($"plain - {folder}", "Saved"), Said());
        b.Block(1);
        Assert.Equal(($"plain * - {folder}", "Not saved"), Said());
        b.Size(b.Window.MinWidth, b.Window.MinHeight);
        b.Move(b.At(10, 10));
        b.Picture("not-saved");
        b.Answers.SavePlace = Path.Combine(b.Folder, "plain.odmap");
        await b.Menu("Save");
        await b.Ready();
        Assert.Equal(($"plain - {folder}", "Saved"), Said());
        Assert.Equal($"{b.State.Cells.Width} × {b.State.Cells.Height}", b.Get<Button>("SizeButton").Content);
        b.Press("SizeButton");
        b.Window.UpdateLayout();
        Assert.True(b.InFront(PanelKind.Properties));
        Assert.Contains("File format", Hand.Read(b.Window));

        (string?, string?) Said() => (b.Get<TextBlock>("TitleText").Text, b.Get<TextBlock>("SavedText").Text);
    });
}
