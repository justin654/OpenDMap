namespace OpenDMap.Editing;

public enum PaintShape { Brush, Area, Fill, Stamp, Spline }

/// <summary>Paints the ground. The right button brings the original back or puts the stamp away. Alt takes from the map.</summary>
public sealed partial class PaintTool(MapEditor editor) : Tool(editor)
{
    /// <summary>A file counts the parts of a tile in one byte.</summary>
    private const int MostParts = byte.MaxValue;
    private const string TooManyText = "Too many textures here";
    public const string OtherSize = "The painted ground has another size than this client's";

    private ToolPoint start;
    private bool picking;
    private Stroke? stroke;
    private (double X, double Y) last;
    /// <summary>
    /// <see cref="Source"/> is ground "from here": the first press after taking it says how far that is moved, as <see cref="moved"/>.
    /// </summary>
    private bool fromHere;
    private PaintSource? moved;

    /// <summary>Null if the map has no ground to paint on.</summary>
    public GroundPixels? Pixels { get; set; }
    private PaintBase? Ground => Pixels?.Base;
    /// <summary>Alt takes its look where it shows through a hole.</summary>
    public WaterBehind? Behind { get; set; }
    /// <summary>Waits for the colours that Fill goes by; for a background thread. Without it each fill works them out anew.</summary>
    public Func<CancellationToken, GroundColours>? Colours { get; set; }

    public PaintShape Shape
    {
        get;
        set
        {
            if (field == value)
                return;
            Finish();
            field = value;
        }
    }

    /// <summary>What the left button paints. Null is the original. With water in the hand neither button touches the ground.</summary>
    public PaintSource? Source
    {
        get;
        set
        {
            if (Equals(field, value))
                return;
            field = value;
            Own = null;
            fromHere = false;
            moved = null;
        }
    }

    /// <summary>The map may not have it, so whatever is painted with it brings it along.</summary>
    public OwnThing? Own { get; set; }
    /// <summary>What the panel calls it, for Undo.</summary>
    public string SourceName { get; set; } = "";
    /// <summary>Optional outer border / shoreline bank texture painted around Brush and Area strokes.</summary>
    public PaintSource? EdgeSource { get; set; }
    /// <summary>Imported asset descriptor for <see cref="EdgeSource"/> when it is a custom user texture.</summary>
    public OwnThing? EdgeOwn { get; set; }
    /// <summary>Display name of <see cref="EdgeSource"/>.</summary>
    public string EdgeName { get; set; } = "";
    public const int MaxEdgeSize = 15;
    /// <summary>Thickness in cells of the outer border / shoreline bank around the inner brush footprint.</summary>
    public int EdgeSize { get; set => field = Math.Clamp(value, 1, MaxEdgeSize); } = 2;
    /// <summary>Keeps the outer edge of the rim/shore crisp over empty sky instead of fading out into airbrush transparency.</summary>
    public bool EdgeHard { get; set; } = true;
    /// <summary>Adds deterministic world-space coastline / rocky edge irregularity so rims and shores don't look like geometric ovals.</summary>
    public bool EdgeOrganic { get; set; } = true;
    /// <summary>2.5D vertical world-cliff silhouette and rock relief shader used over empty sky.</summary>
    public CliffStyle CliffStyle { get; set; } = CliffStyle.Rocky;
    public GroundPick? Pick { get; set; }
    public const int MaxSize = CellTool.MaxSize;
    public int Size { get; set => field = Math.Clamp(value, 1, MaxSize); } = 5;
    public int Soft { get; set; } = 50;
    public int StampSoft { get; set; }
    public int Strength { get; set; } = 100;
    public int Tolerance { get; set; } = 20;
    /// <summary>New water blocks the cells below it, if it is strong enough.</summary>
    public bool Blocks { get; set; } = true;
    /// <summary>Weaker water is less than half of what shows, and such a cell isn't wet.</summary>
    public const int LeastBlocking = 50;
    private bool BlocksNow => Blocks && Strength >= LeastBlocking;
    /// <summary>The water is shown, so land that is painted there takes it away. Else it goes below.</summary>
    public bool SeesWater { get; set; } = true;
    /// <summary>Pixels instead of corners on a blended ground.</summary>
    public bool Fine { get; set; }
    /// <summary>Whole squares of the ground instead of a soft edge. Corners and stamps don't have them.</summary>
    public bool Squares { get; set; }
    /// <summary>Synthesizes a 1024 × 1024 histogram-preserving stochastic super-tile to eliminate repeating 256px grid patterns.</summary>
    public bool Stochastic { get; set; }
    /// <summary>Left-click erases painted strokes or water (soft-feathered back to original), and Right-click paints.</summary>
    public bool Erase { get; set; }
    // what a stamp from a map puts down
    public bool WithGround { get; set; } = true;
    public bool WithCells { get; set; } = true;
    public bool WithThings { get; set; } = true;
    public SymmetryMode Symmetry { get; set; }
    public bool Blended => Ground?.Stamp.Blended == true;

    /// <summary>A source was taken from the map; <see cref="Source"/> has it already.</summary>
    public event Action<PaintSource?>? Picked;
    /// <summary>An edge/cliff texture was sampled from the map with Alt+Shift+Click; <see cref="EdgeSource"/> has it already.</summary>
    public event Action<PaintSource?>? EdgePicked;
    /// <summary>Null when the stamp is put away.</summary>
    public event Action<GroundPick?>? PickedUp;
    /// <summary>
    /// Slow work with its name for Undo. An <see cref="InvalidOperationException"/> has a text for the user. Nobody listens: it runs at
    /// once.
    /// </summary>
    public event Action<string, Func<MapState, CancellationToken, MapState>>? Work;

    public override void Down(ToolPoint at)
    {
        if (Active)
            return;
        if (Shape == PaintShape.Stamp && at.Right)
            PutAway();
        else if (Shape != PaintShape.Stamp && at.Alt && at.Shift)
            TakeEdgeAt(at);
        else if (Shape != PaintShape.Stamp && at.Alt)
            TakeAt(at);
        else if (WhyNot() is { } reason)
            Refuse(reason);
        else if (Shape == PaintShape.Spline)
        {
            SplineDown(at);
            return;
        }
        else
        {
            if (Shape == PaintShape.Brush)
                Begin(at);
            start = at;
            picking = Pick is null || at.Alt;
            Active = true;
        }
        ShowPlace(at);
    }

    private string? WhyNot() => Ground is null ? "This map's ground is missing"
        : Shape == PaintShape.Stamp && Pick?.FromMap == true && !(WithGround || WithCells || WithThings) ? "Nothing ticked"
        : Editor.State.Paint?.Under.Fits(Ground.Stamp) == false ? OtherSize : null;

    public override void Move(ToolPoint at)
    {
        if (Shape == PaintShape.Spline)
        {
            SplineMove(at);
            return;
        }
        if (stroke is not null)
            Draw(OnGround(at));
        ShowPlace(at);
    }

    public override void Up(ToolPoint at)
    {
        if (Shape == PaintShape.Spline)
        {
            SplineUp(at);
            return;
        }
        if (!Active)
            return;
        if (stroke is not null)
            Draw(OnGround(at));
        Active = false;
        switch (Shape)
        {
            case PaintShape.Brush: EndStroke(keep: true); break;
            case PaintShape.Area: PaintArea(Between(start, at)); break;
            case PaintShape.Fill: Fill(); break;
            case PaintShape.Stamp when picking:
                if ((at.X, at.Y) != (start.X, start.Y)) // a click takes nothing
                    PickUp(Between(start, at));
                break;
            default: PutDown(at); break;
        }
        ShowPlace(at);
    }

    /// <summary>Between two strokes it puts the stamp away, or clears an unfinished spline.</summary>
    public override void Cancel()
    {
        if (!Active && Shape == PaintShape.Stamp)
            PutAway();
        if (Shape == PaintShape.Spline)
            ClearSpline();
        End(keep: false);
    }

    public override void Finish()
    {
        if (Shape == PaintShape.Spline)
            ClearSpline();
        End(keep: true);
    }

    public override void Leave()
    {
        if (Shape == PaintShape.Spline && HasSplineInProgress)
        {
            LeaveSplineHover();
            return;
        }
        Finish();
    }

    private void End(bool keep)
    {
        Active = false;
        EndStroke(keep);
        Show(ToolPreview.None);
    }

    private (double X, double Y) OnGround(ToolPoint at) => (at.X - Ground!.Place.Left, at.Y - Ground.Place.Top);

    private bool HasGround(ToolPoint at) =>
        Ground!.Place is var place && at.X >= place.Left && at.X < place.Right && at.Y >= place.Top && at.Y < place.Bottom;

    public bool TakeAt(ToolPoint at)
    {
        if ((WhyNot() ?? (HasGround(at) ? null : "No ground here")) is { } reason)
        {
            Refuse(reason);
            return false;
        }
        var (x, y) = OnGround(at);
        var paint = Editor.State.Paint;
        if (!SeesWater && paint is not null)
            paint = paint with { Water = null };
        var there = Behind?.IsAt(at.X, at.Y) == true && Pixels!.IsHole(paint, x, y) ? Behind.Look : Pixels!.At(paint, x, y);
        if (!SeesWater && there == Pixels.Water?.Look)
            there = null;
        Source = there?.WithStochastic(false) ?? PaintEdits.OwnGround(Ground!.Stamp) with { X = (int)x, Y = (int)y };
        Erase = false;
        fromHere = there is null;
        moved = null;
        Picked?.Invoke(Source);
        return true;
    }

    /// <summary>Samples the ground or puzzle-piece texture under (<paramref name="at"/>) directly into <see cref="EdgeSource"/>.</summary>
    public bool TakeEdgeAt(ToolPoint at)
    {
        if ((WhyNot() ?? (HasGround(at) ? null : "No ground here")) is { } reason)
        {
            Refuse(reason);
            return false;
        }
        var (x, y) = OnGround(at);
        var paint = Editor.State.Paint;
        var there = Pixels!.At(paint, x, y);
        PaintSource? sampled = there switch
        {
            { Kind: PaintKind.Texture } tex => tex,
            { Kind: PaintKind.Empty } => null,
            _ => Pixels.PieceTextureAt((int)x, (int)y) is { } piecePath ? new(PaintKind.Texture, [piecePath]) : null,
        };
        EdgeSource = sampled?.WithStochastic(false);
        EdgePicked?.Invoke(EdgeSource);
        return true;
    }

    private bool ErasingAt(ToolPoint at) => Erase ? !at.Right : at.Right;

    private PaintSource? SourceAt(ToolPoint at)
    {
        if (ErasingAt(at))
            return null;
        if (!fromHere || moved is not null)
            return moved ?? Source;
        var (x, y) = OnGround(at);
        return Source! with { X = Source.X - (int)Math.Floor(x), Y = Source.Y - (int)Math.Floor(y) };
    }

    /// <summary>From now on the source stays moved as it was for this press.</summary>
    private void KeepMoved(ToolPoint at)
    {
        if (fromHere && !ErasingAt(at))
            moved = SourceAt(at);
    }

    private void PickUp(CellRect area)
    {
        area = CellEdits.OnMap(Editor.State, area);
        int wide = area.Right - area.Left + 1, high = area.Bottom - area.Top + 1;
        if (wide > GroundPick.MaxCells || high > GroundPick.MaxCells)
            Refuse("That is too large to pick up");
        else if (wide > 0 && high > 0)
        {
            Pick = GroundPick.Of(Editor.State, Ground!, area, Pixels!.Files);
            PickedUp?.Invoke(Pick);
        }
    }

    private void PutAway()
    {
        if (Pick is null)
            return;
        Pick = null;
        PickedUp?.Invoke(null);
    }

    private void PutDown(ToolPoint at)
    {
        var pick = Pick!;
        if (WithThings && !Allowed(pick.Things.Things.Select(t => t.Thing)))
            return;
        var (x, y) = CellOf(pick, at);
        var before = Editor.State;
        // the ticks are only for what comes from a map
        var parts = (WithGround || !pick.FromMap ? StampParts.Ground : 0) | (WithCells ? StampParts.Cells : 0)
            | (WithThings ? StampParts.Things : 0) | (SeesWater ? StampParts.Water : 0);
        var after = WithSky(before, StampEdits.Stamp(before, Pixels!, pick, x, y, StampSoft, parts), Pixels!, ColoursOf(Pixels!), default);
        if (after.Paint is { } paint && TooMany(Ground!, before.Paint ?? GroundPaint.None(Ground!.Stamp), paint))
            Refuse(TooManyText);
        else
            Editor.Apply("Stamp", _ => after);
    }

    private (int X, int Y) CellAt(ToolPoint at) => Editor.State.Places.CellAt(at.X, at.Y);

    private (int X, int Y) CellOf(GroundPick pick, ToolPoint at)
    {
        var (x, y) = CellAt(at);
        return (x - pick.CellsX / 2, y - pick.CellsY / 2);
    }

    /// <summary>It may reach beyond the map, where often ground is too.</summary>
    private CellRect Between(ToolPoint a, ToolPoint b)
    {
        var (from, to) = (CellAt(a), CellAt(b));
        return new(Math.Min(from.X, to.X), Math.Min(from.Y, to.Y), Math.Max(from.X, to.X), Math.Max(from.Y, to.Y));
    }

    private void ShowPlace(ToolPoint at) => Show(WhyNot() is not null ? ToolPreview.None : Shape switch
    {
        PaintShape.Brush => ToolPreview.None with { Brush = BrushAt(at) },
        PaintShape.Spline => ToolPreview.None with { Spline = BuildSplineShape(OnGround(at)) },
        PaintShape.Stamp when Pick is { } pick && !(Active ? picking : at.Alt) && CellOf(pick, at) is var (x, y) =>
            ToolPreview.None with { Stamp = new(pick, x, y) },
        PaintShape.Area or PaintShape.Stamp when Active => ToolPreview.None with { Area = Between(start, at) },
        _ => ToolPreview.None with { Area = Between(at, at) },
    });

    private BrushShape BrushAt(ToolPoint at)
    {
        var (x, y) = OnGround(at);
        double width = Size * MapGeometry.CellWidth;
        var from = at.Shift && !Active ? LastEnd<(double X, double Y)>() : null;
        var on = stroke?.On ?? CanvasFor(Erase ? null : Source);
        bool showRim = (on.RimSource >= 0 || on.ShoreUnderWater) && !on.OnCorners;
        double outerWidth = showRim ? (Size + 2 * EdgeSize) * MapGeometry.CellWidth : 0;
        return new(x, y, width, Soft / 100.0, on.OnCorners ? CornerPaint.Under(Ground!, from, x, y, width) : [], from,
            SquaresOn(on) ? [.. PaintStroke.SquaresUnder(x, y, width)] : [], outerWidth);
    }
}
