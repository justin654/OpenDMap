using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>Brush, area and fill.</summary>
public sealed partial class PaintTool
{
    private void Begin(ToolPoint at)
    {
        var source = SourceAt(at);
        var (paint, number) = With(source);
        var brush = new PaintStroke(paint, Pixels!, number, Size * MapGeometry.CellWidth, Soft, Strength, !Fine);
        stroke = new(brush, paint, !Fine && CornerPaint.Takes(paint, number), Editor.Begin(NameOf("Paint", source)),
            source is null ? null : Own);
        if (at.Shift && LastEnd<(double X, double Y)>() is { } from)
            Draw(from);
        Draw(OnGround(at));
    }

    private void Draw((double X, double Y) to)
    {
        var now = stroke!;
        last = to;
        var paint = now.Brush.To(to.X, to.Y);
        // that its source is in the list now is no edit
        if (!ReferenceEquals(paint, now.Before))
            now.Edits.Apply(s => SetPaint(s, paint, now.Own));
    }

    private void EndStroke(bool keep)
    {
        if (stroke is not { } ended)
            return;
        stroke = null;
        bool tooMany = keep && Editor.State.Paint is { } paint && TooMany(Ground!, ended.Before, paint);
        if (!keep || tooMany)
            ended.Edits.Dispose();
        else
        {
            ended.Edits.Commit();
            KeepEnd(last);
            KeepMoved(start);
        }
        if (tooMany)
            Refuse(TooManyText);
    }

    private static MapState SetPaint(MapState s, GroundPaint paint, OwnThing? own) =>
        PaintEdits.SetPaint(own is null ? s : OwnPictures.Add(s, own), paint);

    private void PaintArea(CellRect area)
    {
        var source = SourceAt(start);
        var (paint, number) = With(source);
        // the work may run while the tool gets other values
        var (pixels, places, soft, strength, corners) = (Pixels!, Editor.State.Places, Soft, Strength, !Fine);
        KeepMoved(start);
        Run(NameOf("Paint", source), source, paint, stop =>
            PaintEdits.Area(paint, pixels, places, area, number, soft, strength, corners, stop));
    }

    private void Fill()
    {
        if (!HasGround(start))
        {
            Refuse("No ground here");
            return;
        }
        var source = SourceAt(start);
        var (paint, number) = With(source);
        var pixels = Pixels!;
        var options = new FillOptions(Alike, Strength, Everywhere: start.Shift);
        var (x, y) = OnGround(start);
        var colours = Colours ?? (stop => GroundColours.Of(pixels, stop));
        bool corners = !Fine && CornerPaint.Takes(paint, number);
        KeepMoved(start);
        Run(NameOf("Fill", source), source, paint, stop => corners
            ? PaintFill.Corners(paint, pixels, x, y, number, options.Everywhere, stop)
            : PaintFill.Pixels(paint, colours(stop), x, y, number, options, stop));
    }

    private void Run(string name, PaintSource? source, GroundPaint before, Func<CancellationToken, GroundPaint?> work)
    {
        var (ground, own) = (Ground!, source is null ? null : Own);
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
                return s;
            return TooMany(ground, before, next) ? throw new InvalidOperationException(TooManyText) : SetPaint(s, next, own);
        }
    }

    private (GroundPaint Paint, int Number) With(PaintSource? source)
    {
        var paint = Editor.State.Paint ?? GroundPaint.None(Ground!.Stamp);
        return source is null ? (paint, -1) : PaintEdits.With(paint, source);
    }

    private string NameOf(string verb, PaintSource? source) =>
        source is null ? "Original" : source.Kind == PaintKind.Empty ? "Empty" : $"{verb} {SourceName}".TrimEnd();

    private static bool TooMany(PaintBase ground, GroundPaint before, GroundPaint now)
    {
        const int steps = PaintedGround.Corners - 1;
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
