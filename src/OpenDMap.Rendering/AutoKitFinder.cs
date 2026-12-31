using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Rendering;

/// <summary>A ready-to-use autotile kit automatically assembled from a client's assets and maps.</summary>
public sealed record DiscoveredKit(Preset Kit, string Summary, int Score, string Family);

/// <summary>
/// Automatically discovers and assembles pixel-seamless autotile wall, fence, railing, and floor kits from a Conquer client by combining:
/// 1) Clean naming-family &amp; multi-slice (base + roof, e.g. wall11a + wall11b) grouping (stripping .tga/.dds/.bmp extensions),
/// 2) Real-map world-pixel stride mining (exact sub-cell pixel repeat distances, paired / and \ runs, and verified corner junctions), and
/// 3) Exact ground-contact joint &amp; razor-cut fragment analysis so sliced multi-tile fragments never pollute wall or post slots.
/// </summary>
public static class AutoKitFinder
{
    private enum PieceRole
    {
        Unknown,
        AlongY,       // '/' wall/fence running down-left (+Y, screen slope ~ -0.5)
        AlongX,       // '\' wall/fence running down-right (+X, screen slope ~ +0.5)
        CornerTop,    // ∧
        CornerRight,  // >
        CornerBottom, // ∨
        CornerLeft,   // <
        Post,
        Floor,
    }

    private sealed record NameParts(
        string Prefix,
        int Number,
        bool HasNumber,
        char SliceLetter,
        PieceRole NameHint);

    private sealed record Silhouette(
        int FullWidth,
        int FullHeight,
        int Left,
        int Top,
        int Right,
        int Bottom,
        int BotAtLeft,
        int BotAtRight,
        bool IsCutBorderFragment,
        bool IsHorizontallySliced,
        float R,
        float G,
        float B,
        PieceRole Role,
        double Confidence,
        int EstimatedStep)
    {
        public int OpaqueWidth => Math.Max(1, Right - Left);
        public int OpaqueHeight => Math.Max(1, Bottom - Top);
        public WallJoints ToJoints(int stridePx = 0) =>
            new(Left, BotAtLeft, Math.Max(Left + 1, Right - 1), BotAtRight, stridePx > 0 ? stridePx : OpaqueWidth);
    }

    private sealed record CandidateUnit(
        string Key,
        string TableKey,
        string Prefix,
        int Number,
        bool HasNumber,
        NameParts NameInfo,
        CoverObject Primary,
        PresetUnit Unit,
        Silhouette? Shape,
        PieceRole Role,
        double Confidence,
        int Step,
        int StridePx,
        int Uses);

    private sealed class MapObservations
    {
        public readonly Dictionary<string, List<int>> StepsX = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, List<int>> StepsY = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, List<int>> StridesPxX = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, List<int>> StridesPxY = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, int> TotalPlacements = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, Dictionary<string, (PresetUnit Unit, int Count)>> StackCandidates = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, PresetUnit> StackedUnits = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<(string KeyY, string KeyX), int> WallPairs = [];
        public readonly Dictionary<(string WallKey, PieceRole CornerRole), Dictionary<string, int>> Corners = [];
        public readonly Dictionary<string, (Preset Prefab, int Uses, string Prefix)> MultiSlicePrefabs = new(StringComparer.OrdinalIgnoreCase);
    }

    private static readonly string[] NatureBlacklist =
    [
        "tree", "flower", "grass", "bush", "plant", "bulrush", "weed", "lotus", "leaf", "vine",
        "rock", "stone", "sand0", "sand1", "sand2", "cloud", "bird", "mushroom", "coral", "kelp",
    ];

    private static readonly string[] StructuralKeywords =
    [
        "wall", "fence", "rail", "balust", "hedge", "palis", "gate", "bridge", "cbridge", "wbridge",
        "city", "c-city", "capital", "ct", "palace", "fort", "castle", "courtyard", "sandcity", "land-city",
        "altar", "prison", "dungeon", "arena", "guild", "border", "barrier", "parapet",
        "floor", "tile", "pave", "brick", "slab",
    ];

    /// <summary>Enriches any kit preset whose wall or corner units lack measured pixel joints.</summary>
    public static Preset EnrichPreset(Preset preset, GameFiles? files)
    {
        if (files is null || preset.Kind != PresetKind.Kit)
            return preset;
        return preset with
        {
            AlongY = WithMeasuredJoints(preset.AlongY, files),
            AlongX = WithMeasuredJoints(preset.AlongX, files),
            CornerTop = WithMeasuredJoints(preset.CornerTop, files),
            CornerRight = WithMeasuredJoints(preset.CornerRight, files),
            CornerBottom = WithMeasuredJoints(preset.CornerBottom, files),
            CornerLeft = WithMeasuredJoints(preset.CornerLeft, files),
        };
    }

    /// <summary>Measures and attaches <see cref="WallJoints"/> to a unit from its primary sprite if not already present.</summary>
    public static PresetUnit? WithMeasuredJoints(PresetUnit? unit, GameFiles? files, int stridePx = 0)
    {
        if (unit is null || unit.IsEmpty || files is null)
            return unit;
        if (unit.Joints is { } existing && (stridePx <= 0 || existing.StridePx == stridePx))
            return unit;
        if (unit.Pieces[0].Thing is not CoverObject cover || cover.OnGround)
            return unit;
        var shape = AnalyzePicture(files, cover);
        return shape is null ? unit : unit with { Joints = shape.ToJoints(stridePx) };
    }

    /// <summary>Discovers all high-confidence wall, fence, railing, and floor autotile kits across the client.</summary>
    public static IReadOnlyList<DiscoveredKit> FindAll(
        GameClient? client,
        GameFiles files,
        Library? library,
        MapState? openMap = null,
        IProgress<double>? progress = null,
        CancellationToken stop = default)
    {
        var items = GatherPictures(library, openMap);
        if (items.Count == 0)
            return [];

        progress?.Report(0.05);
        var observations = MineMaps(client, openMap, progress, stop);
        FinalizeVerifiedStacks(observations);
        stop.ThrowIfCancellationRequested();

        var candidates = BuildCandidates(items, files, observations, onlyStructuralOrObserved: true, progress, stop);
        var results = candidates.Count > 0 ? AssembleAllKits(candidates, observations) : [];
        foreach (var (_, (prefab, uses, prefix)) in observations.MultiSlicePrefabs.OrderByDescending(kv => kv.Value.Uses))
        {
            int count = prefab.Prefab.Pieces.Length;
            int score = 45 + Math.Min(45, count * 3) + Math.Min(25, uses * 5);
            results.Add(new(prefab, $"prefab · {count} slices", score, prefix));
        }
        progress?.Report(1.0);
        return [.. results.OrderByDescending(r => r.Score).ThenBy(r => r.Kit.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Gathers a curated family of sibling variants around <paramref name="seed"/> (such as <c>flower39..45</c>, <c>tree05..12</c>,
    /// or <c>nin-rock13..64</c>) for the multi-prop Scatter brush, filtering out razor-cut multi-tile fragments, pure shadow overlays,
    /// floating roof/canopy slices, and mismatched scales or palettes.
    /// </summary>
    public static IReadOnlyList<LibraryItem> FindScatterFamily(
        LibraryItem seed,
        Library? library,
        MapState? openMap = null,
        GameFiles? files = null,
        int maxCount = 12)
    {
        if (seed.Example is not MapObject seedObj || seedObj is BackgroundObject)
            return [];

        var seedParts = SplitName(seed.Name);
        if (seedParts.Prefix.Length == 0)
            return [seed];

        string seedTable = GameText.PathKey(seed.Table);
        string seedId = ScatterItemKey(seed);
        var pool = new Dictionary<string, LibraryItem>(StringComparer.OrdinalIgnoreCase);

        if (library is not null)
            foreach (var item in library.Find("", seed.Kind))
                if (GameText.PathKey(item.Table) == seedTable)
                    pool.TryAdd(ScatterItemKey(item), item);

        if (openMap is not null)
            foreach (var placed in openMap.Lying.Concat(openMap.Objects))
                if (LibraryItem.Of(placed.Thing) is { } mapItem
                    && mapItem.Kind == seed.Kind
                    && GameText.PathKey(mapItem.Table) == seedTable)
                    pool.TryAdd(ScatterItemKey(mapItem), mapItem);

        bool? seedOnGround = (seedObj as CoverObject)?.OnGround;
        var matched = new List<(LibraryItem Item, NameParts Parts)>();
        foreach (var (id, item) in pool)
        {
            if (id.Equals(seedId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (item.Example is not MapObject obj || obj is BackgroundObject)
                continue;
            if (seedOnGround is { } lying && (obj as CoverObject)?.OnGround != lying)
                continue;

            var parts = SplitName(item.Name);
            if (!parts.Prefix.Equals(seedParts.Prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            // Skip upper multi-slice fragments (e.g. wall11b / tree01b) when the seed is not a slice itself
            if (seedParts.SliceLetter == '\0' && parts.SliceLetter is 'b' or 'c')
                continue;
            if (seedParts.SliceLetter != '\0' && parts.SliceLetter != seedParts.SliceLetter)
                continue;

            matched.Add((item, parts));
        }

        if (matched.Count == 0 || maxCount <= 1)
            return [seed];

        // Identify the contiguous/near-contiguous numbered run around seed (gap <= 3, e.g. flower39..45)
        var localCluster = new HashSet<int>();
        if (seedParts.HasNumber)
        {
            var nums = matched.Where(m => m.Parts.HasNumber).Select(m => m.Parts.Number).Append(seedParts.Number).Distinct().Order().ToArray();
            int idx = Array.BinarySearch(nums, seedParts.Number);
            if (idx >= 0)
            {
                localCluster.Add(seedParts.Number);
                for (int i = idx - 1; i >= 0 && nums[i + 1] - nums[i] <= 3; i--)
                    localCluster.Add(nums[i]);
                for (int i = idx + 1; i < nums.Length && nums[i] - nums[i - 1] <= 3; i++)
                    localCluster.Add(nums[i]);
            }
        }

        // Order nearest numbers first so sprite analysis bounds stay instant even on 200-entry tables
        var orderedCandidates = matched
            .OrderBy(m => seedParts.HasNumber && m.Parts.HasNumber ? (localCluster.Contains(m.Parts.Number) ? 0 : 1) : 0)
            .ThenBy(m => seedParts.HasNumber && m.Parts.HasNumber ? Math.Abs(m.Parts.Number - seedParts.Number) : 0)
            .ThenBy(m => m.Item.Name, StringComparer.OrdinalIgnoreCase)
            .Take(64)
            .ToList();

        Silhouette? seedShape = files is not null && seedObj is CoverObject sc ? AnalyzePicture(files, sc) : null;
        var scored = new List<(LibraryItem Item, NameParts Parts, double Score)>();

        foreach (var (item, parts) in orderedCandidates)
        {
            bool inCluster = seedParts.HasNumber && parts.HasNumber && localCluster.Contains(parts.Number);
            double score = inCluster ? 45.0 : 0.0;
            if (seedParts.HasNumber && parts.HasNumber)
                score -= Math.Min(36.0, Math.Abs(parts.Number - seedParts.Number) * 1.1);

            if (seedShape is not null && files is not null && item.Example is CoverObject cc)
            {
                if (AnalyzePicture(files, cc) is { } shape)
                {
                    if (!seedShape.IsCutBorderFragment && shape.IsCutBorderFragment)
                        continue;
                    if (!seedShape.IsHorizontallySliced && shape.IsHorizontallySliced)
                        continue;

                    float seedLum = seedShape.R + seedShape.G + seedShape.B;
                    float candLum = shape.R + shape.G + shape.B;
                    if (seedLum > 85f && candLum < 38f)
                        continue;

                    double wRatio = (double)Math.Max(seedShape.OpaqueWidth, shape.OpaqueWidth)
                        / Math.Max(1, Math.Min(seedShape.OpaqueWidth, shape.OpaqueWidth));
                    double hRatio = (double)Math.Max(seedShape.OpaqueHeight, shape.OpaqueHeight)
                        / Math.Max(1, Math.Min(seedShape.OpaqueHeight, shape.OpaqueHeight));
                    if (wRatio > 2.6 || hRatio > 2.6)
                        continue;

                    double dR = seedShape.R - shape.R, dG = seedShape.G - shape.G, dB = seedShape.B - shape.B;
                    double colorDist = Math.Sqrt(dR * dR + dG * dG + dB * dB);
                    double maxColorDist = inCluster ? 115.0 : 58.0;
                    if (colorDist > maxColorDist)
                        continue;

                    score -= colorDist * 0.35 + (wRatio - 1.0) * 10.0 + (hRatio - 1.0) * 10.0;
                }
            }
            else if (seedParts.HasNumber && parts.HasNumber && !inCluster && orderedCandidates.Count > maxCount)
            {
                // When pixel inspection isn't applicable (e.g. Scenes/Effects/Sounds) and a large family has distinct sub-series,
                // keep the local numbered series tight unless the whole family fits in maxCount.
                continue;
            }

            scored.Add((item, parts, score));
        }

        var chosen = scored
            .OrderByDescending(s => s.Score)
            .ThenBy(s => s.Parts.HasNumber ? s.Parts.Number : int.MaxValue)
            .ThenBy(s => s.Item.Name, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(0, maxCount - 1))
            .OrderBy(s => s.Parts.HasNumber ? s.Parts.Number : int.MaxValue)
            .ThenBy(s => s.Item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(s => s.Item);

        return [seed, .. chosen];

        static string ScatterItemKey(LibraryItem i) => $"{i.Kind}|{GameText.PathKey(i.Table)}|{GameText.PathKey(i.Name)}";
    }

    /// <summary>Builds the best autotile kit centered around a single chosen picture from the Library or PresetDialog.</summary>
    public static Preset BuildForItem(
        LibraryItem seed,
        GameClient? client,
        GameFiles files,
        Library? library,
        MapState? openMap = null)
    {
        if (seed.Example is not CoverObject seedCover)
            return new() { Name = seed.Title, Kind = PresetKind.Kit };

        string seedTable = GameText.PathKey(seedCover.Ani.Value);
        var seedParts = SplitName(seedCover.Key.Value);
        var allItems = GatherPictures(library, openMap);

        // Focus on items in the same .ani table with the same stripped prefix (e.g. ct001.tga .. ct106.tga -> prefix "ct")
        var familyItems = allItems
            .Where(c => GameText.PathKey(c.Cover.Ani.Value) == seedTable
                && (seedParts.Prefix.Length == 0 || SplitName(c.Cover.Key.Value).Prefix.Equals(seedParts.Prefix, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (familyItems.Count < 2)
            familyItems = [.. allItems.Where(c => GameText.PathKey(c.Cover.Ani.Value) == seedTable)];
        if (!familyItems.Any(c => ItemKey(c.Cover).Equals(ItemKey(seedCover), StringComparison.OrdinalIgnoreCase)))
            familyItems.Insert(0, (seedCover, seed.Uses));

        var observations = MineMapsForTable(client, openMap, seedTable);
        FinalizeVerifiedStacks(observations);
        var candidates = BuildCandidates(familyItems, files, observations, onlyStructuralOrObserved: false, null, CancellationToken.None);
        string wantedKey = ItemKey(seedCover);
        var seedCandidate = candidates.FirstOrDefault(c =>
            c.Unit.Pieces.Any(p => p.Thing is CoverObject co && ItemKey(co).Equals(wantedKey, StringComparison.OrdinalIgnoreCase)))
            ?? MakeFallbackCandidate(seedCover, seed.Uses, files, observations);

        return AssembleKitAroundSeed(seedCandidate, candidates, observations);
    }

    private static List<(CoverObject Cover, int Uses)> GatherPictures(Library? library, MapState? openMap)
    {
        var map = new Dictionary<string, (CoverObject Cover, int Uses)>(StringComparer.OrdinalIgnoreCase);
        if (library is not null)
            foreach (var item in library.Find("", LibraryKind.Picture))
                if (item.Example is CoverObject cover && !string.IsNullOrWhiteSpace(cover.Key.Value))
                    map[ItemKey(cover)] = (cover, item.Uses);
        if (openMap is not null)
        {
            foreach (var thing in openMap.Own.Where(o => o.Kind == OwnKind.Object))
                if (thing.OnMap() is CoverObject ownCover)
                    map.TryAdd(ItemKey(ownCover), (ownCover, 1));
            foreach (var placed in openMap.Lying.Concat(openMap.Objects))
                if (placed.Thing is CoverObject c && !string.IsNullOrWhiteSpace(c.Key.Value))
                    map.TryAdd(ItemKey(c), (c, 1));
        }
        return [.. map.Values];
    }

    private static MapObservations MineMaps(
        GameClient? client,
        MapState? openMap,
        IProgress<double>? progress,
        CancellationToken stop)
    {
        var obs = new MapObservations();
        if (openMap is not null)
            MineSingleMap(openMap.Places, openMap.Objects, obs);
        if (client is null)
            return obs;

        string[] mapFiles = [.. client.MapFiles];
        int done = 0;
        object sync = new();
        Parallel.For(0, mapFiles.Length,
            new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = stop },
            i =>
            {
                DMapFile? dmap = null;
                try
                {
                    dmap = client.ReadMap(mapFiles[i]);
                }
                catch (Exception e) when (FileProblems.Is(e))
                {
                }
                if (dmap is not null)
                {
                    var local = new MapObservations();
                    MineRawObjects(new MapGeometry(dmap.Width, dmap.Height), dmap.Objects, local);
                    lock (sync)
                        MergeObservations(obs, local);
                }
                int now = Interlocked.Increment(ref done);
                if (mapFiles.Length > 0)
                    progress?.Report(0.05 + 0.45 * now / mapFiles.Length);
            });
        return obs;
    }

    private static MapObservations MineMapsForTable(GameClient? client, MapState? openMap, string tableKey)
    {
        var obs = new MapObservations();
        if (openMap is not null)
            MineSingleMap(openMap.Places, openMap.Objects, obs, tableKey);
        if (client is null)
            return obs;

        string[] mapFiles = [.. client.MapFiles];
        object sync = new();
        Parallel.For(0, mapFiles.Length,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) },
            i =>
            {
                DMapFile? dmap = null;
                try
                {
                    dmap = client.ReadMap(mapFiles[i]);
                }
                catch (Exception e) when (FileProblems.Is(e))
                {
                }
                if (dmap is null)
                    return;
                if (!dmap.Objects.OfType<CoverObject>().Any(c => GameText.PathKey(c.Ani.Value) == tableKey))
                    return;
                var local = new MapObservations();
                MineRawObjects(new MapGeometry(dmap.Width, dmap.Height), dmap.Objects, local, tableKey);
                lock (sync)
                    MergeObservations(obs, local);
            });
        return obs;
    }

    private static void MineSingleMap(MapGeometry places, ImmutableArray<Placed> placed, MapObservations obs, string? filterTable = null) =>
        MineCovers(places, [.. placed.Select(p => p.Thing).OfType<CoverObject>().Where(c => !c.OnGround)], obs, filterTable);

    private static void MineRawObjects(MapGeometry places, ImmutableArray<MapObject> objects, MapObservations obs, string? filterTable = null) =>
        MineCovers(places, [.. objects.OfType<CoverObject>().Where(c => !c.OnGround)], obs, filterTable);

    private static void MineCovers(MapGeometry places, CoverObject[] covers, MapObservations obs, string? filterTable)
    {
        if (covers.Length < 2)
            return;

        var byCell = new Dictionary<(int X, int Y), List<CoverObject>>();
        foreach (var c in covers)
        {
            if (filterTable is not null && GameText.PathKey(c.Ani.Value) != filterTable)
                continue;
            string ik = ItemKey(c);
            obs.TotalPlacements[ik] = obs.TotalPlacements.GetValueOrDefault(ik) + 1;
            if (!byCell.TryGetValue((c.X, c.Y), out var list))
                byCell[(c.X, c.Y)] = list = new(2);
            list.Add(c);
        }

        var cellPrimary = new Dictionary<(int X, int Y), (string Key, CoverObject Primary, int WorldLeft, int WorldTop)>(byCell.Count);
        foreach (var (cell, stack) in byCell)
        {
            var ordered = stack
                .OrderBy(c => SplitName(c.Key.Value).SliceLetter is 'b' or 'c' ? 1 : 0)
                .ThenByDescending(c => Math.Max(c.BaseWidth, c.BaseHeight))
                .ThenBy(c => c.OffsetY)
                .ToList();
            var primary = ordered[0];
            string key = ItemKey(primary);
            var mid = places.CellMiddle(cell.X, cell.Y);
            cellPrimary[cell] = (key, primary, mid.X - primary.OffsetX, mid.Y - primary.OffsetY);

            // Vote on stacked multi-slice units (require consistent co-occurrence before accepting in FinalizeVerifiedStacks!)
            if (ordered.Count is >= 2 and <= 4)
            {
                string p0 = SplitName(primary.Key.Value).Prefix;
                string t0 = GameText.PathKey(primary.Ani.Value);
                var sameFamily = ordered
                    .Where(c => GameText.PathKey(c.Ani.Value) == t0
                        && SplitName(c.Key.Value).Prefix.Equals(p0, StringComparison.OrdinalIgnoreCase))
                    .DistinctBy(ItemKey)
                    .ToList();
                if (sameFamily.Count >= 2)
                {
                    string sig = string.Join("+", sameFamily.Select(ItemKey));
                    if (!obs.StackCandidates.TryGetValue(key, out var map))
                        obs.StackCandidates[key] = map = new(StringComparer.OrdinalIgnoreCase);
                    if (map.TryGetValue(sig, out var prev))
                        map[sig] = (prev.Unit, prev.Count + 1);
                    else
                        map[sig] = (new([.. sameFamily.Select(c => new PresetPiece(c with { X = 0, Y = 0 }, 0, 0))], []), 1);
                }
            }
        }

        // Group cells by primary piece key to detect repeating isometric runs along '\' (+X) and '/' (+Y) in both cells & world pixels!
        var byPiece = new Dictionary<string, List<(int X, int Y, int Left, int Top)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (cell, info) in cellPrimary)
        {
            if (!byPiece.TryGetValue(info.Key, out var cells))
                byPiece[info.Key] = cells = [];
            cells.Add((cell.X, cell.Y, info.WorldLeft, info.WorldTop));
        }

        var xRunCells = new Dictionary<(int X, int Y), (string Key, int Step)>();
        var yRunCells = new Dictionary<(int X, int Y), (string Key, int Step)>();

        foreach (var (key, pts) in byPiece)
        {
            if (pts.Count < 2 || pts.Count > 600)
                continue;

            for (int i = 0; i < pts.Count; i++)
            {
                var a = pts[i];

                // Nearest neighbor along '\' (+X, |dY| <= 1)
                (int X, int Y, int Left, int Top) bestX = default;
                int bestDx = int.MaxValue;
                for (int j = 0; j < pts.Count; j++)
                {
                    var b = pts[j];
                    int dx = b.X - a.X, dy = Math.Abs(b.Y - a.Y);
                    if (dx is >= 1 and <= 10 && dy <= 1 && dx < bestDx)
                    {
                        bestDx = dx;
                        bestX = b;
                    }
                }
                if (bestDx <= 10)
                {
                    int dxPx = bestX.Left - a.Left, dyPx = bestX.Top - a.Top;
                    if (dxPx is >= 24 and <= 360 && dyPx is >= 10 and <= 185 && Math.Abs((double)dxPx / dyPx - 2.0) < 0.42)
                    {
                        AddStep(obs.StepsX, key, bestDx);
                        AddStep(obs.StridesPxX, key, dxPx);
                        xRunCells[(a.X, a.Y)] = (key, bestDx);
                        xRunCells[(bestX.X, bestX.Y)] = (key, bestDx);
                    }
                }

                // Nearest neighbor along '/' (+Y, |dX| <= 1)
                (int X, int Y, int Left, int Top) bestY = default;
                int bestDy = int.MaxValue;
                for (int j = 0; j < pts.Count; j++)
                {
                    var b = pts[j];
                    int dy = b.Y - a.Y, dx = Math.Abs(b.X - a.X);
                    if (dy is >= 1 and <= 10 && dx <= 1 && dy < bestDy)
                    {
                        bestDy = dy;
                        bestY = b;
                    }
                }
                if (bestDy <= 10)
                {
                    int dxPx = bestY.Left - a.Left, dyPx = bestY.Top - a.Top;
                    if (dxPx is <= -24 and >= -360 && dyPx is >= 10 and <= 185 && Math.Abs((double)(-dxPx) / dyPx - 2.0) < 0.42)
                    {
                        AddStep(obs.StepsY, key, bestDy);
                        AddStep(obs.StridesPxY, key, -dxPx);
                        yRunCells[(a.X, a.Y)] = (key, bestDy);
                        yRunCells[(bestY.X, bestY.Y)] = (key, bestDy);
                    }
                }
            }
        }

        MineMultiSlicePrefabs(covers, filterTable, obs);

        if (xRunCells.Count == 0 || yRunCells.Count == 0)
            return;

        foreach (var (xCell, xInfo) in xRunCells)
        {
            int reach = Math.Max(xInfo.Step, 3) + 3;
            string xTable = TableFromItemKey(xInfo.Key);
            for (int dy = -reach; dy <= reach; dy++)
                for (int dx = -reach; dx <= reach; dx++)
                {
                    if (!yRunCells.TryGetValue((xCell.X + dx, xCell.Y + dy), out var yInfo))
                        continue;
                    if (yInfo.Key.Equals(xInfo.Key, StringComparison.OrdinalIgnoreCase) || TableFromItemKey(yInfo.Key) != xTable)
                        continue;
                    var pairKey = (yInfo.Key, xInfo.Key);
                    obs.WallPairs[pairKey] = obs.WallPairs.GetValueOrDefault(pairKey) + 1;

                    (int X, int Y) junction = (xCell.X + dx, xCell.Y);
                    PieceRole cornerRole = (xCell.X > junction.X, xCell.Y + dy > junction.Y) switch
                    {
                        (true, true) => PieceRole.CornerTop,
                        (false, true) => PieceRole.CornerRight,
                        (false, false) => PieceRole.CornerBottom,
                        (true, false) => PieceRole.CornerLeft,
                    };

                    for (int py = -2; py <= 2; py++)
                        for (int px = -2; px <= 2; px++)
                            if (cellPrimary.TryGetValue((junction.X + px, junction.Y + py), out var cornerInfo)
                                && !cornerInfo.Key.Equals(xInfo.Key, StringComparison.OrdinalIgnoreCase)
                                && !cornerInfo.Key.Equals(yInfo.Key, StringComparison.OrdinalIgnoreCase)
                                && TableFromItemKey(cornerInfo.Key) == xTable)
                            {
                                VoteCorner(obs, yInfo.Key, cornerRole, cornerInfo.Key);
                                VoteCorner(obs, xInfo.Key, cornerRole, cornerInfo.Key);
                            }
                }
        }
    }

    /// <summary>Accepts a stacked multi-piece unit only when it co-occurs consistently (>= 3 times and >= 45% of base placements).</summary>
    private static void FinalizeVerifiedStacks(MapObservations obs)
    {
        foreach (var (key, candidates) in obs.StackCandidates)
        {
            int total = Math.Max(1, obs.TotalPlacements.GetValueOrDefault(key));
            var best = candidates.Values.OrderByDescending(v => v.Count).FirstOrDefault();
            if (best.Unit is not null && best.Count >= 3 && best.Count >= total * 0.45)
                obs.StackedUnits[key] = best.Unit;
        }
    }

    private static void AddStep(Dictionary<string, List<int>> dict, string key, int step)
    {
        if (!dict.TryGetValue(key, out var list))
            dict[key] = list = [];
        if (list.Count < 250)
            list.Add(step);
    }

    private static void VoteCorner(MapObservations obs, string wallKey, PieceRole role, string cornerKey)
    {
        if (!obs.Corners.TryGetValue((wallKey, role), out var counts))
            obs.Corners[(wallKey, role)] = counts = new(StringComparer.OrdinalIgnoreCase);
        counts[cornerKey] = counts.GetValueOrDefault(cornerKey) + 1;
    }

    private static void MergeObservations(MapObservations into, MapObservations from)
    {
        foreach (var (k, v) in from.StepsX)
            foreach (int s in v) AddStep(into.StepsX, k, s);
        foreach (var (k, v) in from.StepsY)
            foreach (int s in v) AddStep(into.StepsY, k, s);
        foreach (var (k, v) in from.StridesPxX)
            foreach (int s in v) AddStep(into.StridesPxX, k, s);
        foreach (var (k, v) in from.StridesPxY)
            foreach (int s in v) AddStep(into.StridesPxY, k, s);
        foreach (var (k, c) in from.TotalPlacements)
            into.TotalPlacements[k] = into.TotalPlacements.GetValueOrDefault(k) + c;
        foreach (var (k, map) in from.StackCandidates)
        {
            if (!into.StackCandidates.TryGetValue(k, out var target))
                into.StackCandidates[k] = target = new(StringComparer.OrdinalIgnoreCase);
            foreach (var (sig, val) in map)
                target[sig] = target.TryGetValue(sig, out var prev) ? (prev.Unit, prev.Count + val.Count) : val;
        }
        foreach (var (k, c) in from.WallPairs)
            into.WallPairs[k] = into.WallPairs.GetValueOrDefault(k) + c;
        foreach (var (k, map) in from.Corners)
            foreach (var (ck, count) in map)
            {
                if (!into.Corners.TryGetValue(k, out var target))
                    into.Corners[k] = target = new(StringComparer.OrdinalIgnoreCase);
                target[ck] = target.GetValueOrDefault(ck) + count;
            }
        foreach (var (sig, entry) in from.MultiSlicePrefabs)
            if (into.MultiSlicePrefabs.TryGetValue(sig, out var existing))
                into.MultiSlicePrefabs[sig] = (existing.Prefab, existing.Uses + entry.Uses, existing.Prefix);
            else if (into.MultiSlicePrefabs.Count < 150)
                into.MultiSlicePrefabs[sig] = entry;
    }

    private static void MineMultiSlicePrefabs(CoverObject[] covers, string? filterTable, MapObservations obs)
    {
        foreach (var family in covers.GroupBy(c => (Table: GameText.PathKey(c.Ani.Value), Prefix: SplitName(c.Key.Value).Prefix.ToLowerInvariant())))
        {
            if (filterTable is not null && family.Key.Table != filterTable)
                continue;
            if (family.Key.Prefix.Length < 2)
                continue;
            var arr = family.ToArray();
            if (arr.Length < 3 || arr.Length > 400)
                continue;

            var visited = new bool[arr.Length];
            var q = new Queue<int>();
            for (int i = 0; i < arr.Length; i++)
            {
                if (visited[i])
                    continue;
                visited[i] = true;
                q.Enqueue(i);
                var cluster = new List<CoverObject> { arr[i] };
                while (q.Count > 0)
                {
                    int cur = q.Dequeue();
                    var a = arr[cur];
                    for (int j = 0; j < arr.Length; j++)
                    {
                        if (visited[j])
                            continue;
                        var b = arr[j];
                        if (Math.Abs(a.X - b.X) <= 3 && Math.Abs(a.Y - b.Y) <= 3)
                        {
                            visited[j] = true;
                            q.Enqueue(j);
                            cluster.Add(b);
                        }
                    }
                }

                if (cluster.Count is < 3 or > 32)
                    continue;
                int minX = cluster.Min(c => c.X), maxX = cluster.Max(c => c.X);
                int minY = cluster.Min(c => c.Y), maxY = cluster.Max(c => c.Y);
                if (maxX - minX > 20 || maxY - minY > 20)
                    continue;

                var distinctKeys = cluster.Select(c => GameText.PathKey(c.Key.Value)).Distinct(StringComparer.Ordinal).Order().ToArray();
                if (distinctKeys.Length < 3 || distinctKeys.Length < cluster.Count * 0.65)
                    continue;

                string sig = $"{family.Key.Table}:{string.Join(",", distinctKeys)}";
                if (obs.MultiSlicePrefabs.TryGetValue(sig, out var known))
                {
                    obs.MultiSlicePrefabs[sig] = (known.Prefab, known.Uses + 1, known.Prefix);
                    continue;
                }

                int anchorX = maxX, anchorY = maxY;
                var pieces = cluster
                    .Select(c => new PresetPiece(c with { X = 0, Y = 0 }, c.X - anchorX, c.Y - anchorY))
                    .ToImmutableArray();
                string rawPrefix = SplitName(cluster[0].Key.Value).Prefix;
                int firstNum = cluster.Select(c => SplitName(c.Key.Value)).Where(p => p.HasNumber).Select(p => p.Number).DefaultIfEmpty(0).Min();
                string title = firstNum > 0 ? $"{rawPrefix} ({firstNum:00} prefab)" : $"{rawPrefix} prefab";
                var preset = new Preset
                {
                    Name = title,
                    Kind = PresetKind.Prefab,
                    Prefab = new(pieces, []),
                    Blocks = true,
                };
                obs.MultiSlicePrefabs[sig] = (preset, 1, rawPrefix);
            }
        }
    }

    private static List<CandidateUnit> BuildCandidates(
        List<(CoverObject Cover, int Uses)> items,
        GameFiles files,
        MapObservations obs,
        bool onlyStructuralOrObserved,
        IProgress<double>? progress,
        CancellationToken stop)
    {
        var byExactStem = items
            .GroupBy(i =>
            {
                var p = SplitName(i.Cover.Key.Value);
                return (Table: GameText.PathKey(i.Cover.Ani.Value), Prefix: p.Prefix.ToLowerInvariant(), p.HasNumber, p.Number);
            })
            .ToDictionary(g => g.Key, g => g.ToList());

        var absorbedRoofKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var autoStacks = new Dictionary<string, PresetUnit>(StringComparer.OrdinalIgnoreCase);

        foreach (var (_, group) in byExactStem)
        {
            if (group.Count < 2)
                continue;
            var partA = group.FirstOrDefault(x => SplitName(x.Cover.Key.Value).SliceLetter == 'a');
            var partB = group.FirstOrDefault(x => SplitName(x.Cover.Key.Value).SliceLetter == 'b');
            if (partA.Cover is null || partB.Cover is null)
                continue;
            string keyA = ItemKey(partA.Cover), keyB = ItemKey(partB.Cover);
            absorbedRoofKeys.Add(keyB);
            if (obs.StackedUnits.TryGetValue(keyA, out var mapStack))
                autoStacks[keyA] = mapStack;
            else
            {
                var baseCover = partA.Cover with { X = 0, Y = 0 };
                var roofCover = partB.Cover with
                {
                    X = 0,
                    Y = 0,
                    OffsetY = partB.Uses > 0 ? partB.Cover.OffsetY : partA.Cover.OffsetY + Math.Max(24, partB.Cover.OffsetY / 2),
                };
                autoStacks[keyA] = new([new(baseCover, 0, 0), new(roofCover, 0, 0)], []);
            }
        }

        var toAnalyze = items.Where(i =>
        {
            string key = ItemKey(i.Cover);
            if (absorbedRoofKeys.Contains(key))
                return false;
            if (onlyStructuralOrObserved && IsNatureProp(i.Cover.Key.Value))
                return false;
            if (!onlyStructuralOrObserved)
                return true;
            if (obs.StepsX.ContainsKey(key) || obs.StepsY.ContainsKey(key))
                return true;
            if (obs.Corners.Values.Any(d => d.ContainsKey(key)))
                return true;
            return HasStructuralName(i.Cover.Ani.Value, i.Cover.Key.Value)
                || (i.Cover.BaseWidth > 1 && i.Cover.BaseHeight == 1)
                || (i.Cover.BaseHeight > 1 && i.Cover.BaseWidth == 1);
        }).ToArray();

        var results = new ConcurrentBag<CandidateUnit>();
        int done = 0;
        Parallel.For(0, toAnalyze.Length,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2), CancellationToken = stop },
            i =>
            {
                var (cover, uses) = toAnalyze[i];
                results.Add(MakeFallbackCandidate(cover, uses, files, obs, autoStacks));
                int now = Interlocked.Increment(ref done);
                if (toAnalyze.Length > 0)
                    progress?.Report(0.50 + 0.42 * now / toAnalyze.Length);
            });

        return [.. results.OrderBy(c => c.TableKey, StringComparer.Ordinal).ThenBy(c => c.Prefix, StringComparer.Ordinal).ThenBy(c => c.Number)];
    }

    private static CandidateUnit MakeFallbackCandidate(
        CoverObject cover,
        int uses,
        GameFiles files,
        MapObservations obs,
        Dictionary<string, PresetUnit>? autoStacks = null)
    {
        string key = ItemKey(cover);
        string tableKey = GameText.PathKey(cover.Ani.Value);
        var nameParts = SplitName(cover.Key.Value);
        var shape = AnalyzePicture(files, cover);

        PieceRole role = PieceRole.Unknown;
        double confidence = 0.0;
        int step = 1;
        int stridePx = shape?.OpaqueWidth ?? 32;

        int xRuns = obs.StepsX.TryGetValue(key, out var sxList) ? sxList.Count : 0;
        int yRuns = obs.StepsY.TryGetValue(key, out var syList) ? syList.Count : 0;
        bool hasVerifiedStack = obs.StackedUnits.ContainsKey(key) || (autoStacks?.ContainsKey(key) == true);

        // If a single un-stacked sprite was chopped horizontally across a 128x128 tile boundary (sawtooth slice), it belongs in a
        // multi-slice Prefab, never a 1-piece repeating wall slot!
        if (shape is { IsHorizontallySliced: true } && !hasVerifiedStack && nameParts.NameHint == PieceRole.Unknown)
        {
            role = PieceRole.Unknown;
            confidence = 0.0;
        }
        else if (xRuns >= 2 && xRuns > yRuns * 2 && (shape is null || shape.Role == PieceRole.AlongX))
        {
            role = PieceRole.AlongX;
            int minedPx = obs.StridesPxX.TryGetValue(key, out var pxList) ? Median(pxList) : 0;
            if (minedPx >= 24 && (shape is null || minedPx <= shape.OpaqueWidth * 1.12))
            {
                stridePx = minedPx;
                step = Math.Max(1, (int)Math.Round(stridePx / 32.0));
            }
            else
            {
                stridePx = shape?.OpaqueWidth ?? Median(sxList!) * 32;
                step = Math.Max(1, (int)Math.Round(stridePx / 32.0));
            }
            confidence = 0.98;
        }
        else if (yRuns >= 2 && yRuns > xRuns * 2 && (shape is null || shape.Role == PieceRole.AlongY))
        {
            role = PieceRole.AlongY;
            int minedPx = obs.StridesPxY.TryGetValue(key, out var pyList) ? Median(pyList) : 0;
            if (minedPx >= 24 && (shape is null || minedPx <= shape.OpaqueWidth * 1.12))
            {
                stridePx = minedPx;
                step = Math.Max(1, (int)Math.Round(stridePx / 32.0));
            }
            else
            {
                stridePx = shape?.OpaqueWidth ?? Median(syList!) * 32;
                step = Math.Max(1, (int)Math.Round(stridePx / 32.0));
            }
            confidence = 0.98;
        }
        else if (nameParts.NameHint != PieceRole.Unknown)
        {
            role = nameParts.NameHint;
            step = role switch
            {
                PieceRole.AlongX => cover.BaseWidth > 1 ? cover.BaseWidth : shape?.EstimatedStep ?? 1,
                PieceRole.AlongY => cover.BaseHeight > 1 ? cover.BaseHeight : shape?.EstimatedStep ?? 1,
                _ => 1,
            };
            stridePx = shape?.OpaqueWidth ?? step * 32;
            confidence = 0.90;
        }
        else if (!cover.OnGround && cover.BaseWidth > 1 && cover.BaseHeight == 1)
        {
            // Verify silhouette slope agrees if sprite is available (some multi-slice fragments have arbitrary BaseWidth)
            if (shape is null || shape.Role is PieceRole.AlongX or PieceRole.Unknown)
            {
                role = PieceRole.AlongX;
                stridePx = shape?.OpaqueWidth ?? cover.BaseWidth * 32;
                step = Math.Max(1, (int)Math.Round(stridePx / 32.0));
                confidence = shape?.Role == PieceRole.AlongX ? 0.90 : 0.78;
            }
            else
            {
                role = shape.Role;
                step = shape.EstimatedStep;
                confidence = shape.Confidence;
            }
        }
        else if (!cover.OnGround && cover.BaseHeight > 1 && cover.BaseWidth == 1)
        {
            if (shape is null || shape.Role is PieceRole.AlongY or PieceRole.Unknown)
            {
                role = PieceRole.AlongY;
                stridePx = shape?.OpaqueWidth ?? cover.BaseHeight * 32;
                step = Math.Max(1, (int)Math.Round(stridePx / 32.0));
                confidence = shape?.Role == PieceRole.AlongY ? 0.90 : 0.78;
            }
            else
            {
                role = shape.Role;
                step = shape.EstimatedStep;
                confidence = shape.Confidence;
            }
        }
        else if (cover.OnGround)
        {
            role = PieceRole.Floor;
            step = Math.Max(1, shape?.EstimatedStep ?? cover.BaseWidth);
            confidence = 0.85;
        }
        else if (shape is not null && shape.Role != PieceRole.Unknown)
        {
            role = shape.Role;
            step = shape.EstimatedStep;
            stridePx = shape.OpaqueWidth;
            confidence = shape.Confidence;
        }

        var adjusted = NormalizeUnusedAnchor(cover, uses, shape, role, step);
        PresetUnit baseUnit = obs.StackedUnits.TryGetValue(key, out var mapUnit) ? mapUnit
            : autoStacks is not null && autoStacks.TryGetValue(key, out var pairUnit) ? pairUnit
            : PresetUnit.OfSingle(adjusted);

        if (shape is not null && !adjusted.OnGround)
            baseUnit = baseUnit with { Joints = shape.ToJoints(stridePx) };

        return new(key, tableKey, nameParts.Prefix, nameParts.Number, nameParts.HasNumber, nameParts, adjusted, baseUnit, shape, role,
            confidence, Math.Clamp(step, 1, 16), Math.Max(16, stridePx), uses);
    }

    private static CoverObject NormalizeUnusedAnchor(CoverObject cover, int uses, Silhouette? shape, PieceRole role, int step)
    {
        if (uses > 0 || shape is null)
            return cover with { X = 0, Y = 0 };
        if (role == PieceRole.AlongX && step > 1)
        {
            int offX = Math.Clamp(shape.Right - 32, 16, shape.FullWidth);
            int offY = Math.Clamp(shape.Bottom - 16, 16, shape.FullHeight);
            return cover with { X = 0, Y = 0, BaseWidth = step, BaseHeight = 1, OffsetX = offX, OffsetY = offY };
        }
        if (role == PieceRole.AlongY && step > 1)
        {
            int offX = Math.Clamp(shape.Left + 32, 16, shape.FullWidth);
            int offY = Math.Clamp(shape.Bottom - 16, 16, shape.FullHeight);
            return cover with { X = 0, Y = 0, BaseWidth = 1, BaseHeight = step, OffsetX = offX, OffsetY = offY };
        }
        return cover with
        {
            X = 0,
            Y = 0,
            OffsetX = (shape.Left + shape.Right) / 2,
            OffsetY = Math.Max(16, shape.Bottom - 16),
        };
    }

    private static Silhouette? AnalyzePicture(GameFiles files, CoverObject cover)
    {
        try
        {
            if (files.Frames(cover.Ani.Value, cover.Key.Value) is not [var first, ..])
                return null;
            var fullSize = files.SizeOf(first);
            // Read at full 1:1 resolution up to 512px so ground-contact joints (BotAtLeft/BotAtRight) are exact to the single pixel!
            int level = fullSize is { Width: > 512 } or { Height: > 512 } ? 1 : 0;
            var pic = Images.Read(files, first, level);
            int scale = 1 << level;
            int w = pic.Width, h = pic.Height;
            byte[] px = pic.Pixels;

            int minX = w, minY = h, maxX = -1, maxY = -1;
            int leftBorderHits = 0, rightBorderHits = 0, topBorderHits = 0, botBorderHits = 0;
            long sumR = 0, sumG = 0, sumB = 0, sumW = 0;

            for (int y = 0; y < h; y++)
            {
                int row = y * w * 4;
                for (int x = 0; x < w; x++)
                {
                    int a = px[row + x * 4 + 3];
                    if (a <= 32)
                        continue;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                    if (x == 0) leftBorderHits++;
                    if (x == w - 1) rightBorderHits++;
                    if (y == 0) topBorderHits++;
                    if (y == h - 1) botBorderHits++;
                    sumB += px[row + x * 4] * a;
                    sumG += px[row + x * 4 + 1] * a;
                    sumR += px[row + x * 4 + 2] * a;
                    sumW += a;
                }
            }

            if (maxX < minX || sumW == 0)
                return null;

            float meanR = (float)sumR / sumW, meanG = (float)sumG / sumW, meanB = (float)sumB / sumW;
            int opW = (maxX - minX + 1) * scale;
            int opH = (maxY - minY + 1) * scale;
            int fullW = fullSize?.Width ?? w * scale;
            int fullH = fullSize?.Height ?? h * scale;

            // Measure exact ground-contact bottom Y at left & right ends (probing 3px inward to ignore 1px anti-alias fringe)
            int botAtLeft = minY, botAtRight = minY;
            for (int y = minY; y <= maxY; y++)
            {
                int row = y * w * 4;
                for (int dx = 0; dx <= 2 && minX + dx <= maxX; dx++)
                    if (px[row + (minX + dx) * 4 + 3] > 32)
                        botAtLeft = y;
                for (int dx = 0; dx <= 2 && maxX - dx >= minX; dx++)
                    if (px[row + (maxX - dx) * 4 + 3] > 32)
                        botAtRight = y;
            }

            int cols = maxX - minX + 1;
            int minYFlatRun = 0, maxYFlatRun = 0;
            for (int cx = minX; cx <= maxX; cx++)
            {
                if (px[(minY * w + cx) * 4 + 3] > 32 || (minY + 1 < h && px[((minY + 1) * w + cx) * 4 + 3] > 32))
                    minYFlatRun++;
                if (px[(maxY * w + cx) * 4 + 3] > 32 || (maxY - 1 >= 0 && px[((maxY - 1) * w + cx) * 4 + 3] > 32))
                    maxYFlatRun++;
            }

            bool isCutBorder = (leftBorderHits * scale >= 10) || (rightBorderHits * scale >= 10)
                || (topBorderHits * scale >= 10) || (botBorderHits * scale >= 10);
            // Detects both edge-flush horizontal slices AND padded power-of-2 horizontal cuts (e.g. 128x80 slice inside 128x128 TGA)!
            bool isHorizSliced = (topBorderHits * scale >= 24) || (botBorderHits * scale >= 28)
                || (minYFlatRun * scale >= 26 && minYFlatRun >= cols * 0.30)
                || (maxYFlatRun * scale >= 28 && maxYFlatRun >= cols * 0.32);
            if (cols < 4)
            {
                PieceRole narrowRole = !isCutBorder && opH >= opW && opW <= 48 ? PieceRole.Post : PieceRole.Unknown;
                return new(fullW, fullH, minX * scale, minY * scale, (maxX + 1) * scale, (maxY + 1) * scale,
                    botAtLeft * scale, botAtRight * scale, isCutBorder, isHorizSliced,
                    meanR, meanG, meanB, narrowRole, narrowRole == PieceRole.Post ? 0.68 : 0.0, 1);
            }

            var topProfile = new double[cols];
            var botProfile = new double[cols];
            var valid = new bool[cols];
            for (int cx = minX; cx <= maxX; cx++)
            {
                int t = h, b = -1;
                for (int y = minY; y <= maxY; y++)
                    if (px[(y * w + cx) * 4 + 3] > 32)
                    {
                        if (y < t) t = y;
                        b = y;
                    }
                int idx = cx - minX;
                if (b >= t)
                {
                    valid[idx] = true;
                    topProfile[idx] = t;
                    botProfile[idx] = b;
                }
            }

            var (role, conf) = ClassifyProfile(topProfile, botProfile, valid, opW, opH, isCutBorder);
            int estStep = role is PieceRole.AlongX or PieceRole.AlongY
                ? Math.Clamp((int)Math.Round(opW / 32.0), 1, 12)
                : role == PieceRole.Floor
                    ? Math.Clamp((int)Math.Round(opW / 64.0), 1, 8)
                    : 1;

            return new(fullW, fullH, minX * scale, minY * scale, (maxX + 1) * scale, (maxY + 1) * scale,
                botAtLeft * scale, botAtRight * scale, isCutBorder, isHorizSliced,
                meanR, meanG, meanB, role, conf, estStep);
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            return null;
        }
    }

    private static (PieceRole Role, double Confidence) ClassifyProfile(
        double[] top,
        double[] bot,
        bool[] valid,
        int opW,
        int opH,
        bool isCutBorder)
    {
        int n = top.Length;
        var (botSlope, botR2) = FitLine(bot, valid, 0, n - 1);
        var (topSlope, topR2) = FitLine(top, valid, 0, n - 1);

        int midL = Math.Max(1, (int)(n * 0.45));
        int midR = Math.Min(n - 2, (int)(n * 0.55));
        var (botSlopeL, botR2L) = FitLine(bot, valid, 0, midL);
        var (botSlopeR, botR2R) = FitLine(bot, valid, midR, n - 1);
        var (topSlopeL, topR2L) = FitLine(top, valid, 0, midL);
        var (topSlopeR, topR2R) = FitLine(top, valid, midR, n - 1);

        double leftThick = AvgThickness(top, bot, valid, 0, Math.Max(0, n / 4));
        double midThick = AvgThickness(top, bot, valid, n / 3, Math.Min(n - 1, 2 * n / 3));
        double rightThick = AvgThickness(top, bot, valid, Math.Min(n - 1, 3 * n / 4), n - 1);

        // 1. Standalone vertical pillar / post — NEVER a razor-cut texture slice fragment (like ct023 / ct053)!
        if (!isCutBorder && opW <= 44 && opH >= opW * 1.15)
            return (PieceRole.Post, 0.75);

        // 2. Crisp '/' wall/fence (AlongY: bottom edge rises left -> right at ~ -0.5)
        if (opW >= 28 && botSlope is <= -0.24 and >= -0.85 && botR2 >= 0.76
            && botSlopeL < -0.14 && botSlopeR < -0.14 && topSlope <= -0.08)
            return (PieceRole.AlongY, 0.70 + 0.25 * Math.Min(1.0, (botR2 + Math.Max(0, topR2)) * 0.5));

        // 3. Crisp '\' wall/fence (AlongX: bottom edge descends left -> right at ~ +0.5)
        if (opW >= 28 && botSlope is >= 0.24 and <= 0.85 && botR2 >= 0.76
            && botSlopeL > 0.14 && botSlopeR > 0.14 && topSlope >= 0.08)
            return (PieceRole.AlongX, 0.70 + 0.25 * Math.Min(1.0, (botR2 + Math.Max(0, topR2)) * 0.5));

        // 4. Flat ~2:1 isometric floor diamond
        double aspect = (double)opW / Math.Max(1, opH);
        if (opW >= 54 && aspect is >= 1.65 and <= 2.45 && midThick > 0
            && leftThick < midThick * 0.55 && rightThick < midThick * 0.55
            && botSlopeL > 0.20 && botSlopeR < -0.20 && topSlopeL < -0.20 && topSlopeR > 0.20)
            return (PieceRole.Floor, 0.76);

        // 5. '∨' Bottom corner: BOTH bottom arms AND top arms form clean symmetric V slopes (rejecting asymmetric stair/ruin blocks like ct061!)
        double botDropL = bot[midL] - bot[0], botDropR = bot[midR] - bot[n - 1];
        bool symBottom = botDropL >= 5 && botDropR >= 5 && Math.Max(botDropL, botDropR) <= Math.Min(botDropL, botDropR) * 1.65;
        if (opW >= 36 && symBottom && botSlopeL >= 0.22 && botSlopeR <= -0.22 && botR2L >= 0.72 && botR2R >= 0.72
            && topSlopeL >= 0.14 && topSlopeR <= -0.14)
            return (PieceRole.CornerBottom, 0.80);

        // 6. '∧' Top corner: BOTH top arms AND bottom arms form clean symmetric ∧ slopes
        double topRiseL = top[0] - top[midL], topRiseR = top[n - 1] - top[midR];
        bool symTop = topRiseL >= 5 && topRiseR >= 5 && Math.Max(topRiseL, topRiseR) <= Math.Min(topRiseL, topRiseR) * 1.65;
        if (opW >= 36 && symTop && topSlopeL <= -0.20 && topSlopeR >= 0.20 && topR2L >= 0.72 && topR2R >= 0.72
            && botSlopeL <= -0.10 && botSlopeR >= 0.10)
            return (PieceRole.CornerTop, 0.80);

        // 7. '<' Left corner
        if (!isCutBorder && opW >= 32 && leftThick > rightThick * 1.25 && topSlope < -0.14 && botSlope > 0.14
            && topR2 >= 0.65 && botR2 >= 0.65)
            return (PieceRole.CornerLeft, 0.76);

        // 8. '>' Right corner
        if (!isCutBorder && opW >= 32 && rightThick > leftThick * 1.25 && topSlope > 0.14 && botSlope < -0.14
            && topR2 >= 0.65 && botR2 >= 0.65)
            return (PieceRole.CornerRight, 0.76);

        return (PieceRole.Unknown, 0.0);
    }

    private static (double Slope, double R2) FitLine(double[] y, bool[] valid, int from, int to)
    {
        int count = 0;
        double sx = 0, sy = 0, sxx = 0, sxy = 0, syy = 0;
        for (int i = Math.Max(0, from); i <= Math.Min(y.Length - 1, to); i++)
        {
            if (!valid[i])
                continue;
            count++;
            sx += i;
            sy += y[i];
            sxx += (double)i * i;
            sxy += i * y[i];
            syy += y[i] * y[i];
        }
        if (count < 2)
            return (0, 0);
        double denom = count * sxx - sx * sx;
        if (Math.Abs(denom) < 1e-9)
            return (0, 0);
        double slope = (count * sxy - sx * sy) / denom;
        double varY = count * syy - sy * sy;
        if (varY <= 1e-6)
            return (slope, 0);
        double num = count * sxy - sx * sy;
        double r2 = (num * num) / (denom * varY);
        return (slope, Math.Clamp(r2, 0.0, 1.0));
    }

    private static double AvgThickness(double[] top, double[] bot, bool[] valid, int from, int to)
    {
        double sum = 0;
        int count = 0;
        for (int i = Math.Max(0, from); i <= Math.Min(top.Length - 1, to); i++)
            if (valid[i])
            {
                sum += bot[i] - top[i] + 1;
                count++;
            }
        return count == 0 ? 0 : sum / count;
    }

    private static List<DiscoveredKit> AssembleAllKits(List<CandidateUnit> candidates, MapObservations obs)
    {
        var kits = new List<DiscoveredKit>();
        var usedWalls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var family in candidates.GroupBy(c => (c.TableKey, Prefix: c.Prefix.ToLowerInvariant())))
        {
            var members = family.ToList();
            var wallsY = members.Where(m => m.Role == PieceRole.AlongY && m.Confidence >= 0.72).ToList();
            var wallsX = members.Where(m => m.Role == PieceRole.AlongX && m.Confidence >= 0.72).ToList();

            var pairs = new List<(CandidateUnit? Y, CandidateUnit? X, double PairScore)>();
            var pairedX = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var wy in wallsY.OrderByDescending(w => obs.StepsY.TryGetValue(w.Key, out var l) ? l.Count : 0).ThenBy(w => w.Number))
            {
                CandidateUnit? bestX = null;
                double bestScore = double.NegativeInfinity;
                foreach (var wx in wallsX)
                {
                    if (pairedX.Contains(wx.Key))
                        continue;
                    double score = CompatibilityScore(wy, wx, obs);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestX = wx;
                    }
                }
                if (bestX is not null && bestScore > -38.0)
                {
                    pairedX.Add(bestX.Key);
                    pairs.Add((wy, bestX, bestScore));
                }
                else if (HasStructuralName(wy.Primary.Ani.Value, wy.Primary.Key.Value))
                {
                    pairs.Add((wy, null, 0));
                }
            }

            foreach (var wx in wallsX.Where(x => !pairedX.Contains(x.Key)))
                if (HasStructuralName(wx.Primary.Ani.Value, wx.Primary.Key.Value))
                    pairs.Add((null, wx, 0));

            foreach (var (wy, wx, _) in pairs)
            {
                var anchor = wy ?? wx!;
                if (!usedWalls.Add(anchor.Key))
                    continue;
                if (wx is not null)
                    usedWalls.Add(wx.Key);

                bool hasBoth = wy is not null && wx is not null;
                bool mapProven = (wy is not null && obs.StepsY.ContainsKey(wy.Key)) || (wx is not null && obs.StepsX.ContainsKey(wx.Key));
                bool namedStructural = HasStructuralName(anchor.Primary.Ani.Value, anchor.Primary.Key.Value);
                if (!hasBoth && !(mapProven && namedStructural))
                    continue;
                if (!mapProven && !namedStructural && (!hasBoth || wy!.Step != wx!.Step || wy.Confidence < 0.84 || wx.Confidence < 0.84))
                    continue;

                var kit = BuildKitFromPair(wy, wx, members, obs, multiInFamily: pairs.Count > 1);
                int score = ScoreKit(kit, mapProven, namedStructural);
                kits.Add(new(kit, DescribeKit(kit), score, anchor.Prefix));
            }

            if (pairs.Count == 0)
            {
                var floors = members.Where(m => m.Role == PieceRole.Floor && HasFloorName(m.Primary.Key.Value)).Take(2).ToList();
                if (floors.Count > 0)
                {
                    string name = PrettifyName(floors[0].Prefix, floors[0].Primary.Key.Value, false, floors[0].Number);
                    var floorKit = new Preset
                    {
                        Name = name,
                        Kind = PresetKind.Kit,
                        Floors = [.. floors.Select(f => ForceOnGround(f.Unit))],
                        FloorStepX = Math.Max(1, floors[0].Step),
                        FloorStepY = Math.Max(1, floors[0].Step),
                        Blocks = false,
                    };
                    kits.Add(new(floorKit, DescribeKit(floorKit), 35 + floors.Count * 10, floors[0].Prefix));
                }
            }
        }

            return [.. kits
            .DistinctBy(k => $"{k.Kit.AlongY?.Pieces.FirstOrDefault()?.Thing}|{k.Kit.AlongX?.Pieces.FirstOrDefault()?.Thing}")
            .OrderByDescending(k => k.Score)
            .ThenBy(k => k.Kit.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private static Preset AssembleKitAroundSeed(CandidateUnit seed, List<CandidateUnit> siblings, MapObservations obs)
    {
        CandidateUnit? wy = seed.Role == PieceRole.AlongY ? seed : null;
        CandidateUnit? wx = seed.Role == PieceRole.AlongX ? seed : null;

        if (wy is null)
            wy = siblings.Where(s => s.Role == PieceRole.AlongY && s.Key != seed.Key)
                .Select(s => (Candidate: s, Score: CompatibilityScore(s, seed, obs)))
                .Where(x => x.Score > -38.0)
                .OrderByDescending(x => x.Score)
                .Select(x => x.Candidate)
                .FirstOrDefault();

        if (wx is null)
            wx = siblings.Where(s => s.Role == PieceRole.AlongX && s.Key != seed.Key)
                .Select(s => (Candidate: s, Score: CompatibilityScore(wy ?? seed, s, obs)))
                .Where(x => x.Score > -38.0)
                .OrderByDescending(x => x.Score)
                .Select(x => x.Candidate)
                .FirstOrDefault();

        if (wy is null && wx is null && seed.Role is PieceRole.Unknown)
            wy = seed with { Role = PieceRole.AlongY };

        bool multi = siblings.Count(s => s.Role is PieceRole.AlongX or PieceRole.AlongY) > 2;
        var kit = BuildKitFromPair(wy, wx, siblings, obs, multiInFamily: multi);
        kit = seed.Role switch
        {
            PieceRole.CornerTop when kit.CornerTop is null => kit with { CornerTop = seed.Unit },
            PieceRole.CornerRight when kit.CornerRight is null => kit with { CornerRight = seed.Unit },
            PieceRole.CornerBottom when kit.CornerBottom is null => kit with { CornerBottom = seed.Unit },
            PieceRole.CornerLeft when kit.CornerLeft is null => kit with { CornerLeft = seed.Unit },
            PieceRole.Post when kit.Post is null => kit with { Post = seed.Unit },
            PieceRole.Floor when kit.Floors.IsEmpty => kit with { Floors = [ForceOnGround(seed.Unit)], Blocks = false },
            _ => kit,
        };
        return kit;
    }

    private static Preset BuildKitFromPair(
        CandidateUnit? wy,
        CandidateUnit? wx,
        List<CandidateUnit> siblings,
        MapObservations obs,
        bool multiInFamily)
    {
        var anchor = wy ?? wx!;
        int stepY = wy?.Step ?? wx?.Step ?? 1;
        int stepX = wx?.Step ?? wy?.Step ?? 1;

        var usedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (wy is not null) usedKeys.Add(wy.Key);
        if (wx is not null) usedKeys.Add(wx.Key);

        int MinNumberDistance(CandidateUnit candidate)
        {
            int dist = int.MaxValue;
            if (candidate.HasNumber)
            {
                if (wy is { HasNumber: true }) dist = Math.Min(dist, Math.Abs(candidate.Number - wy.Number));
                if (wx is { HasNumber: true }) dist = Math.Min(dist, Math.Abs(candidate.Number - wx.Number));
            }
            return dist == int.MaxValue ? 0 : dist;
        }

        PresetUnit? PickCorner(PieceRole wanted)
        {
            // 1. Map-observed corner junction votes, verified by silhouette shape + visual compatibility (rejecting nearby ruins/gates/bushes!)
            var voteTotals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var wall in (ReadOnlySpan<CandidateUnit?>)[wy, wx])
                if (wall is not null && obs.Corners.TryGetValue((wall.Key, wanted), out var votes))
                    foreach (var (ck, count) in votes)
                        voteTotals[ck] = voteTotals.GetValueOrDefault(ck) + count;

            foreach (var (ck, _) in voteTotals.OrderByDescending(kv => kv.Value))
                if (!usedKeys.Contains(ck)
                    && siblings.FirstOrDefault(s => s.Key.Equals(ck, StringComparison.OrdinalIgnoreCase)) is { } match
                    && (match.Role == wanted || match.NameInfo.NameHint == wanted)
                    && BestWallCloseness(wy, wx, match) > -16.0)
                {
                    usedKeys.Add(match.Key);
                    return match.Unit;
                }

            // 2. Strict silhouette/name match: close number proximity & close color/height (since pixel-stitched walls already form clean
            // corners on their own, never gamble on a distant or mismatched piece!)
            int maxNumGap = wanted == PieceRole.Post ? 4 : 8;
            var best = siblings
                .Where(s => !usedKeys.Contains(s.Key)
                    && s.Role == wanted
                    && (s.NameInfo.NameHint == wanted || (MinNumberDistance(s) <= maxNumGap && s.Confidence >= 0.74)))
                .Select(s => (Candidate: s, Score: BestWallCloseness(wy, wx, s)))
                .Where(x => x.Score > -18.0)
                .OrderByDescending(x => x.Score)
                .FirstOrDefault();
            if (best.Candidate is null)
                return null;
            usedKeys.Add(best.Candidate.Key);
            return best.Candidate.Unit;
        }

        var cTop = PickCorner(PieceRole.CornerTop);
        var cRight = PickCorner(PieceRole.CornerRight);
        var cBottom = PickCorner(PieceRole.CornerBottom);
        var cLeft = PickCorner(PieceRole.CornerLeft);
        var post = PickCorner(PieceRole.Post);

        string name = PrettifyName(anchor.Prefix, anchor.Primary.Key.Value, multiInFamily, anchor.Number);
        return new Preset
        {
            Name = name,
            Kind = PresetKind.Kit,
            AlongY = wy?.Unit,
            StepY = Math.Clamp(stepY, 1, 16),
            AlongX = wx?.Unit,
            StepX = Math.Clamp(stepX, 1, 16),
            CornerTop = cTop,
            CornerRight = cRight,
            CornerBottom = cBottom,
            CornerLeft = cLeft,
            Post = post,
            Blocks = true,
        };
    }

    private static double BestWallCloseness(CandidateUnit? wy, CandidateUnit? wx, CandidateUnit other)
    {
        double sY = wy is not null ? SiblingCloseness(wy, other) : double.NegativeInfinity;
        double sX = wx is not null ? SiblingCloseness(wx, other) : double.NegativeInfinity;
        return Math.Max(sY, sX);
    }

    private static double CompatibilityScore(CandidateUnit a, CandidateUnit b, MapObservations obs)
    {
        double score = SiblingCloseness(a, b);
        int pairVotes = obs.WallPairs.GetValueOrDefault((a.Key, b.Key)) + obs.WallPairs.GetValueOrDefault((b.Key, a.Key));
        if (pairVotes > 0)
            score += 220.0 + Math.Min(100, pairVotes * 10);

        int pxDiff = Math.Abs(a.StridePx - b.StridePx);
        if (pxDiff <= 4)
            score += 32.0; // e.g. ct057 (68px) + ct055 (69px), or ct011 (206px) + ct105 (207px)!
        else if (a.Step == b.Step)
            score += 16.0;
        else
            score -= Math.Abs(a.Step - b.Step) * 10.0;

        if (a.Unit.Pieces.Length == b.Unit.Pieces.Length && a.Unit.Pieces.Length > 1)
            score += 22.0;
        return score;
    }

    private static double SiblingCloseness(CandidateUnit anchor, CandidateUnit other)
    {
        double score = 0.0;
        if (anchor.HasNumber && other.HasNumber)
        {
            int diff = Math.Abs(anchor.Number - other.Number);
            if (anchor.Number / 10 == other.Number / 10)
                score += 16.0;
            score -= Math.Min(42.0, diff * 1.5);
        }
        if (anchor.Shape is { } sa && other.Shape is { } sb)
        {
            double colorDist = Math.Sqrt(Sq(sa.R - sb.R) + Sq(sa.G - sb.G) + Sq(sa.B - sb.B));
            score -= colorDist * 0.50;
            double heightRatio = (double)Math.Min(sa.OpaqueHeight, sb.OpaqueHeight) / Math.Max(1, Math.Max(sa.OpaqueHeight, sb.OpaqueHeight));
            score += heightRatio * 20.0;
        }
        return score;

        static double Sq(double x) => x * x;
    }

    private static int ScoreKit(Preset kit, bool mapProven, bool namedStructural)
    {
        int score = 0;
        if (kit.AlongY is not null) score += 30;
        if (kit.AlongX is not null) score += 30;
        if (kit.AlongY is not null && kit.AlongX is not null) score += 30;
        int corners = (kit.CornerTop is not null ? 1 : 0) + (kit.CornerRight is not null ? 1 : 0)
            + (kit.CornerBottom is not null ? 1 : 0) + (kit.CornerLeft is not null ? 1 : 0);
        score += corners * 12;
        if (kit.Post is not null) score += 6;
        if ((kit.AlongY?.Pieces.Length ?? 0) > 1 || (kit.AlongX?.Pieces.Length ?? 0) > 1) score += 15;
        if (mapProven) score += 35;
        if (namedStructural) score += 20;
        return score;
    }

    public static string DescribeKit(Preset kit)
    {
        var parts = new List<string>(4);
        bool roofed = (kit.AlongY?.Pieces.Length ?? 0) > 1 || (kit.AlongX?.Pieces.Length ?? 0) > 1;
        if (roofed)
            parts.Add("roofed");
        if (kit.AlongY is not null && kit.AlongX is not null)
            parts.Add($"/ + \\ ({kit.StepY}×{kit.StepX})");
        else if (kit.AlongY is not null)
            parts.Add($"/ wall (step {kit.StepY})");
        else if (kit.AlongX is not null)
            parts.Add($"\\ wall (step {kit.StepX})");
        int corners = (kit.CornerTop is not null ? 1 : 0) + (kit.CornerRight is not null ? 1 : 0)
            + (kit.CornerBottom is not null ? 1 : 0) + (kit.CornerLeft is not null ? 1 : 0);
        if (corners > 0)
            parts.Add($"{corners} corner{(corners == 1 ? "" : "s")}");
        if (kit.Post is not null)
            parts.Add("post");
        if (!kit.Floors.IsEmpty)
            parts.Add($"{kit.Floors.Length} floor{(kit.Floors.Length == 1 ? "" : "s")}");
        return parts.Count == 0 ? "Empty kit" : string.Join(" · ", parts);
    }

    private static PresetUnit ForceOnGround(PresetUnit unit) => new(
        [.. unit.Pieces.Select(p => p.Thing is CoverObject c ? p with { Thing = c with { OnGround = true } } : p)],
        unit.BlockedCells);

    private static bool IsNatureProp(string key)
    {
        string clean = Path.GetFileNameWithoutExtension(key);
        foreach (string word in NatureBlacklist)
            if (clean.Contains(word, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static bool HasStructuralName(string table, string key)
    {
        string combined = $"{Path.GetFileNameWithoutExtension(table)} {Path.GetFileNameWithoutExtension(key)}";
        foreach (string kw in StructuralKeywords)
            if (combined.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static bool HasFloorName(string key) =>
        key.Contains("floor", StringComparison.OrdinalIgnoreCase)
        || key.Contains("tile", StringComparison.OrdinalIgnoreCase)
        || key.Contains("pave", StringComparison.OrdinalIgnoreCase)
        || key.Contains("slab", StringComparison.OrdinalIgnoreCase);

    private static NameParts SplitName(string raw)
    {
        string s = raw.Trim();
        if (s.Length == 0)
            return new("", 0, false, '\0', PieceRole.Unknown);

        // Strip image file extension (.tga / .dds / .bmp / .png / .webp) BEFORE extracting slice letters and numbers!
        if (Path.GetExtension(s).ToLowerInvariant() is ".tga" or ".dds" or ".bmp" or ".png" or ".webp")
            s = Path.GetFileNameWithoutExtension(s);

        PieceRole hint = PieceRole.Unknown;
        string lower = s.ToLowerInvariant();
        if (EndsWithToken(lower, "post", "pillar", "cap"))
            hint = PieceRole.Post;
        else if (EndsWithToken(lower, "floor", "tile", "pave", "ground"))
            hint = PieceRole.Floor;
        else if (EndsWithToken(lower, "cornertop", "corner_top", "corner-top", "top", "north", "cn"))
            hint = PieceRole.CornerTop;
        else if (EndsWithToken(lower, "cornerbottom", "corner_bottom", "corner-bottom", "bottom", "south", "cs"))
            hint = PieceRole.CornerBottom;
        else if (EndsWithToken(lower, "cornerleft", "corner_left", "corner-left", "left", "west", "cw"))
            hint = PieceRole.CornerLeft;
        else if (EndsWithToken(lower, "cornerright", "corner_right", "corner-right", "right", "east", "ce"))
            hint = PieceRole.CornerRight;
        else if (EndsWithToken(lower, "alongy", "wall_y", "fence_y", "slash", "ns", "sw", "ne"))
            hint = PieceRole.AlongY;
        else if (EndsWithToken(lower, "alongx", "wall_x", "fence_x", "backslash", "ew", "se", "nw"))
            hint = PieceRole.AlongX;

        string work = StripTrailingDirectionalToken(s);
        if (work.EndsWith(')') && work.LastIndexOf('(') is > 0 and int openParen
            && openParen + 1 < work.Length - 1
            && work.AsSpan(openParen + 1, work.Length - openParen - 2).ToArray().All(char.IsAsciiDigit))
        {
            work = string.Concat(work.AsSpan(0, openParen).TrimEnd(" _-"), work.AsSpan(openParen + 1, work.Length - openParen - 2));
        }

        char slice = '\0';
        if (work.Length >= 3 && work[^1] is 'a' or 'b' or 'c' or 'A' or 'B' or 'C' && char.IsAsciiDigit(work[^2]))
        {
            slice = char.ToLowerInvariant(work[^1]);
            work = work[..^1];
        }

        int numEnd = work.Length;
        int numStart = numEnd;
        while (numStart > 0 && char.IsAsciiDigit(work[numStart - 1]))
            numStart--;

        bool hasNum = numStart < numEnd && numEnd - numStart <= 6;
        int number = hasNum && int.TryParse(work.AsSpan(numStart, numEnd - numStart), NumberStyles.None, CultureInfo.InvariantCulture, out int n)
            ? n : 0;
        string prefix = (hasNum ? work[..numStart] : work).TrimEnd('_', '-', ' ', '.');
        if (prefix.Length == 0)
            prefix = work;

        return new(prefix, number, hasNum, slice, hint);
    }

    private static bool EndsWithToken(string lower, params ReadOnlySpan<string> tokens)
    {
        foreach (string tok in tokens)
        {
            if (!lower.EndsWith(tok, StringComparison.Ordinal))
                continue;
            int before = lower.Length - tok.Length - 1;
            if (before < 0 || lower[before] is '_' or '-' or ' ' or '.')
                return true;
        }
        return false;
    }

    private static string StripTrailingDirectionalToken(string text)
    {
        int sep = text.LastIndexOfAny(['_', '-', ' ']);
        if (sep <= 0)
            return text;
        string tail = text[(sep + 1)..].ToLowerInvariant();
        return tail is "post" or "pillar" or "cap" or "floor" or "tile" or "pave" or "ground"
            or "top" or "bottom" or "left" or "right" or "north" or "south" or "east" or "west"
            or "cn" or "cs" or "cw" or "ce" or "ns" or "ew" or "sw" or "ne" or "se" or "nw"
            or "alongx" or "alongy" or "slash" or "backslash" or "x" or "y"
            ? text[..sep].TrimEnd('_', '-', ' ')
            : text;
    }

    private static string PrettifyName(string prefix, string fallbackKey, bool includeNumber, int number)
    {
        string raw = string.IsNullOrWhiteSpace(prefix) ? Path.GetFileNameWithoutExtension(fallbackKey) : prefix;
        string clean = raw.Replace('_', ' ').Trim();
        return includeNumber && number > 0 ? $"{clean} {number:00}" : clean;
    }

    private static int Median(List<int> values)
    {
        var sorted = values.Order().ToArray();
        return sorted[sorted.Length / 2];
    }

    private static string ItemKey(CoverObject c) => $"{GameText.PathKey(c.Ani.Value)}|{GameText.PathKey(c.Key.Value)}";

    private static string TableFromItemKey(string itemKey)
    {
        int bar = itemKey.IndexOf('|');
        return bar >= 0 ? itemKey[..bar] : "";
    }
}
