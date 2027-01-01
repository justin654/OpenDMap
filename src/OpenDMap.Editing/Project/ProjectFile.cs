using System.Collections.Immutable;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// What an .odmap file holds: a ZIP. These files get shared, so nothing in them is trusted, and no folder of this computer goes in.
/// </summary>
internal sealed record ProjectFile(ProjectInfo Info, byte[] Map, byte[]? OtherData, byte[]? Original, byte[]? OriginalOtherData,
    ImmutableDictionary<string, byte[]> Files)
{
    private const int Format = 3, MaxEntries = 200_000; // 1 had no paint and nothing imported, 2 no water
    private const long MaxEntry = 256L << 20, MaxTotal = 1L << 30;
    private const string PaintFolder = "paint/", WaterFolder = "water/", FloodedPath = "water/cells.bin";
    private const string Tiles = "tiles.bin"; // in both folders; only MaxTotal limits it
    internal static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    public GroundPaint? Paint { get; init; }
    /// <summary>As <see cref="WaterCells.Pack"/> makes it. Null without water.</summary>
    public byte[]? Flooded { get; init; }
    public ImmutableArray<OwnThing> Own { get; init; } = [];
    public ImmutableArray<ServerSpawn> Spawns { get; init; } = [];
    public uint AmbientLight { get; init; } = 0xFFFFFFFF;

    /// <summary>What this version doesn't know is kept when saving.</summary>
    public ImmutableDictionary<string, byte[]> UnknownEntries { get; init; } = ImmutableDictionary<string, byte[]>.Empty;
    public Dictionary<string, JsonElement>? UnknownFields { get; init; }

    private sealed class Head
    {
        [JsonRequired] public int Format { get; init; }
        [JsonRequired] public Guid Id { get; init; }
        public required string Kind { get; init; }
        public required string Name { get; init; }
        public required string File { get; init; }
        public uint? Number { get; init; }
        [JsonRequired] public int PieceSize { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? AmbientLight { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public OwnThing[]? Own { get; init; }
        [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; init; }
    }

    /// <summary>Throws <see cref="GameFileException"/> if it would be too large to be opened again.</summary>
    public ArraySegment<byte> Pack()
    {
        var entries = new List<(string Path, byte[] Data)>();
        Add("project.json", JsonSerializer.SerializeToUtf8Bytes(new Head
        {
            Format = Paint?.Water is null ? 2 : Format,
            Id = Info.Id, Kind = Info.Kind.ToString().ToLowerInvariant(), Name = Info.Name, File = Info.File,
            Number = Info.Number, PieceSize = Info.PieceSize,
            AmbientLight = (AmbientLight & 0xFFFFFFu) == 0xFFFFFFu ? null : $"#{AmbientLight & 0xFFFFFFu:X6}",
            Own = Own.IsEmpty ? null : [.. Own], Unknown = UnknownFields,
        }, Options));
        Add("map.dmap", Map);
        Add("map.otherdata", OtherData);
        Add("original.dmap", Original);
        Add("original.otherdata", OriginalOtherData);
        AddPaint(PaintFolder, Paint);
        AddPaint(WaterFolder, Paint?.Water);
        Add(FloodedPath, Flooded);
        if (!Spawns.IsEmpty)
            Add("server.json", JsonSerializer.SerializeToUtf8Bytes(Spawns, Options));
        foreach (var (path, data) in Files)
            Add("files/" + path, data);
        foreach (var (path, data) in UnknownEntries)
            Add(path, data);

        long total = entries.Sum(e => (long)e.Data.Length);
        if (total > MaxTotal || entries.Count > MaxEntries || entries.Any(e => e.Data.Length > Most(e.Path)))
            throw TooLarge();
        // enough from the start: growing would take three times as much for a moment
        var result = new MemoryStream((int)total + 300 * entries.Count);
        using (var zip = new ZipArchive(result, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (path, bytes) in entries)
            {
                // these are packed already
                bool stored = path.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) || IsTiles(path);
                using var entry = zip.CreateEntry(path, stored ? CompressionLevel.NoCompression : CompressionLevel.Optimal).Open();
                entry.Write(bytes);
            }
        return result.Length <= MaxTotal && result.TryGetBuffer(out var all) ? all : throw TooLarge();

        void Add(string path, byte[]? data)
        {
            if (data is not null)
                entries.Add((path, data));
        }
        void AddPaint(string folder, GroundPaint? paint)
        {
            if (paint is null)
                return;
            var file = PaintFile.Of(paint);
            Add(folder + "paint.json", file.Head);
            Add(folder + Tiles, file.Tiles);
            Add(folder + "corners.bin", file.Corners);
        }
        GameFileException TooLarge() => new($"The project is too large: {total >> 20} MB of pictures.");
    }

    private static long Most(string path) => IsTiles(path) ? MaxTotal : MaxEntry;

    private static bool IsTiles(string path) => path.Equals(PaintFolder + Tiles, StringComparison.OrdinalIgnoreCase)
        || path.Equals(WaterFolder + Tiles, StringComparison.OrdinalIgnoreCase);

    /// <summary>Throws <see cref="GameFileException"/> with words for the user, whatever the bytes are.</summary>
    public static ProjectFile Unpack(ArraySegment<byte> data, string name, CancellationToken stop = default)
    {
        GameFileException Wrong(string what) => new($"{name} can't be opened: {what}.");
        try
        {
            using var zip = new ZipArchive(new MemoryStream(data.Array!, data.Offset, data.Count), ZipArchiveMode.Read);
            if (zip.Entries.Count > MaxEntries)
                throw Wrong("it holds too many files");
            long total = 0;

            var first = zip.GetEntry("project.json") ?? throw Wrong("it is not an OpenDMap project");
            var (info, head) = HeadIn(Read(first, ref total, Wrong, stop), Wrong);

            var entries = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in zip.Entries)
            {
                if (entry == first || entry.FullName.EndsWith('/') && entry.Length == 0) // a folder; other programs add those
                    continue;
                if (!IsInside(entry.FullName))
                    throw Wrong($"it holds a file with the forbidden name \"{entry.FullName}\"");
                if (entry.FullName.Equals(first.FullName, StringComparison.OrdinalIgnoreCase)
                    || !entries.TryAdd(entry.FullName, Read(entry, ref total, Wrong, stop)))
                    throw Wrong($"it holds {entry.FullName} twice");
            }
            byte[]? Take(string path) => entries.Remove(path, out byte[]? bytes) ? bytes : null;
            byte[] map = Take("map.dmap") ?? throw Wrong("it holds no map");
            byte[]? otherData = Take("map.otherdata"), original = Take("original.dmap"), originalOther = Take("original.otherdata");
            if (info.Kind == ProjectKind.New ? (original ?? originalOther) is not null : original is null)
                throw Wrong(info.Kind == ProjectKind.New ? "a new map can't have an original" : "the map it started from is missing");
            var files = ImmutableDictionary.CreateBuilder<string, byte[]>();
            foreach (string path in entries.Keys.Where(p => p.StartsWith("files/", StringComparison.OrdinalIgnoreCase)).ToList())
                files.Add(IsGround(path[6..], info) || OwnFiles.IsOurs(path[6..]) ? path[6..]
                    : throw Wrong($"it brings {path[6..]}, which doesn't belong to its map"), Take(path)!);
            GroundPaint? paint = TakePaint(PaintFolder, isWater: false), water = TakePaint(WaterFolder, isWater: true);
            byte[]? flooded = Take(FloodedPath);
            byte[]? spawnsJson = Take("server.json");
            ImmutableArray<ServerSpawn> spawns = [];
            if (spawnsJson is not null)
            {
                var rawSpawns = JsonSerializer.Deserialize<ServerSpawn?[]>(spawnsJson, ServerExporter.JsonOpts) ?? [];
                if (rawSpawns.Length > 50_000)
                    throw Damaged();
                spawns = [.. rawSpawns.OfType<ServerSpawn>().Select(s => s.Sanitize())];
            }
            if (water is null ? flooded is not null : water.Under != paint?.Under)
                throw Damaged();
            if (water is not null)
                paint = paint! with { Water = water };
            if (paint is { Under: { Blended: false, PieceSize: var size } } && size != info.PieceSize || head.Own?.All(IsPossible) == false)
                throw Damaged();
            return new(info, map, otherData, original, originalOther, files.ToImmutable())
            {
                Paint = paint, Flooded = flooded, Own = [.. head.Own ?? []], Spawns = spawns,
                AmbientLight = ParseAmbientHex(head.AmbientLight),
                UnknownEntries = entries.ToImmutableDictionary(), UnknownFields = head.Unknown,
            };

            GroundPaint? TakePaint(string folder, bool isWater)
            {
                byte[]? start = Take(folder + "paint.json"), tiles = Take(folder + Tiles), corners = Take(folder + "corners.bin");
                if (start is not null && tiles is not null)
                    return new PaintFile(start, tiles, corners).Read(stop, isWater);
                return (start ?? tiles ?? corners) is null ? null : throw Damaged();
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException or NotSupportedException or JsonException or ArgumentException
            or OverflowException)
        {
            throw Damaged();
        }

        GameFileException Damaged() => Wrong("the file is damaged");
    }

    private static byte[] Read(ZipArchiveEntry entry, ref long total, Func<string, GameFileException> wrong, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        // .NET never unpacks more than the length that an entry claims
        if (entry.Length < 0 || entry.Length > Most(entry.FullName) || (total += entry.Length) > MaxTotal)
            throw wrong("it is too large");
        byte[] bytes = new byte[entry.Length];
        using var stream = entry.Open();
        stream.ReadExactly(bytes);
        return Crc(bytes) == entry.Crc32 ? bytes : throw wrong($"{entry.FullName} in it is damaged"); // .NET 10 doesn't check it
    }

    private static (ProjectInfo Info, Head Head) HeadIn(byte[] json, Func<string, GameFileException> wrong)
    {
        using (var document = JsonDocument.Parse(json))
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("format", out var format)
                || format.ValueKind != JsonValueKind.Number || !format.TryGetInt32(out int number) || number < 1)
                throw wrong("it is not an OpenDMap project");
            else if (number > Format)
                throw new GameFileException("This project was made with a newer OpenDMap.");
        var head = JsonSerializer.Deserialize<Head>(json, Options)!;
        ProjectKind kind = head.Kind switch
        {
            "change" => ProjectKind.Change,
            "copy" => ProjectKind.Copy,
            "new" => ProjectKind.New,
            _ => throw wrong($"it is of an unknown kind, \"{head.Kind}\""),
        };
        var info = new ProjectInfo(head.Id, kind, head.Name, head.File, head.Number, head.PieceSize);
        if (Problem(info) is { } problem)
            throw wrong(problem);
        return (info, head);
    }

    private static bool IsPossible(OwnThing thing)
    {
        if (thing is not { Files.IsDefaultOrEmpty: false, FrameTime: >= 0 } || string.IsNullOrWhiteSpace(thing.Name)
            || !thing.Files.All(f => Is(f, thing.Kind == OwnKind.Background ? FileRole.Ground : FileRole.Picture)))
            return false;
        return thing.Kind == OwnKind.Object ? Is(thing.Table, FileRole.Table) && new FixedText(128, thing.Name).Value == thing.Name
            : thing is { Table: null, Files.Length: 1 };

        static bool Is(string? path, FileRole role) => path is not null && OwnFiles.IsOurs(path) && OwnFiles.RoleOf(path) == role;
    }

    public static string GroundPath(string name) => $"map/puzzle/{name}.pul";
    public static bool IsGround(string path, ProjectInfo info) => GameText.PathKey(path) == GameText.PathKey(GroundPath(info.Name));

    /// <summary>
    /// Asked when a project is made as well as when one is opened, so that nothing can be saved that can't be opened again.
    /// </summary>
    public static string? Problem(ProjectInfo info) =>
        !IsFileName(info.Name) || GameText.PathKey(info.File) is var file && file != GameText.PathKey($"map/map/{info.Name}.dmap")
            && file != GameText.PathKey($"map/map/{info.Name}.7z")
            ? $"\"{info.File}\" is not a map in map/map"
        : info.PieceSize is not (128 or 256) ? $"its ground can't have pieces of {info.PieceSize} pixels"
        : info.Kind != ProjectKind.Change && info.Number is null ? "its map has no number" : null;

    /// <summary>One plain file name that means the same on every system.</summary>
    private static bool IsFileName(string name) => name.Length is > 0 and <= 100 && name == name.Trim(' ', '.')
        && !name.Any(c => char.IsControl(c) || @"/\:*?""<>|".Contains(c)) && !IsDevice(name);

    /// <summary>Windows keeps these names for itself, whatever stands behind a dot.</summary>
    public static bool IsDevice(string name) => name.Split('.')[0].TrimEnd().ToLowerInvariant() is "con" or "prn" or "aux" or "nul"
        or ['c', 'o', 'm', >= '0' and <= '9'] or ['l', 'p', 't', >= '0' and <= '9'];

    /// <summary>A relative path that can't lead out of its folder.</summary>
    private static bool IsInside(string path) => path.Length > 0 && path.IndexOfAny([':', '\\', '\0']) < 0
        && path.Split('/').All(part => part is not ("" or "." or ".."));

    private static uint Crc(byte[] data)
    {
        uint crc = ~0u;
        foreach (byte b in data)
            crc = CrcTable[(byte)crc ^ b] ^ crc >> 8;
        return ~crc;
    }

    private static readonly uint[] CrcTable = [.. Enumerable.Range(0, 256)
        .Select(i => Enumerable.Range(0, 8).Aggregate((uint)i, (c, _) => (c & 1) != 0 ? 0xEDB88320 ^ c >> 1 : c >> 1))];

    public static byte[] Load(string path) => new FileInfo(path).Length <= MaxTotal ? File.ReadAllBytes(path)
        : throw new GameFileException($"{Path.GetFileName(path)} can't be opened: it is too large.");

    private static uint ParseAmbientHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return 0xFFFFFFFFu;
        string clean = hex.Trim().TrimStart('#');
        if (clean.Length == 6 && uint.TryParse(clean, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out uint rgb))
            return 0xFF000000u | rgb;
        if (clean.Length == 8 && uint.TryParse(clean, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out uint argb))
            return 0xFF000000u | (argb & 0xFFFFFFu);
        return 0xFFFFFFFFu;
    }

    public static ProjectInfo? TryInfo(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            if (zip.GetEntry("project.json") is not { Length: >= 0 and <= 1 << 20 } entry)
                return null;
            long total = 0;
            return HeadIn(Read(entry, ref total, what => new(what), default), what => new(what)).Info;
        }
        catch
        {
            return null;
        }
    }
}
