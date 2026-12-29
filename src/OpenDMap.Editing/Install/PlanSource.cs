using System.Collections.Immutable;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// <paramref name="Map"/> is the finished file, or null if it could not be written. <paramref name="State"/> is what that file says.
/// </summary>
internal sealed record PlanSource(ProjectInfo Info, MapState? Original, byte[]? OriginalMap, byte[]? Map, MapState State, GameFiles Files)
{
    private const int MostNamed = 5;

    public ImmutableArray<string> Blockers { get; init; } = [];

    public static PlanSource From(MapProject project, MapState state, GameClient client, IProgress<double>? progress,
        CancellationToken stop)
    {
        client.Refresh(); // someone may have unpacked an export there
        var files = project.FilesOver(client);
        project.BringFiles(state);
        ImmutableArray<string> blockers = [];
        if (state.Paint is { IsEmpty: false })
            (state, files, blockers) = Baked(project, state, files, progress, stop);
        state = state with { Paint = null, Own = [],
            Files = state.Files.RemoveRange(state.Files.Keys.Where(f => !Planner.SamePath(f, state.Ground.Value))) };
        byte[]? map = null;
        try
        {
            map = project.MapBytes(state);
        }
        catch (InvalidOperationException)
        {
            // something doesn't fit the map's version; the plan says that it could not be written
        }
        byte[]? was = project.Original is { } original ? project.MapBytes(original) : null;
        return new(project.Info, project.Original, was, map, state, files) { Blockers = blockers };
    }

    private static (MapState State, LayeredFiles Files, ImmutableArray<string> Blockers) Baked(MapProject project, MapState state,
        LayeredFiles files, IProgress<double>? progress, CancellationToken stop)
    {
        if (PaintBase.Of(state, files, project.Info.PieceSize) is not { } ground)
            return (state, files, ["This map's ground is missing."]);
        if (!ground.Stamp.Fits(state.Paint!.Under))
            return (state, files, ["This client's ground has another size than the painted one."]);
        var paint = PaintFile.OnlyUsed(state.Paint);
        if (Missing(paint, ground, files) is { Length: > 0 } missing)
            return (state, files, [.. Named(missing)]);
        try
        {
            BakedGround Bake() => GroundBaker.Bake(ground, paint, files, progress, stop);
            var baked = files == project.Files ? project.Baked(ground, state.Paint, Bake) : Bake();
            return (state with { Ground = new(260, OwnFiles.InMaps(baked.Path)) }, new(files, baked.Files), []);
        }
        catch (GameFileException e)
        {
            return (state, files, [e.Message]);
        }
    }

    /// <summary>If a picture is only in use, an <see cref="IOException"/> says so.</summary>
    private static string[] Missing(GroundPaint paint, PaintBase ground, GameFiles files)
    {
        var pixels = new GroundPixels(files, new(files), ground);
        return [.. paint.AllSources.SelectMany(s => s.Paths.Where(p => IsMissing(s with { Paths = [p] }))).Distinct()];

        bool IsMissing(PaintSource source)
        {
            string path = source.Paths[0];
            if ((source.Kind != PaintKind.Ground ? files.FindPicture(path) : files.Has(path) ? path : null) is not { } found)
                return true;
            files.ReadStart(found, 1);
            return pixels.Missing(source);
        }
    }

    public static IEnumerable<string> Named(IReadOnlyCollection<string> missing)
    {
        foreach (string path in missing.Take(MostNamed))
            yield return $"This {(Path.GetExtension(path) is ".json" or ".pul" or ".pux" ? "file" : "picture")} is missing: {path}";
        if (missing.Count > MostNamed)
            yield return $"and {missing.Count - MostNamed} more";
    }
}
