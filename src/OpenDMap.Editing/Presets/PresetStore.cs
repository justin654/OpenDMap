using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>Reads and writes presets as clean, shareable JSON files.</summary>
public static class PresetStore
{
    public const long MaxImportBytes = 16L << 20;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private sealed class PackDto
    {
        public int Format { get; set; } = 1;
        public List<PresetDto>? Presets { get; set; }
    }

    private sealed class PresetDto
    {
        public Guid Id { get; set; }
        public string? Name { get; set; }
        public PresetKind Kind { get; set; }
        public UnitDto? Prefab { get; set; }
        public UnitDto? AlongX { get; set; }
        public int StepX { get; set; } = 1;
        public UnitDto? AlongY { get; set; }
        public int StepY { get; set; } = 1;
        public UnitDto? CornerTop { get; set; }
        public UnitDto? CornerRight { get; set; }
        public UnitDto? CornerBottom { get; set; }
        public UnitDto? CornerLeft { get; set; }
        public UnitDto? Post { get; set; }
        public List<UnitDto>? Floors { get; set; }
        public int FloorStepX { get; set; } = 1;
        public int FloorStepY { get; set; } = 1;
        public bool Blocks { get; set; } = true;
    }

    private sealed class UnitDto
    {
        public List<PieceDto>? Pieces { get; set; }
        public List<int[]>? Blocked { get; set; }
        public int[]? Joints { get; set; }
    }

    private sealed class PieceDto
    {
        public string? Type { get; set; }
        public int DX { get; set; }
        public int DY { get; set; }
        // CoverObject
        public string? Ani { get; set; }
        public string? Key { get; set; }
        public bool? OnGround { get; set; }
        public int? BaseWidth { get; set; }
        public int? BaseHeight { get; set; }
        public int? OffsetX { get; set; }
        public int? OffsetY { get; set; }
        public int? FrameInterval { get; set; }
        public int? Extra { get; set; }
        // SceneObject / SoundObject
        public string? File { get; set; }
        public int? Range { get; set; }
        public int? Volume { get; set; }
        // EffectObject
        public string? Effect { get; set; }
    }

    public static List<Preset> LoadOrEmpty(string path)
    {
        try
        {
            return File.Exists(path) ? ReadBytes(File.ReadAllBytes(path)) : [];
        }
        catch (Exception e) when (FileProblems.OnDisk(e) || e is JsonException or GameFileException)
        {
            return [];
        }
    }

    public static void Save(string path, IEnumerable<Preset> presets)
    {
        try
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } dir)
                Directory.CreateDirectory(dir);
            UserFiles.Replace(path, WriteBytes(presets));
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
        }
    }

    public static void ExportFile(string path, IEnumerable<Preset> presets) =>
        UserFiles.SaveAtomic(path, WriteBytes(presets));

    public static List<Preset> ImportFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                throw new GameFileException($"{Path.GetFileName(path)} could not be opened: the file isn't there.");
            if (info.Length > MaxImportBytes)
                throw new GameFileException($"{Path.GetFileName(path)} is too large to be a preset file.");
            return ReadBytes(File.ReadAllBytes(path));
        }
        catch (GameFileException)
        {
            throw;
        }
        catch (Exception e) when (FileProblems.OnDisk(e) || e is JsonException or ArgumentException or NotSupportedException)
        {
            string reason = e is JsonException ? "it is not a valid preset file" : UserFiles.Why(e);
            throw new GameFileException($"{Path.GetFileName(path)} could not be imported: {reason}.");
        }
    }

    public static byte[] WriteBytes(IEnumerable<Preset> presets) =>
        JsonSerializer.SerializeToUtf8Bytes(new PackDto { Presets = [.. presets.Select(ToDto)] }, JsonOptions);

    public static List<Preset> ReadBytes(ReadOnlySpan<byte> utf8)
    {
        var pack = JsonSerializer.Deserialize<PackDto>(utf8, JsonOptions);
        if (pack?.Presets is null)
            throw new GameFileException("This file holds no presets.");
        return [.. pack.Presets.Select(FromDto).OfType<Preset>().Where(p => !p.IsEmpty)];
    }

    private static PresetDto ToDto(Preset p) => new()
    {
        Id = p.Id,
        Name = p.Name,
        Kind = p.Kind,
        Prefab = ToUnitDto(p.Prefab),
        AlongX = ToUnitDto(p.AlongX),
        StepX = Math.Clamp(p.StepX, 1, 32),
        AlongY = ToUnitDto(p.AlongY),
        StepY = Math.Clamp(p.StepY, 1, 32),
        CornerTop = ToUnitDto(p.CornerTop),
        CornerRight = ToUnitDto(p.CornerRight),
        CornerBottom = ToUnitDto(p.CornerBottom),
        CornerLeft = ToUnitDto(p.CornerLeft),
        Post = ToUnitDto(p.Post),
        Floors = p.Floors.IsDefaultOrEmpty ? null : [.. p.Floors.Select(ToUnitDto).OfType<UnitDto>()],
        FloorStepX = Math.Clamp(p.FloorStepX, 1, 32),
        FloorStepY = Math.Clamp(p.FloorStepY, 1, 32),
        Blocks = p.Blocks,
    };

    private static UnitDto? ToUnitDto(PresetUnit? unit) => unit is null || unit.IsEmpty ? null : new()
    {
        Pieces = [.. unit.Pieces.Select(ToPieceDto)],
        Blocked = unit.BlockedCells.IsEmpty ? null : [.. unit.BlockedCells.Select(c => (int[])[c.DX, c.DY])],
        Joints = unit.Joints is { } j ? [j.LeftX, j.LeftY, j.RightX, j.RightY, j.StridePx] : null,
    };

    private static PieceDto ToPieceDto(PresetPiece piece) => piece.Thing switch
    {
        CoverObject c => new()
        {
            Type = "picture", DX = piece.DX, DY = piece.DY,
            Ani = c.Ani.Value, Key = c.Key.Value, OnGround = c.OnGround ? true : null,
            BaseWidth = c.BaseWidth, BaseHeight = c.BaseHeight,
            OffsetX = c.OffsetX, OffsetY = c.OffsetY, FrameInterval = c.FrameInterval,
            Extra = c.Extra != 0 ? c.Extra : null,
        },
        SceneObject s => new() { Type = "scene", DX = piece.DX, DY = piece.DY, File = s.File.Value },
        EffectObject e => new() { Type = "effect", DX = piece.DX, DY = piece.DY, Effect = e.Name.Value },
        SoundObject s => new() { Type = "sound", DX = piece.DX, DY = piece.DY, File = s.File.Value, Range = s.Range, Volume = s.Volume },
        _ => new() { Type = "unknown" },
    };

    private static Preset? FromDto(PresetDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Name))
            return null;
        return new()
        {
            Id = dto.Id == Guid.Empty ? Guid.NewGuid() : dto.Id,
            Name = dto.Name.Trim(),
            Kind = Enum.IsDefined(dto.Kind) ? dto.Kind : PresetKind.Prefab,
            Prefab = FromUnitDto(dto.Prefab) ?? PresetUnit.Empty,
            AlongX = FromUnitDto(dto.AlongX),
            StepX = Math.Clamp(dto.StepX, 1, 32),
            AlongY = FromUnitDto(dto.AlongY),
            StepY = Math.Clamp(dto.StepY, 1, 32),
            CornerTop = FromUnitDto(dto.CornerTop),
            CornerRight = FromUnitDto(dto.CornerRight),
            CornerBottom = FromUnitDto(dto.CornerBottom),
            CornerLeft = FromUnitDto(dto.CornerLeft),
            Post = FromUnitDto(dto.Post),
            Floors = dto.Floors is null ? [] : [.. dto.Floors.Select(FromUnitDto).OfType<PresetUnit>()],
            FloorStepX = Math.Clamp(dto.FloorStepX, 1, 32),
            FloorStepY = Math.Clamp(dto.FloorStepY, 1, 32),
            Blocks = dto.Blocks,
        };
    }

    private static PresetUnit? FromUnitDto(UnitDto? dto)
    {
        if (dto?.Pieces is null)
            return null;
        PresetPiece[] pieces = [.. dto.Pieces.Select(FromPieceDto).OfType<PresetPiece>()];
        if (pieces.Length == 0)
            return null;
        (int DX, int DY)[] blocked = dto.Blocked is null ? []
            : [.. dto.Blocked.Where(b => b is { Length: 2 }).Select(b => (b[0], b[1]))];
        WallJoints? joints = dto.Joints is [var lx, var ly, var rx, var ry, .. var rest] && rx >= lx
            ? new(lx, ly, rx, ry, rest is [var sp, ..] ? Math.Max(0, sp) : 0)
            : null;
        return new([.. pieces], [.. blocked], joints);
    }

    private static PresetPiece? FromPieceDto(PieceDto dto)
    {
        try
        {
            int dx = Math.Clamp(dto.DX, -2048, 2048), dy = Math.Clamp(dto.DY, -2048, 2048);
            MapObject? thing = dto.Type switch
            {
                "picture" when !string.IsNullOrWhiteSpace(dto.Ani) && !string.IsNullOrWhiteSpace(dto.Key) => new CoverObject
                {
                    Ani = new(260, dto.Ani), Key = new(128, dto.Key), OnGround = dto.OnGround == true,
                    BaseWidth = Math.Clamp(dto.BaseWidth ?? 1, 0, 999), BaseHeight = Math.Clamp(dto.BaseHeight ?? 1, 0, 999),
                    OffsetX = dto.OffsetX ?? 0, OffsetY = dto.OffsetY ?? 0,
                    FrameInterval = Math.Clamp(dto.FrameInterval ?? 100, 0, 999999), Extra = dto.Extra ?? 0,
                },
                "scene" when !string.IsNullOrWhiteSpace(dto.File) => new SceneObject { File = new(260, dto.File) },
                "effect" when !string.IsNullOrWhiteSpace(dto.Effect) => new EffectObject { Name = new(64, dto.Effect) },
                "sound" when !string.IsNullOrWhiteSpace(dto.File) => new SoundObject
                {
                    File = new(260, dto.File), Range = Math.Clamp(dto.Range ?? 800, 0, 999999),
                    Volume = Math.Clamp(dto.Volume ?? 80, 0, 999999),
                },
                _ => null,
            };
            return thing is null ? null : new(thing, dx, dy);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
