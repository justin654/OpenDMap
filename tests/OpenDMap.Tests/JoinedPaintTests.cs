using System.Collections.Immutable;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using SkiaSharp;

namespace OpenDMap.Tests;

/// <summary>
/// Painting from the list of textures to the client's files, without the window: every part hands on to the next as it does there.
/// </summary>
public sealed class JoinedPaintTests : IDisposable
{
    private readonly TinyClient tiny = TinyClient.WithGrounds(TinyKind.Json);
    private readonly TestFolder folder = new();

    public void Dispose()
    {
        tiny.Dispose();
        folder.Dispose();
    }

    private MapProject Open(GameClient client, string name) => PaintedInstallHelpers.Open(tiny, client, name);

    private static byte[][] Look(MapProject project, LayeredFiles files)
    {
        var state = project.Editor.State;
        var ground = PaintBase.Of(state, files, project.Info.PieceSize)!;
        var pixels = new GroundPixels(files, new(files), ground);
        return [.. from row in Enumerable.Range(0, state.Paint!.Rows) from column in Enumerable.Range(0, state.Paint.Columns)
            select Tile(column, row)];

        byte[] Tile(int column, int row)
        {
            byte[] to = new byte[PaintPlane.Count * 4];
            pixels.Tile(state.Paint, column, row, to);
            return to;
        }
    }

    /// <summary>Picked up on another map, with a picture of ours on it.</summary>
    private (GroundPick Pick, string Picture) StampOfAnotherMap(GameClient client)
    {
        var other = Open(client, "mud");
        var theirs = other.FilesOver(client);
        byte[] made = DdsWriter.Write(PictureReader.ReadTga(TinyClient.Tga(128, 64, 0xFF3060C0, clear: 8)));
        string picture = OwnFiles.Picture(made);
        theirs.Add(new Dictionary<string, byte[]> { [picture] = made });
        var otherGround = PaintBase.Of(other.Editor.State, theirs, 128)!;
        other.Editor.Apply("Stamp", s => StampEdits.Stamp(s, new(theirs, new(theirs), otherGround),
            GroundPick.OfPicture(picture, 128, 64, theirs), 6, 9, 0, StampParts.Ground));
        var pick = GroundPick.Of(other.Editor.State, otherGround, new(4, 7, 9, 12), theirs);
        Assert.Equal([picture], pick.Files.Keys);
        return (pick, picture);
    }

    [Theory, InlineData("mud"), InlineData("blend")]
    public void What_was_painted_comes_back_from_the_project_and_looks_the_same(string name)
    {
        var client = tiny.Open();
        var textures = TextureLibrary.Gather(client, null, Stop);
        var family = new PaintSource(PaintKind.Texture, textures.Items.Single(i => i.Paths.Length == 4).Paths);
        var road = new PaintSource(PaintKind.Texture, textures.Items.Single(i => i.Name == "road000").Paths);
        var project = Open(client, name);
        var files = project.FilesOver(client);
        var ground = PaintBase.Of(project.Editor.State, files, project.Info.PieceSize)!;
        var pixels = new GroundPixels(files, new(files), ground);

        // the road first, on corners where there are any, then the family over it, and some of the original brought back softly
        void Stroke(PaintSource? source, bool corners, double x, double y) => project.Editor.Apply("Paint", s =>
        {
            var (paint, number) = source is null ? (s.Paint!, -1) : PaintEdits.With(s.Paint ?? GroundPaint.None(ground.Stamp), source);
            var stroke = new PaintStroke(paint, pixels, number, 200, 50, 80, corners);
            stroke.To(x, y);
            return PaintEdits.SetPaint(s, stroke.To(x + 200, y + 100));
        });
        Stroke(road, name == "blend", 100, 200);
        Stroke(family, false, 350, 300);
        Stroke(null, false, 250, 250);
        Assert.Equal([family, road], textures.On(project.Editor.State, null)
            .Select(i => new PaintSource(PaintKind.Texture, i.Paths)).OrderByDescending(s => s.Paths.Length));

        var (pick, picture) = StampOfAnotherMap(client);
        files.Add(pick.Files);
        project.Editor.Apply("Stamp", s => StampEdits.Stamp(s, pixels, pick, 5, 8, 20, StampParts.All));

        // a sky that got a movement of its own
        var (sky, file) = LayerEdits.WithRoll((PieceGround)files.ReadGround("map/puzzle/sky.pul")!, 0, 7);
        files.Add(new Dictionary<string, byte[]> { [sky] = file });
        project.Editor.Apply("Add background", s => LayerEdits.Add(s, sky));

        var now = Look(project, files);
        string path = folder.In("a.odmap");
        project.Save(path);
        Assert.False(project.Editor.Unsaved);
        var again = MapProject.Open(path, () => false, Stop);
        var later = again.FilesOver(tiny.Open());
        Assert.Equal(new[] { picture, sky }.Order(StringComparer.Ordinal), later.Added.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(now, Look(again, later));
        var added = again.Editor.State.Layers.SelectMany(l => l.Items).Select(i => i.Thing).OfType<BackgroundObject>()
            .Single(b => OwnFiles.IsOurs(b.File.Value));
        Assert.Equal(7, ((PieceGround)later.ReadGround(added.File.Value)!).RollY);
        Assert.Equal("sky", LayerEdits.NameOf(again.Editor.State, added.File.Value, path => later.ReadGround(path) as PieceGround, null));

        // and all of it can be taken back
        while (project.Editor.UndoName is not null)
            project.Editor.Undo();
        Assert.True(project.Editor.State.SameAs(project.Original!));
    }

    /// <summary>The whole map as the window draws it.</summary>
    private static SKColor[] Drawn(MapState state, GameFiles files, int pieceSize)
    {
        var scene = MapScene.Build(state, files, pieceSize);
        Assert.Empty(scene.Missing);
        using var pictures = new PictureStore(files) { Wait = true };
        using var painter = new MapPainter(pictures);
        using var bitmap = new SKBitmap(new SKImageInfo(1024, 768, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        var place = scene.GroundPlace;
        painter.Draw(canvas, new(place.Left, place.Top, 1, 1024, 768), App.OpenMap.Still(scene, state.Paint), MapLayers.Pictures, 0);
        return bitmap.Pixels;
    }

    /// <summary>A road, an area with this texture, and a hole.</summary>
    private static void PaintByHand(MapProject project, LayeredFiles files, ImmutableArray<string> texture)
    {
        var ground = PaintBase.Of(project.Editor.State, files, project.Info.PieceSize)!;
        var hand = new PaintTool(project.Editor) { Pixels = new(files, new(files), ground), Size = 3 };
        hand.Refused += reason => Assert.Fail(reason);
        ToolPoint At(double x, double y) => new(ground.Place.Left + x, ground.Place.Top + y, false, false, false, false);
        void Drag(PaintShape shape, PaintSource source, params ToolPoint[] way)
        {
            (hand.Shape, hand.Source) = (shape, source);
            hand.Down(way[0]);
            foreach (var at in way[1..])
                hand.Move(at);
            hand.Up(way[^1]);
        }
        Drag(PaintShape.Brush, PaintFixture.Road, At(60, 100), At(300, 180), At(600, 250));
        Drag(PaintShape.Area, new(PaintKind.Texture, texture), At(400, 450), At(560, 480));
        Drag(PaintShape.Brush, PaintSource.Hole, At(200, 600), At(300, 600));
    }

    /// <summary>Painted with the mouse, with pictures of the user as texture, object and background, saved, read and installed.</summary>
    [Theory, MemberData(nameof(PaintedInstallTests.KindsAndMaps), MemberType = typeof(PaintedInstallTests))]
    public void What_the_window_shows_is_what_the_client_shows_after_an_install(TinyKind kind, string name)
    {
        using var other = TinyClient.WithGrounds(kind);
        var client = other.Open();
        var before = other.Game();
        var project = PaintedInstallHelpers.Open(other, client, name);
        var files = project.FilesOver(client);
        MadeThing snow = OwnPictures.Texture("snow",
                PictureFiles.Paint(256, 256, (x, y) => 0xFFE0E8F0 - (uint)((x / 16 + y / 16) % 2 * 8)), 256),
            lamp = OwnPictures.Object("lamp", [PictureFiles.Paint(40, 90, (x, _) => x is > 10 and < 30 ? 0xFFC08020 : 0)], 100),
            clouds = OwnPictures.Background("clouds", PictureFiles.Paint(256, 256, (_, y) => 0xFF406080 + (uint)y / 4),
                project.Info.PieceSize, (1024, 768), true, 0, 0);
        foreach (var made in (MadeThing[])[snow, lamp, clouds])
        {
            files.Add(made.Files);
            project.Editor.Apply("Import", s => OwnPictures.Add(s, made.Thing));
        }
        project.Editor.Apply("Add background", s => LayerEdits.Add(s, clouds.Thing.Files[0]));
        project.Editor.Apply("Place", s => ObjectEdits.Add(s, [lamp.Thing.OnMap() with { X = 6, Y = 9 }], out _));

        PaintByHand(project, files, snow.Thing.Files);
        Assert.Equal(8, project.Editor.Done);

        var shown = Drawn(project.Editor.State, files, project.Info.PieceSize);
        string path = folder.In("b.odmap");
        project.Save(path);
        var again = MapProject.Open(path, () => false, Stop);
        var plan = PaintedInstallHelpers.Plan(again, client);
        Assert.Empty(plan.Blockers);
        var installer = new Installer(client);
        var record = installer.Install(plan);

        using var game = GameClient.Open(other.Folder);
        var installed = MapState.From(game.ReadMap(again.Info.File)!);
        Assert.Null(installed.Paint);
        var seen = Drawn(installed, game, project.Info.PieceSize);
        int[] apart = [.. shown.Zip(seen, (a, b) => Math.Abs(a.Red - b.Red) + Math.Abs(a.Green - b.Green) + Math.Abs(a.Blue - b.Blue))];
        TestContext.Current.TestOutputHelper?.WriteLine($"{apart.Average() / 3:0.00} of 255 apart, at most {apart.Max() / 3}");
        Assert.InRange(apart.Average() / 3, 0, 2);
        Assert.InRange(apart.Max() / 3, 0, 40);

        InstallHelpers.Revert(installer, record);
        TinyClient.AssertSame(before, other.Game());
    }
}
