using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.PanelHand;

namespace OpenDMap.Tests;

/// <summary>How many clicks each thing takes in the real window. None of them may become more.</summary>
public sealed class ClickTests
{
    /// <summary>A click, a drag and a button of a dialog are one each; what is typed is none.</summary>
    private sealed class Mouse(WindowFixture b)
    {
        private int clicks;

        /// <summary>Checks what was needed since the last time.</summary>
        public void Took(int wanted, string what)
        {
            Assert.Equal((what, wanted), (what, clicks));
            clicks = 0;
        }

        /// <summary>In a dialog of Windows, which is not there in a test.</summary>
        public void InWindows(int count) => clicks += count;

        private void Click(Action act)
        {
            clicks++;
            act();
            b.Window.UpdateLayout();
        }

        public void Press(string name) => Click(() => b.Press(name));
        public void On(Control control) => Click(() => Hand.Click(b.Window, control));
        public void On(int x, int y, int up = 0) => Click(() => b.Click(b.At(x, y, up)));
        public void Drag(Point from, Point to) => Click(() => b.Drag(from, to));
        public void Drag(int fromX, int fromY, int toX, int toY) => Drag(b.At(fromX, fromY), b.At(toX, toY));
        public void Group(string panel, string group) => Click(() => Browser.Choose(b.Window, b.Get<Control>(panel), group));
        public void Row(string layer) => On(LayerOf(layer));
        public void Eye(string layer) => On(LayerOf(layer).Eye);

        public async Task Texture(string name)
        {
            clicks++;
            await b.Texture(name);
        }

        public async Task Pick(string name)
        {
            clicks++;
            await b.Pick(name);
        }

        public async Task Map(string name)
        {
            var list = b.Get<ListBox>("MapList");
            await Until(() => list.ItemCount > 0, "the client");
            var item = list.Items.OfType<MapItem>().Single(m => m.Name == name);
            list.ScrollIntoView(item);
            b.Window.UpdateLayout();
            On(list.ContainerFromItem(item)!);
            await Until(() => b.View.Map?.Project.Info.Name == name, "the map");
            await b.Ready();
            b.View.CenterOn(b.State.Places.PixelWidth / 2, b.State.Places.PixelHeight / 2, 1);
            await b.Settled();
        }

        public async Task Menu(string entry)
        {
            clicks += 2;
            await b.Menu(entry);
        }

        public async Task In(Window dialog, string button)
        {
            clicks++;
            await Hand.Click(dialog, button);
        }

        public void In(Window dialog, Control control)
        {
            clicks++;
            Hand.Click(dialog, control);
        }

        public LayerRow LayerOf(string name)
        {
            b.Window.UpdateLayout();
            return b.Get<LayerPanel>("LayerPanel").GetVisualDescendants().OfType<LayerRow>().Single(r => r.Text == name);
        }
    }

    private static Task On(string? map, Func<WindowFixture, Mouse, TinyClient, Task> test) => Headless.Run(async () =>
    {
        using var client = TinyClient.WithGrounds(TinyKind.Json);
        using var b = new WindowFixture(map is null ? null : client.Folder, realDialogs: true);
        await b.Ready();
        var mouse = new Mouse(b);
        if (map is not null)
        {
            await Until(() => b.Get<ListBox>("MapList").ItemCount > 0, "the client");
            await b.Ready();
            await mouse.Map(map);
            mouse.Took(1, "open the first map");
        }
        await test(b, mouse, client);
        await PaintWindow.Idle(b);
    });

    [Fact]
    public Task A_client_is_opened() => On(null, async (b, mouse, client) =>
    {
        b.Pickers.Client = client.Folder;
        mouse.Press("OpenButton");
        mouse.InWindows(2);
        await Until(() => b.Get<ListBox>("MapList").ItemCount > 0, "the client");
        mouse.Took(3, "open a client");
        await b.Ready();
        await mouse.Map("mud");
        mouse.Took(1, "open a map");
        mouse.Press("PaintSpace");
        mouse.On(Tab(b, PanelKind.Maps));
        await mouse.Map("blend");
        mouse.Took(3, "take Paint, and open another map while painting");
        mouse.Press("CellsSpace");
        mouse.Took(1, "take Cells");
        mouse.On(Tab(b, PanelKind.Maps));
        await mouse.Map("mud");
        mouse.Took(2, "open another map, from the folded row");
    });

    [Fact]
    public Task Ground_is_painted() => On("mud", async (b, mouse, _) =>
    {
        mouse.Press("PaintButton");
        await mouse.Texture("grass000");
        mouse.Drag(5, 12, 9, 12);
        mouse.Took(3, "paint a road");
        mouse.Press("ObjectsSpace");
        mouse.Took(1, "take Objects");
        mouse.Press("PaintSpace");
        await mouse.Texture("earth000");
        mouse.Drag(5, 14, 9, 14);
        mouse.Took(3, "paint a road, from another workspace");
        Assert.Equal(2, b.Editor.Done);

        mouse.Group("Textures", "In this map");
        mouse.Took(1, "only the textures of this map");
        mouse.Group("Textures", "road");
        mouse.Took(1, "the textures of one folder");
        Assert.Equal(["Empty", "Original", "Water", "road000"], Browser.Names(b.Get<TexturePanel>("Textures")));
        mouse.Group("Textures", "All");
        mouse.Took(1, "all textures");
        var slider = b.Get<PaintStrip>("PaintOptions").GetVisualDescendants().OfType<Slider>().First(s => s.IsEffectivelyVisible);
        double size = slider.Value;
        mouse.On(slider);
        mouse.Took(1, "change the size");
        Assert.NotEqual(size, slider.Value);
        await mouse.Texture("Empty");
        mouse.Drag(6, 13, 7, 13);
        mouse.Took(2, "make a hole");
        mouse.On(History(b, 1));
        mouse.Took(1, "go back some steps");
        Assert.Equal(1, b.Editor.Done);
    });

    [Fact]
    public Task Ground_is_copied() => On("mud", async (b, mouse, _) =>
    {
        mouse.Press("PaintButton");
        mouse.Press("PaintStamp");
        mouse.Drag(4, 12, 6, 13);
        mouse.On(9, 14);
        await PaintWindow.Idle(b);
        mouse.Took(4, "copy ground");
        Assert.Equal(1, b.Editor.Done);
        b.Pickers.Over = true; // nothing is asked about what isn't saved

        mouse.Press("PaintStamp");
        b.Key(Key.Escape);
        mouse.Drag(4, 12, 6, 13);
        mouse.On(Tab(b, PanelKind.Maps));
        await mouse.Map("blend");
        mouse.Press("PaintButton");
        mouse.On(5, 12);
        await PaintWindow.Idle(b);
        mouse.Took(6, "copy ground from another map");
        Assert.Equal(1, b.Editor.Done);
    });

    [Fact]
    public Task Things_are_placed_and_changed() => On("mud", async (b, mouse, _) =>
    {
        mouse.Press("PlaceButton");
        await mouse.Pick("Tree");
        mouse.On(8, 14);
        mouse.Took(3, "place a thing");
        Assert.Equal(1, b.Editor.Done);
        mouse.Group("Things", "Scenes");
        mouse.Took(1, "only the scenes");
        b.Key(Key.V);
        await b.Settled();
        mouse.On(8, 14, TinyClient.TreeMiddle);
        mouse.On(b.Fields[0]);
        mouse.Took(2, "change a number of a thing");
        b.Key(Key.A, Hand.Ctrl);
        b.Window.KeyTextInput("7");
        b.Key(Key.Enter);
        Assert.Equal(7, ((CoverObject)b.State.Find(b.Editor.Selection.Single())!.Thing).X);
        mouse.Eye("Effects");
        mouse.Took(1, "see the effects");
        Assert.True(b.Window.Layers.On.HasFlag(Rendering.MapLayers.Effects));

        mouse.Press("ExitButton");
        mouse.On(5, 14);
        mouse.On(b.Fields[^1]);
        mouse.Took(3, "an exit with its number");
        mouse.Press("PaintSpace");
        mouse.Press("ExitButton");
        mouse.On(6, 15);
        mouse.On(Tab(b, PanelKind.Properties));
        mouse.On(b.Fields[^1]);
        mouse.Took(5, "take Paint, and an exit with its number while painting");
    });

    [Fact]
    public Task A_picture_of_ones_own_is_placed() => On("mud", async (b, mouse, _) =>
    {
        string file = PaintWindow.Picture(b, "leaf", 64, 64, (_, _) => 0xFF20A030);
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(DataFormat.File, (await b.Window.StorageProvider.TryGetFileFromPathAsync(file))!));
        foreach (var step in (RawDragEventType[])[RawDragEventType.DragEnter, RawDragEventType.DragOver, RawDragEventType.Drop])
            b.Window.DragDrop(Map(b).Center, step, data, DragDropEffects.Copy, RawInputModifiers.None);
        mouse.InWindows(1);
        await Place(5);
        mouse.Took(5, "a picture of one's own, dropped");

        b.Key(Key.V);
        mouse.On(Tab(b, PanelKind.Library));
        mouse.Took(1, "to the library");
        b.Pickers.Pictures = [PaintWindow.Picture(b, "stone", 64, 64, (_, _) => 0xFF808080)];
        mouse.On(b.Get<LibraryPanel>("Things").Tools.GetVisualDescendants().OfType<ImportButton>().Single());
        mouse.InWindows(2);
        await Place(9);
        mouse.Took(7, "the same without dropping");

        async Task Place(int x)
        {
            var dialog = await b.Dialog<ImportDialog>();
            await Until(() => Hand.Works(dialog, "Import"), "the picture");
            mouse.In(dialog, dialog.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Content as string == "Object"));
            Headless.Shoot(dialog, "clicks-import"); // drawn once: a click goes to where things were drawn
            mouse.In(dialog, dialog.GetVisualDescendants().OfType<ImportPreview>().Single());
            await mouse.In(dialog, "Import");
            await Until(() => !dialog.IsVisible, "the import");
            await b.Ready();
            mouse.On(x, 14);
            Assert.Contains(b.State.Objects, o => o.Thing is CoverObject { Y: 14 } c && c.X == x);
        }
    });

    [Fact]
    public Task A_sky_is_put_behind() => On("mud", async (b, mouse, _) =>
    {
        b.Editor.Apply("Delete background", s => s with { Layers = [] });
        mouse.Press("AddBackground");
        var dialog = await b.Dialog<BackgroundDialog>();
        await Until(() => Hand.Named<ListBox>(dialog, "BackgroundList").ItemCount > 0, "the skies");
        dialog.UpdateLayout();
        mouse.In(dialog, dialog.GetVisualDescendants().OfType<ListBoxItem>().First());
        await mouse.In(dialog, "Add background");
        await b.Ready();
        mouse.Took(3, "a sky behind an island");
        Assert.Single(b.State.Layers);
        mouse.On(Speed(b));
        mouse.Took(1, "its speed, right after");
        mouse.Row("Ground");
        mouse.Took(1, "take the ground");
        string sky = b.Background().Text!;
        mouse.Row(sky);
        mouse.On(Speed(b));
        mouse.Took(2, "its speed, later");
        var (from, to) = (Place(b, b.Background()), Place(b, mouse.LayerOf("Water")));
        mouse.Drag(from.Center, new(to.Center.X, to.Top + 3));
        mouse.Took(1, "move it over the ground");
        Assert.True(mouse.LayerOf(sky).Bounds.Y < mouse.LayerOf("Ground").Bounds.Y);
        await mouse.Menu("Block where there is no ground");
        mouse.Took(2, "block where there is no ground");
    });

    [Fact]
    public Task Cells_are_changed() => On("mud", (b, mouse, _) =>
    {
        mouse.Press("BlockedButton");
        mouse.Drag(5, 12, 9, 12);
        mouse.Took(2, "block cells");
        mouse.Press("HeightsButton");
        mouse.Press("RaiseButton");
        mouse.Drag(5, 14, 9, 14);
        mouse.Took(3, "raise a hill");
        Assert.Equal(2, b.Editor.Done);
        mouse.On(b.Get<Slider>("ZoomSlider"));
        mouse.Took(1, "zoom to a value");
        Assert.NotEqual(1, b.View.Zoom);
        b.Key(Key.V);
        Assert.Contains("1004", Hand.Read(b.Window));
        mouse.Took(0, "read the file format");
        mouse.Press("CellsSpace");
        mouse.Took(1, "take Cells");
        mouse.Press("SizeButton");
        mouse.Took(1, "read the file format, with Properties folded");
        Assert.True(b.InFront(PanelKind.Properties));
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_map_is_made_checked_and_installed() => On("mud", async (b, mouse, _) =>
    {
        b.Block(5);
        mouse.Press("CheckButton");
        mouse.Took(1, "check");
        (await b.Dialog<CheckDialog>()).Close();
        mouse.Press("InstallButton");
        await mouse.In(await b.Dialog<InstallDialog>(), "Install");
        await b.Ready();
        mouse.Took(2, "install");
        mouse.Press("BarButton");
        await b.Ready();
        mouse.Took(1, "undo an install at once");
        mouse.Press("InstallButton");
        await mouse.In(await b.Dialog<InstallDialog>(), "Install");
        await b.Ready();
        mouse.Took(2, "install again");
        await mouse.Menu("Installs…");
        var installs = await b.Dialog<InstallsDialog>();
        mouse.In(installs, installs.GetVisualDescendants().OfType<ListBoxItem>().First());
        await mouse.In(installs, "Put the old files back");
        mouse.Took(4, "undo an install later");
        await Until(() => Hand.Read(installs).Contains("is as it was before."), "the old files");
        installs.Close();
        await b.Ready();

        mouse.Press("ExportButton");
        mouse.Took(1, "export");
        (await b.Dialog<ExportDialog>()).Close();
        await b.Ready();
        b.Pickers.ServerPlace = Path.Combine(b.Folder, "server.DMap");
        await mouse.Menu("Export for a server…");
        mouse.Took(2, "export for a server");
        await b.Ready();
        b.Pickers.Over = true;
        await mouse.Menu("New map…");
        mouse.Took(2, "a new map");
        (await b.Dialog<NewMapDialog>()).Close();
        await b.Ready();
    });

    private static Control History(WindowFixture b, int step)
    {
        var list = b.Get<ListBox>("Steps");
        list.ScrollIntoView(step);
        b.Window.UpdateLayout();
        return list.ContainerFromIndex(step)!;
    }

    private static TextBox Speed(WindowFixture b)
    {
        b.Window.UpdateLayout();
        return b.Get<LayerPanel>("LayerPanel").GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible);
    }
}
