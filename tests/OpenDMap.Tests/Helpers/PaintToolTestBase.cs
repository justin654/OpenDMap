using OpenDMap.Editing;

namespace OpenDMap.Tests;

/// <summary>The paint tool on both kinds of ground, without the window.</summary>
public abstract class PaintToolTestBase : IDisposable
{
    private protected PaintFixture fixture = null!;
    protected MapEditor editor = null!;
    protected PaintTool tool = null!;
    protected readonly List<string> refused = [];
    protected readonly List<PaintSource?> picked = [];
    protected readonly List<GroundPick?> pickedUp = [];

    /// <summary>The kinds of ground: pieces, corners of a blended one, and its pixels.</summary>
    public static TheoryData<string, bool> Grounds => new() { { "mud", false }, { "blend", false }, { "blend", true } };

    public void Dispose() => fixture?.Dispose();

    protected void Open(string map, bool fine = false, byte[]? ground = null, bool water = false)
    {
        fixture?.Dispose();
        fixture = new(map, ground, water: water);
        Take(new(fixture.State));
        tool.Fine = fine;
    }

    protected void Take(MapEditor from)
    {
        editor = from;
        tool = new(editor) { Pixels = fixture.Pixels, Source = PaintFixture.Road, SourceName = "road" };
        tool.Refused += refused.Add;
        tool.Picked += picked.Add;
        tool.PickedUp += pickedUp.Add;
    }

    /// <summary>A ground pixel under the mouse.</summary>
    protected ToolPoint At(double x, double y, bool right = false, bool shift = false, bool alt = false) =>
        new(fixture.Ground.Place.Left + x, fixture.Ground.Place.Top + y, right, shift, false, alt);

    protected void Drag(params ToolPoint[] points)
    {
        tool.Down(points[0]);
        foreach (var point in points[1..])
            tool.Move(point);
        tool.Up(points[^1]);
    }

    protected GroundPaint? Paint => editor.State.Paint;
    protected (int X, int Y) CellAt(ToolPoint at) => editor.State.Places.CellAt(at.X, at.Y);

    protected CellRect Cells(ToolPoint a, ToolPoint b)
    {
        var ((ax, ay), (bx, by)) = (CellAt(a), CellAt(b));
        return new(Math.Min(ax, bx), Math.Min(ay, by), Math.Max(ax, bx), Math.Max(ay, by));
    }

    protected static void AssertSame(GroundPaint? wanted, GroundPaint? now) => Assert.True(PaintFile.Same(wanted, now));

    /// <summary>What the stroke itself makes of these points.</summary>
    protected GroundPaint Stroke(GroundPaint? before, PaintSource? source, params (double X, double Y)[] points)
    {
        var (paint, number) = source is null ? (before ?? fixture.None, -1) : PaintEdits.With(before ?? fixture.None, source);
        var stroke = new PaintStroke(paint, fixture.Pixels, number, tool.Size * 64, tool.Soft, tool.Strength, !tool.Fine);
        foreach (var (x, y) in points)
            paint = stroke.To(x, y);
        return paint;
    }

    protected void AssertUndone(string name, MapState before)
    {
        Assert.Equal(name, editor.UndoName);
        editor.Undo();
        Assert.Same(before, editor.State);
        editor.Redo();
    }
}
