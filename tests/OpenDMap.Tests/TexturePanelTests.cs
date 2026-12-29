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
        public Tile[] Tiles => Browser.Tiles(Panel);
        public string[] Names => Browser.Names(Panel);
        public string[] Marked => Browser.Chosen(Panel);
        public void Click(string name) => Hand.Click(Window, Tiles.First(t => t.Look!.Name == name));
        public void Choose(string group) => Browser.Choose(Window, Panel, group);
        public void Type(string text)
        {
            Hand.Type(Window, Panel.Tools.Search, text);
            Update();
        }
        public void Update() => Window.UpdateLayout();
        public void Resize(double width, double height)
        {
            (Window.Width, Window.Height) = (width, height);
            Dispatcher.UIThread.RunJobs();
            Update();
        }
    }

    private Task WithPanel(Func<Shown, GameClient, Task> test, double width = 600) => Headless.Run(async () =>
    {
        var client = tiny.Open();
        var textures = await Task.Run(() => Gather(client));
        using var pictures = new Thumbnails(client);
        var map = State(client, "mud") with { Own = [Snow, Statue, Logo] };
        var panel = new TexturePanel { Pictures = pictures, Map = map, Ground = Base(client, "mud", 128) };
        DockPanel.SetDock(panel.Tools, Dock.Top);
        var shown = new Shown(new Window { Width = width, Height = 600, Content = new DockPanel { Children = { panel.Tools, panel } } },
            panel, textures);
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
        Assert.Equal(["Empty", "Original", "Water", "snow", "logo"], s.Names); // these don't have to wait
        s.Panel.Problem = "The client's maps could not be looked through";
        s.Update();
        Assert.Contains(s.Panel.Problem, Hand.Read(s.Window));
        s.Panel.Textures = s.Textures;
        s.Update();
        Assert.DoesNotContain(s.Panel.Problem, Hand.Read(s.Window));
        // what is on the map stands before all the others, each only once
        Assert.Equal(["Empty", "Original", "Water", "mud 00", "snow", "logo", "earth000", "grass000", "road000"], s.Names);
        Assert.Equal(["earth", "grass", "road"], Browser.Heads(s.Panel));
        Assert.Equal([("All", 6), ("In this map", 1), ("Own", 2), ("Recent", 0), ("earth", 1), ("grass", 1), ("mud", 1), ("road", 1)],
            Browser.Counts(s.Panel));
        Headless.Shoot(s.Window, "textures-tiny");

        s.Choose("grass");
        Assert.Equal(["Empty", "Original", "Water", "grass000"], s.Names);
        s.Choose("Own");
        Assert.Equal(["Empty", "Original", "Water", "snow", "logo"], s.Names);
        s.Choose("In this map");
        Assert.Equal(["Empty", "Original", "Water", "mud 00"], s.Names);
        s.Panel.Map = WithSnow(s.Panel);
        s.Update();
        Assert.Equal(["Empty", "Original", "Water", "mud 00", "snow"], s.Names); // nothing that was there moves
        Assert.Contains(("In this map", 2), Browser.Counts(s.Panel));
        s.Panel.Map = null; // the map was closed
        s.Update();
        Assert.Equal(["Empty", "Original", "Water"], s.Names);
        s.Choose("All");
        Assert.Equal(["Empty", "Original", "Water", .. s.Textures.Items.Select(i => i.Name)], s.Names);
        Assert.Equal(["grass", "mud", "road"], Browser.Heads(s.Panel)); // the first line needs none
        Assert.False(s.Panel.Tools.Import.IsEnabled);
        Assert.Equal("No map open", ToolTip.GetTip(s.Panel.Tools.Import));
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_click_chooses_and_the_chosen_one_has_the_frame() => WithPanel((s, client) =>
    {
        s.Panel.Textures = s.Textures;
        s.Update();
        Assert.Empty(s.Marked);
        foreach (string name in (string[])["grass000", "Empty", "Original", "Water", "logo", "snow", "mud 00"])
        {
            s.Click(name);
            Assert.Equal([name], s.Marked);
        }
        Assert.Equal(["chosen grass000 Texture", "chosen Empty Empty", "chosen Original null", "chosen Water Water", "picture logo",
            "chosen snow Texture", "chosen mud 00 Texture"], s.Raised);
        s.Raised.Clear();
        var mine = s.Panel.Map!.Ground.Value;
        foreach (var (source, name) in ((PaintSource?, string?)[])[(null, "Original"),
            (new(PaintKind.Ground, [mine], Width: 128), "Original"), (new(PaintKind.Ground, [mine], 128, 0, 128), null),
            (new(PaintKind.Picture, Logo.Files, 5, 6, 70, 80), "logo"), (PaintSource.Hole, "Empty"),
            (new(PaintKind.Texture, [.. s.Textures.Items[1].Paths.Select(p => p.Replace('/', '\\').ToUpperInvariant())]),
                s.Textures.Items[1].Name)])
        {
            s.Panel.Show(source);
            Assert.Equal(name is null ? [] : [name], s.Marked);
            Assert.Equal(name ?? "From here", s.Panel.NameOf(source));
        }
        // of another client
        Assert.Equal("ice-mix21", s.Panel.NameOf(new(PaintKind.Texture, [@"data\map\puzzle\iceland\mix\ice-mix21.dds"])));
        Assert.Empty(s.Raised);
        Hand.Click(s.Window, s.Panel.Tools.Import);
        Assert.Equal(["import"], s.Raised);
        Assert.Equal("Import pictures  Ctrl+P", ToolTip.GetTip(s.Panel.Tools.Import));
        return Task.CompletedTask;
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
        string[] before = ["Empty", "Original", "Water", "road000", "mud 00", "snow", "logo", "earth000", "grass000"];
        Assert.Equal(before, s.Names);
        Assert.Contains(("Recent", 1), Browser.Counts(s.Panel));
        s.Panel.Used(Of("mud"));
        s.Panel.Used(new(PaintKind.Texture, Snow.Files));
        s.Panel.Map = WithSnow(s.Panel);
        s.Update();
        Assert.Equal(before, s.Names); // one is still painting and aims at them
        s.Panel.PutAway();
        s.Update();
        string[] now = ["Empty", "Original", "Water", "snow", "mud 00", "road000", "logo", "earth000", "grass000"];
        Assert.Equal(now, s.Names); // each only once
        s.Choose("Recent");
        Assert.Equal(["Empty", "Original", "Water", "snow", "mud 00", "road000"], s.Names);
        s.Choose("mud");
        Assert.Equal(["Empty", "Original", "Water", "mud 00"], s.Names);
        s.Choose("All");
        s.Type("road");
        Assert.Equal(["Empty", "Original", "Water", "road000"], s.Names);
        s.Panel.Map = s.Panel.Map! with { Own = [Snow with { Name = "beside road000" }] };
        s.Type("Road000 ");
        Assert.Equal(["Empty", "Original", "Water", "road000", "beside road000"], s.Names);
        return Task.CompletedTask;
    });

    /// <summary>As high as it is below the map on a laptop.</summary>
    [Fact]
    public Task A_low_panel_shows_textures_too() => WithPanel((s, client) =>
    {
        s.Panel.Textures = s.Textures;
        s.Resize(600, 122 + s.Panel.Tools.Bounds.Height);
        string[] Seen() => [.. s.Tiles.Where(t => t.TranslatePoint(new(0, t.Bounds.Height), s.Window)!.Value.Y <= s.Window.Height)
            .Select(t => t.Look!.Name)];
        Assert.Equal(["Empty", "Original", "Water", "mud 00"], Seen());
        Assert.Equal(4, s.Tiles.Length); // nothing of the next line, which would only be cut off
        s.Type("road");
        Assert.Equal(["Empty", "Original", "Water", "road000"], Seen());
        Hand.Press(s.Window, Key.Enter);
        Assert.Equal(["chosen road000 Texture"], s.Raised);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Even_in_the_lowest_panel_something_is_seen() => WithPanel((s, client) =>
    {
        s.Panel.Textures = s.Textures;
        foreach (int height in Enumerable.Range(60, 100))
        {
            s.Resize(600, height);
            Assert.NotEmpty(s.Tiles);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task It_can_be_used_by_keys_alone() => WithPanel((s, client) =>
    {
        s.Panel.Textures = s.Textures;
        s.Update();
        s.Panel.Find();
        s.Window.KeyTextInput("puzzle earth");
        s.Update();
        Assert.Equal(["Empty", "Original", "Water", "earth000"], s.Names);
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
        Assert.Equal(["Empty", "Original", "Water", "snow"], s.Names); // own ones by their name
        Hand.Press(s.Window, Key.A, RawInputModifiers.Control);
        Hand.Press(s.Window, Key.Delete);
        s.Raised.Clear();
        s.Update();
        // Empty, Original, mud, snow | logo | earth | grass | road
        foreach (var key in (Key[])[Key.Down, Key.Enter, Key.Right, Key.Enter, Key.Down, Key.Enter, Key.Down, Key.Down, Key.Enter,
            Key.Up, Key.Up, Key.Up, Key.Enter, Key.End, Key.Down, Key.Right, Key.Enter, Key.Home, Key.Enter])
        {
            Hand.Press(s.Window, key);
            s.Update();
        }
        Assert.Equal(["chosen Empty Empty", "chosen Original null", "picture logo", "chosen grass000 Texture", "chosen Empty Empty",
            "chosen road000 Texture", "chosen Empty Empty"], s.Raised);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Only_own_ones_can_be_deleted_and_only_when_unused() => WithPanel(async (s, client) =>
    {
        s.Panel.Textures = s.Textures;
        s.Update();
        MenuItem[] Menu(string name)
        {
            var at = s.Tiles.First(t => t.Look!.Name == name).TranslatePoint(new(20, 20), s.Window)!.Value;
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
        Assert.DoesNotContain("logo", s.Names);
    });

    [Theory, InlineData(220, 56, 3), InlineData(220, 88, 2), InlineData(308, 88, 3), InlineData(600, 88, 4), InlineData(540, 56, 5),
        InlineData(1000, 160, 4)]
    public Task The_pictures_are_as_wide_as_the_size_says(double width, double side, int columns) => WithPanel((s, client) =>
    {
        s.Panel.Textures = s.Textures;
        s.Panel.TileSize = side;
        s.Update();
        var places = s.Tiles.Select(t => new Rect(t.TranslatePoint(default, s.Window)!.Value, t.Bounds.Size)).ToArray();
        Assert.Equal(columns, places.Count(p => p.Y == places[0].Y));
        Assert.Equal((width < 420 ? 0 : 173) + 12, places[0].X);
        Assert.InRange(width - 12 - places[columns - 1].Right, 0, side + 8);
        Assert.All(places, p => Assert.Equal(side, p.Width));
        bool named = Hand.Read(s.Window).Contains("snow");
        Assert.Equal(side >= 72, named);
        return Task.CompletedTask;
    }, width);

    [Fact]
    public Task In_a_narrow_panel_the_groups_open_above_the_pictures() => WithPanel((s, client) =>
    {
        s.Panel.Textures = s.Textures;
        s.Choose("grass");
        s.Resize(400, 600);
        var choice = s.Panel.GetVisualDescendants().OfType<ComboBox>().Single();
        Assert.False(Browser.Groups(s.Panel).IsEffectivelyVisible);
        Assert.True(choice.IsEffectivelyVisible);
        Assert.Equal("grass", ((TileGroup)choice.SelectedItem!).Name);
        choice.SelectedIndex = 2;
        s.Update();
        Assert.Equal(["Empty", "Original", "Water", "snow", "logo"], s.Names);
        foreach (var part in s.Panel.Tools.Children)
            Assert.InRange(part.TranslatePoint(new(part.Bounds.Width, 0), s.Window)!.Value.X, 40, 400);
        s.Resize(600, 600);
        Assert.Equal("Own", ((TileGroup)Browser.Groups(s.Panel).SelectedItem!).Name);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Large_pictures_are_asked_for_when_small_ones_would_be_blown_up() => WithPanel((s, client) =>
    {
        s.Panel.Textures = s.Textures;
        s.Update();
        Assert.All(s.Tiles, t => Assert.Equal(Thumbnails.Size, t.Pixels));
        s.Window.SetRenderScaling(1.25);
        Dispatcher.UIThread.RunJobs();
        s.Update();
        Assert.All(s.Tiles, t => Assert.Equal(Thumbnails.Large, t.Pixels));
        s.Window.SetRenderScaling(1);
        s.Panel.TileSize = 160;
        s.Update();
        Assert.All(s.Tiles, t => Assert.Equal(Thumbnails.Large, t.Pixels));
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_same_textures_again_change_nothing() => WithPanel((s, client) =>
    {
        s.Panel.Textures = s.Textures;
        s.Update();
        var before = s.Tiles.Select(t => t.Look).ToArray();
        s.Panel.Map = WithSnow(s.Panel);
        s.Panel.Ground = s.Panel.Ground;
        s.Update();
        Assert.All(s.Tiles.Zip(before), t => Assert.Same(t.Second, t.First.Look));
        return Task.CompletedTask;
    });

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
