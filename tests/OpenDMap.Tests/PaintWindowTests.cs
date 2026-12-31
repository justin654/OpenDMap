using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using static OpenDMap.Tests.Hand;
using static OpenDMap.Tests.PaintWindow;

namespace OpenDMap.Tests;

/// <summary>Painting, backgrounds and imports with the mouse and the keys, in the real window.</summary>
public sealed class PaintWindowTests
{
    [Fact]
    public Task The_water_of_the_map_painted_over_its_shore() => With("mud", async (b, _) =>
    {
        b.Press("PaintButton");
        b.Click(b.At(14, 5), keys: RawInputModifiers.Alt);
        Assert.Equal((WaterFiles.Look, "Water"), (Tool(b).Source, Tool(b).SourceName));
        Assert.Equal("Left: paint   Right: erase   Shift: line   Alt: take", b.Said);
        b.Drag(b.At(4, 12), b.At(10, 12));
        await Idle(b);
        Assert.Equal("Paint Water", b.Editor.UndoName);
        Assert.Equal(WaterFiles.Look, Shows(b, 7, 12));
        Assert.True(b.State.Cells[7, 12].IsBlocked);
        Assert.Single(b.State.Layers); // the sky
        await Sees(b, 7, 12, Blue);
        b.Picture("job-water");
        b.Click(b.At(7, 12), MouseButton.Right);
        Assert.Equal("Erase Water", b.Editor.UndoName);
        await Sees(b, 7, 12, Brown);
        Assert.False(b.State.Cells[7, 12].IsBlocked);
    }, tiny => tiny.WithWater().Write("map/puzzle/mud.pul", WaterFiles.Lake));

    [Fact]
    public Task A_road() => With("mud", async (b, _) =>
    {
        b.Get<CheckBox>("GroundBox").IsChecked = false;
        b.Press("PaintButton");
        Assert.True(b.Get<CheckBox>("GroundBox").IsChecked);
        Assert.True(b.InFront(PanelKind.Textures));
        Assert.Equal("Left: paint   Right: original   Shift: line   Alt: take", b.Said);
        await b.Texture("road000");
        Assert.Equal(PaintFixture.Road, Tool(b).Source);
        b.Drag(b.At(4, 12), b.At(10, 12));
        Assert.Equal("Paint road000", b.Editor.UndoName);
        Assert.Equal("Undo Paint road000  Ctrl+Z", ToolTip.GetTip(b.Get<Control>("UndoButton")));
        Assert.Equal(PaintFixture.Road, Shows(b, 7, 12));
        // a click with Shift draws the line on
        b.Move(b.At(10, 18));
        Assert.Null(b.Map.Tools.Preview.Brush!.Value.From);
        b.KeyDown(Key.LeftShift);
        Assert.NotNull(b.Map.Tools.Preview.Brush!.Value.From);
        b.Click(b.At(10, 18), keys: Shift);
        b.KeyUp(Key.LeftShift);
        Assert.Null(b.Map.Tools.Preview.Brush!.Value.From);
        Assert.Equal(PaintFixture.Road, Shows(b, 10, 15));
        await Sees(b, 7, 12, Grey);
        await Sees(b, 10, 13, Grey);
        b.Picture("job-road");
        b.Click(b.At(10, 13), MouseButton.Right);
        Assert.Equal("Original", b.Editor.UndoName);
        Assert.Null(Shows(b, 10, 13));
        await Sees(b, 10, 13, Brown);
        // Esc ends a stroke without it
        int done = b.Editor.Done;
        b.Down(b.At(4, 18));
        b.Move(b.At(6, 18), RawInputModifiers.LeftMouseButton);
        b.Key(Key.Escape);
        b.Up(b.At(6, 18));
        Assert.Equal(done, b.Editor.Done);
        b.Key(Key.V);
        Assert.False(b.Get<CheckBox>("GroundBox").IsChecked);
        // what was painted with stands first in the list
        b.Key(Key.T);
        Assert.Contains("road000", b.Get<TexturePanel>("Textures").Recent[0]);
    });

    [Fact]
    public Task The_first_click_paints_and_a_picked_texture_too() => With("blend", async (b, _) =>
    {
        b.Key(Key.T);
        Assert.NotNull(Tool(b).Source);
        Assert.Equal(b.Get<TexturePanel>("Textures").Textures!.On(b.State, b.Map.Ground)[0].Paths, Tool(b).Source!.Paths);
        b.Key(Key.D3);
        Assert.Equal("Click: fill   Right: original   Shift: everywhere   Alt: take", b.Said);
        await b.Texture("road000");
        b.Click(b.At(6, 14));
        await Idle(b);
        Assert.Equal("Fill road000", b.Editor.UndoName);
        Assert.Equal(PaintFixture.Road, Shows(b, 6, 14));

        // by the menu, with any other tool
        b.Key(Key.V);
        b.Click(b.At(6, 14), MouseButton.Right);
        await Until(() => b.Entries.Length == 7, "the menu");
        Hand.Click(b.Window, b.Entries.Single(e => (string)e.Header! == "Paint with this"));
        await Until(() => b.Map.Tools.Kind == ToolKind.Paint, "the tool");
        Assert.Equal((PaintFixture.Road, "road000"), (Tool(b).Source, Tool(b).SourceName));
    });

    [Fact]
    public Task Snow_from_a_picture() => With("mud", async (b, _) =>
    {
        b.Key(Key.T);
        b.Key(Key.F, Ctrl);
        b.Window.KeyTextInput("road"); // what was looked for must not hide what comes in
        await Import(b, "Texture", Picture(b, "snow", 300, 300, (x, y) => 0xFFE0E8F0 - (uint)((x / 9 + y / 7) % 5)));
        Assert.Equal("Import snow", b.Editor.UndoName);
        Assert.Equal((ToolKind.Paint, "snow"), (b.Map.Tools.Kind, Tool(b).SourceName));
        b.Key(Key.D2);
        b.Drag(b.At(3, 10), b.At(9, 16));
        await Idle(b);
        Assert.Equal("Paint snow", b.Editor.UndoName);
        Assert.Equal(Tool(b).Source, Shows(b, 6, 13));
        await Sees(b, 6, 13, White);
        b.Picture("job-snow");
        // it is in the panel, and can't be deleted while it is on the map
        await b.Texture("snow");
        Assert.NotNull(OwnPictures.WhyNotDelete(b.State, b.State.Own.Single()));
    });

    [Fact]
    public Task A_water_hole_is_covered_and_blocked_again() => With("mud", async (b, _) =>
    {
        b.Key(Key.T);
        await b.Texture("Empty");
        b.Get<NumericUpDown>("PaintSoft").Value = 0;
        b.Click(b.At(8, 13));
        Assert.Equal("Hole", b.Editor.UndoName);
        Assert.Equal(PaintSource.Hole, Shows(b, 8, 13));
        b.Key(Key.K, Ctrl);
        await b.Ready();
        Assert.Equal("Block where there is no ground", b.Editor.UndoName);
        Assert.True(b.State.Cells[8, 13].IsBlocked);
        Assert.False(b.State.Cells[3, 18].IsBlocked);
        Assert.EndsWith("cells blocked", b.Said);
        Assert.True(b.Get<CheckBox>("BlockedBox").IsChecked); // and one sees them
        b.Get<CheckBox>("BlockedBox").IsChecked = false;
        await Sees(b, 8, 13, Blue);
        b.Picture("job-hole");
        b.Key(Key.K, Ctrl);
        await b.Ready();
        Assert.Equal("Nothing to block", b.Said);
        b.Key(Key.Z, Ctrl);
        Assert.DoesNotContain("block", b.Said);
        await b.Texture("grass000");
        b.Click(b.At(8, 13));
        Assert.Equal(PaintFixture.Grass, Shows(b, 8, 13));
        await Sees(b, 8, 13, Green);
    });

    [Fact]
    public Task A_plaza_goes_to_another_map() => With("blend", async (b, _) =>
    {
        b.Key(Key.V);
        b.Key(Key.T);
        b.Key(Key.D4);
        Assert.Equal("Drag: pick up", b.Said);
        b.Drag(b.At(4, 4), b.At(9, 9));
        Assert.Equal("Click: stamp   Right: put away   Alt+drag: pick up", b.Said);
        var pick = Tool(b).Pick;
        Assert.Equal(2, pick!.Things.Things.Length);

        await b.Open("mud");
        Assert.Equal((ToolKind.Paint, PaintShape.Stamp, pick), (b.Map.Tools.Kind, Tool(b).Shape, Tool(b).Pick));
        Assert.True(b.Get<ToggleButton>("PaintStamp").IsChecked);
        int trees = b.State.Objects.Length;
        b.Click(b.At(10, 16));
        Assert.Equal("Stamp", b.Editor.UndoName);
        Assert.Equal(trees + 2, b.State.Objects.Length);
        Assert.NotNull(Shows(b, 10, 16));
        await b.Settled();
        await Sees(b, 8, 15, Green);
        b.Picture("job-plaza");
        b.Key(Key.Escape);
        Assert.Null(Tool(b).Pick);
        Assert.Equal("Drag: pick up", b.Said);
        // with another tool in the hand the next map is only looked at
        b.Drag(b.At(4, 4), b.At(9, 9));
        b.Key(Key.V);
        b.Pickers.Over = true; // don't save
        await b.Open("blend");
        Assert.Equal(ToolKind.View, b.Map.Tools.Kind);
        Assert.NotNull(Tool(b).Pick);
    });

    [Fact]
    public Task An_island_under_a_sky() => With("mud", async (b, _) =>
    {
        Hand.Click(b.Window, b.Background());
        b.Press("DeleteBackground");
        await b.Ready();
        Assert.Empty(b.State.Layers);
        b.Key(Key.D1, Shift);
        Assert.False(b.Window.Layers.On.HasFlag(MapLayers.Backgrounds));
        b.Key(Key.B, Ctrl);
        var dialog = await b.Dialog<BackgroundDialog>();
        await Until(() => Read(dialog).Contains("sky"), "the backgrounds");
        Hand.Click(dialog, Named<CheckBox>(dialog, "ShowAll"));
        dialog.UpdateLayout();
        var list = dialog.GetVisualDescendants().OfType<ListBox>().Single();
        Hand.Click(dialog, list.ContainerFromIndex(0)!, 2);
        await b.Ready();
        Assert.Equal("Add background", b.Editor.UndoName);
        Assert.True(b.Window.Layers.On.HasFlag(MapLayers.Backgrounds));
        Assert.True(b.Background().IsEffectivelyVisible && b.Background().IsLit);
        b.Window.UpdateLayout();
        b.Key(Key.T);
        await b.Texture("Empty");
        b.Key(Key.D3);
        b.Click(b.At(6, 14), keys: Shift);
        await Idle(b);
        await b.Settled();
        await Sees(b, 6, 12, Blue);
        b.Picture("job-island");

        // over the ground, faster, and gone again
        Hand.Click(b.Window, b.Background()); // the tool has let go of it
        b.Press("BackgroundUp");
        Assert.Equal("Move background", b.Editor.UndoName);
        await b.Settled();
        b.Picture("job-island-over");
        b.Get<NumericUpDown>("SpeedAcross").Value = 60;
        b.Get<LayerPanel>("LayerPanel").Finish();
        Assert.Equal((60, "Background speed"), (b.State.Layers.Single().Info.MoveRateX, b.Editor.UndoName));
        b.Get<NumericUpDown>("DriftDown").Value = 25;
        b.Key(Key.S, Ctrl); // before saving, what still waits is done
        b.Pickers.SavePlace = Path.Combine(b.Folder, "island.odmap");
        await b.Ready();
        var sky = (BackgroundObject)b.State.Layers.Single().Items.Single().Thing;
        Assert.True(OwnFiles.IsOurs(sky.File.Value));
        Assert.Equal(25, ((PieceGround)b.Map.Files.ReadGround(sky.File.Value)!).RollY);
        b.Press("DeleteBackground");
        await b.Ready();
        Assert.Empty(b.State.Layers);
    });

    [Fact]
    public Task A_hidden_background_is_only_not_drawn() => With("mud", async (b, _) =>
    {
        var (before, ground) = (b.State, b.Map.Scene.GroundPlace);
        var small = b.Map.Overview(b.Map.Scene, null, 200, 150);
        var (x, y) = b.State.Places.CellAt(ground.Left + 2.5 * 128, ground.Top + 3.5 * 128); // the hole
        await Sees(b, x, y, Blue);
        b.View.Hidden = [b.State.Layers.Single().Items.Single().Id];
        await Sees(b, x, y, c => c.Red + c.Green + c.Blue == 0);
        Assert.Equal(small, b.Map.Overview(b.Map.Scene, null, 200, 150));
        Assert.Same(before, b.State);
        b.View.Hidden = [];
        await Sees(b, x, y, Blue);
    });

    [Fact]
    public Task Effects_in_a_background_are_asked_about() => With("mud", async (b, _) =>
    {
        var fire = new Placed(Placed.NewId(), new EffectObject { Name = new(64, "fire"), X = 5, Y = 6 }.FitTo(b.State.Version));
        b.Editor.Apply("Add", s => s with { Layers = [.. s.Layers.Select(l => l with { Items = l.Items.Add(fire) })] });
        var before = b.State;
        (string, int, string)[] answers = [("Cancel", 2, "Add"), ("Keep them", 1, "Delete background"), ("Delete", 0, "Delete background")];
        foreach (var (answer, things, step) in answers)
        {
            Hand.Click(b.Window, b.Background());
            b.Press("DeleteBackground");
            await Until(() => b.Window.OwnedWindows.Count == 1, "the question");
            var question = Child(b.Window);
            Assert.Contains("Delete the effect in it too?", Read(question));
            await Click(question, answer);
            await b.Ready();
            Assert.Equal((things, step), (b.State.Layers.Sum(l => l.Items.Length), b.Editor.UndoName));
            if (b.State != before)
                b.Key(Key.Z, Ctrl);
        }
    });

    [Fact]
    public Task Pictures_become_what_the_window_says() => With("mud", async (b, client) =>
    {
        string statue = Picture(b, "statue", 40, 90, (x, y) => x is > 5 and < 34 && y > 5 ? 0xFF909090 : 0);
        await Import(b, "Object", statue);
        Assert.Equal((ToolKind.Place, "Import statue"), (b.Map.Tools.Kind, b.Editor.UndoName));
        b.Click(b.At(10, 14));
        Assert.Equal("Place statue", b.Editor.UndoName);
        Assert.Contains(b.State.Objects, o => o.Thing is CoverObject { X: 10, Y: 14 } c && c.Key.Value == "statue");
        b.Key(Key.V);
        await b.Settled();
        Assert.Empty(b.Map.Scene.Missing);

        await Import(b, "Stamp", statue);
        Assert.Equal((ToolKind.Paint, PaintShape.Stamp, false), (b.Map.Tools.Kind, Tool(b).Shape, Tool(b).Pick!.FromMap));
        b.Click(b.At(6, 14));
        Assert.Equal(PaintKind.Picture, Shows(b, 6, 14)?.Kind);

        await Import(b, "Background", Picture(b, "clouds", 256, 256, (_, y) => 0xFF406080 + (uint)y / 4));
        Assert.Equal("Import clouds", b.Editor.UndoName);
        Assert.Equal(2, b.State.Layers.Length);

        await Import(b, "Ground picture", Picture(b, "all", 512, 384, (x, y) => 0xFF000000 | (uint)(x / 2) << 8 | (uint)(y / 2)));
        Assert.Equal("Ground picture", b.Editor.UndoName);
        Assert.Equal(PaintKind.Picture, Shows(b, 3, 18)?.Kind);
        await b.Settled();
        b.Picture("job-import");

        // saved, opened, and out again
        b.Pickers.SavePlace = Path.Combine(b.Folder, "all.odmap");
        b.Key(Key.S, Ctrl);
        await b.Ready();
        Assert.False(b.Editor.Unsaved);
        b.Pickers.ServerPlace = Path.Combine(b.Folder, "server.DMap");
        b.Key(Key.E, Ctrl | Shift);
        await b.Ready();
        Assert.Equal("Exported as server.DMap", b.Said);
        Assert.True(File.Exists(b.Pickers.ServerPlace));
        b.Editor.GoTo(0);
        Assert.True(b.State.SameAs(b.Map.Project.Original!));
        b.Pickers.Over = true;
        b.Pickers.Project = b.Pickers.SavePlace;
        await b.Menu("Open project…");
        await Until(() => b.Map.Project.Path == b.Pickers.SavePlace, "the project");
        await b.Ready();
        Assert.Equal(4, b.State.Own.Length);
    });

    [Fact]
    public Task Files_are_dropped_where_they_belong() => With("mud", async (b, _) =>
    {
        string file = Picture(b, "leaf", 64, 64, (_, _) => 0xFF20A030);
        b.Key(Key.T);
        foreach (var (place, kind) in ((string, string)[])[("Textures", "Texture"), ("View", "Object")])
        {
            var control = b.Get<Control>(place);
            var at = control.TranslatePoint(new(control.Bounds.Width / 2, control.Bounds.Height / 2), b.Window)!.Value;
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(DataFormat.File, (await b.Window.StorageProvider.TryGetFileFromPathAsync(file))!));
            foreach (var step in (RawDragEventType[])[RawDragEventType.DragEnter, RawDragEventType.DragOver, RawDragEventType.Drop])
                b.Window.DragDrop(at, step, data, DragDropEffects.Copy, RawInputModifiers.None);
            var dialog = await b.Dialog<ImportDialog>();
            await Until(() => Works(dialog, "Import"), "the picture");
            Assert.True(dialog.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Content as string == kind).IsChecked);
            Headless.Shoot(dialog, "drop-" + kind); // drawn once: a click goes to where things were drawn
            await Click(dialog, "Cancel");
            await b.Ready();
        }
        Assert.Null(b.Editor.UndoName);
    });

    [Fact]
    public Task Another_client_starts_with_a_texture_of_its_own() => With("blend", async (b, _) =>
    {
        b.Key(Key.T);
        await Import(b, "Texture", Picture(b, "mine", 64, 64, (_, _) => 0xFF884422));
        b.Key(Key.D4);
        b.Drag(b.At(4, 4), b.At(6, 6));
        Assert.NotNull(Tool(b).Pick);
        using var second = TinyClient.WithGrounds(TinyKind.Json);
        (b.Pickers.Client, b.Pickers.Over) = (second.Folder, true);
        var first = b.Window.Client;
        await b.Menu("Open a client folder…");
        await Until(() => b.Window.Client is { } now && now != first, "the other client");
        await b.Open("mud");
        await Until(() => b.Get<TexturePanel>("Textures").Textures is not null, "the textures");
        b.Key(Key.T);
        Assert.Null(Tool(b).Pick);
        Assert.NotEqual("mine", Tool(b).SourceName);
        Assert.NotEqual("", Tool(b).SourceName);
    });

    [Fact]
    public Task An_export_that_fails_says_why() => With("mud", async (b, _) =>
    {
        b.Pickers.ServerPlace = Path.Combine(b.Folder, "no such folder", "mud.DMap");
        b.Key(Key.E, Ctrl | Shift);
        await Until(() => b.Window.OwnedWindows.Count == 1, "the reason");
        await Click(Child(b.Window), "OK");
        await b.Ready();
        Assert.False(Directory.Exists(Path.GetDirectoryName(b.Pickers.ServerPlace)));
        Assert.DoesNotContain("Export", b.Said);
    });

    [Fact]
    public Task An_own_picture_is_deleted_once_nothing_uses_it() => With("mud", async (b, _) =>
    {
        await Import(b, "Texture", Picture(b, "sand", 64, 64, (_, _) => 0xFFDDCC88));
        b.Click(b.At(6, 14));
        Assert.Equal("Paint sand", b.Editor.UndoName);
        await Delete(works: false);
        b.Key(Key.Escape);
        b.Key(Key.Z, Ctrl);
        await Delete(works: true);
        Assert.Equal("Delete sand", b.Editor.UndoName);
        Assert.Empty(b.State.Own);

        async Task Delete(bool works)
        {
            b.Window.UpdateLayout();
            var square = b.Get<TexturePanel>("Textures").GetVisualDescendants().OfType<Control>()
                .First(c => c.IsEffectivelyVisible && ToolTip.GetTip(c) as string == "sand");
            var at = square.TranslatePoint(new(10, 10), b.Window)!.Value;
            b.Click(at, MouseButton.Right);
            await Until(() => b.Entries.Any(e => e.Header as string == "Delete"), "the menu");
            var del = b.Entry("Delete");
            Assert.Equal(works, del.IsEffectivelyEnabled);
            if (works)
                Hand.Click(b.Window, del);
        }
    });

    [Fact]
    public Task Without_a_ground_painting_says_so() => With("blend", async (b, client) =>
    {
        File.Delete(client.PathOf("map/puzzle/mud.pul"));
        await b.Open("mud");
        b.Key(Key.T);
        b.Click(b.At(6, 14));
        Assert.Equal("This map's ground is missing", b.Said);
        b.Click(b.At(6, 14), keys: Alt);
        b.Key(Key.K, Ctrl);
        await b.Ready();
        Assert.Equal("This map's ground is missing", b.Said);
        Assert.Null(b.Editor.UndoName);
    });

    [Fact]
    public Task Before_a_texture_is_known_the_brush_asks_for_one() => With("mud", (b, _) =>
    {
        b.Map.Tools.Choose(ToolKind.Paint);
        (Tool(b).Source, Tool(b).SourceName) = (null, "");
        b.Click(b.At(6, 14));
        Assert.Equal("Choose a texture", b.Said);
        Assert.Null(b.Editor.UndoName);
        return Task.CompletedTask;
    });
}
