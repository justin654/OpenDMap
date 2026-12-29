using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Rendering;
using static OpenDMap.Tests.TextureHelpers;

namespace OpenDMap.Tests;

/// <summary>The panel with the textures to paint with.</summary>
public sealed class TexturePanelTests : IDisposable
{
    private readonly TinyClient tiny = TinyClient.WithGrounds(TinyKind.Json);
    public void Dispose() => tiny.Dispose();

    private sealed record Shown(Window Window, TexturePanel Panel, TextureLibrary Textures)
    {
        public List<string> Raised { get; } = [];
        public Control[] Squares =>
            [.. Panel.GetVisualDescendants().OfType<Control>().Where(c => c.GetType().Name == "Square" && c.IsEffectivelyVisible)
            .OrderBy(c => c.TranslatePoint(default, Window)!.Value.Y).ThenBy(c => c.TranslatePoint(default, Window)!.Value.X)];
        public string[] Tips => [.. Squares.Select(s => (string)ToolTip.GetTip(s)!)];
        public string[] Heads =>
            [.. Panel.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("head") && t.IsEffectivelyVisible)
            .OrderBy(t => t.TranslatePoint(default, Window)!.Value.Y).Select(t => t.Text!)];
        /// <summary>The squares with the frame of the chosen one.</summary>
        public string[] Marked =>
            [.. Squares.Where(s => s.GetVisualChildren().OfType<Border>().Any(b => b.IsVisible && b.BorderThickness.Left == 3))
            .Select(s => (string)ToolTip.GetTip(s)!)];
        public void Click(string tip) => Hand.Click(Window, Squares.First(s => (string)ToolTip.GetTip(s)! == tip));
        public TextBox Search => Panel.GetVisualDescendants().OfType<TextBox>().First();
        public ComboBox Groups => Panel.GetVisualDescendants().OfType<ComboBox>().Single();
        public CheckBox OnMap => Panel.GetVisualDescendants().OfType<CheckBox>().Single();
        public void Update() => Window.UpdateLayout();
    }

    private Task WithPanel(Func<Shown, GameClient, Task> test, double width = 268) => Headless.Run(async () =>
    {
        var client = tiny.Open();
        var textures = await Task.Run(() => Gather(client));
        using var pictures = new Thumbnails(client);
        var map = State(client, "mud") with { Own = [Snow, Statue, Logo] };
        var panel = new TexturePanel { Pictures = pictures, Map = map, Ground = Base(client, "mud", 128), Margin = new(6, 0) };
        var shown = new Shown(new Window { Width = width, Height = 600, Content = panel }, panel, textures);
        panel.Chosen += source => shown.Raised.Add($"chosen {panel.NameOf(source)} {source?.Kind.ToString() ?? "null"}");
        panel.PictureChosen += thing => shown.Raised.Add($"picture {thing.Name}");
        panel.DeleteWanted += thing => shown.Raised.Add($"delete {thing.Name}");
        panel.ImportWanted += () => shown.Raised.Add("import");
        shown.Window.Show();
        shown.Update();
        try
        {
            await test(shown, client);
        }
        finally
        {
            shown.Window.Close();
        }
    });

    /// <summary>The map with a tile of snow.</summary>
    private static MapState WithSnow(TexturePanel panel) => panel.Map! with
    {
        Paint = (GroundPaint.None(panel.Ground!.Stamp) with { Sources = [new(PaintKind.Texture, Snow.Files)] })
            .WithTiles([(0, 0, new([new(0, PaintPlane.Full)]))]),
    };

    [Fact]
    public Task The_panel_shows_what_there_is() => WithPanel((s, client) =>
    {
        Assert.Contains("Looking through the client's maps…", Hand.Read(s.Window));
        Assert.Equal(["Empty", "Original", "snow", "logo"], s.Tips); // these don't have to wait
        s.Panel.Problem = "The client's maps could not be looked through";
        s.Update();
        Assert.Contains(s.Panel.Problem, Hand.Read(s.Window));
        s.Panel.Textures = s.Textures;
        s.Update();
        Assert.DoesNotContain(s.Panel.Problem, Hand.Read(s.Window));
        Assert.Equal(["Own", "earth", "grass", "mud", "road"], s.Heads);
        Assert.Equal(["Empty", "Original", "snow", "logo", .. s.Textures.Items.Select(i => i.Name)], s.Tips);
        Assert.Equal(["All textures", "Own", "earth", "grass", "mud", "road"], s.Groups.Items.Cast<string>());
        Headless.Shoot(s.Window, "textures-tiny");

        s.Groups.SelectedItem = "grass";
        s.Update();
        Assert.Equal(["Empty", "Original", "grass000"], s.Tips);
        Assert.Equal(["grass"], s.Heads);
        s.Groups.SelectedItem = "Own";
        s.Update();
        Assert.Equal(["Empty", "Original", "snow", "logo"], s.Tips);
        s.Groups.SelectedIndex = 0;
        s.OnMap.IsChecked = true;
        s.Update();
        Assert.Equal(["Empty", "Original", "mud 00"], s.Tips);
        Assert.Equal(["On this map"], s.Heads);
        s.Panel.Map = WithSnow(s.Panel);
        s.Update();
        Assert.Equal(["Empty", "Original", "snow", "mud 00"], s.Tips);
        s.Panel.Map = null; // the map was closed
        s.Update();
        Assert.Equal(["Empty", "Original", .. s.Textures.Items.Select(i => i.Name)], s.Tips);
        Assert.False(Hand.Works(s.Window, "Import…"));
        Assert.Equal("No map open", ToolTip.GetTip(Hand.Find(s.Window, "Import…")!));
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_click_chooses_and_the_chosen_one_has_the_frame() => WithPanel(async (s, client) =>
    {
        s.Panel.Textures = s.Textures;
        s.Update();
        Assert.Empty(s.Marked);
        foreach (string tip in (string[])["grass000", "Empty", "Original", "logo", "snow", "mud 00"])
        {
            s.Click(tip);
            Assert.Equal([tip], s.Marked);
        }
        Assert.Equal(["chosen grass000 Texture", "chosen Empty Empty", "chosen Original null", "picture logo", "chosen snow Texture",
            "chosen mud 00 Texture"], s.Raised);
        s.Raised.Clear();
        var mine = s.Panel.Map!.Ground.Value;
        foreach (var (source, tip) in ((PaintSource?, string?)[])[(null, "Original"),
            (new(PaintKind.Ground, [mine], Width: 128), "Original"), (new(PaintKind.Ground, [mine], 128, 0, 128), null),
            (new(PaintKind.Picture, Logo.Files, 5, 6, 70, 80), "logo"), (PaintSource.Hole, "Empty"),
            (new(PaintKind.Texture, [.. s.Textures.Items[1].Paths.Select(p => p.Replace('/', '\\').ToUpperInvariant())]),
                s.Textures.Items[1].Name)])
        {
            s.Panel.Show(source);
            Assert.Equal(tip is null ? [] : [tip], s.Marked);
            Assert.Equal(tip ?? "From here", s.Panel.NameOf(source));
        }
        // of another client
        Assert.Equal("ice-mix21", s.Panel.NameOf(new(PaintKind.Texture, [@"data\map\puzzle\iceland\mix\ice-mix21.dds"])));
        Assert.Empty(s.Raised);
        await Hand.Click(s.Window, "Import…");
        Assert.Equal(["import"], s.Raised);
        Assert.Equal("Import pictures  Ctrl+P", ToolTip.GetTip(Hand.Find(s.Window, "Import…")!));
    });

    [Fact]
    public Task What_was_used_last_stands_behind_the_first_two() => WithPanel((s, client) =>
    {
        s.Panel.Textures = s.Textures;
        var settings = new Settings();
        PaintSource Of(string group) => new(PaintKind.Texture, s.Textures.Items.Single(i => i.Group == group).Paths);
        settings.RecentTextures.AddRange([TexturePanel.KeyOf(Of("road").Paths), "data/of/another/client.dds"]);
        s.Panel.Recent = settings.RecentTextures;
        s.Update();
        Assert.Equal(["Empty", "Original", "road000", "snow", "logo"], s.Tips.Take(5));
        s.Panel.Used(Of("mud"));
        s.Panel.Used(new(PaintKind.Texture, Snow.Files));
        s.Update();
        Assert.Equal("snow", s.Tips[2]);
        s.Groups.SelectedItem = "mud";
        s.Update();
        Assert.Equal(["Empty", "Original", "mud 00", "mud 00"], s.Tips);
        s.Groups.SelectedIndex = 0;
        s.Update();
        Assert.Equal(["Empty", "Original", "snow", "mud 00", "road000"], s.Tips.Take(5));
        Hand.Type(s.Window, s.Search, "road");
        s.Update();
        Assert.Equal(["Empty", "Original", "road000"], s.Tips);
        return Task.CompletedTask;
    });

    /// <summary>As high as it is below the map on a laptop.</summary>
    [Fact]
    public Task A_low_panel_shows_textures_too() => WithPanel((s, client) =>
    {
        s.Panel.Textures = s.Textures;
        High(106);
        Control[] Seen() => [.. s.Squares.Where(q => q.TranslatePoint(new(0, q.Bounds.Height), s.Window)!.Value.Y <= 106)];
        Assert.Equal(["Empty", "Original", "snow", "logo"], Seen().Take(4).Select(q => ToolTip.GetTip(q)));
        Assert.Empty(s.Heads);
        Hand.Type(s.Window, s.Search, "road");
        s.Update();
        Assert.Equal(["Empty", "Original", "road000"], Seen().Select(q => ToolTip.GetTip(q)));
        Hand.Press(s.Window, Key.Enter);
        Assert.Equal(["chosen road000 Texture"], s.Raised);
        High(600);
        Assert.Equal(["road"], s.Heads);
        return Task.CompletedTask;

        void High(double height)
        {
            s.Window.Height = height;
            Dispatcher.UIThread.RunJobs();
            s.Update();
        }
    }, 600);

    [Fact]
    public Task It_can_be_used_by_keys_alone() => WithPanel((s, client) =>
    {
        s.Panel.Textures = s.Textures;
        s.Update();
        s.Panel.Find();
        s.Window.KeyTextInput("puzzle earth");
        s.Update();
        Assert.Equal(["Empty", "Original", "earth000"], s.Tips);
        Hand.Press(s.Window, Key.Enter);
        Assert.Equal(["chosen earth000 Texture"], s.Raised);
        s.Panel.Find();
        s.Window.KeyTextInput("nowhere");
        s.Update();
        Assert.Contains("Nothing found", Hand.Read(s.Window));
        Hand.Press(s.Window, Key.Enter);
        Assert.Single(s.Raised);
        s.Panel.Find();
        s.Window.KeyTextInput("sno");
        s.Update();
        Assert.Equal(["Empty", "Original", "snow"], s.Tips); // own ones by their name
        Hand.Press(s.Window, Key.A, RawInputModifiers.Control);
        Hand.Press(s.Window, Key.Delete);
        s.Raised.Clear();
        s.Update();
        // Empty, Original | snow, logo | earth | ...
        foreach (var key in (Key[])[Key.Down, Key.Enter, Key.Right, Key.Enter, Key.Down, Key.Enter, Key.Down, Key.Enter, Key.Up, Key.Left,
            Key.Left, Key.Left, Key.Enter, Key.End, Key.Down, Key.Right, Key.Enter, Key.Home, Key.Enter])
        {
            Hand.Press(s.Window, key);
            s.Update();
        }
        Assert.Equal(["chosen Empty Empty", "chosen Original null", "picture logo", "chosen earth000 Texture", "chosen Empty Empty",
            "chosen road000 Texture", "chosen Empty Empty"], s.Raised);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Only_own_ones_can_be_deleted_and_only_when_unused() => WithPanel(async (s, client) =>
    {
        s.Panel.Textures = s.Textures;
        s.Update();
        MenuItem[] Menu(string tip)
        {
            var square = s.Squares.First(q => (string)ToolTip.GetTip(q)! == tip);
            var at = square.TranslatePoint(new(20, 20), s.Window)!.Value;
            s.Window.MouseMove(at);
            s.Window.MouseDown(at, MouseButton.Right);
            s.Window.MouseUp(at, MouseButton.Right);
            s.Update();
            return [.. s.Window.GetVisualDescendants().OfType<MenuItem>().Where(m => m.IsEffectivelyVisible)];
        }
        Assert.Empty(Menu("earth000"));
        s.Panel.Map = WithSnow(s.Panel);
        s.Update();
        var used = Assert.Single(Menu("snow"));
        Assert.Equal(("Delete", false, "Used on this map"), (used.Header, used.IsEnabled, ToolTip.GetTip(used)));
        Assert.True(ToolTip.GetShowOnDisabled(used)); // or nobody would see why
        Hand.Press(s.Window, Key.Escape);
        await Until(() => !s.Window.GetVisualDescendants().Contains(used), "the menu to close");
        var free = Assert.Single(Menu("logo"));
        Assert.True(free.IsEnabled);
        Hand.Click(s.Window, free);
        Assert.Equal(["delete logo"], s.Raised);
        s.Panel.Map = s.Panel.Map! with { Own = [Snow] };
        s.Update();
        Assert.DoesNotContain("logo", s.Tips);
    });

    [Theory, InlineData(188, 3), InlineData(268, 4), InlineData(420, 6)]
    public Task As_many_side_by_side_as_fit(double width, int columns) => WithPanel((s, client) =>
    {
        s.Panel.Textures = s.Textures;
        s.Panel.Recent = [.. s.Textures.Items.Select(i => TexturePanel.KeyOf(i.Paths))];
        s.Update();
        var places = s.Squares.Select(q => new Rect(q.TranslatePoint(default, s.Window)!.Value, q.Bounds.Size)).ToArray();
        Assert.Equal(columns, places.Count(p => p.Y == places[0].Y));
        Assert.Equal(6, places[0].X);
        Assert.InRange(places[columns - 1].Right, width - 6 - columns, width - 6); // they fill the panel and nothing is cut
        Assert.All(places, p => Assert.InRange(p.Width, 50, 75));
        return Task.CompletedTask;
    }, width);

    [Fact]
    public Task In_a_narrow_panel_the_group_can_be_read() => WithPanel((s, client) =>
    {
        s.Panel.Textures = s.Textures;
        s.Update();
        Assert.True(s.Groups.Bounds.Width >= 180);
        Assert.True(s.OnMap.TranslatePoint(default, s.Window)!.Value.Y >= s.Groups.TranslatePoint(new(0, s.Groups.Bounds.Height),
            s.Window)!.Value.Y);
        return Task.CompletedTask;
    }, 200);

    [Fact]
    public Task The_last_twelve_textures_are_remembered() => Headless.Run(() =>
    {
        var settings = new Settings();
        var panel = new TexturePanel { Recent = settings.RecentTextures };
        PaintSource One(int i) => new(PaintKind.Texture, [$"data/{i}.dds"]);
        for (int i = 0; i < 14; i++)
            panel.Used(One(i));
        foreach (var other in (PaintSource?[])[null, PaintSource.Hole, new(PaintKind.Ground, ["map/puzzle/plain.pul"]),
            new(PaintKind.Picture, ["data/a.dds"])])
            panel.Used(other);
        Assert.Equal(Enumerable.Range(2, 12).Reverse().Select(i => $"data/{i}.dds"), settings.RecentTextures);
        panel.Used(One(5) with { Paths = [@"Data\5.DDS"] }); // it moves up and doesn't come twice
        panel.Used(One(0) with { Paths = ["data/0.dds", "data/1.dds"] });
        Assert.Equal(["data/0.dds|data/1.dds", "data/5.dds", "data/13.dds"], settings.RecentTextures.Take(3));
        Assert.Equal(12, settings.RecentTextures.Count);
        return Task.CompletedTask;
    });
}
