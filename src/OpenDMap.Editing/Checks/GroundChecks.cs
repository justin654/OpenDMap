using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>What the project has done to the ground: the original map never had any of it.</summary>
internal sealed class GroundChecks(CheckedFiles looked, Library? library, ProjectInfo info, CancellationToken stop)
{
    private readonly GameFiles files = looked.Files;

    public IEnumerable<Finding> Of(MapState state, MapState? original, SceneGrid scenes)
    {
        foreach (string text in Missing(state))
            yield return Problem(text);
        if (looked.GroundOf(state, info) is not { } ground)
            yield break;
        var shown = Shown(state, ground);
        if (state.Paint is { IsEmpty: false } paint)
        {
            if (!paint.Under.Fits(ground.Stamp))
                yield return Problem("The painted ground has another size than this client's.");
            else if (paint.Under.Hash != ground.Stamp.Hash)
                yield return Hint("This client's ground is not quite the one that was painted.");
            if (shown is not null && GroundBaker.WhyNot(ground, shown, files) is { } why)
                yield return Problem(why);
            if (shown is not null && Moving(state, ground, shown) is { } cell)
                yield return Hint("Moving ground was painted over. It stands still now.", cell);
            if (library?.OthersStandOn(state.Ground.Value, info.File) == true)
                yield return Hint("The ground is used by other maps too. They keep the old one.");
        }
        if (NoGround(state, original, scenes, ground, shown) is { Count: > 0 and var count } cells)
            yield return Hint(count == 1 ? "1 free cell has no ground." : $"{count} free cells have no ground.",
                cells.MinBy(c => (c.Y, c.X)));

        static Finding Problem(string text) => new(Severity.Problem, text, null, null, false);
        static Finding Hint(string text, (int, int)? cell = null) => new(Severity.Hint, text, cell, null, false);
    }

    /// <summary>Without the sources it doesn't use. Null if there is no paint, or if the ground has another size.</summary>
    public static GroundPaint? Shown(MapState state, PaintBase ground) =>
        state.Paint is { IsEmpty: false } paint && paint.Under.Fits(ground.Stamp) ? PaintFile.OnlyUsed(paint) : null;

    public static bool HasPiece(PaintBase ground, int x, int y) => ground.File switch
    {
        PieceGround pieces => pieces.Pieces[y * pieces.Columns + x] != PieceGround.Empty,
        PaintedGround blocks => blocks.Blocks[y * blocks.Columns + x].Length > 0,
        _ => false,
    };

    /// <summary>The tile has paint or water, or one of its corners: on a block every corner counts for all of it.</summary>
    public static bool IsPainted(GroundPaint? paint, int column, int row) =>
        paint is not null && (paint.HasTile(column, row) || CornerPaint.Any(paint, column, row));

    /// <summary>One tile as it is seen; full of <paramref name="unknown"/> while another program holds what it needs.</summary>
    public static void ReadTile(GroundPixels pixels, GroundPaint? paint, int column, int row, byte[] to, byte unknown)
    {
        try
        {
            pixels.Tile(paint, column, row, to);
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            to.AsSpan().Fill(unknown);
        }
    }

    /// <summary>The files that an install would miss, and pictures of the client that the paint names.</summary>
    private IEnumerable<string> Missing(MapState state)
    {
        var paint = state.Paint is { IsEmpty: false } some ? PaintFile.OnlyUsed(some) : null;
        string[] texts = [.. MissingInPaint(state, paint), .. MissingOfOurs(state, paint)];
        return texts.Distinct();
    }

    private IEnumerable<string> MissingInPaint(MapState state, GroundPaint? paint)
    {
        foreach (var source in paint?.AllSources ?? [])
            foreach (string path in source.Paths.Where(p => !OwnFiles.IsOurs(p) && !Planner.SamePath(p, state.Ground.Value)))
                if (source.Kind == PaintKind.Ground)
                {
                    if (looked.GroundProblem("ground", path) is { } problem)
                        yield return problem;
                }
                else if (files.FindPicture(path) is null)
                    yield return $"The picture {Path.GetFileName(path)} is missing.";
                else if (files.SizeOf(path) is null)
                    yield return $"The picture {Path.GetFileName(path)} can't be read.";
    }

    private IEnumerable<string> MissingOfOurs(MapState state, GroundPaint? paint)
    {
        const int most = 5; // of a ground of ours thousands can be missing
        string[] gone = [.. OwnFiles.Needed(state with { Paint = paint, Own = [] }, files).Missing.Where(p => !looked.Told.Contains(p))];
        if (gone.Length == 0)
            return [];
        var names = new Dictionary<string, string>();
        var bare = state with { Ground = new(260), Files = state.Files.Clear(), Paint = null, Layers = [], Lying = [], Objects = [] };
        foreach (var thing in state.Own)
            foreach (string path in OwnFiles.Needed(bare with { Own = [thing] }, files).Missing)
                names.TryAdd(path, thing.Name);
        string[] others = [.. gone.Where(p => !names.ContainsKey(p))];
        IEnumerable<string> texts = gone.Where(names.ContainsKey).Select(p => names[p])
            .Concat(others.Take(most).Select(p => Path.GetFileName(p))).Select(name => $"The picture {name} is missing.");
        return others.Length > most ? texts.Append($"{others.Length - most} more pictures are missing.") : texts;
    }

    private (int X, int Y)? Moving(MapState state, PaintBase ground, GroundPaint paint)
    {
        if (ground.File is not PieceGround pieces)
            return null;
        int size = ground.Stamp.PieceSize, inTile = PaintPlane.Size / size;
        byte[] weights = new byte[PaintPlane.Count];
        for (int y = 0; y < pieces.Rows; y++)
            for (int x = 0; x < pieces.Columns; x++)
                if (paint.HasTile(x / inTile, y / inTile) && HasPiece(ground, x, y)
                    && looked.PicturesOf(pieces, pieces.Pieces[y * pieces.Columns + x]) is { Length: > 1 }
                    && (IsPaintedOn(paint, x, y) || paint.Water is { } water && IsPaintedOn(water, x, y)))
                    return state.Places.CellAt(ground.Place.Left + (x + 0.5) * size, ground.Place.Top + (y + 0.5) * size);
        return null;

        bool IsPaintedOn(GroundPaint on, int x, int y) => on.Tile(x / inTile, y / inTile) is { } tile
            && (inTile == 1 || tile.Parts.Any(part =>
        {
            part.Weight.Read(weights);
            for (int line = y % inTile * size, end = line + size; line < end; line++)
                if (weights.AsSpan(line * PaintPlane.Size + x % inTile * size, size).ContainsAnyExcept((byte)0))
                    return true;
            return false;
        }));
    }

    /// <summary>A free cell on a painted tile. Changed: by the project; if not, only the paint can have taken its ground away.</summary>
    private readonly record struct FreeCell(int X, int Y, int AlphaAt, bool Changed);

    /// <summary>
    /// Free cells without ground, if the project changed the cell or its paint took the ground away. Where a scene lies there is something
    /// to walk on: a bridge.
    /// </summary>
    private List<(int X, int Y)> NoGround(MapState state, MapState? original, SceneGrid scenes, PaintBase ground, GroundPaint? paint)
    {
        var found = new List<(int X, int Y)>();
        var painted = new Dictionary<(int Column, int Row), List<FreeCell>>();
        var places = state.Places;
        for (int y = 0; y < places.Height; y++)
        {
            stop.ThrowIfCancellationRequested();
            for (int x = 0; x < places.Width; x++)
            {
                if (state.Cells[x, y].IsBlocked || scenes.At(x, y) is not null)
                    continue;
                bool changed = original is null || !original.Places.Contains(x, y) || original.Cells[x, y] != state.Cells[x, y];
                if (ground.Below(places, x, y) is not var (left, top))
                {
                    if (changed)
                        found.Add((x, y));
                    continue;
                }
                var tile = (left / PaintPlane.Size, top / PaintPlane.Size);
                if (IsPainted(paint, tile.Item1, tile.Item2))
                {
                    if (!painted.TryGetValue(tile, out var cells))
                        painted[tile] = cells = [];
                    cells.Add(new(x, y, GroundPixels.AlphaAt(left, top), changed));
                }
                else if (changed && !HasPiece(ground, left / ground.Stamp.PieceSize, top / ground.Stamp.PieceSize))
                    found.Add((x, y));
            }
        }
        if (painted.Count > 0)
            found.AddRange(NoGroundIn(painted, ground, paint!));
        return found;
    }

    private List<(int X, int Y)> NoGroundIn(Dictionary<(int Column, int Row), List<FreeCell>> painted, PaintBase ground, GroundPaint paint)
    {
        const byte half = 128;
        var found = new List<(int X, int Y)>();
        var pixels = new GroundPixels(files, new(files), ground);
        Parallel.ForEach(painted, new() { CancellationToken = stop },
            () => (Now: new byte[PaintPlane.Count * 4], Before: new byte[PaintPlane.Count * 4]), (one, _, tiles) =>
        {
            var (column, row) = one.Key;
            if (paint.Water?.Tile(column, row) is null && paint.Tile(column, row) is { Parts: [var only] } && only.Weight == PaintPlane.Full
                && paint.Sources[only.Source].Kind is PaintKind.Texture or PaintKind.Picture)
                return tiles; // painted all over
            ReadTile(pixels, paint, column, row, tiles.Now, unknown: 255);
            ReadTile(pixels, null, column, row, tiles.Before, unknown: 255);
            byte[]? water = WaterEdits.WeightsOn(paint, column, row); // however clear, it is no hole
            var gone = one.Value.Where(c => tiles.Now[c.AlphaAt] < half && !(water?[c.AlphaAt / 4] >= half)
                && (c.Changed || tiles.Before[c.AlphaAt] >= half));
            lock (found)
                found.AddRange(gone.Select(c => (c.X, c.Y)));
            return tiles;
        }, _ => { });
        return found;
    }
}
