using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

public readonly record struct ToolPoint(double X, double Y, bool Right, bool Shift, bool Ctrl, bool Alt);

public interface IHitTest
{
    /// <summary>Ids, the topmost first.</summary>
    IReadOnlyList<int> At(double x, double y);
    IReadOnlyList<int> In(double left, double top, double right, double bottom);
}

/// <summary>
/// An ellipse half as high as <paramref name="Width"/>. <paramref name="Soft"/> is the part, 0 to 1, that gets weaker towards the rim.
/// <paramref name="Corners"/> or the <paramref name="Rows"/> of squares are shown instead of the ellipse. A straight line begins at
/// <paramref name="From"/>.
/// </summary>
public readonly record struct BrushShape(double X, double Y, double Width, double Soft, ImmutableArray<(int X, int Y)> Corners,
    (double X, double Y)? From = null, ImmutableArray<SquareRow> Rows = default, double OuterWidth = 0);

/// <summary>Squares beside each other, without the one at <paramref name="Right"/>. In ground pixels.</summary>
public readonly record struct SquareRow(int Left, int Top, int Right)
{
    public const int Height = GroundColours.Square;
}

public readonly record struct StampShape(GroundPick Pick, int CellX, int CellY);

/// <summary>
/// A spline being drawn, in ground pixels: its nodes, the curve through them, where bank props go, and the road that Apply paints with
/// the rim or shore under it. A <paramref name="Curve"/> of one point is the brush before the first click.
/// </summary>
public readonly record struct SplineShape(ImmutableArray<(double X, double Y)> Nodes, ImmutableArray<(double X, double Y)> Curve,
    int ActiveNode, ImmutableArray<(double X, double Y)> BankProps, SplineBand Road, SplineBand? Rim, int Strength, SymmetryMode Symmetry);

/// <summary>A band along a spline, <paramref name="Width"/> in ground pixels and feathered by <paramref name="Soft"/>, 0 to 100.</summary>
public readonly record struct SplineBand(SplineInk Ink, double Width, int Soft);

/// <summary>What a band of a spline shows before it is painted.</summary>
public abstract record SplineInk
{
    private SplineInk() { }

    /// <summary>Paint taken away.</summary>
    public sealed record Erase : SplineInk;
    /// <summary>The original ground brought back.</summary>
    public sealed record Original : SplineInk;
    public sealed record Hole : SplineInk;
    /// <summary>Water without a texture.</summary>
    public sealed record FlatWater(uint Tint) : SplineInk;
    /// <summary>A texture tiled over the world; <paramref name="Tint"/> is not 0 for textured water.</summary>
    public sealed record Texture(string Path, uint Tint, bool Stochastic = false) : SplineInk;
    /// <summary>Ground without a texture of its own, such as ground taken from elsewhere on the map.</summary>
    public sealed record Untextured : SplineInk;

    public static SplineInk Of(PaintSource? source) => source switch
    {
        null => new Original(),
        { Kind: PaintKind.Empty } => new Hole(),
        { Kind: PaintKind.Water, Paths.IsEmpty: true } => new FlatWater(source.Tint),
        { Paths: [var path, ..] } => new Texture(path, source.Kind == PaintKind.Water ? source.Tint : 0, source.Stochastic),
        _ => new Untextured(),
    };
}

/// <param name="Hidden">Things whose ghosts are shown instead.</param>
public sealed record ToolPreview(ImmutableArray<MapThing> Ghosts, ImmutableHashSet<int> Hidden,
    ImmutableArray<(int X, int Y)> Cells, CellRect? Area,
    (double Left, double Top, double Right, double Bottom)? Box, BrushShape? Brush = null, StampShape? Stamp = null,
    SplineShape? Spline = null)
{
    public static readonly ToolPreview None = new([], [], [], null, null);
}

/// <summary>What the mouse does on the map. It knows no window: that gives it points and shows its preview.</summary>
public abstract class Tool(MapEditor editor)
{
    /// <summary>Where a stroke ended, by the map as it was then.</summary>
    private readonly ConditionalWeakTable<MapState, object> ends = [];

    protected MapEditor Editor => editor;
    public abstract void Down(ToolPoint at);
    /// <summary>Also without a button held.</summary>
    public abstract void Move(ToolPoint at);
    public abstract void Up(ToolPoint at);
    /// <summary>Esc: as if it never began.</summary>
    public abstract void Cancel();
    /// <summary>The mouse was lost, another tool was picked, or the map is being saved: keeps a brush stroke, cancels the rest.</summary>
    public abstract void Finish();
    /// <summary>The mouse left the map while idle: hides hover outlines without discarding multi-click work in progress.</summary>
    public virtual void Leave() => Finish();
    public bool Active { get; protected set; }
    public ToolPreview Preview { get; protected set; } = ToolPreview.None;
    public event Action? PreviewChanged;
    /// <summary>Why something can't be done, in words for the user.</summary>
    public event Action<string>? Refused;

    protected void KeepEnd<T>(T at) where T : struct => ends.AddOrUpdate(editor.State, at);

    /// <summary>The end of the last stroke that wasn't undone: with Shift the next one begins with a straight line from there.</summary>
    protected T? LastEnd<T>() where T : struct =>
        (T?)editor.StatesSoFar.Select(s => ends.TryGetValue(s, out var at) ? at : null).FirstOrDefault(at => at is not null);

    protected void Refuse(string reason) => Refused?.Invoke(reason);

    protected void Show(ToolPreview preview)
    {
        if (preview == Preview)
            return;
        Preview = preview;
        PreviewChanged?.Invoke();
    }

    protected bool Allowed(IEnumerable<MapThing> things)
    {
        if ((ObjectEdits.WhyNot(editor.State, things) ?? ObjectEdits.Outside(editor.State, things)) is not { } reason)
            return true;
        Refuse(reason);
        return false;
    }
}
