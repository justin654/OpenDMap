using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.Tests;

/// <summary>
/// Runs on real game folders, only reading them. Set OPENDMAP_CLIENTS to their paths, separated by semicolons;
/// without it these tests are skipped.
/// </summary>
public class RealClientTests(ITestOutputHelper output)
{
    public static TheoryData<string> Clients()
    {
        var data = new TheoryData<string>();
        foreach (string path in (Environment.GetEnvironmentVariable("OPENDMAP_CLIENTS") ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            data.Add(path);
        return data;
    }

    [Theory(SkipTestWithoutData = true), MemberData(nameof(Clients))]
    public void Every_map_ground_and_scene_comes_back_byte_for_byte(string folder)
    {
        using var client = GameClient.Open(folder);
        var counts = new ConcurrentDictionary<string, int>();
        var failed = new ConcurrentBag<string>();
        string[] files = [.. new[] { "map/map", "map/puzzle", "map/puzzlesave", "map/scene", "map/scenepart" }.SelectMany(client.Loose.In)];
        Parallel.ForEach(files, file =>
        {
            string kind = Path.GetExtension(file).ToLowerInvariant();
            try
            {
                byte[] data = File.ReadAllBytes(file);
                if (kind == ".7z")
                    data = PackedMap.Unpack(data, file);
                byte[]? again = kind switch
                {
                    ".dmap" or ".7z" => MapState.From(DMapFile.Read(data)).ToFile().Write(), // through the editor's own form
                    ".pul" or ".pux" => GroundFile.Read(data).Write(),
                    ".scene" => SceneFile.Read(data).Write(),
                    _ => null,
                };
                if (kind is ".dmap" or ".7z")
                {
                    var map = DMapFile.Read(data);
                    counts.AddOrUpdate($"map version {map.Version}, {map.Head.Tail.Length} bytes after", 1, (_, n) => n + 1);
                    if (map.WrongRows.Length > 0)
                        counts.AddOrUpdate("maps with wrong row checks", 1, (_, n) => n + 1);
                }
                if (again is null)
                    counts.AddOrUpdate($"{kind} not read", 1, (_, n) => n + 1);
                else if (again.AsSpan().SequenceEqual(data))
                    counts.AddOrUpdate(kind, 1, (_, n) => n + 1);
                else
                    failed.Add($"{Path.GetFileName(file)}: came back different");
            }
            catch (Exception e)
            {
                failed.Add($"{Path.GetFileName(file)}: {e.GetType().Name} {e.Message}");
            }
        });
        output.WriteLine(string.Join("\n", counts.OrderBy(c => c.Key).Select(c => $"{c.Key}: {c.Value}")));
        output.WriteLine($"failed: {failed.Count}\n{string.Join("\n", failed.Order().Take(40))}");
        Assert.Empty(failed);
    }

    /// <summary>Looks for the pictures that one map names.</summary>
    private sealed class PictureSearch(GameClient client)
    {
        public int Found { get; private set; }
        public int Lost { get; private set; }
        public int Painted { get; private set; }

        public void In(DMapFile map)
        {
            Ground(map.Ground.Value);
            foreach (var item in map.GroundObjects.Concat(map.Objects).Concat(map.Layers.SelectMany(l => l.Objects)))
                switch (item)
                {
                    case CoverObject cover: Look(cover.Ani.Value, cover.Key.Value); break;
                    case BackgroundObject back: Ground(back.File.Value); break;
                    case SceneObject scene when client.ReadScene(scene.File.Value) is { } parts:
                        foreach (var part in parts.Parts)
                            Look(part.Ani.Value, part.Key.Value);
                        break;
                    case SceneObject: Lost++; break;
                }
        }

        private void Look(string table, string key)
        {
            if (client.Frames(table, key) is { Length: > 0 } frames && client.FindPicture(frames[0]) is not null)
                Found++;
            else
                Lost++;
        }

        private void Ground(string path)
        {
            switch (client.ReadGround(path))
            {
                case PieceGround pieces:
                    foreach (ushort piece in pieces.Pieces.Distinct().Where(p => p != PieceGround.Empty))
                        Look(pieces.Ani.Value, $"Puzzle{piece}");
                    break;
                case PaintedGround paint:
                    Painted++;
                    foreach (var texture in paint.Blocks.SelectMany(b => b).Select(p => paint.Textures[p.Texture]).Distinct())
                        Look(texture.Ani, texture.Key);
                    break;
                default:
                    Lost++;
                    break;
            }
        }
    }

    /// <summary>Every listed map opens. Missing artwork is counted: real clients do lack some.</summary>
    [Theory(SkipTestWithoutData = true), MemberData(nameof(Clients))]
    public void Every_listed_map_opens_and_its_pictures_are_counted(string folder)
    {
        using var client = GameClient.Open(folder);
        var broken = new ConcurrentBag<string>();
        var incomplete = new ConcurrentDictionary<string, int>();
        int found = 0, noFile = 0, painted = 0;
        string[] files = [.. client.Maps.Select(m => GameText.PathKey(m.File)).Distinct()];
        Parallel.ForEach(files, file =>
        {
            try
            {
                if (client.ReadMap(file) is not { } map)
                {
                    Interlocked.Increment(ref noFile);
                    return;
                }
                var search = new PictureSearch(client);
                search.In(map);
                Interlocked.Add(ref found, search.Found);
                Interlocked.Add(ref painted, search.Painted);
                if (search.Lost > 0)
                    incomplete[file] = search.Lost;
            }
            catch (Exception e)
            {
                broken.Add($"{file}: {e.GetType().Name} {e.Message}");
            }
        });
        output.WriteLine($"{client.Maps.Count} listed, {files.Length} files, {noFile} not there, {painted} painted grounds, "
            + $"{found} pictures found, {incomplete.Count} maps lack some");
        output.WriteLine(string.Join("\n", incomplete.OrderByDescending(i => i.Value).Take(25).Select(i => $"  {i.Key} {i.Value}")));
        output.WriteLine(string.Join("\n", client.Problems.Concat(broken.Order().Take(40))));
        Assert.Empty(broken);
    }

    /// <summary>The maps of the client's list, or all in its folder if it has none.</summary>
    [Theory(SkipTestWithoutData = true), MemberData(nameof(Clients))]
    public void Every_map_can_be_laid_out(string folder)
    {
        using var client = GameClient.Open(folder);
        var maps = client.Maps.GroupBy(m => GameText.PathKey(Path.ChangeExtension(m.File, null))).Select(g => g.First()).ToList();
        if (maps.Count == 0)
            maps = [.. client.Loose.In("map/map").Where(f => Path.GetExtension(f).ToLowerInvariant() is ".dmap" or ".7z")
                .Select(f => new MapEntry(0, "map/map/" + Path.GetFileName(f), 0))];
        var failed = new ConcurrentBag<string>();
        var absent = new ConcurrentBag<string>();
        var fits = new ConcurrentBag<(double Fit, int ClearPairs, string Name)>();
        Parallel.ForEach(maps, entry =>
        {
            string name = Path.GetFileNameWithoutExtension(entry.File.Replace('\\', '/'));
            try
            {
                if (client.ReadMap(entry.File) is not { } map)
                {
                    absent.Add(name);
                    return;
                }
                // not told to sort, so lying pictures keep the file's order
                var scene = MapScene.Build(MapState.From(map), client, entry.PieceSize);
                if (scene.Lying.Length > 1)
                {
                    PixelRect[] places =
                        [.. scene.Lying.Select(s => new PixelRect(s.Place.Left, s.Place.Top, s.Place.Right, s.Place.Bottom))];
                    var (fit, pairs) = DrawOrder.FileOrderFit(places, [.. scene.Lying.Select(s => s.Feet)]);
                    fits.Add((fit, pairs, $"{name} ({scene.Lying.Length})"));
                }
            }
            catch (Exception e)
            {
                failed.Add($"{name}: {e.GetType().Name} {e.Message}");
            }
        });
        output.WriteLine($"{maps.Count} maps, {fits.Count} with lying pictures, {absent.Count} not in the client: "
            + $"{string.Join(", ", absent.Order())}");
        output.WriteLine("How well the file order of lying pictures fits: "
            + string.Join(", ", fits.Order().Select(f => $"{f.Name} {f.Fit:0.00} of {f.ClearPairs}")));
        Assert.Empty(failed);
    }

    /// <summary>One map for each ground that can be painted.</summary>
    private static List<(MapState State, PaintBase Ground)> Grounds(GameClient client) =>
        [.. client.Maps.DistinctBy(m => GameText.PathKey(m.File)).AsParallel().AsOrdered()
            .Select(m => (Map: client.ReadMap(m.File), m.PieceSize)).Where(m => m.Map is not null)
            .Select(m => (State: MapState.From(m.Map!), m.PieceSize))
            .Select(m => (m.State, Ground: PaintBase.Of(m.State, client, m.PieceSize)!)).Where(m => m.Ground is not null)
            .ToList().DistinctBy(m => (GameText.PathKey(m.Ground.Stamp.Path), m.Ground.Stamp.PieceSize))];

    /// <summary>
    /// A stroke through the middle, soft or by corners, and the original over it: no paint is left, and the ground is written as it
    /// was.
    /// </summary>
    [Theory(SkipTestWithoutData = true), MemberData(nameof(Clients))]
    public void Every_ground_comes_back_from_a_stroke(string folder)
    {
        using var client = GameClient.Open(folder);
        var grounds = Grounds(client);
        var failed = new ConcurrentBag<string>();
        int blended = 0;
        var pictures = new PixelCache(client);
        Parallel.ForEach(grounds, one =>
        {
            var (stamp, name) = (one.Ground.Stamp, one.Ground.Stamp.Path);
            var pixels = new GroundPixels(client, pictures, one.Ground);
            try
            {
                foreach (bool corners in stamp.Blended ? new[] { false, true } : [false])
                {
                    var before = GroundPaint.None(stamp) with { Sources = [new(PaintKind.Texture, ["data/map/puzzle/a.dds"])] };
                    var painted = Stroke(before, pixels, 0, 200, corners);
                    if (painted.IsEmpty || corners == painted.Corners.All(r => !r.AsSpan().ContainsAnyExcept(GroundPaint.NotPainted)))
                        failed.Add($"{name}: nothing was painted");
                    if (!PaintFile.Same(painted, PaintFile.Of(painted).Read(Stop)))
                        failed.Add($"{name}: the paint came back different from its file");
                    if (!Stroke(painted, pixels, -1, 400, corners).IsEmpty)
                        failed.Add($"{name}: paint is left");
                }
                byte[] data = client.Read(name)!;
                GroundFile again = one.Ground.File switch
                {
                    PieceGround pieces => pieces.With(pieces.Ani.Value, pieces.Pieces),
                    PaintedGround paint => paint.With([], [.. paint.Blocks.Select((b, i) =>
                        CornerPaint.Block(b, GroundPaint.None(stamp), i % paint.Columns, i / paint.Columns, s => (ushort)s))]),
                    _ => throw new InvalidOperationException(),
                };
                if (!again.Write().AsSpan().SequenceEqual(data))
                    failed.Add($"{name}: written different");
                Interlocked.Add(ref blended, stamp.Blended ? 1 : 0);
            }
            catch (Exception e)
            {
                failed.Add($"{name}: {e.GetType().Name} {e.Message}");
            }
        });
        output.WriteLine($"{grounds.Count} grounds, {blended} blended; failed: {failed.Count}\n"
            + $"{string.Join("\n", failed.Order().Take(40))}");
        Assert.Empty(failed);
    }

    private static GroundPaint Stroke(GroundPaint paint, GroundPixels pixels, int source, double width, bool corners)
    {
        var stroke = new PaintStroke(paint, pixels, source, width, source < 0 ? 0 : 50, 100, corners);
        var ground = pixels.Base.Stamp;
        double x = ground.Columns * ground.PieceSize / 2.0, y = ground.Rows * ground.PieceSize / 2.0;
        stroke.To(x - 300, y);
        return stroke.To(x + 300, y + 100);
    }

    /// <summary>A road on the largest ground of each kind, baked in memory, looks as it was painted when its files are read.</summary>
    [Theory(SkipTestWithoutData = true), MemberData(nameof(Clients))]
    public void A_road_can_be_baked_and_read_again(string folder)
    {
        using var client = GameClient.Open(folder);
        var grounds = Grounds(client).OrderByDescending(g => (long)g.Ground.File.Columns * g.Ground.File.Rows)
            .DistinctBy(g => (g.Ground.Stamp.Blended, g.Ground.Stamp.PieceSize)).ToList();
        var texture = TextureLibrary.Gather(client, null, Stop).Items[0];
        foreach (var (state, ground) in grounds)
        {
            var files = new LayeredFiles(client, ImmutableDictionary<string, byte[]>.Empty);
            var paint = GroundPaint.None(ground.Stamp) with { Sources = [new(PaintKind.Texture, texture.Paths)] };
            var was = new GroundPixels(files, new(files), ground);
            var road = new PaintStroke(paint, was, 0, 300, 50, 100, false);
            for (int i = 1; i < 40; i++)
                paint = road.To(ground.Stamp.Columns * ground.Stamp.PieceSize * i / 40.0,
                    ground.Stamp.Rows * ground.Stamp.PieceSize * (0.5 + 0.2 * Math.Sin(i / 5.0)));
            Assert.Null(GroundBaker.WhyNot(ground, paint));
            var watch = Stopwatch.StartNew();
            var baked = GroundBaker.Bake(ground, paint, files, null, Stop);
            long took = watch.ElapsedMilliseconds;
            files.Add(baked.Files);
            var after = PaintBase.Of(state with { Ground = new(260, OwnFiles.InMaps(baked.Path)) }, files, ground.Stamp.PieceSize)!;
            var now = new GroundPixels(files, new(files), after);
            byte[] want = new byte[PaintPlane.Count * 4], got = new byte[PaintPlane.Count * 4];
            double error = 0;
            long count = 0;
            for (int row = 0; row < paint.Rows; row++)
                for (int column = 0; column < paint.Columns; column++)
                {
                    if (paint.Tile(column, row) is null)
                        continue;
                    was.Tile(paint, column, row, want);
                    now.Tile(null, column, row, got);
                    for (int i = 0; i < want.Length; i++)
                    {
                        // as it is seen: the colour of a clear pixel is nobody's business
                        double off = (i & 3) == 3 ? want[i] - got[i] : (want[i] * want[i | 3] - got[i] * got[i | 3]) / 255.0;
                        error += off * off;
                    }
                    count += want.Length;
                }
            double decibels = 10 * Math.Log10(255 * 255 / Math.Max(1e-9, error / count));
            output.WriteLine($"{ground.Stamp.Path}: {count / want.Length} tiles, {baked.Files.Count} files, "
                + $"{baked.Files.Values.Sum(f => (long)f.Length) >> 10} KB in {took} ms, {decibels:0.0} dB");
            Assert.True(decibels >= 35, $"{ground.Stamp.Path}: {decibels:0.0} dB");
        }
    }

    /// <summary>The known clients, told apart by how many different maps they list. Of others the numbers are only written down.</summary>
    [Theory(SkipTestWithoutData = true), MemberData(nameof(Clients))]
    public void The_textures_to_paint_with_are_counted(string folder)
    {
        using var client = GameClient.Open(folder);
        var watch = Stopwatch.StartNew();
        var items = TextureLibrary.Gather(client, null, Stop).Items;
        int maps = client.Maps.DistinctBy(m => GameText.PathKey(m.File)).Count();
        // a family can have one member; its name is that of the folder, never the file's
        var families = items.Where(i => i.Paths.Length > 1 || i.Name != Path.GetFileNameWithoutExtension(i.Paths[0])).ToList();
        output.WriteLine($"{maps} maps, {items.Length - families.Count} textures, {families.Count} families in "
            + $"{watch.ElapsedMilliseconds} ms; largest: "
            + $"{string.Join(", ", families.OrderByDescending(f => f.Paths.Length).Take(5).Select(f => $"{f.Name} {f.Paths.Length}"))}");
        Assert.All(items.SelectMany(i => i.Paths).Distinct(), p => Assert.NotNull(client.FindPicture(p)));
        // 5017, 5517, 7878
        if (new Dictionary<int, (int, int)> { [137] = (400, 77), [180] = (0, 62), [281] = (679, 86) }.TryGetValue(maps, out var expected))
            Assert.Equal(expected, (items.Length - families.Count, families.Count));
    }

    /// <summary>The same key twice in a table: the last row counts. The first rows of bp-flag don't fit their neighbours.</summary>
    [Theory(SkipTestWithoutData = true), MemberData(nameof(Clients))]
    public void Of_a_key_twice_the_last_row_counts(string folder)
    {
        using var client = GameClient.Open(folder);
        if (client.Maps.FirstOrDefault(m => m.File.Contains("bp-flag", StringComparison.OrdinalIgnoreCase)) is not { } entry
            || client.ReadGround(client.ReadMap(entry.File)!.Ground.Value) is not PieceGround ground)
        {
            Assert.Skip("no bp-flag");
            return;
        }
        string[] files =
            [.. Enumerable.Range(122, 3).Select(i => Path.GetFileNameWithoutExtension(client.Frames(ground.Ani.Value, $"Puzzle{i}")![0]))];
        output.WriteLine(string.Join(", ", files));
        Assert.Equal(["loess053", "loess054", "loess062"], files.Select(f => f.ToLowerInvariant()));
    }
}
