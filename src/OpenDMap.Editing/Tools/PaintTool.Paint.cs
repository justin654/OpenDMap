using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>Brush, area and fill.</summary>
public sealed partial class PaintTool
{
    /// <summary>
    /// What is painted on, each with the number of the source there: the ground, the water, or both when land goes over the water.
    /// </summary>
    private sealed record Canvas(GroundPaint Paint, int? Land, GroundPaint? Water, int WaterSource, bool OnCorners,
        int RimSource = -1, bool ShoreUnderWater = false)
    {
        public bool HasRim => RimSource >= 0 || ShoreUnderWater;
    }

    private sealed record Stroke(Canvas On, PaintStroke? Land, PaintStroke? Water, EditGroup Edits, OwnThing? Own, OwnThing? EdgeOwn)
    {
        public (double X, double Y)[]? LastMirrored { get; set; }
    }

    /// <summary>Land on corners has no squares, and then what it does to the water has none either.</summary>
    private bool SquaresOn(Canvas on) => Squares && !on.OnCorners;
    private bool HasWater => Source is { Kind: PaintKind.Water };
    private PaintSource? Styled(PaintSource? s) => s?.WithStochastic(Stochastic);

    private Canvas CanvasFor(PaintSource? source)
    {
        var paint = Editor.State.Paint ?? GroundPaint.None(Ground!.Stamp);
        var styled = Styled(source);
        var activeEdge = styled is not null && EdgeSource is { Kind: PaintKind.Texture or PaintKind.Ground } es ? Styled(es) : null;
        if (HasWater)
        {
            var (water, look) = WaterEdits.Of(paint, Styled(Source!)!);
            if (activeEdge is not null)
            {
                (paint, int shoreNum) = PaintEdits.With(paint, activeEdge);
                return new(paint, shoreNum, water, look, false, RimSource: -1, ShoreUnderWater: true);
            }
            return new(paint, null, water, styled is null ? -1 : look, false);
        }
        (paint, int number) = styled is null ? (paint, -1) : PaintEdits.With(paint, styled);
        bool onCorners = !Fine && CornerPaint.Takes(paint, number);
        int rimNum = -1;
        if (!onCorners && activeEdge is not null && !activeEdge.Equals(styled))
            (paint, rimNum) = PaintEdits.With(paint, activeEdge);
        return new(paint, number, SeesWater ? paint.Water : null, -1, onCorners, RimSource: rimNum);
    }

    private void Begin(ToolPoint at)
    {
        stroke = NewStroke(at, "Paint");
        if (at.Shift && LastEnd<(double X, double Y)>() is { } from)
            Draw(from);
        Draw(OnGround(at));
    }

    private Stroke NewStroke(ToolPoint at, string verb)
    {
        var source = SourceAt(at);
        var on = CanvasFor(source);
        return new(on,
            on.Land is { } land ? LandBrushOn(on, land) : null,
            on.Water is { } water ? WaterBrushOn(on, water) : null,
            Editor.Begin(NameOf(verb, source)),
            source is null ? null : Own,
            on.HasRim ? EdgeOwn : null);
    }

    private PaintStroke LandBrushOn(Canvas c, int number)
    {
        bool use3dCliff = CliffStyle != CliffStyle.Flat;
        if (c.ShoreUnderWater)
            return new(c.Paint, Pixels!, number, (Size + 2.4 * EdgeSize) * MapGeometry.CellWidth, EdgeHard ? 0 : Soft, Strength,
                false, SquaresOn(c), hardOuter: EdgeHard, organic: EdgeOrganic, hardOnlyOverSky: use3dCliff);
        double rimPx = c.RimSource >= 0 ? EdgeSize * MapGeometry.CellWidth : 0;
        bool isCliffHole = number >= 0 && c.Paint.Sources[number].Kind == PaintKind.Empty
            && (EdgeSource is not null || CliffEdits.ExistingCliffMaterial(c.Paint) is not null);
        bool useHard = (c.RimSource >= 0 || isCliffHole) && EdgeHard;
        bool org = (c.RimSource >= 0 || isCliffHole) && EdgeOrganic;
        return new(c.Paint, Pixels!, number, Size * MapGeometry.CellWidth, Soft, Strength, c.OnCorners, SquaresOn(c),
            c.RimSource, rimPx, useHard, organic: org, hardOnlyOverSky: c.RimSource >= 0 && use3dCliff);
    }

    private PaintStroke WaterBrushOn(Canvas c, GroundPaint water)
    {
        if (c.ShoreUnderWater)
        {
            // Natural shallow-water shelf over submerged shore pebbles/sand (reveals riverbed near the bank, dry shore lip outside)
            double waterWidth = (Size + 0.55 * EdgeSize) * MapGeometry.CellWidth;
            int shallowSoft = Math.Clamp(Math.Max(Soft, 42), 28, 68);
            return new(water, Pixels!, c.WaterSource, waterWidth, shallowSoft, Strength, false, SquaresOn(c), organic: EdgeOrganic);
        }
        // When painting rimmed land over existing water, displace water out to the outer rim
        double widthPx = (c.RimSource >= 0 ? Size + 2 * EdgeSize : Size) * MapGeometry.CellWidth;
        bool crisp = c.RimSource >= 0 && EdgeHard;
        return new(water, Pixels!, c.WaterSource, widthPx, crisp ? 0 : Soft, Strength, false, SquaresOn(c),
            hardOuter: crisp, organic: c.RimSource >= 0 && EdgeOrganic);
    }

    private void Draw((double X, double Y) to)
    {
        var now = stroke!;
        var paint = Advance(now, to);
        // that its source is in the list now is no edit
        if (!ReferenceEquals(paint, now.On.Paint))
        {
            if (EdgeHard && now.Land?.TouchedBox is { } box && box.Width * (long)box.Height <= 900_000
                && ShouldExtrudeCliff(now.On))
            {
                paint = CliffEdits.ExtrudeOverSky(paint, Pixels!, box, WorldCliffMaterial(now.On, box), EdgeSize, EdgeOrganic, CliffStyle, now.On.Paint);
            }
            now.Edits.Apply(s => SetPaint(s, paint, now.Own, now.EdgeOwn));
        }
    }

    /// <summary>Takes the brushes of a stroke, and their mirrors, on to a point; gives what they have painted by then.</summary>
    private GroundPaint Advance(Stroke now, (double X, double Y) to)
    {
        last = to;
        GroundPaint paint;
        if (Symmetry == SymmetryMode.Off)
        {
            paint = now.Land?.To(to.X, to.Y) ?? now.On.Paint;
            return now.Water is { } wet ? WaterEdits.With(paint, wet.To(to.X, to.Y)) : paint;
        }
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
        return paint;
    }

    private bool ShouldExtrudeCliff(Canvas c) =>
        CliffStyle != CliffStyle.Flat
        && (c.RimSource >= 0 || c.ShoreUnderWater || CliffEdits.ExistingCliffMaterial(c.Paint) is not null);

    /// <summary>Preserves the local island's outer cliff material when painting interior water shores or footpaths near a cliff brink.</summary>
    private PaintSource? WorldCliffMaterial(Canvas c, PixelRect? nearBox = null) =>
        c.ShoreUnderWater ? (CliffEdits.ExistingCliffMaterial(c.Paint, nearBox) ?? EdgeSource)
        : (EdgeSource ?? CliffEdits.ExistingCliffMaterial(c.Paint, nearBox));

    /// <summary>False if the stroke was taken back. <paramref name="also"/> goes into the same step when it is kept.</summary>
    private bool EndStroke(bool keep, Func<MapState, MapState>? also = null)
    {
        if (stroke is not { } ended)
            return false;
        stroke = null;
        if (keep && EdgeHard && ended.Land?.TouchedBox is { } fullBox && Editor.State.Paint is { } curPaint
            && ShouldExtrudeCliff(ended.On))
        {
            // Re-run over the full stroke box from the pre-extruded stroke result so large drags get complete 3D world cliffs
            var cleanTop = ended.Land.CurrentPaint ?? curPaint;
            if (ended.Water?.CurrentPaint is { } curWater)
                cleanTop = WaterEdits.With(cleanTop, curWater);
            var withCliff = CliffEdits.ExtrudeOverSky(cleanTop, Pixels!, fullBox, WorldCliffMaterial(ended.On, fullBox), EdgeSize, EdgeOrganic, CliffStyle, ended.On.Paint);
            if (!ReferenceEquals(withCliff, curPaint))
                ended.Edits.Apply(s => SetPaint(s, withCliff, ended.Own, ended.EdgeOwn));
        }
        bool tooMany = keep && Editor.State.Paint is { } paint && TooMany(Ground!, ended.On.Paint, paint);
        bool nothing = keep && ended.On is { Land: null, WaterSource: < 0 } && ReferenceEquals(Editor.State, ended.Edits.Before);
        if (!keep || tooMany)
            ended.Edits.Dispose();
        else
        {
            var (pixels, colours) = (Pixels!, ColoursOf(Pixels!));
            ended.Edits.Apply(s => (also ?? (next => next))(WithSky(ended.Edits.Before,
                WaterCells.Follow(ended.Edits.Before, s, pixels.Base.Place, BlocksNow), pixels, colours, default)));
            ended.Edits.Commit();
            KeepEnd(last);
            KeepMoved(start);
        }
        if (tooMany || nothing)
            Refuse(tooMany ? TooManyText : NothingToErase());
        return keep && !tooMany;
    }

    private string NothingToErase()
    {
        var (x, y) = OnGround(start);
        return Pixels!.Water is { } own && own.Look.Equals(Pixels.At(null, x, y)) ? "Take map's water first" : "No painted water here";
    }

    private static MapState SetPaint(MapState s, GroundPaint paint, OwnThing? own, OwnThing? edgeOwn = null)
    {
        if (own is not null)
            s = OwnPictures.Add(s, own);
        if (edgeOwn is not null && edgeOwn != own)
            s = OwnPictures.Add(s, edgeOwn);
        return PaintEdits.SetPaint(s, paint);
    }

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
        var (edgeCells, edgeHard, edgeOrg, cliffStyle) = (EdgeSize, EdgeHard, EdgeOrganic, CliffStyle);
        var areas = Editing.Symmetry.Areas(Symmetry, places, area);
        KeepMoved(start);
        Run(NameOf("Area", source), source, on.Paint, stop =>
        {
            var next = on.Paint;
            if (on.Land is { } land)
            {
                foreach (var rect in areas)
                {
                    if (on.ShoreUnderWater)
                    {
                        var bankRect = new CellRect(rect.Left - edgeCells, rect.Top - edgeCells, rect.Right + edgeCells, rect.Bottom + edgeCells);
                        next = PaintEdits.Area(next, pixels, places, bankRect, land, edgeHard ? 0 : soft, strength, false, stop, squares,
                            hardOuter: edgeHard);
                    }
                    else
                    {
                        int areaRimCells = on.RimSource >= 0 && (!edgeHard || cliffStyle == CliffStyle.Flat) ? edgeCells : 0;
                        bool areaHard = on.RimSource >= 0 && edgeHard;
                        next = PaintEdits.Area(next, pixels, places, rect, land, soft, strength, on.OnCorners, stop, squares,
                            areaRimCells > 0 ? on.RimSource : -1, areaRimCells, areaHard);
                    }
                }
            }
            if (on.Water is { } water)
            {
                foreach (var rect in areas)
                {
                    if (on.ShoreUnderWater)
                    {
                        water = PaintEdits.Area(water, pixels, places, rect, on.WaterSource, edgeHard ? Math.Min(soft, 14) : soft,
                            strength, false, stop, squares);
                    }
                    else
                    {
                        var clearRect = on.RimSource >= 0
                            ? new CellRect(rect.Left - edgeCells, rect.Top - edgeCells, rect.Right + edgeCells, rect.Bottom + edgeCells)
                            : rect;
                        bool crisp = on.RimSource >= 0 && edgeHard;
                        water = PaintEdits.Area(water, pixels, places, clearRect, on.WaterSource, crisp ? 0 : soft, strength, false,
                            stop, squares, hardOuter: crisp);
                    }
                }
                next = WaterEdits.With(next, water);
            }
            if (edgeHard && cliffStyle != CliffStyle.Flat
                && (on.RimSource >= 0 || on.ShoreUnderWater || CliffEdits.ExistingCliffMaterial(on.Paint) is not null))
            {
                var beforeArea = on.Paint;
                foreach (var rect in areas)
                {
                    var outR = new CellRect(rect.Left - edgeCells - 1, rect.Top - edgeCells - 1, rect.Right + edgeCells + 1, rect.Bottom + edgeCells + 1);
                    int ow = outR.Right - outR.Left + 1, oh = outR.Bottom - outR.Top + 1;
                    if (ow > 0 && oh > 0)
                    {
                        var areaBox = GroundPick.PlaceOf(places, outR.Left, outR.Top, ow, oh,
                            (ow + oh) * MapGeometry.CellWidth / 2, (oh + ow) * MapGeometry.CellHeight / 2).RelativeTo(pixels.Base.Place);
                        next = CliffEdits.ExtrudeOverSky(next, pixels, areaBox, WorldCliffMaterial(on, areaBox), edgeCells, edgeOrg, cliffStyle, beforeArea);
                    }
                }
            }
            return next;
        }, on.RimSource >= 0 || on.ShoreUnderWater ? EdgeOwn : null);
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
            : WaterEdits.Fill(on.Paint, Styled(hand!)!, colours(stop), x, y, options, stop));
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

    private void Run(string name, PaintSource? source, GroundPaint before, Func<CancellationToken, GroundPaint?> work,
        OwnThing? extraOwn = null)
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
            return WithSky(s, WaterCells.Follow(s, SetPaint(s, next, own, extraOwn), pixels.Base.Place, blocks), pixels, colours, stop);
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
