using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenDMap.Editing;

public enum ServerSpawnKind
{
    Npc,
    Generator,
    Passway,
    Revive,
}

/// <summary>
/// Editor-side server planning marker (NPC, Monster Generator spawn box, Portal Passway target, or Revive spot) persisted in .odmap
/// projects and exportable to MySQL SQL (cq_npc / cq_generator / cq_passway), JSON, or CSV.
/// </summary>
public sealed record ServerSpawn : Formats.MapThing
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public ServerSpawnKind Kind { get; init; } = ServerSpawnKind.Npc;
    public string Name { get; init; } = "New NPC";
    public int EntityId { get; init; }
    /// <summary>NPC lookface/mesh, or Monster cq_monstertype ID for Generator, or Exit portal index for Passway.</summary>
    public int TypeOrLook { get; init; } = 1000;
    /// <summary>NPC type (e.g. 2 = Shopkeeper / Talker), or max monsters per generator.</summary>
    public int SubTypeOrCount { get; init; } = 2;
    /// <summary>Facing direction (0..7) for NPC, or respawn rest seconds for Generator.</summary>
    public int DirectionOrRest { get; init; } = 60;
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; } = 1;
    public int Height { get; init; } = 1;
    /// <summary>Destination map ID and cell for Passway / Revive.</summary>
    public uint TargetMapId { get; init; } = 1002;
    public int TargetX { get; init; } = 430;
    public int TargetY { get; init; } = 380;

    /// <summary>Clamps and sanitizes fields loaded from untrusted or hand-edited JSON.</summary>
    public ServerSpawn Sanitize()
    {
        string cleanName = string.IsNullOrWhiteSpace(Name) ? "Spawn" : Name.Trim();
        if (cleanName.Length > 64)
            cleanName = cleanName[..64];
        return this with
        {
            Id = Id == Guid.Empty ? Guid.NewGuid() : Id,
            Kind = Enum.IsDefined(Kind) ? Kind : ServerSpawnKind.Npc,
            Name = cleanName,
            EntityId = Math.Max(0, EntityId),
            TypeOrLook = Math.Max(0, TypeOrLook),
            SubTypeOrCount = Math.Max(0, SubTypeOrCount),
            DirectionOrRest = Math.Max(0, DirectionOrRest),
            X = Math.Clamp(X, 0, Formats.DMapFile.MaxSize),
            Y = Math.Clamp(Y, 0, Formats.DMapFile.MaxSize),
            Width = Math.Clamp(Width, 1, Formats.DMapFile.MaxSize),
            Height = Math.Clamp(Height, 1, Formats.DMapFile.MaxSize),
            TargetX = Math.Clamp(TargetX, 0, Formats.DMapFile.MaxSize),
            TargetY = Math.Clamp(TargetY, 0, Formats.DMapFile.MaxSize),
        };
    }
}

public enum ServerExportFormat
{
    Sql,
    Json,
    Csv,
}

public static class ServerExporter
{
    internal static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static string Format(IReadOnlyList<ServerSpawn> spawns, uint mapId, string mapName, ServerExportFormat format,
        uint ambientLight = 0xFFFFFFFF) =>
        format switch
        {
            ServerExportFormat.Json => ToJson(spawns, mapId, mapName, ambientLight),
            ServerExportFormat.Csv => ToCsv(spawns, mapId),
            _ => ToSql(spawns, mapId, mapName, ambientLight),
        };

    public static string ToSql(IReadOnlyList<ServerSpawn> spawns, uint mapId, string mapName, uint ambientLight = 0xFFFFFFFF)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"-- OpenDMap Server Export for {SqlSafe(mapName)} (MapId {mapId})");
        sb.AppendLine();

        if ((ambientLight & 0xFFFFFFu) != 0xFFFFFFu)
        {
            uint cqColor = 0xFF000000u | (ambientLight & 0xFFFFFFu);
            sb.AppendLine("-- Map Ambient Lighting (cq_map)");
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"UPDATE `cq_map` SET `color` = 0x{cqColor:X8} WHERE `id` = {mapId};"));
            sb.AppendLine();
        }

        var npcs = spawns.Where(s => s.Kind == ServerSpawnKind.Npc).ToArray();
        if (npcs.Length > 0)
        {
            sb.AppendLine("-- NPCs (cq_npc)");
            int nextNpcId = 100_000 + (int)(mapId % 10_000) * 100;
            foreach (var n in npcs)
            {
                int id = n.EntityId > 0 ? n.EntityId : nextNpcId++;
                int look = n.TypeOrLook * 10 + Math.Clamp(n.DirectionOrRest, 0, 7);
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"INSERT INTO `cq_npc` (`id`, `name`, `type`, `lookface`, `mapid`, `cellx`, `celly`) VALUES "
                    + $"({id}, '{SqlSafe(n.Name)}', {n.SubTypeOrCount}, {look}, {mapId}, {n.X}, {n.Y});"));
            }
            sb.AppendLine();
        }

        var gens = spawns.Where(s => s.Kind == ServerSpawnKind.Generator).ToArray();
        if (gens.Length > 0)
        {
            sb.AppendLine("-- Monster Spawns (cq_generator)");
            int nextGenId = 200_000 + (int)(mapId % 10_000) * 100;
            foreach (var g in gens)
            {
                int id = g.EntityId > 0 ? g.EntityId : nextGenId++;
                int cx = Math.Max(1, g.Width), cy = Math.Max(1, g.Height);
                int count = Math.Max(1, g.SubTypeOrCount);
                int rest = Math.Max(1, g.DirectionOrRest);
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"INSERT INTO `cq_generator` (`id`, `mapid`, `bound_x`, `bound_y`, `bound_cx`, `bound_cy`, `max_per_gen`, `rest_secs`, `npctype`) VALUES "
                    + $"({id}, {mapId}, {g.X}, {g.Y}, {cx}, {cy}, {count}, {rest}, {g.TypeOrLook}); -- {SqlSafe(g.Name)}"));
            }
            sb.AppendLine();
        }

        var portals = spawns.Where(s => s.Kind == ServerSpawnKind.Passway).ToArray();
        if (portals.Length > 0)
        {
            sb.AppendLine("-- Portals / Exits (cq_passway)");
            foreach (var p in portals)
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"INSERT INTO `cq_passway` (`mapid`, `passway_idx`, `target_mapid`, `target_x`, `target_y`) VALUES "
                    + $"({mapId}, {p.TypeOrLook}, {p.TargetMapId}, {p.TargetX}, {p.TargetY}); -- {SqlSafe(p.Name)} at ({p.X}, {p.Y})"));
            sb.AppendLine();
        }

        var revives = spawns.Where(s => s.Kind == ServerSpawnKind.Revive).ToArray();
        if (revives.Length > 0)
        {
            sb.AppendLine("-- Revive / Spawn Points");
            foreach (var r in revives)
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"UPDATE `cq_map` SET `portal0_x` = {r.X}, `portal0_y` = {r.Y}, `reborn_map` = {r.TargetMapId} WHERE `id` = {mapId}; -- {SqlSafe(r.Name)}"));
        }

        return sb.ToString().TrimEnd() + Environment.NewLine;
    }

    public static string ToJson(IReadOnlyList<ServerSpawn> spawns, uint mapId, string mapName, uint ambientLight = 0xFFFFFFFF) =>
        (ambientLight & 0xFFFFFFu) == 0xFFFFFFu
            ? JsonSerializer.Serialize(new { MapId = mapId, MapName = mapName, Spawns = spawns }, JsonOpts)
            : JsonSerializer.Serialize(new { MapId = mapId, MapName = mapName, AmbientLight = $"#{ambientLight & 0xFFFFFFu:X6}", Spawns = spawns }, JsonOpts);

    public static string ToCsv(IReadOnlyList<ServerSpawn> spawns, uint mapId)
    {
        var sb = new StringBuilder();
        sb.AppendLine("MapId,Kind,EntityId,Name,X,Y,Width,Height,TypeOrLook,CountOrSubType,DirectionOrRest,TargetMapId,TargetX,TargetY");
        foreach (var s in spawns)
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"{mapId},{s.Kind},{s.EntityId},\"{s.Name.Replace("\"", "\"\"")}\",{s.X},{s.Y},{s.Width},{s.Height},"
                + $"{s.TypeOrLook},{s.SubTypeOrCount},{s.DirectionOrRest},{s.TargetMapId},{s.TargetX},{s.TargetY}"));
        return sb.ToString();
    }

    private static string SqlSafe(string text) => text.Replace("\\", "\\\\").Replace("'", "''").Replace("\r", " ").Replace("\n", " ");
}
