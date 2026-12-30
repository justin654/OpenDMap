using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using SkiaSharp;
using static OpenDMap.Tests.Hand;
using static OpenDMap.Tests.PictureFiles;

namespace OpenDMap.Tests;

/// <summary>The window that makes things out of the user's pictures, on a made-up client.</summary>
public sealed class ImportDialogTests : IDisposable
{
    private readonly TinyClient tiny = TinyClient.WithGrounds(TinyKind.Json);
    private readonly TestFolder folder = new();

    public void Dispose()
    {
        tiny.Dispose();
        folder.Dispose();
    }

    private string File(string name, byte[] data)
    {
        string path = folder.In(name);
        System.IO.File.WriteAllBytes(path, data);
        return path;
    }

    /// <summary>A lamp post of 60 x 200 pixels on white or clear, in a picture of 160 x 240.</summary>
    private static byte[] Lamp(SKColor behind, int flame = 0)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(160, 240, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        using (var paint = new SKPaint { Color = new(60, 50, 40) })
        {
            canvas.Clear(behind);
            canvas.DrawRect(74, 60, 12, 150, paint);
            canvas.DrawRect(50, 210, 60, 10, paint);
            paint.Color = new(255, (byte)(200 - flame * 40), 40);
            canvas.DrawRect(55 + flame * 5, 20, 50 - flame * 10, 40, paint);
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static byte[] Meadow(int width, int height) => Encode(Paint(width, height, (x, y) =>
    {
        uint red = (uint)(60 + 40 * Math.Sin(x / 17.0) * Math.Sin(y / 23.0) + (x * 7 + y * 13) % 9);
        return 0xFF000028 | red << 16 | (uint)(110 + 50 * Math.Sin(x / 40.0 + y / 31.0)) << 8;
    }), SKEncodedImageFormat.Png);

    private OpenMap Open(string name = "cave")
    {
        var client = tiny.Open();
        return new(client, MapProject.FromClient(client, tiny.FileOf(name), null, 128, () => false));
    }

    private static ImportDialog Window(OpenMap map, ImportKind kind, params string[] files) => new(map, kind, files, (8, 8));

    private static async Task<ImportResult?> Answer(ImportDialog dialog, Func<ImportDialog, Task> how, string? picture = null)
    {
        var answer = dialog.ShowDialog<ImportResult?>(Owner());
        await Until(() => Works(dialog, "Import"), "the picture");
        Headless.Shoot(dialog, picture ?? "import"); // drawn once: a click goes to where things were drawn
        await how(dialog);
        return await End(answer);
    }

    private static Func<ImportDialog, Task> Pushing(string button) => d => Click(d, button);
    private static RadioButton Choice(Window window, string text) =>
        window.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Content as string == text);
    private static bool Sees(Window window, string name) =>
        window.GetVisualDescendants().OfType<Control>().Any(c => c.Name == name && c.IsEffectivelyVisible);
    private static void Set(Window window, string name, int value) => Named<NumericUpDown>(window, name).Value = value;
    private static ImportPreview Preview(Window window) => window.GetVisualDescendants().OfType<ImportPreview>().Single();
    private static Point Middle(Window window) => Preview(window).TranslatePoint(new(150, 150), window)!.Value;

    [Fact]
    public Task An_object_from_one_picture() => Headless.Run(async () =>
    {
        using var map = Open();
        string file = File("My Lamp.png", Lamp(SKColors.Transparent));
        var result = await Answer(Window(map, ImportKind.Object, file), async d =>
        {
            Assert.Equal("my-lamp", Named<TextBox>(d, "NameBox").Text);
            Assert.Contains("60 × 200", Read(d));
            Assert.True(Sees(d, "SizeBox") && !Sees(d, "TimeBox") && !Sees(d, "ToleranceBox")
                && !Sees(d, "SideBox") && !Sees(d, "RepeatBox"));
            Set(d, "SizeBox", 50);
            Assert.Contains("30 × 100", Read(d));
            var foot = Middle(d) + new Point(0, 50);
            d.MouseDown(foot, MouseButton.Left);
            d.MouseMove(foot - new Point(0, 20));
            d.MouseUp(foot - new Point(0, 20), MouseButton.Left);
            Click(d, Choice(d, "Lying"));
            Headless.Shoot(d, "import-foot");
            Type(d, Named<TextBox>(d, "NameBox"), "Lamp Post");
            Press(d, Key.Enter);
            await Task.Yield();
        }, "import-object");
        var thing = Assert.Single(result!.Things).Thing;
        Assert.Equal((ImportKind.Object, true, "lamp-post", 15), (result.Kind, result.Lying, thing.Name, thing.FootX));
        Assert.InRange(thing.FootY, 78, 82); // seen as large as on the map
    });

    [Fact]
    public Task A_colour_becomes_clear() => Headless.Run(async () =>
    {
        using var map = Open();
        var result = await Answer(Window(map, ImportKind.Object, File("lamp.png", Lamp(SKColors.White))), async d =>
        {
            Assert.Contains("160 × 240", Read(d));
            Named<ComboBox>(d, "ThroughBox").SelectedIndex = 1;
            Assert.True(Sees(d, "ToleranceBox"));
            var at = Middle(d) + new Point(-60, 0);
            d.MouseMove(at);
            d.MouseDown(at, MouseButton.Left);
            d.MouseUp(at, MouseButton.Left);
            Assert.Contains("60 × 200", Read(d));
            Headless.Shoot(d, "import-see-through");
            Named<ComboBox>(d, "ThroughBox").SelectedIndex = 0;
            Assert.Contains("160 × 240", Read(d));
            Named<ComboBox>(d, "ThroughBox").SelectedIndex = 1;
            d.MouseDown(at, MouseButton.Left);
            d.MouseUp(at, MouseButton.Left);
            await Click(d, "Import");
        });
        var made = Assert.Single(result!.Things);
        Assert.Equal((30, 200), (made.Thing.FootX, made.Thing.FootY));
        Assert.Equal(0u, At(PictureReader.ReadDds(made.Files[made.Thing.Files[0]]), 2, 100) >> 24);
    });

    [Fact]
    public Task Several_pictures_are_one_animation_or_single_objects() => Headless.Run(async () =>
    {
        using var map = Open();
        string[] files = [.. new[] { 10, 2, 1 }.Select((n, i) => File($"lamp {n}.png", Lamp(SKColors.Transparent, i)))];
        var together = await Answer(Window(map, ImportKind.Object, files), async d =>
        {
            Assert.True(Choice(d, "One animation").IsChecked);
            Assert.Equal("lamp", Named<TextBox>(d, "NameBox").Text);
            foreach (string kind in (string[])["Background", "Ground picture"])
                Assert.Equal((false, "Only one picture"), (Choice(d, kind).IsEnabled, ToolTip.GetTip(Choice(d, kind)) as string));
            Set(d, "TimeBox", 250);
            await Click(d, "Import");
        }, "import-animation");
        var thing = Assert.Single(together!.Things);
        Assert.Equal((3, 250, "lamp"), (thing.Thing.Files.Length, thing.Thing.FrameTime, thing.Thing.Name));
        // sorted by their numbers: the one with the widest light was made for number 10
        Assert.Equal(255, Alpha(2));
        Assert.Equal(0, Alpha(0));
        int Alpha(int frame) => PictureReader.ReadDds(thing.Files[thing.Thing.Files[frame]]).Pixels[(20 * 64 + 6) * 4 + 3];

        var single = await Answer(Window(map, ImportKind.Object, files), async d =>
        {
            Click(d, Choice(d, "Single objects"));
            await Until(() => Works(d, "Import") && !Sees(d, "NameBox"));
            Assert.False(Sees(d, "TimeBox"));
            Click(d, Choice(d, "Lying"));
            Headless.Shoot(d, "import-single");
            await Click(d, "Import");
        });
        Assert.Equal(["lamp-1", "lamp-2", "lamp-10"], single!.Things.Select(t => t.Thing.Name));
        Assert.True(single.Lying);

        // names that have nothing to do with each other
        string[] others = [files[0], File("статуя.png", Lamp(SKColors.Transparent)),
            File("雕像.png", Lamp(SKColors.Transparent, 1))];
        var mixed = await Answer(Window(map, ImportKind.Object, others), d =>
        {
            Assert.True(Choice(d, "Single objects").IsChecked);
            return Click(d, "Import");
        });
        Assert.Equal(["lamp-10", "picture", "picture-2"], mixed!.Things.Select(t => t.Thing.Name));
    });

    [Fact]
    public Task A_moving_picture_shows_its_time() => Headless.Run(async () =>
    {
        using var map = Open();
        string file = File("a.gif", Gif(40, 40,
            new(0, 0, 40, 40, (_, _) => 1, 20), new(0, 0, 40, 40, (_, _) => 2, 20), new(0, 0, 40, 40, (_, _) => 3, 40)));
        var result = await Answer(Window(map, ImportKind.Object, file), d =>
        {
            Assert.Equal(200, Named<NumericUpDown>(d, "TimeBox").Value);
            return Click(d, "Import");
        });
        var thing = result!.Things[0].Thing;
        Assert.Equal((4, 200, 3), (thing.Files.Length, thing.FrameTime, thing.Files.Distinct().Count()));
    });

    [Fact]
    public Task Textures_and_stamps() => Headless.Run(async () =>
    {
        using var map = Open("mud");
        string one = File("Луг.png", Meadow(300, 200)), two = File("b.png", Meadow(64, 64));
        var texture = await Answer(Window(map, ImportKind.Texture, one), async d =>
        {
            Assert.Equal("Луг", Named<TextBox>(d, "NameBox").Text);
            Assert.Contains("256 × 128", Read(d));
            Named<ComboBox>(d, "SideBox").SelectedItem = 512;
            Assert.Contains("512 × 256", Read(d));
            await Click(d, "Import");
        }, "import-texture");
        Assert.Equal((OwnKind.Texture, "Луг"), (texture!.Things[0].Thing.Kind, texture.Things[0].Thing.Name));
        Assert.Equal(512, PictureReader.ReadDds(texture.Things[0].Files.Values.Single()).Width);

        var stamps = await Answer(Window(map, ImportKind.Stamp, one, two), Pushing("Import"), "import-stamps");
        Assert.Equal([("Луг", OwnKind.Picture), ("b", OwnKind.Picture)], stamps!.Things.Select(t => (t.Thing.Name, t.Thing.Kind)));
        var stamp = await Answer(Window(map, ImportKind.Stamp, one), Pushing("Import"), "import-stamp");
        Assert.Equal(300, PictureReader.ReadDds(stamp!.Things[0].Files.Values.Single()).Width);
        Assert.Null(stamp.GroundPicture);
    });

    [Fact]
    public Task A_background() => Headless.Run(async () =>
    {
        using var map = Open("mud");
        string file = File("sky.png", Meadow(300, 200));
        var result = await Answer(Window(map, ImportKind.Background, file), async d =>
        {
            Set(d, "DriftAcross", 15);
            Set(d, "DriftDown", -5);
            await Click(d, "Import");
        }, "import-background");
        var made = Assert.Single(result!.Things);
        var ground = (PieceGround)GroundFile.Read(made.Files[made.Thing.Files[0]]);
        Assert.Equal((15, -5), (ground.RollX, ground.RollY));
        Assert.True(ground.Columns * 128 >= 1024 + 1920);

        result = await Answer(Window(map, ImportKind.Background, file), async d =>
        {
            Click(d, Named<CheckBox>(d, "RepeatBox"));
            Headless.Shoot(d, "import-background-once");
            await Click(d, "Import");
        });
        ground = (PieceGround)GroundFile.Read(result!.Things[0].Files[result.Things[0].Thing.Files[0]]);
        Assert.Equal((3, 2), (ground.Columns, ground.Rows));
    });

    [Fact]
    public Task A_picture_of_the_whole_ground() => Headless.Run(async () =>
    {
        using var map = Open("mud"); // 1024 x 768
        string file = File("map.png", Meadow(300, 200));
        var result = await Answer(Window(map, ImportKind.GroundPicture, file), Pushing("Import"), "import-ground");
        var made = Assert.Single(result!.Things);
        Assert.Equal(new PaintSource(PaintKind.Picture, made.Thing.Files, 0, 0, 1024, 768), result.GroundPicture);
        Assert.Equal(300, PictureReader.ReadDds(made.Files.Values.Single()).Width); // not larger than it was

        result = await Answer(Window(map, ImportKind.GroundPicture, File("large.png", Meadow(2100, 1050))), async d =>
        {
            Click(d, Choice(d, "Keep shape"));
            Headless.Shoot(d, "import-ground-keep");
            await Click(d, "Import");
        });
        Assert.Equal((0, 128, 1024, 512), result!.GroundPicture is { } p ? (p.X, p.Y, p.Width, p.Height) : default);
        Assert.Equal(1024, PictureReader.ReadDds(result.Things[0].Files.Values.Single()).Width);
    });

    [Fact]
    public Task What_a_map_can_not_have_is_grey() => Headless.Run(async () =>
    {
        string file = File("a.png", Lamp(SKColors.Transparent));
        GroundPaint? asked = null;
        foreach (bool ground in (bool[])[true, false])
        {
            if (!ground)
                System.IO.File.Delete(tiny.PathOf("map/puzzle/plain.pul"));
            using var map = Open("plain");
            string reason = ground ? "This map's ground is too large" : "This map's ground is missing";
            var dialog = new ImportDialog(map, ImportKind.GroundPicture, [file], (0, 0))
            {
                WhyNotPaint = (_, paint) =>
                {
                    asked = paint;
                    return "This map's ground is too large";
                },
            };
            Assert.Null(await Answer(dialog, d =>
            {
                Assert.True(Choice(d, "Object").IsChecked);
                var picture = Choice(d, "Ground picture");
                Assert.Equal((false, reason), (picture.IsEnabled, ToolTip.GetTip(picture) as string));
                Assert.Equal((ground, ground), (Choice(d, "Texture").IsEnabled, Choice(d, "Stamp").IsEnabled));
                Assert.True(Choice(d, "Background").IsEnabled);
                Assert.Equal(map.State.Version >= 1006, Choice(d, "Lying").IsEnabled);
                return Click(d, "Cancel");
            }, ground ? "import-grey" : null));
        }
        Assert.All(asked!.Tiles.SelectMany(row => row), t => Assert.Equal(PaintPlane.Full, Assert.Single(t!.Parts).Weight));
    });

    [Fact]
    public Task Names_a_table_can_not_hold() => Headless.Run(async () =>
    {
        using var map = Open();
        map.Editor.Apply("Import", s => OwnPictures.Add(s, OwnPictures.Object("lamp", [Paint(20, 20, (_, _) => 0xFFFFFFFF)], 100).Thing));
        var result = await Answer(Window(map, ImportKind.Object, File("lamp.png", Lamp(SKColors.Transparent))), async d =>
        {
            var box = Named<TextBox>(d, "NameBox");
            Assert.Equal("lamp-2", box.Text);
            foreach (var (typed, problem) in ((string, string)[])[("", "Type a name"), ("лампа", "Only a to z, 0 to 9, - and _")])
            {
                Type(d, box, typed);
                await Until(() => Read(d).Contains(problem), problem);
                Press(d, Key.Enter);
                Assert.True(d.IsVisible);
            }
            Headless.Shoot(d, "import-name");
            Click(d, Choice(d, "Background")); // there it can have that name
            await Until(() => Works(d, "Import"));
            await Until(() => !Read(d).Contains("Only a to z"));
            Click(d, Choice(d, "Object"));
            Type(d, box, "Lamp");
            await Click(d, "Import");
        });
        Assert.Equal("lamp-2", result!.Things[0].Thing.Name); // that one is taken
    });

    [Fact]
    public Task Files_that_can_not_be_read() => Headless.Run(async () =>
    {
        using var map = Open();
        string good = File("a1.png", Lamp(SKColors.Transparent)), bad = File("a2.png", [1, 2, 3]);
        string missing = folder.In("gone.png");
        async Task Fails(string problem, bool shows, params string[] files)
        {
            var dialog = Window(map, ImportKind.Object, files);
            var answer = dialog.ShowDialog<ImportResult?>(Owner());
            await Until(() => Read(dialog).Contains(problem), problem);
            Headless.Shoot(dialog, "import-problem");
            Assert.Equal(shows, Works(dialog, "Import"));
            await Click(dialog, "Cancel");
            Assert.Null(await End(answer));
        }
        await Fails("This picture can't be read", false, bad);
        await Fails("gone.png", false, missing);
        await Fails("a2.png: This picture can't be read", false, good, bad);

        // of single objects only the first is read at the beginning
        var single = Window(map, ImportKind.Stamp, good, bad);
        var made = single.ShowDialog<ImportResult?>(Owner());
        await Until(() => Works(single, "Import"));
        Headless.Shoot(single, "import");
        await Click(single, "Import");
        await Until(() => Read(single).Contains("a2.png: This picture can't be read"), "the problem");
        Assert.True(Works(single, "Import") && !made.IsCompleted);
        // and one animation needs all of them, but the way back is open
        Click(single, Choice(single, "Object"));
        await Until(() => !Works(single, "Import") && Read(single).Contains("a2.png"), "the problem again");
        Headless.Shoot(single, "import");
        Click(single, Choice(single, "Single objects"));
        await Until(() => Works(single, "Import"));
        single.Close();
        Assert.Null(await End(made));

        // the way was taken while they were still read
        var quick = Window(map, ImportKind.Object, good, bad);
        var none = quick.ShowDialog<ImportResult?>(Owner());
        Choice(quick, "Single objects").IsChecked = true;
        await Until(() => Works(quick, "Import"), "the first picture");
        quick.Close();
        Assert.Null(await End(none));

        string empty = File("empty.png", Encode(Paint(30, 30, (_, _) => 0), SKEncodedImageFormat.Png));
        await Answer(Window(map, ImportKind.Object, empty), async d =>
        {
            Assert.Contains("This picture is empty", Read(d));
            await Click(d, "Import");
            await Until(() => Read(d).Split("This picture is empty").Length == 3, "the problem");
            await Click(d, "Cancel");
        });
    });

    [Fact]
    public Task It_can_be_closed_while_it_reads() => Headless.Run(async () =>
    {
        using var map = Open();
        string large = File("large.bmp", Bmp(Paint(3000, 3000, (x, y) => (uint)(x * y) | 0xFF000000)));
        var dialog = Window(map, ImportKind.Object, large);
        var answer = dialog.ShowDialog<ImportResult?>(Owner());
        Press(dialog, Key.Escape);
        Assert.Null(await End(answer));
        await Until(() => !dialog.IsVisible);
        System.IO.File.Delete(large); // nothing holds it, or will soon
    });

    [Fact]
    public Task The_keyboard_reaches_everything() => Headless.Run(async () =>
    {
        using var map = Open();
        var result = await Answer(Window(map, ImportKind.Object, File("lamp.png", Lamp(SKColors.Transparent))), async d =>
        {
            var round = Round(d);
            foreach (string part in (string[])["Object", "ImportPreview", "ThroughBox", "Standing", "Import", "Cancel"])
                Assert.Contains(part, round);
            Preview(d).Focus();
            for (int i = 0; i < 7; i++)
                Press(d, Key.Left);
            Press(d, Key.Up);
            await Click(d, "Import");
        });
        var thing = result!.Things[0].Thing;
        Assert.Equal((23, 199), (thing.FootX, thing.FootY));
    });
}
