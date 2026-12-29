using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Rendering;
using static OpenDMap.Tests.TextureHelpers;

namespace OpenDMap.Tests;

/// <summary>The panel with the things to place, and among them those the user has imported.</summary>
public sealed class LibraryPanelTests : IDisposable
{
    private static readonly OwnThing Tree = Statue with { Name = "my tree", Table = "ani/odm-00000000000000ee.json" };

    private readonly TinyClient tiny = TinyClient.WithGrounds(TinyKind.Json);
    public void Dispose() => tiny.Dispose();

    private sealed record Shown(Window Window, LibraryPanel Panel, MapState Map)
    {
        public T Only<T>() => Panel.GetVisualDescendants().OfType<T>().Single();
        public ListBox List => Only<ListBox>();
        public CheckBox OnMap => Only<CheckBox>();
        public ComboBox Kinds => Only<ComboBox>();
        public TextBox Search => Panel.GetVisualDescendants().OfType<TextBox>().First();
        public string[] Rows
        {
            get
            {
                Dispatcher.UIThread.RunJobs(); // a change of the text is told a moment later
                return [.. List.Items.OfType<LibraryItem>().Select(i => i.Name)];
            }
        }

        public void WithStatue() => Panel.Map =
            Panel.Map! with { Objects = [.. Map.Objects, new(Placed.NewId(), Statue.OnMap() with { X = 5, Y = 5 })] };
        public void WithoutStatue() => Panel.Map = Panel.Map! with { Objects = Map.Objects };

        /// <summary>What the right button offers on the first row.</summary>
        public MenuItem Menu()
        {
            var at = List.ContainerFromIndex(0)!.TranslatePoint(new(20, 20), Window)!.Value;
            Window.MouseDown(at, MouseButton.Right);
            Window.MouseUp(at, MouseButton.Right);
            Window.UpdateLayout();
            return Assert.Single(Window.GetVisualDescendants().OfType<MenuItem>(), m => m.IsEffectivelyVisible);
        }
    }

    [Fact]
    public Task Own_objects_come_first_in_the_library() => Headless.Run(async () =>
    {
        var client = tiny.Open();
        var map = State(client, "plain");
        var panel = new LibraryPanel { Map = map with { Own = [Snow, Statue, Tree] } };
        var window = new Window { Width = 268, Height = 600, Content = panel };
        window.Show();
        window.UpdateLayout();
        var shown = new Shown(window, panel, map);
        int imports = 0;
        panel.ImportWanted += () => imports++;
        Hand.Click(window, shown.Only<ImportButton>());
        Assert.Equal(1, imports);
        Assert.Equal(["statue", "my tree"], shown.Rows); // also while the client is still looked through
        var before = shown.List.ItemsSource;
        using var pictures = new Thumbnails(client);
        panel.Pictures = pictures;
        Assert.NotSame(before, shown.List.ItemsSource); // or the rows would keep the pictures of the map before
        shown.OnMap.IsChecked = true;
        Assert.Empty(shown.Rows);
        shown.WithStatue();
        Assert.Equal(["statue"], shown.Rows);
        shown.WithoutStatue();
        shown.OnMap.IsChecked = false;
        panel.Library = await Task.Run(() => Library.Gather(client, null, Stop));
        FilteredWithTheRest(shown);
        await ChosenAndDeleted(shown);
        panel.Map = null;
        shown.Kinds.SelectedIndex = 0;
        Assert.DoesNotContain("statue", shown.Rows);
        window.Close();
    });

    private static void FilteredWithTheRest(Shown shown)
    {
        Assert.Equal(["statue", "my tree", "Exit"], shown.Rows.Take(3));
        Assert.Equal(["Everything", "Own", "Pictures"], shown.Kinds.Items.Cast<string>().Take(3));
        shown.Kinds.SelectedItem = "Own";
        Assert.Equal(["statue", "my tree"], shown.Rows);
        shown.Kinds.SelectedItem = "Sounds";
        Assert.DoesNotContain("statue", shown.Rows);
        shown.Kinds.SelectedIndex = 0;
        shown.Search.Text = "tree";
        Assert.Equal(["my tree", "Tree"], shown.Rows);
        shown.Search.Text = "";
        shown.OnMap.IsChecked = true;
        Assert.DoesNotContain("statue", shown.Rows);
        shown.WithStatue();
        Assert.Equal("statue", shown.Rows[0]);
        Assert.Single(shown.Rows, "statue");
        shown.Kinds.SelectedItem = "Own";
        Assert.Equal(["statue"], shown.Rows);
    }

    /// <summary>With the list as <see cref="FilteredWithTheRest"/> leaves it: the statue alone, which is on the map.</summary>
    private static async Task ChosenAndDeleted(Shown shown)
    {
        var (window, panel) = (shown.Window, shown.Panel);
        var gone = new List<OwnThing>();
        LibraryItem? chosen = null;
        panel.DeleteWanted += gone.Add;
        panel.Chosen += item => chosen = item;
        window.UpdateLayout();
        Assert.Contains("Own", Hand.Read(window).Split('\n'));
        Hand.Click(window, shown.List.ContainerFromIndex(0)!);
        Assert.Equal(Statue.OnMap(), chosen!.Example);
        var used = shown.Menu();
        Assert.False(used.IsEnabled);
        Hand.Press(window, Key.Escape);
        await Until(() => !window.GetVisualDescendants().Contains(used), "the menu to close");
        shown.WithoutStatue();
        shown.OnMap.IsChecked = false;
        Assert.Equal(["statue", "my tree"], shown.Rows);
        window.UpdateLayout();
        Hand.Click(window, shown.Menu());
        Assert.Equal([Statue], gone);
    }
}
