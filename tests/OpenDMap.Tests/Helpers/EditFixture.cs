using System.Collections.Concurrent;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using SkiaSharp;

namespace OpenDMap.Tests;

/// <summary>
/// Someone who edits a map, whatever they do it with: <see cref="ToolFixture"/> with the tools alone; a test of the window can
/// do it with mouse and keys. <see cref="Edit"/> is the same work for each, and <see cref="Edited"/> what must come out.
/// </summary>
public abstract class EditFixture : IDisposable
{
    /// <summary>A picture is taken by its middle, for a tree so many map pixels above the middle of its cell.</summary>
    protected const int TreeMiddle = 48;

    public abstract MapProject Project { get; }
    public MapEditor Editor => Project.Editor;
    public MapState State => Editor.State;
    /// <summary>What the user was last told about something that can't be placed.</summary>
    public abstract string? Refused { get; }

    /// <summary>Presses on one cell and lets go over another.</summary>
    public abstract void Paint(CellShape shape, CellField field, int value, (int X, int Y) from, (int X, int Y) to);
    public abstract void Place(MapThing thing, int x, int y);
    /// <summary>Drags the tree on one cell to another.</summary>
    public abstract void Move((int X, int Y) from, (int X, int Y) to);
    /// <summary>Selects the tree on a cell and deletes it.</summary>
    public abstract void Delete(int x, int y);
    public virtual void Dispose() => GC.SuppressFinalize(this);

    /// <summary>A thing as the client's own maps place it.</summary>
    public static MapThing Example(Library library, string name) =>
        library.Find(name).Single(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Example;

    /// <summary>
    /// Some of everything, with the tools. <see cref="Edited"/> does the same by hand, for a map of <see cref="TinyClient"/>.
    /// </summary>
    public void Edit(Library library)
    {
        Paint(CellShape.Brush, CellField.Blocked, 0, (1, 10), (6, 10));
        Paint(CellShape.Area, CellField.Height, 20, (16, 4), (14, 2));
        Paint(CellShape.Fill, CellField.GroundType, 7, (10, 14), (10, 14));
        Place(Example(library, "bush"), 2, 13);
        Move((5, 5), (6, 7));
        Delete(8, 6);
        Place(Example(library, "exit"), 3, 10); // which is blocked by now
        int exit = Assert.Single(Editor.Selection);
        Assert.True(Editor.Apply("Number", s => ObjectEdits.Replace(s, exit, (Exit)s.Find(exit)!.Thing with { Number = 5 })));
        var before = State;
        Place(((CoverObject)Example(library, "leaf")) with { OnGround = true }, 10, 3);
        Assert.Equal(State.Version < 1006, Refused is not null);
        Assert.Equal(State.Version < 1006, ReferenceEquals(before, State));
    }

    public static DMapFile Edited(DMapFile map)
    {
        MapCell[] cells = [.. map.Cells.Select(c => c with { GroundType = 7 })];
        for (int x = 1; x <= 6; x++)
            cells[10 * map.Width + x] = cells[10 * map.Width + x] with { Blocked = 1 };
        for (int y = 2; y <= 4; y++)
            for (int x = 14; x <= 16; x++)
                cells[y * map.Width + x] = cells[y * map.Width + x] with { Height = 20 };
        return new(map.Head, map.Ground, map.Width, map.Height, [.. cells], [.. map.Exits, new(3, 10, 5)], map.Version < 1006 ? []
            : [.. map.GroundObjects, TinyClient.Leaf(10, 3)],
            [TinyClient.Picture("Bush", 2, 13), TinyClient.Picture("Tree", 6, 7), .. map.Objects.Skip(2)], map.Layers);
    }

    /// <summary>
    /// What <see cref="TinyClient.LooksText"/> becomes with it: the entries follow their pictures, and the new ones have sizes.
    /// </summary>
    public static string EditedLooks() => TinyClient.LooksText(tree: "1")
        .Replace("[InteractiveLayerPicSize0]\r\nMapObjAmount=2\r\nMapObjIndex0=0\r\nWidth0=64\r\nHeight0=96",
        "[InteractiveLayerPicSize0]\r\nMapObjAmount=2\r\nMapObjIndex0=0\r\nWidth0=32\r\nHeight0=32")
        .Replace("[TerrainLayerPicSize0]\r\nMapObjAmount=2", "[TerrainLayerPicSize0]\r\nMapObjAmount=3")
        .Replace("\r\n\r\n[InteractiveLayerPicSize0]",
        "\r\nMapObjIndex2=2\r\nWidth2=64\r\nHeight2=32\r\nZFInterface2=0\r\n\r\n[InteractiveLayerPicSize0]");

    /// <summary>One more cell of another ground type.</summary>
    public static DMapFile WithType9(DMapFile map) =>
        new(map.Head, map.Ground, map.Width, map.Height, map.Cells.SetItem(15 * map.Width + 19, map[19, 15] with { GroundType = 9 }),
        map.Exits, map.GroundObjects, map.Objects, map.Layers);
}

/// <summary>
/// The parts joined as the window joins them: tools change the editor, a scene is built in the background, the frame
/// maker holds the ghosts until it is there, and the hit test goes by the frame shown.
/// </summary>
public sealed class ToolFixture : EditFixture
{
    private readonly BlockingCollection<MapScene> scenes = [];
    private readonly GameFiles files;
    private readonly FrameMaker maker;
    private readonly SceneUpdater updater;
    private readonly HitTester hits;
    private Tool? tool;
    private string? refused;

    public override MapProject Project { get; }
    public MapFrame Frame { get; private set; } = null!;
    public override string? Refused => refused;

    public ToolFixture(MapProject project, GameClient client)
    {
        (Project, files) = (project, project.FilesOver(client));
        maker = new(MapScene.Build(State, files, project.Info.PieceSize));
        updater = new(files, maker.Scene);
        updater.Ready += scenes.Add;
        updater.Failed += _ => scenes.CompleteAdding();
        hits = new(files) { Layers = MapLayers.Pictures | MapLayers.Exits | MapLayers.Effects | MapLayers.Sounds | MapLayers.Edge };
        Editor.Changed += Show;
        Show();
    }

    private void Show()
    {
        Frame = maker.Make(State, Editor.Selection, tool?.Preview ?? ToolPreview.None);
        (hits.Frame, hits.State) = (Frame, State);
    }

    private void Take(Tool next)
    {
        tool?.Finish();
        tool = next;
        next.PreviewChanged += Show;
        next.Refused += reason => refused = reason;
    }

    /// <summary>
    /// Press on one cell, let go over another. <paramref name="up"/>: so many pixels above the middle of the cells, to hit what
    /// stands there.
    /// </summary>
    private void Drag((int X, int Y) from, (int X, int Y) to, int up = 0)
    {
        ToolPoint At((int X, int Y) cell) => State.Places.CellMiddle(cell.X, cell.Y) is var (x, y)
            ? new(x, y - up, false, false, false, false) : default;
        Settle(); // an undo or a delete came before
        tool!.Move(At(from));
        tool.Down(At(from));
        tool.Move(At(((from.X + to.X) / 2, (from.Y + to.Y) / 2)));
        tool.Move(At(to));
        tool.Up(At(to));
        // the new scene isn't there yet: what was dropped is still shown as a ghost, or it would jump back
        Assert.True(maker.Scene.FitsObjectsOf(State) || !Frame.Ghosts.IsEmpty);
        tool.Finish();
        Settle();
    }

    /// <summary>Waits for the scene of the map as it is now.</summary>
    private void Settle()
    {
        while (!maker.Scene.FitsObjectsOf(State))
        {
            updater.Show(State);
            maker.Arrived(scenes.Take(Stop));
        }
        Show();
        Assert.Empty(Frame.Ghosts);
    }

    public override void Paint(CellShape shape, CellField field, int value, (int X, int Y) from, (int X, int Y) to)
    {
        Take(new CellTool(Editor) { Shape = shape, Field = field, Value = value });
        Drag(from, to);
    }

    public override void Place(MapThing thing, int x, int y)
    {
        Take(new PlaceTool(Editor) { Thing = thing });
        Drag((x, y), (x, y));
    }

    public override void Move((int X, int Y) from, (int X, int Y) to)
    {
        var before = State;
        Take(new SelectTool(Editor, hits));
        Drag(from, to, TreeMiddle);
        Assert.NotSame(before, State);
    }

    public override void Delete(int x, int y)
    {
        Take(new SelectTool(Editor, hits));
        Drag((x, y), (x, y), TreeMiddle);
        Assert.Single(Editor.Selection);
        Assert.True(Editor.Apply("Delete", s => ObjectEdits.Delete(s, Editor.Selection)));
    }

    public SKColor[] Picture()
    {
        using var pictures = new PictureStore(files) { Wait = true };
        using var painter = new MapPainter(pictures);
        using var bitmap =
            new SKBitmap(new SKImageInfo(State.Places.PixelWidth, State.Places.PixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        painter.Draw(canvas, new(0, 0, 1, bitmap.Width, bitmap.Height), Frame, MapLayers.Pictures | MapLayers.Edge, 0);
        return bitmap.Pixels;
    }

    public override void Dispose() => updater.Dispose();
}
