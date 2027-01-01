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
/// Discovers pixel-seamless autotile wall, fence, railing, and floor kits from a Conquer client using naming families,
/// real-map pixel stride mining, and sprite silhouette joint analysis.
/// </summary>
public static class AutoKitFinder
{
    private enum PieceRole { Unknown, AlongY, AlongX, CornerTop, CornerRight, CornerBottom, CornerLeft, Post, Floor }
    private sealed record NameParts(string Prefix, int Number, bool HasNumber, char SliceLetter, PieceRole NameHint);
    private sealed record RunPoint(int X, int Y, int Left, int Top);
    private sealed record CellInfo(string Key, CoverObject Primary, int WorldLeft, int WorldTop);
    private readonly record struct PixelBounds(int MinX, int MinY, int MaxX, int MaxY, int LH, int RH, int TH, int BH, float R, float G, float B);
    private readonly record struct LineFit(double Slope, double R2);
    private readonly record struct ProfileData(double[] Top, double[] Bot, bool[] Valid, int BotL, int BotR, int TopRun, int BotRun);
    private sealed record CandidateUnit(string Key, string TableKey, NameParts NameInfo, CoverObject Primary, PresetUnit Unit,
        Silhouette? Shape, PieceRole Role, double Confidence, int Step, int StridePx, int Uses);

    private sealed record Silhouette(int FullWidth, int FullHeight, int Left, int Top, int Right, int Bottom,
        int BotAtLeft, int BotAtRight, bool IsCutBorderFragment, bool IsHorizontallySliced,
        float R, float G, float B, PieceRole Role, double Confidence, int EstimatedStep)
    {
        public int OpaqueWidth => Math.Max(1, Right - Left);
        public int OpaqueHeight => Math.Max(1, Bottom - Top);
        public WallJoints ToJoints(int stridePx = 0) =>
            new(Left, BotAtLeft, Math.Max(Left + 1, Right - 1), BotAtRight, stridePx > 0 ? stridePx : OpaqueWidth);
    }

    private sealed class MapObservations
    {
        // Axis 0 = Y ('/'), Axis 1 = X ('\')
        public readonly Dictionary<string, List<int>>[] Steps = [new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase)];
        public readonly Dictionary<string, List<int>>[] StridesPx = [new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase)];
        public readonly Dictionary<string, int> TotalPlacements = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, Dictionary<string, (PresetUnit Unit, int Count)>> StackCandidates = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, PresetUnit> StackedUnits = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<(string KeyY, string KeyX), int> WallPairs = [];
        public readonly Dictionary<(string WallKey, PieceRole CornerRole), Dictionary<string, int>> Corners = [];
        public readonly Dictionary<string, (Preset Prefab, int Uses, string Prefix)> MultiSlicePrefabs = new(StringComparer.OrdinalIgnoreCase);
    }

    private static readonly string[] NatureBlacklist =
        ["tree", "flower", "grass", "bush", "plant", "bulrush", "weed", "lotus", "leaf", "vine",
         "rock", "stone", "sand0", "sand1", "sand2", "cloud", "bird", "mushroom", "coral", "kelp"];

    private static readonly string[] StructuralKeywords =
        ["wall", "fence", "rail", "balust", "hedge", "palis", "gate", "bridge", "cbridge", "wbridge",
         "city", "c-city", "capital", "ct", "palace", "fort", "castle", "courtyard", "sandcity", "land-city",
         "altar", "prison", "dungeon", "arena", "guild", "border", "barrier", "parapet", "floor", "tile", "pave", "brick", "slab"];

    private static readonly (PieceRole Role, string[] Tokens)[] RoleTokens =
    [
        (PieceRole.Post, ["post", "pillar", "cap"]),
        (PieceRole.Floor, ["floor", "tile", "pave", "ground"]),
        (PieceRole.CornerTop, ["cornertop", "corner_top", "corner-top", "top", "north", "cn"]),
        (PieceRole.CornerBottom, ["cornerbottom", "corner_bottom", "corner-bottom", "bottom", "south", "cs"]),
        (PieceRole.CornerLeft, ["cornerleft", "corner_left", "corner-left", "left", "west", "cw"]),
        (PieceRole.CornerRight, ["cornerright", "corner_right", "corner-right", "right", "east", "ce"]),
        (PieceRole.AlongY, ["alongy", "wall_y", "fence_y", "slash", "ns", "sw", "ne"]),
        (PieceRole.AlongX, ["alongx", "wall_x", "fence_x", "backslash", "ew", "se", "nw"]),
    ];

    private static readonly HashSet<string> StripTokens = new(StringComparer.Ordinal)
    {
        "post", "pillar", "cap", "floor", "tile", "pave", "ground", "top", "bottom", "left", "right",
        "north", "south", "east", "west", "cn", "cs", "cw", "ce", "ns", "ew", "sw", "ne", "se", "nw",
        "alongx", "alongy", "slash", "backslash", "x", "y",
    };

    /// <summary>Enriches any kit preset whose wall or corner units lack measured pixel joints.</summary>
    public static Preset EnrichPreset(Preset preset, GameFiles? files) =>
        files is null || preset.Kind != PresetKind.Kit ? preset : preset with
        {
            AlongY = WithMeasuredJoints(preset.AlongY, files), AlongX = WithMeasuredJoints(preset.AlongX, files),
            CornerTop = WithMeasuredJoints(preset.CornerTop, files), CornerRight = WithMeasuredJoints(preset.CornerRight, files),
            CornerBottom = WithMeasuredJoints(preset.CornerBottom, files), CornerLeft = WithMeasuredJoints(preset.CornerLeft, files),
        };

    /// <summary>Measures and attaches <see cref="WallJoints"/> to a unit from its primary sprite if not already present.</summary>
    public static PresetUnit? WithMeasuredJoints(PresetUnit? unit, GameFiles? files, int stridePx = 0)
    {
        if (unit is null || unit.IsEmpty || files is null) return unit;
        if (unit.Joints is { } existing && (stridePx <= 0 || existing.StridePx == stridePx)) return unit;
        if (unit.Pieces[0].Thing is not CoverObject cover || cover.OnGround) return unit;
        return AnalyzePicture(files, cover) is { } shape ? unit with { Joints = shape.ToJoints(stridePx) } : unit;
    }

    /// <summary>Discovers all high-confidence wall, fence, railing, and floor autotile kits across the client.</summary>
    public static IReadOnlyList<DiscoveredKit> FindAll(GameClient? client, GameFiles files, Library? library,
        MapState? openMap = null, IProgress<double>? progress = null, CancellationToken stop = default)
    {
        var items = GatherPictures(library, openMap);
        if (items.Count == 0) return [];
        progress?.Report(0.05);
        var obs = MineMaps(client, openMap, null, progress, stop);
        FinalizeVerifiedStacks(obs);
        stop.ThrowIfCancellationRequested();

        var candidates = BuildCandidates(items, files, obs, onlyStructuralOrObserved: true, progress, stop);
        var results = candidates.Count > 0 ? AssembleAllKits(candidates, obs) : [];
        foreach (var (_, (prefab, uses, prefix)) in obs.MultiSlicePrefabs.OrderByDescending(kv => kv.Value.Uses))
            results.Add(new(prefab, $"prefab · {prefab.Prefab.Pieces.Length} slices",
                45 + Math.Min(45, prefab.Prefab.Pieces.Length * 3) + Math.Min(25, uses * 5), prefix));
        progress?.Report(1.0);
        return [.. results.OrderByDescending(r => r.Score).ThenBy(r => r.Kit.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Gathers sibling variants around <paramref name="seed"/> for the multi-prop Scatter brush.</summary>
    public static IReadOnlyList<LibraryItem> FindScatterFamily(LibraryItem seed, Library? library,
        MapState? openMap = null, GameFiles? files = null, int maxCount = 12)
    {
        if (seed.Example is not MapObject seedObj || seedObj is BackgroundObject) return [];
        var seedParts = SplitName(seed.Name);
        if (seedParts.Prefix.Length == 0) return [seed];

        var matched = GatherScatterCandidates(seed, seedObj, seedParts, library, openMap);
        if (matched.Count == 0 || maxCount <= 1) return [seed];

        var cluster = BuildLocalCluster(seedParts, matched);
        var ordered = OrderScatterCandidates(seedParts, matched, cluster);
        var seedShape = files is not null && seedObj is CoverObject sc ? AnalyzePicture(files, sc) : null;
        var scored = ScoreScatterCandidates(seedParts, seedShape, cluster, ordered, files, maxCount);
        return [seed, .. PickTopScatter(scored, maxCount)];
    }

    private static List<(LibraryItem Item, NameParts Parts)> OrderScatterCandidates(
        NameParts seedParts, List<(LibraryItem Item, NameParts Parts)> matched, HashSet<int> cluster) =>
        [.. matched
            .OrderBy(m => seedParts.HasNumber && m.Parts.HasNumber && !cluster.Contains(m.Parts.Number) ? 1 : 0)
            .ThenBy(m => seedParts.HasNumber && m.Parts.HasNumber ? Math.Abs(m.Parts.Number - seedParts.Number) : 0)
            .ThenBy(m => m.Item.Name, StringComparer.OrdinalIgnoreCase)
            .Take(64)];

    private static IEnumerable<LibraryItem> PickTopScatter(
        List<(LibraryItem Item, NameParts Parts, double Score)> scored, int maxCount) =>
        scored.OrderByDescending(s => s.Score)
            .ThenBy(s => NumOrder(s.Parts)).ThenBy(s => s.Item.Name, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(0, maxCount - 1))
            .OrderBy(s => NumOrder(s.Parts)).ThenBy(s => s.Item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(s => s.Item);

    private static int NumOrder(NameParts p) => p.HasNumber ? p.Number : int.MaxValue;

    private static List<(LibraryItem Item, NameParts Parts)> GatherScatterCandidates(
        LibraryItem seed, MapObject seedObj, NameParts seedParts, Library? library, MapState? openMap)
    {
        string seedTable = GameText.PathKey(seed.Table), seedId = ScatterKey(seed);
        var pool = new Dictionary<string, LibraryItem>(StringComparer.OrdinalIgnoreCase);
        if (library is not null)
            foreach (var item in library.Find("", seed.Kind).Where(i => GameText.PathKey(i.Table) == seedTable))
                pool.TryAdd(ScatterKey(item), item);
        if (openMap is not null)
            foreach (var item in openMap.Lying.Concat(openMap.Objects).Select(p => LibraryItem.Of(p.Thing))
                .OfType<LibraryItem>().Where(mi => mi.Kind == seed.Kind && GameText.PathKey(mi.Table) == seedTable))
                pool.TryAdd(ScatterKey(item), item);

        bool? seedOnGround = (seedObj as CoverObject)?.OnGround;
        return [.. pool.Where(kv => MatchesScatterItem(kv.Key, kv.Value, seedId, seedParts, seedOnGround))
            .Select(kv => (kv.Value, SplitName(kv.Value.Name)))];

        static string ScatterKey(LibraryItem i) => $"{i.Kind}|{GameText.PathKey(i.Table)}|{GameText.PathKey(i.Name)}";
    }

    private static bool MatchesScatterItem(string id, LibraryItem item, string seedId, NameParts seedParts, bool? seedOnGround)
    {
        if (id.Equals(seedId, StringComparison.OrdinalIgnoreCase) || item.Example is not MapObject obj || obj is BackgroundObject)
            return false;
        if (seedOnGround is { } lying && (obj is not CoverObject co || co.OnGround != lying))
            return false;
        var parts = SplitName(item.Name);
        if (!parts.Prefix.Equals(seedParts.Prefix, StringComparison.OrdinalIgnoreCase))
            return false;
        return seedParts.SliceLetter == '\0' ? parts.SliceLetter is not ('b' or 'c') : parts.SliceLetter == seedParts.SliceLetter;
    }

    private static HashSet<int> BuildLocalCluster(NameParts seedParts, List<(LibraryItem Item, NameParts Parts)> matched)
    {
        var cluster = new HashSet<int>();
        if (!seedParts.HasNumber) return cluster;
        int[] nums = [.. matched.Where(m => m.Parts.HasNumber).Select(m => m.Parts.Number).Append(seedParts.Number).Distinct().Order()];
        int idx = Array.BinarySearch(nums, seedParts.Number);
        if (idx < 0) return cluster;
        cluster.Add(seedParts.Number);
        for (int i = idx - 1; i >= 0 && nums[i + 1] - nums[i] <= 3; i--) cluster.Add(nums[i]);
        for (int i = idx + 1; i < nums.Length && nums[i] - nums[i - 1] <= 3; i++) cluster.Add(nums[i]);
        return cluster;
    }

    private static List<(LibraryItem Item, NameParts Parts, double Score)> ScoreScatterCandidates(
        NameParts seedParts, Silhouette? seedShape, HashSet<int> cluster,
        List<(LibraryItem Item, NameParts Parts)> ordered, GameFiles? files, int maxCount)
    {
        var scored = new List<(LibraryItem Item, NameParts Parts, double Score)>();
        foreach (var (item, parts) in ordered)
        {
            bool hasNums = seedParts.HasNumber && parts.HasNumber;
            bool inCluster = hasNums && cluster.Contains(parts.Number);
            double score = (inCluster ? 45.0 : 0.0) - (hasNums ? Math.Min(36.0, Math.Abs(parts.Number - seedParts.Number) * 1.1) : 0.0);
            if (!CheckScatterShape(seedShape, files, item, inCluster, ordered.Count > maxCount, hasNums, out double penalty))
                continue;
            scored.Add((item, parts, score - penalty));
        }
        return scored;
    }

    private static bool CheckScatterShape(Silhouette? seed, GameFiles? files, LibraryItem item,
        bool inCluster, bool exceedsMax, bool hasNums, out double penalty)
    {
        penalty = 0;
        if (seed is null || files is null || item.Example is not CoverObject cc)
            return !hasNums || inCluster || !exceedsMax;
        if (AnalyzePicture(files, cc) is not { } cand)
            return true;
        return CompareScatterSilhouettes(seed, cand, inCluster, out penalty);
    }

    private static bool CompareScatterSilhouettes(Silhouette seed, Silhouette cand, bool inCluster, out double penalty)
    {
        penalty = 0;
        if ((!seed.IsCutBorderFragment && cand.IsCutBorderFragment) || (!seed.IsHorizontallySliced && cand.IsHorizontallySliced))
            return false;
        if (seed.R + seed.G + seed.B > 85f && cand.R + cand.G + cand.B < 38f)
            return false;
        double wRatio = Ratio(seed.OpaqueWidth, cand.OpaqueWidth), hRatio = Ratio(seed.OpaqueHeight, cand.OpaqueHeight);
        double colorDist = ColorDist(seed, cand);
        if (wRatio > 2.6 || hRatio > 2.6 || colorDist > (inCluster ? 115.0 : 58.0))
            return false;
        penalty = colorDist * 0.35 + (wRatio - 1.0) * 10.0 + (hRatio - 1.0) * 10.0;
        return true;

        static double Ratio(int a, int b) => (double)Math.Max(a, b) / Math.Max(1, Math.Min(a, b));
    }

    /// <summary>Builds the best autotile kit centered around a single chosen picture from the Library or PresetDialog.</summary>
    public static Preset BuildForItem(LibraryItem seed, GameClient? client, GameFiles files, Library? library, MapState? openMap = null)
    {
        if (seed.Example is not CoverObject seedCover) return new() { Name = seed.Title, Kind = PresetKind.Kit };
        string table = GameText.PathKey(seedCover.Ani.Value), prefix = SplitName(seedCover.Key.Value).Prefix;
        var all = GatherPictures(library, openMap);
        var family = all.Where(c => GameText.PathKey(c.Cover.Ani.Value) == table
            && (prefix.Length == 0 || SplitName(c.Cover.Key.Value).Prefix.Equals(prefix, StringComparison.OrdinalIgnoreCase))).ToList();
        if (family.Count < 2) family = [.. all.Where(c => GameText.PathKey(c.Cover.Ani.Value) == table)];
        string wanted = ItemKey(seedCover);
        if (!family.Any(c => ItemKey(c.Cover).Equals(wanted, StringComparison.OrdinalIgnoreCase)))
            family.Insert(0, (seedCover, seed.Uses));

        var obs = MineMaps(client, openMap, table, null, CancellationToken.None);
        FinalizeVerifiedStacks(obs);
        var candidates = BuildCandidates(family, files, obs, onlyStructuralOrObserved: false, null, CancellationToken.None);
        var seedCand = candidates.FirstOrDefault(c =>
            c.Unit.Pieces.Any(p => p.Thing is CoverObject co && ItemKey(co).Equals(wanted, StringComparison.OrdinalIgnoreCase)))
            ?? MakeCandidate(seedCover, seed.Uses, files, obs, null);
        return AssembleKitAroundSeed(seedCand, candidates, obs);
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
            foreach (var c in openMap.Own.Where(o => o.Kind == OwnKind.Object).Select(o => o.OnMap()).OfType<CoverObject>())
                map.TryAdd(ItemKey(c), (c, 1));
            foreach (var c in openMap.Lying.Concat(openMap.Objects).Select(p => p.Thing).OfType<CoverObject>()
                .Where(c => !string.IsNullOrWhiteSpace(c.Key.Value)))
                map.TryAdd(ItemKey(c), (c, 1));
        }
        return [.. map.Values];
    }

    private static MapObservations MineMaps(GameClient? client, MapState? openMap, string? filterTable,
        IProgress<double>? progress, CancellationToken stop)
    {
        var obs = new MapObservations();
        if (openMap is not null)
            MineCovers(openMap.Places, [.. openMap.Objects.Select(p => p.Thing).OfType<CoverObject>().Where(c => !c.OnGround)], obs, filterTable);
        if (client is null) return obs;

        string[] mapFiles = [.. client.MapFiles];
        int done = 0;
        object sync = new();
        Parallel.For(0, mapFiles.Length,
            new ParallelOptions { MaxDegreeOfParallelism = filterTable is null ? 2 : Math.Max(1, Environment.ProcessorCount / 2), CancellationToken = stop },
            i =>
            {
                if (TryReadMap(client, mapFiles[i]) is { } dmap
                    && (filterTable is null || dmap.Objects.OfType<CoverObject>().Any(c => GameText.PathKey(c.Ani.Value) == filterTable)))
                {
                    var local = new MapObservations();
                    MineCovers(new(dmap.Width, dmap.Height), [.. dmap.Objects.OfType<CoverObject>().Where(c => !c.OnGround)], local, filterTable);
                    lock (sync) MergeObservations(obs, local);
                }
                int now = Interlocked.Increment(ref done);
                if (progress is not null && mapFiles.Length > 0) progress.Report(0.05 + 0.45 * now / mapFiles.Length);
            });
        return obs;
    }

    private static DMapFile? TryReadMap(GameClient client, string file)
    {
        try { return client.ReadMap(file); }
        catch (Exception e) when (FileProblems.Is(e)) { return null; }
    }

    private static void MineCovers(MapGeometry places, CoverObject[] covers, MapObservations obs, string? filterTable)
    {
        if (covers.Length < 2) return;
        var byCell = new Dictionary<(int X, int Y), List<CoverObject>>();
        foreach (var c in covers)
            if (filterTable is null || GameText.PathKey(c.Ani.Value) == filterTable)
            {
                AddCount(obs.TotalPlacements, ItemKey(c), 1);
                (byCell.TryGetValue((c.X, c.Y), out var l) ? l : byCell[(c.X, c.Y)] = new(2)).Add(c);
            }

        var cellPrimary = RecordCellPrimariesAndStacks(byCell, places, obs);
        var byPiece = new Dictionary<string, List<RunPoint>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (cell, info) in cellPrimary)
            (byPiece.TryGetValue(info.Key, out var l) ? l : byPiece[info.Key] = []).Add(new(cell.X, cell.Y, info.WorldLeft, info.WorldTop));

        Dictionary<(int X, int Y), (string Key, int Step)>[] runs = [[], []];
        foreach (var (key, pts) in byPiece)
            if (pts.Count is >= 2 and <= 600)
                for (int i = 0; i < pts.Count; i++)
                {
                    RecordRun(pts, i, axis: 1, key, obs, runs[1]);
                    RecordRun(pts, i, axis: 0, key, obs, runs[0]);
                }

        MineMultiSlicePrefabs(covers, filterTable, obs);
        MineCornerVotes(runs[1], runs[0], cellPrimary, obs);
    }

    private static Dictionary<(int X, int Y), CellInfo> RecordCellPrimariesAndStacks(
        Dictionary<(int X, int Y), List<CoverObject>> byCell, MapGeometry places, MapObservations obs)
    {
        var cellPrimary = new Dictionary<(int X, int Y), CellInfo>(byCell.Count);
        foreach (var (cell, stack) in byCell)
        {
            var ordered = stack.OrderBy(c => SplitName(c.Key.Value).SliceLetter is 'b' or 'c' ? 1 : 0)
                .ThenByDescending(c => Math.Max(c.BaseWidth, c.BaseHeight)).ThenBy(c => c.OffsetY).ToList();
            var primary = ordered[0];
            string key = ItemKey(primary);
            var mid = places.CellMiddle(cell.X, cell.Y);
            cellPrimary[cell] = new(key, primary, mid.X - primary.OffsetX, mid.Y - primary.OffsetY);

            if (ordered.Count is < 2 or > 4) continue;
            string p0 = SplitName(primary.Key.Value).Prefix, t0 = GameText.PathKey(primary.Ani.Value);
            var same = ordered.Where(c => GameText.PathKey(c.Ani.Value) == t0
                && SplitName(c.Key.Value).Prefix.Equals(p0, StringComparison.OrdinalIgnoreCase)).DistinctBy(ItemKey).ToList();
            if (same.Count < 2) continue;
            string sig = string.Join("+", same.Select(ItemKey));
            var map = GetMap(obs.StackCandidates, key);
            map[sig] = map.TryGetValue(sig, out var prev) ? (prev.Unit, prev.Count + 1)
                : (new([.. same.Select(c => new PresetPiece(c with { X = 0, Y = 0 }, 0, 0))], []), 1);
        }
        return cellPrimary;
    }

    private static void RecordRun(List<RunPoint> pts, int idx, int axis, string key,
        MapObservations obs, Dictionary<(int X, int Y), (string Key, int Step)> runCells)
    {
        bool alongX = axis == 1;
        RunPoint a = pts[idx];
        RunPoint? best = null;
        int bestDist = int.MaxValue;
        for (int j = 0; j < pts.Count; j++)
        {
            var b = pts[j];
            int main = alongX ? b.X - a.X : b.Y - a.Y, cross = Math.Abs(alongX ? b.Y - a.Y : b.X - a.X);
            if (main is >= 1 and <= 10 && cross <= 1 && main < bestDist)
                (bestDist, best) = (main, b);
        }
        if (best is not { } hit) return;
        int horiz = alongX ? hit.Left - a.Left : a.Left - hit.Left, dyPx = hit.Top - a.Top;
        if (horiz is < 24 or > 360 || dyPx is < 10 or > 185 || Math.Abs((double)horiz / dyPx - 2.0) >= 0.42) return;
        AddStep(obs.Steps[axis], key, bestDist);
        AddStep(obs.StridesPx[axis], key, horiz);
        runCells[(a.X, a.Y)] = runCells[(hit.X, hit.Y)] = (key, bestDist);
    }

    private static void MineCornerVotes(Dictionary<(int X, int Y), (string Key, int Step)> xRuns,
        Dictionary<(int X, int Y), (string Key, int Step)> yRuns, Dictionary<(int X, int Y), CellInfo> cellPrimary, MapObservations obs)
    {
        if (xRuns.Count == 0 || yRuns.Count == 0) return;
        foreach (var (xCell, xInfo) in xRuns)
        {
            int reach = Math.Max(xInfo.Step, 3) + 3;
            string xTable = TableFromItemKey(xInfo.Key);
            for (int dy = -reach; dy <= reach; dy++)
                for (int dx = -reach; dx <= reach; dx++)
                    if (yRuns.TryGetValue((xCell.X + dx, xCell.Y + dy), out var yInfo)
                        && !yInfo.Key.Equals(xInfo.Key, StringComparison.OrdinalIgnoreCase) && TableFromItemKey(yInfo.Key) == xTable)
                    {
                        AddCount(obs.WallPairs, (yInfo.Key, xInfo.Key), 1);
                        VoteJunction(xCell, (xCell.X + dx, xCell.Y), xCell.Y + dy, xInfo.Key, yInfo.Key, xTable, cellPrimary, obs);
                    }
        }
    }

    private static void VoteJunction((int X, int Y) xCell, (int X, int Y) junction, int yCellY, string xKey, string yKey,
        string xTable, Dictionary<(int X, int Y), CellInfo> cellPrimary, MapObservations obs)
    {
        PieceRole role = (xCell.X > junction.X, yCellY > junction.Y) switch
        {
            (true, true) => PieceRole.CornerTop, (false, true) => PieceRole.CornerRight,
            (false, false) => PieceRole.CornerBottom, (true, false) => PieceRole.CornerLeft,
        };
        for (int py = -2; py <= 2; py++)
            for (int px = -2; px <= 2; px++)
                if (cellPrimary.TryGetValue((junction.X + px, junction.Y + py), out var info)
                    && !info.Key.Equals(xKey, StringComparison.OrdinalIgnoreCase)
                    && !info.Key.Equals(yKey, StringComparison.OrdinalIgnoreCase) && TableFromItemKey(info.Key) == xTable)
                {
                    AddCount(GetMap(obs.Corners, (yKey, role)), info.Key, 1);
                    AddCount(GetMap(obs.Corners, (xKey, role)), info.Key, 1);
                }
    }

    private static void FinalizeVerifiedStacks(MapObservations obs)
    {
        foreach (var (key, candidates) in obs.StackCandidates)
        {
            var best = candidates.Values.OrderByDescending(v => v.Count).FirstOrDefault();
            if (best.Unit is not null && best.Count >= 3 && best.Count >= Math.Max(1, obs.TotalPlacements.GetValueOrDefault(key)) * 0.45)
                obs.StackedUnits[key] = best.Unit;
        }
    }

    private static void MergeObservations(MapObservations into, MapObservations from)
    {
        for (int a = 0; a < 2; a++) { MergeSteps(into.Steps[a], from.Steps[a]); MergeSteps(into.StridesPx[a], from.StridesPx[a]); }
        foreach (var (k, c) in from.TotalPlacements) AddCount(into.TotalPlacements, k, c);
        foreach (var (k, c) in from.WallPairs) AddCount(into.WallPairs, k, c);
        foreach (var (k, map) in from.StackCandidates)
        {
            var target = GetMap(into.StackCandidates, k);
            foreach (var (sig, val) in map) target[sig] = target.TryGetValue(sig, out var prev) ? (prev.Unit, prev.Count + val.Count) : val;
        }
        foreach (var (k, map) in from.Corners)
        {
            var target = GetMap(into.Corners, k);
            foreach (var (ck, count) in map) AddCount(target, ck, count);
        }
        foreach (var (sig, entry) in from.MultiSlicePrefabs)
            if (into.MultiSlicePrefabs.TryGetValue(sig, out var e)) into.MultiSlicePrefabs[sig] = (e.Prefab, e.Uses + entry.Uses, e.Prefix);
            else if (into.MultiSlicePrefabs.Count < 150) into.MultiSlicePrefabs[sig] = entry;
    }

    private static void MineMultiSlicePrefabs(CoverObject[] covers, string? filterTable, MapObservations obs)
    {
        foreach (var family in covers.GroupBy(c => (Table: GameText.PathKey(c.Ani.Value), Prefix: SplitName(c.Key.Value).Prefix.ToLowerInvariant())))
        {
            if ((filterTable is not null && family.Key.Table != filterTable) || family.Key.Prefix.Length < 2) continue;
            var arr = family.ToArray();
            if (arr.Length is < 3 or > 400) continue;
            var visited = new bool[arr.Length];
            for (int i = 0; i < arr.Length; i++)
                if (!visited[i]) TryRecordPrefabCluster(ExtractCluster(arr, visited, i), family.Key.Table, obs);
        }
    }

    private static List<CoverObject> ExtractCluster(CoverObject[] arr, bool[] visited, int start)
    {
        visited[start] = true;
        var q = new Queue<int>(); q.Enqueue(start);
        var cluster = new List<CoverObject> { arr[start] };
        while (q.Count > 0)
        {
            var a = arr[q.Dequeue()];
            for (int j = 0; j < arr.Length; j++)
                if (!visited[j] && Math.Abs(a.X - arr[j].X) <= 3 && Math.Abs(a.Y - arr[j].Y) <= 3)
                { visited[j] = true; q.Enqueue(j); cluster.Add(arr[j]); }
        }
        return cluster;
    }

    private static void TryRecordPrefabCluster(List<CoverObject> cluster, string tableKey, MapObservations obs)
    {
        if (cluster.Count is < 3 or > 32) return;
        int maxX = cluster.Max(c => c.X), maxY = cluster.Max(c => c.Y);
        if (maxX - cluster.Min(c => c.X) > 20 || maxY - cluster.Min(c => c.Y) > 20) return;
        string[] distinct = [.. cluster.Select(c => GameText.PathKey(c.Key.Value)).Distinct(StringComparer.Ordinal).Order()];
        if (distinct.Length < 3 || distinct.Length < cluster.Count * 0.65) return;

        string sig = $"{tableKey}:{string.Join(",", distinct)}";
        if (obs.MultiSlicePrefabs.TryGetValue(sig, out var known))
        { obs.MultiSlicePrefabs[sig] = (known.Prefab, known.Uses + 1, known.Prefix); return; }

        var pieces = cluster.Select(c => new PresetPiece(c with { X = 0, Y = 0 }, c.X - maxX, c.Y - maxY)).ToImmutableArray();
        string rawPrefix = SplitName(cluster[0].Key.Value).Prefix;
        int firstNum = cluster.Select(c => SplitName(c.Key.Value)).Where(p => p.HasNumber).Select(p => p.Number).DefaultIfEmpty(0).Min();
        string title = firstNum > 0 ? $"{rawPrefix} ({firstNum:00} prefab)" : $"{rawPrefix} prefab";
        obs.MultiSlicePrefabs[sig] = (new() { Name = title, Kind = PresetKind.Prefab, Prefab = new(pieces, []), Blocks = true }, 1, rawPrefix);
    }

    private static List<CandidateUnit> BuildCandidates(List<(CoverObject Cover, int Uses)> items, GameFiles files,
        MapObservations obs, bool onlyStructuralOrObserved, IProgress<double>? progress, CancellationToken stop)
    {
        var (absorbed, autoStacks) = PairSliceAB(items, obs);
        var toAnalyze = items.Where(i => ShouldAnalyze(i.Cover, absorbed, obs, onlyStructuralOrObserved)).ToArray();
        var results = new ConcurrentBag<CandidateUnit>();
        int done = 0;
        Parallel.For(0, toAnalyze.Length,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2), CancellationToken = stop },
            i =>
            {
                results.Add(MakeCandidate(toAnalyze[i].Cover, toAnalyze[i].Uses, files, obs, autoStacks));
                int now = Interlocked.Increment(ref done);
                if (progress is not null && toAnalyze.Length > 0) progress.Report(0.50 + 0.42 * now / toAnalyze.Length);
            });
        return [.. results.OrderBy(c => c.TableKey, StringComparer.Ordinal).ThenBy(c => c.NameInfo.Prefix, StringComparer.Ordinal).ThenBy(c => c.NameInfo.Number)];
    }

    private static (HashSet<string> Absorbed, Dictionary<string, PresetUnit> Stacks) PairSliceAB(
        List<(CoverObject Cover, int Uses)> items, MapObservations obs)
    {
        var absorbed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var autoStacks = new Dictionary<string, PresetUnit>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in items.GroupBy(i =>
        { var p = SplitName(i.Cover.Key.Value); return (GameText.PathKey(i.Cover.Ani.Value), p.Prefix.ToLowerInvariant(), p.HasNumber, p.Number); }))
        {
            if (group.Count() < 2) continue;
            var partA = group.FirstOrDefault(x => SplitName(x.Cover.Key.Value).SliceLetter == 'a');
            var partB = group.FirstOrDefault(x => SplitName(x.Cover.Key.Value).SliceLetter == 'b');
            if (partA.Cover is null || partB.Cover is null) continue;
            string keyA = ItemKey(partA.Cover);
            absorbed.Add(ItemKey(partB.Cover));
            autoStacks[keyA] = obs.StackedUnits.TryGetValue(keyA, out var s) ? s
                : new([new(partA.Cover with { X = 0, Y = 0 }, 0, 0), new(partB.Cover with
                { X = 0, Y = 0, OffsetY = partB.Uses > 0 ? partB.Cover.OffsetY : partA.Cover.OffsetY + Math.Max(24, partB.Cover.OffsetY / 2) }, 0, 0)], []);
        }
        return (absorbed, autoStacks);
    }

    private static bool ShouldAnalyze(CoverObject c, HashSet<string> absorbed, MapObservations obs, bool strict)
    {
        string key = ItemKey(c);
        if (absorbed.Contains(key) || (strict && IsNatureProp(c.Key.Value))) return false;
        return !strict || obs.Steps[0].ContainsKey(key) || obs.Steps[1].ContainsKey(key)
            || obs.Corners.Values.Any(d => d.ContainsKey(key)) || HasStructuralName(c.Ani.Value, c.Key.Value)
            || (c.BaseWidth > 1 && c.BaseHeight == 1) || (c.BaseHeight > 1 && c.BaseWidth == 1);
    }

    private static CandidateUnit MakeCandidate(CoverObject cover, int uses, GameFiles files, MapObservations obs,
        Dictionary<string, PresetUnit>? autoStacks)
    {
        string key = ItemKey(cover);
        var name = SplitName(cover.Key.Value);
        var shape = AnalyzePicture(files, cover);
        bool hasStack = obs.StackedUnits.ContainsKey(key) || autoStacks?.ContainsKey(key) == true;
        var (role, conf, step, stridePx) = ClassifyCandidate(cover, key, name, shape, hasStack, obs);
        var adjusted = NormalizeUnusedAnchor(cover, uses, shape, role, step);
        PresetUnit unit = obs.StackedUnits.TryGetValue(key, out var mu) ? mu
            : autoStacks is not null && autoStacks.TryGetValue(key, out var pu) ? pu : PresetUnit.OfSingle(adjusted);
        if (shape is not null && !adjusted.OnGround) unit = unit with { Joints = shape.ToJoints(stridePx) };
        return new(key, GameText.PathKey(cover.Ani.Value), name, adjusted, unit, shape, role, conf,
            Math.Clamp(step, 1, 16), Math.Max(16, stridePx), uses);
    }

    private static (PieceRole Role, double Conf, int Step, int StridePx) ClassifyCandidate(
        CoverObject cover, string key, NameParts name, Silhouette? shape, bool hasStack, MapObservations obs)
    {
        int w = shape?.OpaqueWidth ?? 32;
        if (shape is { IsHorizontallySliced: true } && !hasStack && name.NameHint == PieceRole.Unknown)
            return (PieceRole.Unknown, 0.0, 1, w);
        if (TryObservedWall(key, shape, obs) is { } observed) return observed;
        if (name.NameHint != PieceRole.Unknown) return NamedWallOrRole(cover, name.NameHint, shape);
        return ClassifyFallbackRole(cover, shape, w);
    }

    private static (PieceRole, double, int, int)? TryObservedWall(string key, Silhouette? shape, MapObservations obs)
    {
        int axis = DominantObservedAxis(obs.Steps[0].GetValueOrDefault(key)?.Count ?? 0, obs.Steps[1].GetValueOrDefault(key)?.Count ?? 0);
        if (axis < 0) return null;
        var role = axis == 1 ? PieceRole.AlongX : PieceRole.AlongY;
        if (shape is not null && shape.Role != role) return null;
        int stride = ObservedStridePx(axis, key, shape, obs);
        return (role, 0.98, Math.Max(1, (int)Math.Round(stride / 32.0)), stride);
    }

    private static int ObservedStridePx(int axis, string key, Silhouette? shape, MapObservations obs)
    {
        int minedPx = obs.StridesPx[axis].TryGetValue(key, out var px) ? Median(px) : 0;
        return minedPx >= 24 && (shape is null || minedPx <= shape.OpaqueWidth * 1.12)
            ? minedPx : shape?.OpaqueWidth ?? Median(obs.Steps[axis][key]) * 32;
    }

    private static int DominantObservedAxis(int yRuns, int xRuns) =>
        xRuns >= 2 && xRuns > yRuns * 2 ? 1 : yRuns >= 2 && yRuns > xRuns * 2 ? 0 : -1;

    private static (PieceRole, double, int, int) NamedWallOrRole(CoverObject cover, PieceRole hint, Silhouette? shape)
    {
        int step = hint is PieceRole.AlongX ? (cover.BaseWidth > 1 ? cover.BaseWidth : shape?.EstimatedStep ?? 1)
            : hint is PieceRole.AlongY ? (cover.BaseHeight > 1 ? cover.BaseHeight : shape?.EstimatedStep ?? 1) : 1;
        return (hint, 0.90, step, shape?.OpaqueWidth ?? step * 32);
    }

    private static (PieceRole, double, int, int) ClassifyFallbackRole(CoverObject cover, Silhouette? shape, int defaultStride)
    {
        if (!cover.OnGround && IsSingleAxisSpan(cover))
            return ResolveSpanWall(cover.BaseWidth > 1 ? PieceRole.AlongX : PieceRole.AlongY, Math.Max(cover.BaseWidth, cover.BaseHeight), shape);
        if (cover.OnGround)
            return (PieceRole.Floor, 0.85, Math.Max(1, shape?.EstimatedStep ?? cover.BaseWidth), defaultStride);
        return shape is { Role: not PieceRole.Unknown }
            ? (shape.Role, shape.Confidence, shape.EstimatedStep, shape.OpaqueWidth) : (PieceRole.Unknown, 0.0, 1, defaultStride);
    }

    private static bool IsSingleAxisSpan(CoverObject c) => (c.BaseWidth > 1 && c.BaseHeight == 1) || (c.BaseHeight > 1 && c.BaseWidth == 1);

    private static (PieceRole, double, int, int) ResolveSpanWall(PieceRole dir, int span, Silhouette? shape)
    {
        if (shape is not null && shape.Role != dir && shape.Role != PieceRole.Unknown)
            return (shape.Role, shape.Confidence, shape.EstimatedStep, shape.OpaqueWidth);
        int stride = shape?.OpaqueWidth ?? span * 32;
        return (dir, shape?.Role == dir ? 0.90 : 0.78, Math.Max(1, (int)Math.Round(stride / 32.0)), stride);
    }

    private static CoverObject NormalizeUnusedAnchor(CoverObject cover, int uses, Silhouette? shape, PieceRole role, int step)
    {
        if (uses > 0 || shape is null) return cover with { X = 0, Y = 0 };
        if (role is PieceRole.AlongX or PieceRole.AlongY && step > 1)
        {
            bool x = role == PieceRole.AlongX;
            return cover with
            {
                X = 0, Y = 0, BaseWidth = x ? step : 1, BaseHeight = x ? 1 : step,
                OffsetX = Math.Clamp(x ? shape.Right - 32 : shape.Left + 32, 16, shape.FullWidth),
                OffsetY = Math.Clamp(shape.Bottom - 16, 16, shape.FullHeight),
            };
        }
        return cover with { X = 0, Y = 0, OffsetX = (shape.Left + shape.Right) / 2, OffsetY = Math.Max(16, shape.Bottom - 16) };
    }

    private static Silhouette? AnalyzePicture(GameFiles files, CoverObject cover)
    {
        try
        {
            if (files.Frames(cover.Ani.Value, cover.Key.Value) is not [var first, ..]) return null;
            var fullSize = files.SizeOf(first);
            int level = fullSize is { Width: > 512 } or { Height: > 512 } ? 1 : 0;
            return AnalyzePixels(Images.Read(files, first, level), fullSize, 1 << level);
        }
        catch (Exception e) when (FileProblems.Is(e)) { return null; }
    }

    private static Silhouette? AnalyzePixels(Picture pic, (int Width, int Height)? fullSize, int scale)
    {
        if (!ScanBounds(pic.Pixels, pic.Width, pic.Height, out var b)) return null;
        var p = BuildProfiles(pic.Pixels, pic.Width, pic.Height, b);
        int cols = b.MaxX - b.MinX + 1, opW = cols * scale, opH = (b.MaxY - b.MinY + 1) * scale;
        bool isCut = Math.Max(Math.Max(b.LH, b.RH), Math.Max(b.TH, b.BH)) * scale >= 10;
        bool isSliced = IsHorizontallySliced(b, p, cols, scale);
        var (role, conf, step) = ClassifySilhouette(p, cols, opW, opH, isCut);
        return new(fullSize?.Width ?? pic.Width * scale, fullSize?.Height ?? pic.Height * scale,
            b.MinX * scale, b.MinY * scale, (b.MaxX + 1) * scale, (b.MaxY + 1) * scale,
            p.BotL * scale, p.BotR * scale, isCut, isSliced, b.R, b.G, b.B, role, conf, step);
    }

    private static bool IsHorizontallySliced(PixelBounds b, ProfileData p, int cols, int scale) =>
        b.TH * scale >= 24 || b.BH * scale >= 28
        || (p.TopRun * scale >= 26 && p.TopRun >= cols * 0.30)
        || (p.BotRun * scale >= 28 && p.BotRun >= cols * 0.32);

    private static (PieceRole Role, double Conf, int Step) ClassifySilhouette(ProfileData p, int cols, int opW, int opH, bool isCut)
    {
        if (cols < 4)
            return !isCut && opH >= opW && opW <= 48 ? (PieceRole.Post, 0.68, 1) : (PieceRole.Unknown, 0.0, 1);
        var (role, conf) = ClassifyProfile(p, opW, opH, isCut);
        int step = role is PieceRole.AlongX or PieceRole.AlongY ? Math.Clamp((int)Math.Round(opW / 32.0), 1, 12)
            : role == PieceRole.Floor ? Math.Clamp((int)Math.Round(opW / 64.0), 1, 8) : 1;
        return (role, conf, step);
    }

    private static bool ScanBounds(byte[] px, int w, int h, out PixelBounds bounds)
    {
        int minX = w, minY = h, maxX = -1, maxY = -1, lh = 0, rh = 0, th = 0, bh = 0;
        long sr = 0, sg = 0, sb = 0, sw = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int off = (y * w + x) * 4, a = px[off + 3];
                if (a <= 32) continue;
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                if (x == 0) lh++; if (x == w - 1) rh++; if (y == 0) th++; if (y == h - 1) bh++;
                sb += px[off] * a; sg += px[off + 1] * a; sr += px[off + 2] * a; sw += a;
            }
        bounds = sw == 0 || maxX < minX ? default
            : new(minX, minY, maxX, maxY, lh, rh, th, bh, (float)sr / sw, (float)sg / sw, (float)sb / sw);
        return sw > 0 && maxX >= minX;
    }

    private static ProfileData BuildProfiles(byte[] px, int w, int h, PixelBounds b)
    {
        int cols = b.MaxX - b.MinX + 1, botL = b.MinY, botR = b.MinY, topRun = 0, botRun = 0;
        double[] top = new double[cols], bot = new double[cols];
        bool[] valid = new bool[cols];
        for (int i = 0; i < cols; i++)
        {
            int cx = b.MinX + i, t = h, bt = -1;
            for (int y = b.MinY; y <= b.MaxY; y++)
                if (px[(y * w + cx) * 4 + 3] > 32) (t, bt) = (Math.Min(t, y), y);
            if (bt < t) continue;
            (valid[i], top[i], bot[i]) = (true, t, bt);
            if (i <= 2) botL = Math.Max(botL, bt);
            if (i >= cols - 3) botR = Math.Max(botR, bt);
            if (t <= b.MinY + 1) topRun++;
            if (bt >= b.MaxY - 1) botRun++;
        }
        return new(top, bot, valid, botL, botR, topRun, botRun);
    }

    private static (PieceRole Role, double Confidence) ClassifyProfile(ProfileData p, int opW, int opH, bool isCut)
    {
        int n = p.Top.Length, midL = Math.Max(1, (int)(n * 0.45)), midR = Math.Min(n - 2, (int)(n * 0.55));
        var bAll = FitLine(p.Bot, p.Valid, 0, n - 1); var tAll = FitLine(p.Top, p.Valid, 0, n - 1);
        var bL = FitLine(p.Bot, p.Valid, 0, midL); var bR = FitLine(p.Bot, p.Valid, midR, n - 1);
        var tL = FitLine(p.Top, p.Valid, 0, midL); var tR = FitLine(p.Top, p.Valid, midR, n - 1);

        if (!isCut && opW <= 44 && opH >= opW * 1.15) return (PieceRole.Post, 0.75);
        if (MatchesWall(opW, bAll, tAll, bL.Slope, bR.Slope, -1)) return (PieceRole.AlongY, WallConf(bAll.R2, tAll.R2));
        if (MatchesWall(opW, bAll, tAll, bL.Slope, bR.Slope, +1)) return (PieceRole.AlongX, WallConf(bAll.R2, tAll.R2));
        return ClassifyFloorOrCorner(p, opW, opH, isCut, midL, midR, bAll, tAll, bL, bR, tL, tR);

        static double WallConf(double bR2, double tR2) => 0.70 + 0.25 * Math.Min(1.0, (bR2 + Math.Max(0, tR2)) * 0.5);
    }

    private static (PieceRole Role, double Confidence) ClassifyFloorOrCorner(ProfileData p, int opW, int opH, bool isCut,
        int midL, int midR, LineFit bAll, LineFit tAll, LineFit bL, LineFit bR, LineFit tL, LineFit tR)
    {
        int n = p.Top.Length;
        double lT = AvgThickness(p.Top, p.Bot, p.Valid, 0, Math.Max(0, n / 4));
        double mT = AvgThickness(p.Top, p.Bot, p.Valid, n / 3, Math.Min(n - 1, 2 * n / 3));
        double rT = AvgThickness(p.Top, p.Bot, p.Valid, Math.Min(n - 1, 3 * n / 4), n - 1);
        if (MatchesFloor(opW, opH, lT, mT, rT, bL.Slope, bR.Slope, tL.Slope, tR.Slope)) return (PieceRole.Floor, 0.76);
        if (MatchesVCorner(opW, p.Bot[midL] - p.Bot[0], p.Bot[midR] - p.Bot[n - 1], bL, bR, tL.Slope, tR.Slope, 0.22, 0.14)) return (PieceRole.CornerBottom, 0.80);
        if (MatchesVCorner(opW, p.Top[0] - p.Top[midL], p.Top[n - 1] - p.Top[midR], new(-tL.Slope, tL.R2), new(-tR.Slope, tR.R2), -bL.Slope, -bR.Slope, 0.20, 0.10)) return (PieceRole.CornerTop, 0.80);
        if (MatchesSideCorner(isCut, opW, tAll, bAll, lT, rT, -1)) return (PieceRole.CornerLeft, 0.76);
        if (MatchesSideCorner(isCut, opW, tAll, bAll, rT, lT, +1)) return (PieceRole.CornerRight, 0.76);
        return (PieceRole.Unknown, 0.0);
    }

    private static bool MatchesFloor(int opW, int opH, double lT, double mT, double rT, double bL, double bR, double tL, double tR) =>
        opW >= 54 && (double)opW / Math.Max(1, opH) is >= 1.65 and <= 2.45 && mT > 0
        && lT < mT * 0.55 && rT < mT * 0.55 && bL > 0.20 && bR < -0.20 && tL < -0.20 && tR > 0.20;

    private static bool MatchesSideCorner(bool isCut, int opW, LineFit tAll, LineFit bAll, double thickSide, double thinSide, int sign) =>
        !isCut && opW >= 32 && tAll.R2 >= 0.65 && bAll.R2 >= 0.65
        && thickSide > thinSide * 1.25 && tAll.Slope * sign > 0.14 && bAll.Slope * sign < -0.14;

    private static bool MatchesWall(int opW, LineFit b, LineFit t, double bL, double bR, int sign) =>
        opW >= 28 && b.Slope * sign is >= 0.24 and <= 0.85 && b.R2 >= 0.76 && bL * sign > 0.14 && bR * sign > 0.14 && t.Slope * sign >= 0.08;

    private static bool MatchesVCorner(int opW, double dL, double dR, LineFit pL, LineFit pR, double oL, double oR, double minP, double minO) =>
        opW >= 36 && dL >= 5 && dR >= 5 && Math.Max(dL, dR) <= Math.Min(dL, dR) * 1.65
        && pL.Slope >= minP && pR.Slope <= -minP && pL.R2 >= 0.72 && pR.R2 >= 0.72 && oL >= minO && oR <= -minO;

    private static LineFit FitLine(double[] y, bool[] valid, int from, int to)
    {
        int count = 0; double sx = 0, sy = 0, sxx = 0, sxy = 0, syy = 0;
        for (int i = Math.Max(0, from); i <= Math.Min(y.Length - 1, to); i++)
            if (valid[i]) { count++; sx += i; sy += y[i]; sxx += (double)i * i; sxy += i * y[i]; syy += y[i] * y[i]; }
        double denom = count * sxx - sx * sx, varY = count * syy - sy * sy, num = count * sxy - sx * sy;
        return count < 2 || Math.Abs(denom) < 1e-9 ? default : new(num / denom, varY <= 1e-6 ? 0 : Math.Clamp(num * num / (denom * varY), 0, 1));
    }

    private static double AvgThickness(double[] top, double[] bot, bool[] valid, int from, int to)
    {
        double sum = 0; int count = 0;
        for (int i = Math.Max(0, from); i <= Math.Min(top.Length - 1, to); i++)
            if (valid[i]) { sum += bot[i] - top[i] + 1; count++; }
        return count == 0 ? 0 : sum / count;
    }

    private static List<DiscoveredKit> AssembleAllKits(List<CandidateUnit> candidates, MapObservations obs)
    {
        var kits = new List<DiscoveredKit>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var family in candidates.GroupBy(c => (c.TableKey, Prefix: c.NameInfo.Prefix.ToLowerInvariant())))
        {
            var members = family.ToList();
            var pairs = PairFamilyWalls(members, obs);
            foreach (var (wy, wx) in pairs)
                if (TryBuildFamilyKit(wy, wx, members, obs, pairs.Count > 1, used) is { } dk) kits.Add(dk);
            if (pairs.Count == 0 && TryBuildFloorKit(members) is { } fk) kits.Add(fk);
        }
        return [.. kits.DistinctBy(k => $"{k.Kit.AlongY?.Pieces.FirstOrDefault()?.Thing}|{k.Kit.AlongX?.Pieces.FirstOrDefault()?.Thing}")
            .OrderByDescending(k => k.Score).ThenBy(k => k.Kit.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private static List<(CandidateUnit? Y, CandidateUnit? X)> PairFamilyWalls(List<CandidateUnit> members, MapObservations obs)
    {
        var wallsY = members.Where(m => m.Role == PieceRole.AlongY && m.Confidence >= 0.72).ToList();
        var wallsX = members.Where(m => m.Role == PieceRole.AlongX && m.Confidence >= 0.72).ToList();
        var pairs = new List<(CandidateUnit? Y, CandidateUnit? X)>();
        var pairedX = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var wy in wallsY.OrderByDescending(w => obs.Steps[0].TryGetValue(w.Key, out var l) ? l.Count : 0).ThenBy(w => w.NameInfo.Number))
        {
            var best = wallsX.Where(x => !pairedX.Contains(x.Key))
                .Select(x => (X: x, Score: CompatibilityScore(wy, x, obs))).OrderByDescending(p => p.Score).FirstOrDefault();
            if (best.X is not null && best.Score > -38.0) { pairedX.Add(best.X.Key); pairs.Add((wy, best.X)); }
            else if (HasStructuralName(wy.Primary.Ani.Value, wy.Primary.Key.Value)) pairs.Add((wy, null));
        }
        pairs.AddRange(wallsX.Where(x => !pairedX.Contains(x.Key) && HasStructuralName(x.Primary.Ani.Value, x.Primary.Key.Value))
            .Select(wx => ((CandidateUnit?)null, (CandidateUnit?)wx)));
        return pairs;
    }

    private static DiscoveredKit? TryBuildFamilyKit(CandidateUnit? wy, CandidateUnit? wx, List<CandidateUnit> members,
        MapObservations obs, bool multi, HashSet<string> used)
    {
        var anchor = wy ?? wx!;
        if (!used.Add(anchor.Key)) return null;
        if (wx is not null) used.Add(wx.Key);
        bool mapProven = (wy is not null && obs.Steps[0].ContainsKey(wy.Key)) || (wx is not null && obs.Steps[1].ContainsKey(wx.Key));
        bool named = HasStructuralName(anchor.Primary.Ani.Value, anchor.Primary.Key.Value);
        if (!PassesKitGate(wy, wx, mapProven, named)) return null;
        var kit = BuildKitFromPair(wy, wx, members, obs, multi);
        return new(kit, DescribeKit(kit), ScoreKit(kit, mapProven, named), anchor.NameInfo.Prefix);
    }

    private static bool PassesKitGate(CandidateUnit? wy, CandidateUnit? wx, bool mapProven, bool named) =>
        (wy is not null && wx is not null)
            ? (mapProven || named || (wy.Step == wx.Step && wy.Confidence >= 0.84 && wx.Confidence >= 0.84))
            : (mapProven && named);

    private static DiscoveredKit? TryBuildFloorKit(List<CandidateUnit> members)
    {
        var floors = members.Where(m => m.Role == PieceRole.Floor && HasFloorName(m.Primary.Key.Value)).Take(2).ToList();
        if (floors.Count == 0) return null;
        var kit = new Preset
        {
            Name = PrettifyName(floors[0].NameInfo.Prefix, floors[0].Primary.Key.Value, false, floors[0].NameInfo.Number),
            Kind = PresetKind.Kit, Floors = [.. floors.Select(f => ForceOnGround(f.Unit))],
            FloorStepX = Math.Max(1, floors[0].Step), FloorStepY = Math.Max(1, floors[0].Step), Blocks = false,
        };
        return new(kit, DescribeKit(kit), 35 + floors.Count * 10, floors[0].NameInfo.Prefix);
    }

    private static Preset AssembleKitAroundSeed(CandidateUnit seed, List<CandidateUnit> siblings, MapObservations obs)
    {
        var wy = seed.Role == PieceRole.AlongY ? seed : BestPartner(siblings, PieceRole.AlongY, seed, obs);
        var wx = seed.Role == PieceRole.AlongX ? seed : BestPartner(siblings, PieceRole.AlongX, wy ?? seed, obs);
        if (wy is null && wx is null && seed.Role == PieceRole.Unknown) wy = seed with { Role = PieceRole.AlongY };
        var kit = BuildKitFromPair(wy, wx, siblings, obs, siblings.Count(s => s.Role is PieceRole.AlongX or PieceRole.AlongY) > 2);
        return ApplySeedFallback(kit, seed);
    }

    private static Preset ApplySeedFallback(Preset kit, CandidateUnit seed) => seed.Role switch
    {
        PieceRole.CornerTop when kit.CornerTop is null => kit with { CornerTop = seed.Unit },
        PieceRole.CornerRight when kit.CornerRight is null => kit with { CornerRight = seed.Unit },
        PieceRole.CornerBottom when kit.CornerBottom is null => kit with { CornerBottom = seed.Unit },
        PieceRole.CornerLeft when kit.CornerLeft is null => kit with { CornerLeft = seed.Unit },
        PieceRole.Post when kit.Post is null => kit with { Post = seed.Unit },
        PieceRole.Floor when kit.Floors.IsEmpty => kit with { Floors = [ForceOnGround(seed.Unit)], Blocks = false },
        PieceRole.Unknown or PieceRole.AlongY or PieceRole.AlongX
            or PieceRole.CornerTop or PieceRole.CornerRight or PieceRole.CornerBottom or PieceRole.CornerLeft
            or PieceRole.Post or PieceRole.Floor or _ => kit,
    };

    private static CandidateUnit? BestPartner(List<CandidateUnit> siblings, PieceRole role, CandidateUnit anchor, MapObservations obs) =>
        siblings.Where(s => s.Role == role && s.Key != anchor.Key)
            .Select(s => (C: s, Score: role == PieceRole.AlongY ? CompatibilityScore(s, anchor, obs) : CompatibilityScore(anchor, s, obs)))
            .Where(x => x.Score > -38.0).OrderByDescending(x => x.Score).Select(x => x.C).FirstOrDefault();

    private static Preset BuildKitFromPair(CandidateUnit? wy, CandidateUnit? wx, List<CandidateUnit> siblings, MapObservations obs, bool multi)
    {
        var anchor = wy ?? wx!;
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (wy is not null) used.Add(wy.Key);
        if (wx is not null) used.Add(wx.Key);
        PresetUnit? Pick(PieceRole role) => PickVotedCorner(role, wy, wx, siblings, obs, used) ?? PickHeuristicCorner(role, wy, wx, siblings, used);
        return new()
        {
            Name = PrettifyName(anchor.NameInfo.Prefix, anchor.Primary.Key.Value, multi, anchor.NameInfo.Number),
            Kind = PresetKind.Kit, AlongY = wy?.Unit, AlongX = wx?.Unit,
            StepY = Math.Clamp((wy ?? wx)!.Step, 1, 16), StepX = Math.Clamp((wx ?? wy)!.Step, 1, 16),
            CornerTop = Pick(PieceRole.CornerTop), CornerRight = Pick(PieceRole.CornerRight),
            CornerBottom = Pick(PieceRole.CornerBottom), CornerLeft = Pick(PieceRole.CornerLeft),
            Post = Pick(PieceRole.Post), Blocks = true,
        };
    }

    private static PresetUnit? PickVotedCorner(PieceRole wanted, CandidateUnit? wy, CandidateUnit? wx,
        List<CandidateUnit> siblings, MapObservations obs, HashSet<string> used)
    {
        var votes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var wall in (ReadOnlySpan<CandidateUnit?>)[wy, wx])
            if (wall is not null && obs.Corners.TryGetValue((wall.Key, wanted), out var v))
                foreach (var (ck, count) in v) AddCount(votes, ck, count);
        var match = votes.OrderByDescending(kv => kv.Value).Where(kv => !used.Contains(kv.Key))
            .Select(kv => siblings.FirstOrDefault(s => s.Key.Equals(kv.Key, StringComparison.OrdinalIgnoreCase)))
            .FirstOrDefault(s => s is not null && (s.Role == wanted || s.NameInfo.NameHint == wanted) && BestWallCloseness(wy, wx, s) > -16.0);
        if (match is null) return null;
        used.Add(match.Key);
        return match.Unit;
    }

    private static PresetUnit? PickHeuristicCorner(PieceRole wanted, CandidateUnit? wy, CandidateUnit? wx,
        List<CandidateUnit> siblings, HashSet<string> used)
    {
        int maxGap = wanted == PieceRole.Post ? 4 : 8;
        var best = siblings.Where(s => !used.Contains(s.Key) && s.Role == wanted
                && (s.NameInfo.NameHint == wanted || (MinNumDist(s, wy, wx) <= maxGap && s.Confidence >= 0.74)))
            .Select(s => (C: s, Score: BestWallCloseness(wy, wx, s)))
            .Where(x => x.Score > -18.0).OrderByDescending(x => x.Score).FirstOrDefault();
        if (best.C is null) return null;
        used.Add(best.C.Key);
        return best.C.Unit;
    }

    private static int MinNumDist(CandidateUnit c, CandidateUnit? wy, CandidateUnit? wx)
    {
        if (!c.NameInfo.HasNumber) return 0;
        int dist = int.MaxValue;
        if (wy is { NameInfo.HasNumber: true }) dist = Math.Min(dist, Math.Abs(c.NameInfo.Number - wy.NameInfo.Number));
        if (wx is { NameInfo.HasNumber: true }) dist = Math.Min(dist, Math.Abs(c.NameInfo.Number - wx.NameInfo.Number));
        return dist == int.MaxValue ? 0 : dist;
    }

    private static double BestWallCloseness(CandidateUnit? wy, CandidateUnit? wx, CandidateUnit other) =>
        Math.Max(wy is not null ? SiblingCloseness(wy, other) : double.NegativeInfinity,
                 wx is not null ? SiblingCloseness(wx, other) : double.NegativeInfinity);

    private static double CompatibilityScore(CandidateUnit a, CandidateUnit b, MapObservations obs)
    {
        int votes = obs.WallPairs.GetValueOrDefault((a.Key, b.Key)) + obs.WallPairs.GetValueOrDefault((b.Key, a.Key));
        double score = SiblingCloseness(a, b) + (votes > 0 ? 220.0 + Math.Min(100, votes * 10) : 0.0);
        score += Math.Abs(a.StridePx - b.StridePx) <= 4 ? 32.0 : a.Step == b.Step ? 16.0 : -Math.Abs(a.Step - b.Step) * 10.0;
        return score + (a.Unit.Pieces.Length > 1 && a.Unit.Pieces.Length == b.Unit.Pieces.Length ? 22.0 : 0.0);
    }

    private static double SiblingCloseness(CandidateUnit a, CandidateUnit b)
    {
        double score = a.NameInfo.HasNumber && b.NameInfo.HasNumber
            ? (a.NameInfo.Number / 10 == b.NameInfo.Number / 10 ? 16.0 : 0.0) - Math.Min(42.0, Math.Abs(a.NameInfo.Number - b.NameInfo.Number) * 1.5)
            : 0.0;
        return a.Shape is { } sa && b.Shape is { } sb
            ? score + (double)Math.Min(sa.OpaqueHeight, sb.OpaqueHeight) / Math.Max(1, Math.Max(sa.OpaqueHeight, sb.OpaqueHeight)) * 20.0 - ColorDist(sa, sb) * 0.50
            : score;
    }

    private static int CornerCount(Preset kit) =>
        new[] { kit.CornerTop, kit.CornerRight, kit.CornerBottom, kit.CornerLeft }.Count(c => c is not null);
    private static bool IsRoofed(Preset kit) => (kit.AlongY?.Pieces.Length ?? 0) > 1 || (kit.AlongX?.Pieces.Length ?? 0) > 1;
    private static int Flag(bool on, int points) => on ? points : 0;

    private static int ScoreKit(Preset kit, bool mapProven, bool named) =>
        Flag(kit.AlongY is not null, 30) + Flag(kit.AlongX is not null, 30)
        + Flag(kit.AlongY is not null && kit.AlongX is not null, 30)
        + CornerCount(kit) * 12 + Flag(kit.Post is not null, 6) + Flag(IsRoofed(kit), 15)
        + Flag(mapProven, 35) + Flag(named, 20);

    public static string DescribeKit(Preset kit)
    {
        var parts = new List<string>(4);
        if (IsRoofed(kit)) parts.Add("roofed");
        if (WallSummary(kit) is { } walls) parts.Add(walls);
        if (CornerCount(kit) is > 0 and int c) parts.Add($"{c} corner{(c == 1 ? "" : "s")}");
        if (kit.Post is not null) parts.Add("post");
        if (!kit.Floors.IsEmpty) parts.Add($"{kit.Floors.Length} floor{(kit.Floors.Length == 1 ? "" : "s")}");
        return parts.Count == 0 ? "Empty kit" : string.Join(" · ", parts);
    }

    private static string? WallSummary(Preset kit) => (kit.AlongY is not null, kit.AlongX is not null) switch
    {
        (true, true) => $"/ + \\ ({kit.StepY}×{kit.StepX})",
        (true, false) => $"/ wall (step {kit.StepY})",
        (false, true) => $"\\ wall (step {kit.StepX})",
        (false, false) => null,
    };

    private static PresetUnit ForceOnGround(PresetUnit unit) =>
        new([.. unit.Pieces.Select(p => p.Thing is CoverObject c ? p with { Thing = c with { OnGround = true } } : p)], unit.BlockedCells);

    private static bool ContainsAny(string text, string[] words) => words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
    private static bool IsNatureProp(string key) => ContainsAny(Path.GetFileNameWithoutExtension(key), NatureBlacklist);
    private static bool HasStructuralName(string table, string key) =>
        ContainsAny($"{Path.GetFileNameWithoutExtension(table)} {Path.GetFileNameWithoutExtension(key)}", StructuralKeywords);
    private static bool HasFloorName(string key) => ContainsAny(key, ["floor", "tile", "pave", "slab"]);

    private static NameParts SplitName(string raw)
    {
        string s = raw.Trim();
        if (s.Length == 0) return new("", 0, false, '\0', PieceRole.Unknown);
        if (Path.GetExtension(s).ToLowerInvariant() is ".tga" or ".dds" or ".bmp" or ".png" or ".webp")
            s = Path.GetFileNameWithoutExtension(s);
        string work = StripParenDigits(StripTrailingToken(s));
        var (slice, stem) = StripSliceLetter(work);
        int numStart = stem.Length;
        while (numStart > 0 && char.IsAsciiDigit(stem[numStart - 1])) numStart--;
        bool hasNum = numStart < stem.Length && stem.Length - numStart <= 6;
        int number = hasNum && int.TryParse(stem.AsSpan(numStart), NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0;
        string prefix = (hasNum ? stem[..numStart] : stem).TrimEnd('_', '-', ' ', '.');
        return new(prefix.Length == 0 ? stem : prefix, number, hasNum, slice, MatchRoleHint(s.ToLowerInvariant()));
    }

    private static string StripParenDigits(string work) =>
        work.EndsWith(')') && work.LastIndexOf('(') is > 0 and int open && open + 1 < work.Length - 1
            && work.AsSpan(open + 1, work.Length - open - 2).ToArray().All(char.IsAsciiDigit)
            ? string.Concat(work.AsSpan(0, open).TrimEnd(" _-"), work.AsSpan(open + 1, work.Length - open - 2)) : work;

    private static (char Slice, string Stem) StripSliceLetter(string work) =>
        work.Length >= 3 && work[^1] is 'a' or 'b' or 'c' or 'A' or 'B' or 'C' && char.IsAsciiDigit(work[^2])
            ? (char.ToLowerInvariant(work[^1]), work[..^1]) : ('\0', work);

    private static PieceRole MatchRoleHint(string lower)
    {
        foreach (var (role, tokens) in RoleTokens)
            foreach (string tok in tokens)
                if (lower.EndsWith(tok, StringComparison.Ordinal)
                    && (lower.Length - tok.Length - 1 is < 0 || lower[lower.Length - tok.Length - 1] is '_' or '-' or ' ' or '.'))
                    return role;
        return PieceRole.Unknown;
    }

    private static string StripTrailingToken(string text) =>
        text.LastIndexOfAny(['_', '-', ' ']) is > 0 and int sep && StripTokens.Contains(text[(sep + 1)..].ToLowerInvariant())
            ? text[..sep].TrimEnd('_', '-', ' ') : text;

    private static string PrettifyName(string prefix, string fallbackKey, bool includeNumber, int number)
    {
        string clean = (string.IsNullOrWhiteSpace(prefix) ? Path.GetFileNameWithoutExtension(fallbackKey) : prefix).Replace('_', ' ').Trim();
        return includeNumber && number > 0 ? $"{clean} {number:00}" : clean;
    }

    private static double ColorDist(Silhouette a, Silhouette b)
    { double dr = a.R - b.R, dg = a.G - b.G, db = a.B - b.B; return Math.Sqrt(dr * dr + dg * dg + db * db); }

    private static int Median(List<int> values) { var s = values.Order().ToArray(); return s[s.Length / 2]; }
    private static string ItemKey(CoverObject c) => $"{GameText.PathKey(c.Ani.Value)}|{GameText.PathKey(c.Key.Value)}";
    private static string TableFromItemKey(string k) => k.IndexOf('|') is >= 0 and int bar ? k[..bar] : "";
    private static void AddCount<TKey>(Dictionary<TKey, int> d, TKey k, int delta) where TKey : notnull => d[k] = d.GetValueOrDefault(k) + delta;
    private static void AddStep(Dictionary<string, List<int>> d, string k, int s)
    { var l = d.TryGetValue(k, out var e) ? e : d[k] = []; if (l.Count < 250) l.Add(s); }
    private static void MergeSteps(Dictionary<string, List<int>> into, Dictionary<string, List<int>> from)
    { foreach (var (k, v) in from) foreach (int s in v) AddStep(into, k, s); }
    private static Dictionary<string, TVal> GetMap<TOuter, TVal>(Dictionary<TOuter, Dictionary<string, TVal>> d, TOuter k) where TOuter : notnull =>
        d.TryGetValue(k, out var m) ? m : d[k] = new(StringComparer.OrdinalIgnoreCase);
}
