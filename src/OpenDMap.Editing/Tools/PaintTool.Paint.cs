using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>Brush, area and fill.</summary>
public sealed partial class PaintTool
{
    /// <summary>
    /// What is painted on, each with the number of the source there: the ground, the water, or both when land goes over the water.
    /// </summary>
    private sealed record Canvas(GroundPaint Paint, int? Land, GroundPaint? Water, int WaterSource, bool OnCorners)
    {
        /// <param name="edit">Gets a paint, the source, and whether that goes on corners.</param>
        public GroundPaint Change(Func<GroundPaint, int, bool, GroundPaint> edit)
        {
            var next = Land is { } land ? edit(Paint, land, OnCorners) : Paint;
            return Water is null ? next : WaterEdits.With(next, edit(Water, WaterSource, false));
        }
    }

    private sealed record Stroke(Canvas On, PaintStroke? Land, PaintStroke? Water, EditGroup Edits, OwnThing? Own)
    {
        public (double X, double Y)[]? LastMirrored { get; set; }
    }

    /// <summary>Land on corners has no squares, and then what it does to the water has none either.</summary>
    private bool SquaresOn(Canvas on) => Squares && !on.OnCorners;
    private bool HasWater => Source is { Kind: PaintKind.Water };

    private Canvas CanvasFor(PaintSource? source)
    {
        var paint = Editor.State.Paint ?? GroundPaint.None(Ground!.Stamp);
        if (HasWater)
        {
            var (water, look) = WaterEdits.Of(paint, Source!);
            return new(paint, null, water, source is null ? -1 : look, false);
        }
        (paint, int number) = source is null ? (paint, -1) : PaintEdits.With(paint, source);
        return new(paint, number, SeesWater ? paint.Water : null, -1, !Fine && CornerPaint.Takes(paint, number));
    }

    private void Begin(ToolPoint at)
    {
        var source = SourceAt(at);
        var on = CanvasFor(source);
        stroke = new(on, on.Land is { } land ? BrushOn(on.Paint, land, on.OnCorners) : null,
            on.Water is { } water ? BrushOn(water, on.WaterSource, false) : null, Editor.Begin(NameOf("Paint", source)),
            source is null ? null : Own);
        if (at.Shift && LastEnd<(double X, double Y)>() is { } from)
            Draw(from);
        Draw(OnGround(at));

        PaintStroke BrushOn(GroundPaint paint, int number, bool corners) =>
            new(paint, Pixels!, number, Size * MapGeometry.CellWidth, Soft, Strength, corners, SquaresOn(on));
    }

    private void Draw((double X, double Y) to)
    {
        var now = stroke!;
        last = to;
        GroundPaint paint;
        if (Symmetry == SymmetryMode.Off)
        {
            paint = now.Land?.To(to.X, to.Y) ?? now.On.Paint;
            if (now.Water is { } water)
                paint = WaterEdits.With(paint, water.To(to.X, to.Y));
        }
        else
        {
            var place = Ground!.Place;
            var worldMirrors = Editing.Symmetry.WorldPixels(Symmetry, Editor.State.Places, to.X + place.Left, to.Y + place.Top);
            var cur = Array.ConvertAll(worldMirrors, p => (X: p.X - place.Left, Y: p.Y - place.Top));
            var prev = now.LastMirrored is { Length: var len } && len == cur.Length ? now.LastMirrored : cur;
            now.LastMirrored = cur;

            paint = now.On.Paint;
            if (now.Land is { } land)
                for (int i = 0; i < cur.Length; i++)
                    paint = land.Segment(prev[i], cur[i]);
            if (now.Water is { } water)
            {
                GroundPaint wp = now.On.Water!;
                for (int i = 0; i < cur.Length; i++)
                    wp = water.Segment(prev[i], cur[i]);
                paint = WaterEdits.With(paint, wp);
            }
        }
        // that its source is in the list now is no edit
        if (!ReferenceEquals(paint, now.On.Paint))
            now.Edits.Apply(s => SetPaint(s, paint, now.Own));
    }

    private void EndStroke(bool keep)
    {
        if (stroke is not { } ended)
            return;
        stroke = null;
        bool tooMany = keep && Editor.State.Paint is { } paint && TooMany(Ground!, ended.On.Paint, paint);
        bool nothing = keep && ended.On is { Land: null, WaterSource: < 0 } && ReferenceEquals(Editor.State, ended.Edits.Before);
        if (!keep || tooMany)
            ended.Edits.Dispose();
        else
        {
            var (pixels, colours) = (Pixels!, ColoursOf(Pixels!));
            ended.Edits.Apply(s => WithSky(ended.Edits.Before,
                WaterCells.Follow(ended.Edits.Before, s, pixels.Base.Place, BlocksNow), pixels, colours, default));
            ended.Edits.Commit();
            KeepEnd(last);
            KeepMoved(start);
        }
        if (tooMany || nothing)
            Refuse(tooMany ? TooManyText : NothingToErase());
    }

    private string NothingToErase()
    {
        var (x, y) = OnGround(start);
        return Pixels!.Water is { } own && own.Look.Equals(Pixels.At(null, x, y)) ? "Take map's water first" : "No painted water here";
    }

    private static MapState SetPaint(MapState s, GroundPaint paint, OwnThing? own) =>
        PaintEdits.SetPaint(own is null ? s : OwnPictures.Add(s, own), paint);

    private Func<CancellationToken, GroundColours> ColoursOf(GroundPixels pixels) => Colours ?? (stop => GroundColours.Of(pixels, stop));

    /// <summary>The first water of a map also gets a background to show through it, which goes with the last.</summary>
    private static MapState WithSky(MapState before, MapState after, GroundPixels pixels, Func<CancellationToken, GroundColours> colours,
        CancellationToken stop)
    {
        if (after.Paint?.Water is null)
            return WaterSky.Remove(after);
        if (before.Paint?.Water is not null)
            return after;
        try
        {
            return WaterSky.Add(after, pixels, () => colours(stop));
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            return after; // the water is worth more than what is behind it
        }
    }

    private void PaintArea(CellRect area)
    {
        var source = SourceAt(start);
        var on = CanvasFor(source);
        // the work may run while the tool gets other values
        var (pixels, places, soft, strength, squares) = (Pixels!, Editor.State.Places, Soft, Strength, SquaresOn(on));
        var areas = Editing.Symmetry.Areas(Symmetry, places, area);
        KeepMoved(start);
        Run(NameOf("Area", source), source, on.Paint, stop => on.Change((paint, number, corners) =>
        {
            foreach (var rect in areas)
                paint = PaintEdits.Area(paint, pixels, places, rect, number, soft, strength, corners, stop, squares);
            return paint;
        }));
    }

    private void Fill()
    {
        if (!HasGround(start))
        {
            Refuse("No ground here");
            return;
        }
        var (source, hand) = (SourceAt(start), Source);
        var on = CanvasFor(source);
        var options = new FillOptions(Tolerance, Strength, Everywhere: start.Shift, SquaresOn(on));
        var (x, y) = OnGround(start);
        var (pixels, colours, water) = (Pixels!, ColoursOf(Pixels!), HasWater);
        KeepMoved(start);
        Run(NameOf("Fill", source), source, on.Paint, stop =>
            !water ? FillLand(on, pixels, colours, x, y, options, stop)
            : source is null ? WaterEdits.Drain(on.Paint, colours(stop), x, y, null, options, stop)
            : WaterEdits.Fill(on.Paint, hand!, colours(stop), x, y, options, stop));
    }

    private static GroundPaint? FillLand(Canvas on, GroundPixels pixels, Func<CancellationToken, GroundColours> colours, double x, double y,
        FillOptions options, CancellationToken stop)
    {
        var (paint, number) = (on.Paint, on.Land!.Value);
        if (on.Water is not null && WaterEdits.Drain(paint, colours(stop), x, y, number, options, stop) is { } drained)
            return drained;
        var bare = on.Water is null ? paint with { Water = null } : paint; // water that isn't shown is no edge
        var filled = on.OnCorners ? PaintFill.Corners(bare, pixels, x, y, number, options.Everywhere, stop)
            : PaintFill.Pixels(bare, colours(stop), x, y, number, options, stop);
        return filled is null || on.Water is not null ? filled : filled with { Water = paint.Water };
    }

    private void Run(string name, PaintSource? source, GroundPaint before, Func<CancellationToken, GroundPaint?> work)
    {
        var (own, pixels, colours, blocks) = (source is null ? null : Own, Pixels!, ColoursOf(Pixels!), BlocksNow);
        string? nothing = source is null && HasWater ? NothingToErase() : null;
        if (Work is not null)
            Work(name, Painted);
        else
        {
            var after = Painted(Editor.State, default);
            Editor.Apply(name, _ => after);
        }

        MapState Painted(MapState s, CancellationToken stop)
        {
            var next = work(stop);
            if (next is null || ReferenceEquals(next, before))
                return nothing is null ? s : throw new InvalidOperationException(nothing);
            if (TooMany(pixels.Base, before, next))
                throw new InvalidOperationException(TooManyText);
            return WithSky(s, WaterCells.Follow(s, SetPaint(s, next, own), pixels.Base.Place, blocks), pixels, colours, stop);
        }
    }

    private string NameOf(string verb, PaintSource? source) =>
        source is null ? HasWater ? "Erase Water" : "Original" : source.Kind == PaintKind.Empty ? "Hole" : $"{verb} {SourceName}".TrimEnd();

    private static bool TooMany(PaintBase ground, GroundPaint before, GroundPaint now)
    {
        const int steps = PaintedGround.Corners - 1;
        if (now.Water is { } water && !ReferenceEquals(water, before.Water)
            && water.Tiles.Any(row => row.Any(t => t?.Parts.Length > MostParts)))
            return true;
        for (int row = 0; row < now.Rows; row++)
        {
            if (now.Tiles[row] != before.Tiles[row] && now.Tiles[row].Any(t => t?.Parts.Length > MostParts))
                return true;
            if (ground.File is not PaintedGround blended
                || Enumerable.Range(row * steps, steps + 1).All(y => now.Corners[y] == before.Corners[y]))
                continue;
            for (int column = 0; column < now.Columns; column++)
                if (CornerPaint.Block(blended.Blocks[row * blended.Columns + column], now, column, row, _ => 0).Length > MostParts)
                    return true;
        }
        return false;
    }
}
