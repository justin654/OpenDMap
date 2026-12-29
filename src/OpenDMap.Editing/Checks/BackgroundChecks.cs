using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>Whether the backgrounds fit the map and can be seen.</summary>
internal sealed class BackgroundChecks(CheckedFiles looked, Library? library, ProjectInfo info, CancellationToken stop)
{
    private const int ViewWidth = 1920, ViewHeight = 1080;

    private readonly Dictionary<(PaintBase Ground, GroundPaint? Paint), bool> hiding = [];

    public IEnumerable<Finding> Of(MapState state)
    {
        var order = LayerOrder.Of([.. state.Layers.Select(l => l.Info.Index)]);
        int ground = order.IndexOf(LayerOrder.Ground);
        for (int place = 0; place < order.Length; place++)
        {
            if (order[place] < 0)
                continue;
            var layer = state.Layers[order[place]];
            foreach (var item in layer.Items)
                if (item.Thing is BackgroundObject back && looked.Background(back.File.Value) is { } pieces)
                {
                    stop.ThrowIfCancellationRequested();
                    string name = LayerEdits.NameOf(state, back.File.Value, looked.Background, library) ?? back.File.Value;
                    foreach (var (severity, problem) in Problems(state, layer.Info, back, pieces, isBehind: place <= ground))
                        yield return new(severity, $"The background {name} {problem}", null, item.Id, false);
                }
        }
    }

    private IEnumerable<(Severity Severity, string Text)> Problems(MapState state, MapLayer layer, BackgroundObject back,
        PieceGround pieces, bool isBehind)
    {
        if (!WaterSky.Is(back.File.Value) && SizeOfPieces(pieces) is { } size && size != info.PieceSize)
            yield return (Severity.Problem, "has pieces of another size.");
        if (!isBehind || looked.GroundOf(state, info) is not { } ground)
            yield break;
        if (EndsEarly(pieces, layer, ground.Place))
            yield return (Severity.Hint, "ends before the map does.");
        if (Hides(state, ground))
            yield return (Severity.Hint, "is hidden by the ground.");
    }

    /// <summary>
    /// A background slower than the ground needs that part of the ground's size and one view more. One that moves by itself repeats.
    /// </summary>
    private bool EndsEarly(PieceGround pieces, MapLayer layer, PixelRect ground) => pieces is { RollX: 0, RollY: 0 }
        && (pieces.Columns * info.PieceSize < ground.Width * (long)layer.MoveRateX / 100 + ViewWidth
            || pieces.Rows * info.PieceSize < ground.Height * (long)layer.MoveRateY / 100 + ViewHeight);

    /// <summary>The side of the first picture that is there. Null if none is, or if it isn't square.</summary>
    private int? SizeOfPieces(PieceGround ground)
    {
        foreach (ushort piece in ground.Pieces.Distinct().Where(p => p != PieceGround.Empty))
            if (looked.PicturesOf(ground, piece) is [var first, ..] && looked.Files.SizeOf(first) is var (width, height))
                return width == height ? width : null;
        return null;
    }

    private bool Hides(MapState state, PaintBase ground)
    {
        if (hiding.TryGetValue((ground, state.Paint), out bool known))
            return known;
        var paint = GroundChecks.Shown(state, ground);
        return hiding[(ground, state.Paint)] = !HasHole(ground, paint) && IsOpaque(ground, paint);
    }

    /// <summary>A place without a piece and without paint. Quick, and true for nearly every map with a background.</summary>
    private static bool HasHole(PaintBase ground, GroundPaint? paint)
    {
        int inTile = PaintPlane.Size / ground.Stamp.PieceSize;
        for (int y = 0; y < ground.File.Rows; y++)
            for (int x = 0; x < ground.File.Columns; x++)
                if (!GroundChecks.HasPiece(ground, x, y) && !GroundChecks.IsPainted(paint, x / inTile, y / inTile))
                    return true;
        return false;
    }

    private bool IsOpaque(PaintBase ground, GroundPaint? paint)
    {
        const byte nearly = 250; // mixing rounds
        var pixels = new GroundPixels(looked.Files, new(looked.Files), ground);
        int width = ground.Place.Width, height = ground.Place.Height;
        int columns = (width + PaintPlane.Size - 1) / PaintPlane.Size, rows = (height + PaintPlane.Size - 1) / PaintPlane.Size;
        return Parallel.For(0, columns * rows, new() { CancellationToken = stop }, () => new byte[PaintPlane.Count * 4], (n, loop, tile) =>
        {
            int column = n % columns, row = n / columns;
            GroundChecks.ReadTile(pixels, paint, column, row, tile, unknown: 0);
            int right = Math.Min(PaintPlane.Size, width - column * PaintPlane.Size);
            int bottom = Math.Min(PaintPlane.Size, height - row * PaintPlane.Size);
            if (HasClear(tile, right, bottom))
                loop.Stop();
            return tile;
        }, _ => { }).IsCompleted;

        static bool HasClear(byte[] tile, int right, int bottom)
        {
            for (int y = 0; y < bottom; y++)
                for (int x = 0; x < right; x++)
                    if (tile[GroundPixels.AlphaAt(x, y)] < nearly)
                        return true;
            return false;
        }
    }
}
