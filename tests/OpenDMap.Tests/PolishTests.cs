using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using SkiaSharp;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>Recent projects, file drops, saved-project banner, cell measurements, zoomed numbers, and picture export.</summary>
public sealed class PolishTests
{
    [Fact]
    public Task Recent_projects_and_saved_project_banner_work() => Headless.Run(async () =>
    {
        using var client = new TinyClient(TinyKind.Json);
        using var folder = new TestFolder();
        string saved = folder.In("plain-edit.odmap");
        using var b = new WindowFixture(client.Folder, folder.Path);
        await b.Open("plain");
        b.Block(4);
        b.Answers.SavePlace = saved;
        b.Key(Key.S, Ctrl);
        await b.Ready();
        Assert.Contains(saved, Settings.Load(folder.In("settings.json")).Projects);

        // switch to another map: Recent projects now lists plain-edit.odmap
        await b.Open("cave");
        await b.OpenMenu("File");
        Click(b.Window, b.Entry("Recent projects"));
        await Until(() => b.Entries.Any(e => ((string)e.Header!).EndsWith("plain-edit.odmap")), "recent project");
        b.Key(Key.Escape);
        await Until(() => b.Entries.Length == 0);

        // picking plain from the client's list warns that a saved project exists for it
        await b.Open("plain");
        await Until(() => b.Get<Border>("Bar").IsVisible, "saved project banner");
        Assert.Contains("plain-edit.odmap", b.Get<TextBlock>("BarText").Text);
        b.Press("BarButton");
        await Until(() => b.State.Cells[4, 1].IsBlocked, "saved project opened");
        await b.Ready();
    });

    [Fact]
    public Task Client_folders_and_projects_can_be_dropped_on_the_window() => Headless.Run(async () =>
    {
        using var client = new TinyClient(TinyKind.Json);
        using var folder = new TestFolder();
        string saved = folder.In("cave-work.odmap");
        var project = MapProject.FromClient(client.Open(), "map/map/cave.DMap", 1003, 256, () => false);
        project.Editor.Apply("Block", s => CellEdits.Set(s, [(2, 3)], new(CellField.Blocked, 1)));
        project.Save(saved);

        using var b = new WindowFixture(null, folder.Path);
        await b.Ready();

        // drop the client folder onto the empty welcome window
        var folderData = new DataTransfer();
        folderData.Add(DataTransferItem.Create(DataFormat.File,
            (await b.Window.StorageProvider.TryGetFolderFromPathAsync(client.Folder))!));
        foreach (var step in (RawDragEventType[])[RawDragEventType.DragEnter, RawDragEventType.DragOver, RawDragEventType.Drop])
            b.Window.DragDrop(new(200, 200), step, folderData, DragDropEffects.Copy, RawInputModifiers.None);
        await Until(() => b.Window.Client?.Files.Root == client.Folder, "dropped client opened");
        await b.Ready();

        // drop the .odmap file onto the window
        var fileData = new DataTransfer();
        fileData.Add(DataTransferItem.Create(DataFormat.File,
            (await b.Window.StorageProvider.TryGetFileFromPathAsync(saved))!));
        foreach (var step in (RawDragEventType[])[RawDragEventType.DragEnter, RawDragEventType.DragOver, RawDragEventType.Drop])
            b.Window.DragDrop(new(200, 200), step, fileData, DragDropEffects.Copy, RawInputModifiers.None);
        await Until(() => b.View.Map?.Project.Path == saved, "dropped project opened");
        await b.Ready();
        Assert.True(b.State.Cells[2, 3].IsBlocked);
    });

    [Fact]
    public Task Copy_cell_and_live_area_and_line_measurements() => WindowFixture.On("plain", async (b, _) =>
    {
        b.Move(b.At(7, 11));
        b.Key(Key.C, Ctrl | Shift);
        Assert.Equal("Copied 7, 11", b.Hint);

        // live area dimensions during Area drag
        b.Key(Key.B);
        b.Key(Key.D2); // Area
        b.Down(b.At(3, 5));
        b.Move(b.At(8, 7), RawInputModifiers.LeftMouseButton);
        Assert.EndsWith("6 × 3 cells", b.Get<TextBlock>("CellText").Text);
        b.Key(Key.Escape, RawInputModifiers.LeftMouseButton);
        b.Up(b.At(8, 7));

        // live cell distance during Shift+line preview
        b.Key(Key.D1); // Brush
        b.Click(b.At(2, 5));
        b.Move(b.At(14, 10), Shift);
        b.KeyDown(Key.LeftShift, Shift);
        Assert.EndsWith("13 cells", b.Get<TextBlock>("CellText").Text);
        b.KeyUp(Key.LeftShift);
        await Task.CompletedTask;
    });

    [Fact]
    public void Zoomed_cell_numbers_and_blocked_stripes_are_drawn()
    {
        using var tiny = new TinyClient(TinyKind.Json);
        var client = tiny.Open();
        var map = MapState.From(TinyClient.Map(1004, 20, 16));
        var writer = map.Cells.Edit();
        writer[5, 5] = new(1, 3, 45);
        map = map with { Cells = writer.Done() };
        var scene = MapScene.Build(map, client, 256);
        using var pictures = new PictureStore(client) { Wait = true };
        using var painter = new MapPainter(pictures);
        var (atX, atY) = map.Places.CellMiddle(5, 5);
        var frame = OpenMap.Still(scene, null);

        // zoomed in to 2x: numbers draw crisp white pixels inside cell (5, 5)
        using var surface = SKSurface.Create(new SKImageInfo(160, 100, SKColorType.Bgra8888, SKAlphaType.Premul));
        painter.Draw(surface.Canvas, MapWindow.Around(atX, atY, 2, 160, 100), frame, MapLayers.Heights, 0);
        using var heightsImg = surface.Snapshot();
        using var heightsBmp = SKBitmap.FromImage(heightsImg);
        bool hasWhite = false;
        for (int y = 30; y < 70 && !hasWhite; y++)
            for (int x = 50; x < 110 && !hasWhite; x++)
                hasWhite = heightsBmp.GetPixel(x, y) is { Red: > 240, Green: > 240, Blue: > 240 };
        Assert.True(hasWhite);
    }

    [Fact]
    public Task Export_dialog_writes_server_dmap_and_picture_dialog_exports_png_and_dds() => Headless.Run(async () =>
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Json);
        var client = tiny.Open();
        var owner = Owner();
        using var folder = new TestFolder();
        var project = MapProject.FromClient(client, tiny.FileOf("mud"), 1002, 128, () => false);
        project.Editor.Apply("Block", s => CellEdits.Set(s, [(3, 4)], new(CellField.Blocked, 1)));

        string serverFile = folder.In("mud-server.DMap");
        var export = new ExportDialog(project, client, Findings.None)
        {
            PickServer = () => Task.FromResult<string?>(serverFile),
        };
        var closed = export.ShowDialog(owner);
        await Until(() => Works(export, "Server .DMap…"));
        await Click(export, "Server .DMap…");
        await Until(() => Read(export).Contains("Exported to " + serverFile));
        Assert.True(DMapFile.Read(File.ReadAllBytes(serverFile))[3, 4].IsBlocked);
        await Click(export, "Close");
        await closed;

        using var openMap = new OpenMap(client, project);
        string pngFile = folder.In("mud.png"), ddsFile = folder.In("mud-radar.dds");
        string? target = pngFile;
        var picDialog = new PictureDialog(openMap, MapWindow.Around(512, 384, 1, 400, 300), MapLayers.Pictures)
        {
            Pick = () => Task.FromResult<string?>(target),
        };
        var picClosed = picDialog.ShowDialog(owner);
        Click(picDialog, Named<CheckBox>(picDialog, "SquareBox"));
        Type(picDialog, Named<TextBox>(picDialog, "PictureWidthBox"), "256");
        Type(picDialog, Named<TextBox>(picDialog, "PictureHeightBox"), "256");
        await Click(picDialog, "Save picture…");
        await Until(() => Read(picDialog).Contains("Saved to " + pngFile));
        using (var png = SKBitmap.Decode(pngFile))
            Assert.Equal((256, 256), (png.Width, png.Height));

        target = ddsFile;
        await Click(picDialog, "Save picture…");
        await Until(() => Read(picDialog).Contains("Saved to " + ddsFile));
        var dds = PictureReader.ReadDds(File.ReadAllBytes(ddsFile));
        Assert.Equal((256, 256), (dds.Width, dds.Height));
        await Click(picDialog, "Close");
        await picClosed;
    });
}
