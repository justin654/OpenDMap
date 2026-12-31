using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;

namespace OpenDMap.Formats;

/// <summary>One 3D mesh + texture part of a Conquer Online NPC or Monster.</summary>
public sealed record ActorMeshPart(
    string ShapeId,
    string TextureId,
    int Asb = 5,
    int Adb = 6);

/// <summary>A Conquer Online NPC definition from ini/npc (.ini/.json), ini/NpcX.ini, or ini/TerrainNpc (.ini/.json).</summary>
public sealed record NpcDefinition(
    int TypeId,
    string Name,
    int SimpleObjId,
    string? StandbyMotionId,
    int ZoomPercent = 100,
    ImmutableArray<string> TerrainScenes = default,
    string? EffectName = null,
    ImmutableArray<ActorMeshPart> CustomParts = default)
{
    public bool IsTerrainScene => !TerrainScenes.IsDefaultOrEmpty;
    public bool IsDummyClickBox => SimpleObjId is 9970 or 9971;
}

/// <summary>A Conquer Online 3D Monster model definition correlated from ini/armor (.ini/.dbc) and ini/monster (.ini/.json).</summary>
public sealed record MonsterDefinition(
    int MonsterTypeId,
    int Lookface,
    string Name,
    int Level,
    int ZoomPercent,
    ImmutableArray<ActorMeshPart> Parts,
    string? StandbyMotionId);

/// <summary>
/// Reads Conquer Online's 3D NPC and Monster mesh catalogs across classic (.ini), modern (.dbc: RSDB/SIMO/MESH), and JSON clients:
/// ini/npc (.ini/.json), ini/NpcX.ini, ini/TerrainNpc (.ini/.json), ini/monster (.ini/.json),
/// ini/3DSimpleObj (.ini/.dbc/.json), ini/armor (.ini/.dbc), ini/armet (.ini/.dbc), ini/head (.ini/.dbc),
/// ini/3DObj (.ini/.dbc/.json), ini/3DTexture (.ini/.dbc/.json), and ini/3DMotion (.ini/.dbc/.json).
/// </summary>
public sealed class NpcTable
{
    private readonly Dictionary<int, NpcDefinition> npcsByType = [];
    private readonly Dictionary<int, NpcDefinition> npcsBySimpleObj = [];
    private readonly Dictionary<int, NpcDefinition> terrainNpcs = [];
    private readonly Dictionary<int, MonsterDefinition> monstersByType = [];
    private readonly Dictionary<int, MonsterDefinition> monstersByLook = [];
    private readonly Dictionary<int, ImmutableArray<ActorMeshPart>> simpleObjs = [];
    private readonly Dictionary<string, string> shapes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> textures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> motions = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<NpcDefinition> Npcs { get; private set; } = [];
    public IReadOnlyList<MonsterDefinition> Monsters { get; private set; } = [];

    public string? FindShape(string id) => shapes.GetValueOrDefault(NormalizeId(id));
    public string? FindTexture(string id) => textures.GetValueOrDefault(NormalizeId(id));
    public string? FindMotion(string? id) => string.IsNullOrWhiteSpace(id) ? null : motions.GetValueOrDefault(NormalizeId(id));
    public ImmutableArray<ActorMeshPart> FindSimpleObjParts(int simpleObjId) =>
        simpleObjs.TryGetValue(simpleObjId, out var parts) ? parts : [];

    /// <summary>Resolves an NPC by its NpcType ID (or TerrainNpc negative/offset ID, or raw SimpleObjID fallback).</summary>
    public NpcDefinition? FindNpc(int typeOrLook, int subType = 0)
    {
        if (typeOrLook < 0 && terrainNpcs.TryGetValue(-typeOrLook, out var negTerrain))
            return negTerrain;
        if (subType is 16 or 17 or 21 or 26 && terrainNpcs.TryGetValue(typeOrLook, out var byTerrainSub))
            return byTerrainSub;
        if (npcsByType.TryGetValue(typeOrLook, out var direct))
            return direct;
        if (typeOrLook >= 10 && npcsByType.TryGetValue(typeOrLook / 10, out var fromLookface))
            return fromLookface;
        if (npcsBySimpleObj.TryGetValue(typeOrLook, out var bySimple))
            return bySimple;
        if (terrainNpcs.TryGetValue(typeOrLook, out var terrainFallback))
            return terrainFallback;
        return null;
    }

    /// <summary>Resolves a Monster by either its cq_monstertype ID (e.g. 1 = Pheasant) or its 3-digit Lookface (e.g. 201 = Pheasant).</summary>
    public MonsterDefinition? FindMonster(int typeOrLook)
    {
        if (monstersByType.TryGetValue(typeOrLook, out var byType))
            return byType;
        if (monstersByLook.TryGetValue(typeOrLook, out var byLook))
            return byLook;
        if (typeOrLook is > 0 and < 100 && monstersByLook.TryGetValue(200 + typeOrLook, out var plus200))
            return plus200;
        return null;
    }

    public static NpcTable Read(Func<string, byte[]?> read)
    {
        var table = new NpcTable();

        ReadCatalog(read, ["ini/3DObj.ini", "ini/3DObj.dbc", "ini/3DObj.json"], table.shapes);
        ReadCatalog(read, ["ini/3DTexture.ini", "ini/3DTexture.dbc", "ini/3DTexture.json"], table.textures);
        ReadCatalog(read, ["ini/3DMotion.ini", "ini/3DMotion.dbc", "ini/3DMotion.json"], table.motions);

        if (read("ini/3DSimpleObj.ini") is { } simpleIni)
            ReadSimpleObjIni(simpleIni, table.simpleObjs);
        if (read("ini/3DSimpleObj.dbc") is { } simpleDbc)
            ReadSimoDbc(simpleDbc, table.simpleObjs);
        if (read("ini/3DSimpleObj.json") is { } simpleJson)
            ReadSimpleObjJson(simpleJson, table.simpleObjs);

        if (read("ini/npc.ini") is { } npcIni)
            ReadNpcIni(npcIni, table.npcsByType);
        if (read("ini/npc.json") is { } npcJson)
            ReadNpcJson(npcJson, table.npcsByType);

        // Read armor / armet / head mesh tables (.ini + .dbc + Conquer 7000+ ini/c3.wdb) for Monsters and NpcX dressed NPCs
        var armorTable = new Dictionary<long, ImmutableArray<ActorMeshPart>>();
        if (read("ini/armor.ini") is { } armorIni)
            ReadMeshTableIni(armorIni, armorTable);
        if (read("ini/armor.dbc") is { } armorDbc)
            ReadMeshTableDbc(armorDbc, armorTable);

        var armetTable = new Dictionary<long, ImmutableArray<ActorMeshPart>>();
        var headTable = new Dictionary<long, ImmutableArray<ActorMeshPart>>();

        if (read("ini/c3.wdb") is { } wdb)
            WdbArchive.ReadForActors(wdb, table.shapes, table.textures, table.motions, table.simpleObjs,
                armorTable, armetTable, headTable);

        var npcXLooks = new HashSet<int>();
        if (read("ini/NpcX.ini") is { } npcXIni)
        {
            if (read("ini/armet.ini") is { } armetIni)
                ReadMeshTableIni(armetIni, armetTable);
            if (read("ini/armet.dbc") is { } armetDbc)
                ReadMeshTableDbc(armetDbc, armetTable);

            if (read("ini/head.ini") is { } headIni)
                ReadMeshTableIni(headIni, headTable);
            if (read("ini/head.dbc") is { } headDbc)
                ReadMeshTableDbc(headDbc, headTable);

            ReadNpcXIni(npcXIni, armorTable, armetTable, headTable, table, npcXLooks);
        }

        foreach (var npc in table.npcsByType.Values)
            if (npc.SimpleObjId > 0 && !npc.IsDummyClickBox)
                table.npcsBySimpleObj.TryAdd(npc.SimpleObjId, npc);

        if (read("ini/TerrainNpc.ini") is { } tNpcIni)
            ReadTerrainNpcIni(tNpcIni, table.terrainNpcs);
        if (read("ini/TerrainNpc.json") is { } tNpcJson)
            ReadTerrainNpcJson(tNpcJson, table.terrainNpcs);

        var allNpcs = new List<NpcDefinition>(table.npcsByType.Count + table.terrainNpcs.Count);
        allNpcs.AddRange(table.npcsByType.Values.OrderBy(n => n.TypeId));
        foreach (var tn in table.terrainNpcs.Values.OrderBy(t => t.TypeId))
            allNpcs.Add(table.npcsByType.ContainsKey(tn.TypeId) ? tn with { TypeId = -tn.TypeId } : tn);
        table.Npcs = allNpcs;

        // Build Monster catalog from 9-digit >= 100_000_000 entries in armorTable + 3DObj
        var armorMonsters = new Dictionary<int, ImmutableArray<ActorMeshPart>>();
        foreach (var (fullId, parts) in armorTable)
            if (fullId >= 100_000_000L && fullId % 1_000_000L == 0)
                armorMonsters[(int)(fullId / 1_000_000L)] = parts;

        foreach (var (shapeKey, shapePath) in table.shapes)
        {
            if (shapeKey.Length == 9 && shapeKey.EndsWith("000000", StringComparison.Ordinal)
                && long.TryParse(shapeKey, NumberStyles.Integer, CultureInfo.InvariantCulture, out long fullId)
                && fullId >= 100_000_000L
                && shapePath.Contains("monster", StringComparison.OrdinalIgnoreCase))
            {
                int look = (int)(fullId / 1_000_000L);
                if (!armorMonsters.ContainsKey(look))
                    armorMonsters[look] = [new(shapeKey, shapeKey)];
            }
        }

        var monsterInfos = new Dictionary<int, (string Name, int Level, int Zoom)>();
        if (read("ini/Monster.ini") is { } monIni)
            ReadMonsterInfoIni(monIni, monsterInfos);
        if (read("ini/monster.json") is { } monJson)
            ReadMonsterInfoJson(monJson, monsterInfos);

        var allMonsters = new List<MonsterDefinition>(armorMonsters.Count);
        foreach (var (look, parts) in armorMonsters.OrderBy(kv => kv.Key))
        {
            if (!parts.Any(p => table.FindShape(p.ShapeId) is not null))
                continue;

            // Skip NpcX statue/human body templates (e.g. Look=500..520 pointing to human armor shapes) unless explicitly in monsterInfos
            if (npcXLooks.Contains(look) && !monsterInfos.ContainsKey(look)
                && !parts.Any(p => table.FindShape(p.ShapeId) is { } sp
                    && (sp.Contains("monster", StringComparison.OrdinalIgnoreCase) || sp.Contains("ghost", StringComparison.OrdinalIgnoreCase))))
                continue;

            int monTypeId = look;
            string name = $"Monster {look}";
            int level = 1, zoom = 100;

            if (monsterInfos.TryGetValue(look, out var directInfo))
            {
                monTypeId = look;
                (name, level, zoom) = directInfo;
            }
            else if (look is > 200 and < 300 && !monsterInfos.ContainsKey(200) && monsterInfos.TryGetValue(look - 200, out var classicInfo))
            {
                monTypeId = look - 200;
                (name, level, zoom) = classicInfo;
            }

            string standbyKey = (look * 1_000_000L + 100L).ToString(CultureInfo.InvariantCulture);
            string? motionId = table.FindMotion(standbyKey) is not null ? standbyKey : null;
            var def = new MonsterDefinition(monTypeId, look, name, level, Math.Clamp(zoom, 25, 300), parts, motionId);
            allMonsters.Add(def);
            table.monstersByLook[look] = def;
            table.monstersByType.TryAdd(monTypeId, def);
        }

        table.Monsters = allMonsters;
        return table;
    }

    private static void ReadCatalog(Func<string, byte[]?> read, ReadOnlySpan<string> paths, Dictionary<string, string> target)
    {
        foreach (string path in paths)
            if (read(path) is { } data)
            {
                if (path.EndsWith(".dbc", StringComparison.OrdinalIgnoreCase))
                    ReadRsdb(data, target);
                else
                    ReadIdMap(data, path.EndsWith(".json", StringComparison.OrdinalIgnoreCase), target);
            }
    }

    /// <summary>
    /// Reads Conquer Online RSDB binary string tables (3DObj.dbc, 3DTexture.dbc, 3DEffectObj.dbc, 3DMotion.dbc),
    /// auto-detecting 8-byte (uint32 ID) vs 12-byte (uint64 ID) entry strides.
    /// </summary>
    public static void ReadRsdb(byte[] data, Dictionary<string, string> target)
    {
        if (data.Length < 16 || !data.AsSpan(0, 4).SequenceEqual("RSDB"u8))
            return;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        if (count == 0)
            return;

        long tableEnd8 = 8L + (long)count * 8L;
        long tableEnd12 = 8L + (long)count * 12L;
        bool wide64;
        if (data.Length >= 20 && tableEnd12 <= data.Length
            && BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(16)) == (uint)tableEnd12)
            wide64 = true;
        else if (tableEnd8 <= data.Length)
            wide64 = false;
        else
            return;

        int stride = wide64 ? 12 : 8;
        int pos = 8;
        for (uint i = 0; i < count; i++, pos += stride)
        {
            ulong id = wide64
                ? BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(pos))
                : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos));
            uint strOff = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + (wide64 ? 8 : 4)));
            if (strOff >= (uint)data.Length)
                continue;
            int start = (int)strOff;
            int nul = Array.IndexOf(data, (byte)0, start);
            int len = (nul < 0 ? data.Length : nul) - start;
            if (len <= 0 || len > 512)
                continue;
            string path = CleanPath(GameText.Encoding.GetString(data, start, len));
            if (path.Length > 0)
                target[id.ToString(CultureInfo.InvariantCulture)] = path;
        }
    }

    /// <summary>Reads Conquer Online SIMO binary simple-object tables (ini/3DSimpleObj.dbc).</summary>
    private static void ReadSimoDbc(byte[] data, Dictionary<int, ImmutableArray<ActorMeshPart>> target)
    {
        if (data.Length < 8 || !data.AsSpan(0, 4).SequenceEqual("SIMO"u8))
            return;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        int pos = 8;
        for (uint i = 0; i < count && pos + 8 <= data.Length; i++)
        {
            int objId = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos));
            uint partCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 4));
            pos += 8;
            if (partCount > 32 || pos + (long)partCount * 8 > data.Length)
                break;
            var parts = ImmutableArray.CreateBuilder<ActorMeshPart>((int)partCount);
            for (uint p = 0; p < partCount; p++, pos += 8)
            {
                uint shape = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos));
                uint tex = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 4));
                if (shape != 0)
                    parts.Add(new(
                        shape.ToString(CultureInfo.InvariantCulture),
                        (tex != 0 ? tex : shape).ToString(CultureInfo.InvariantCulture)));
            }
            if (objId > 0 && parts.Count > 0)
                target[objId] = parts.ToImmutable();
        }
    }

    /// <summary>Reads Conquer Online MESH binary equipment/monster tables (ini/armor.dbc, ini/armet.dbc, ini/head.dbc).</summary>
    private static void ReadMeshTableDbc(byte[] data, Dictionary<long, ImmutableArray<ActorMeshPart>> target)
    {
        if (data.Length < 8 || !data.AsSpan(0, 4).SequenceEqual("MESH"u8))
            return;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        int pos = 8;
        for (uint i = 0; i < count && pos + 8 <= data.Length; i++)
        {
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos));
            uint partCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 4));
            pos += 8;
            if (partCount > 32 || pos + (long)partCount * 16 > data.Length)
                break;
            var parts = ImmutableArray.CreateBuilder<ActorMeshPart>((int)partCount);
            for (uint p = 0; p < partCount; p++, pos += 16)
            {
                uint mesh = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos));
                uint tex = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 4));
                int asb = data[pos + 13] > 0 ? data[pos + 13] : 5;
                int adb = data[pos + 14] > 0 ? data[pos + 14] : 6;
                if (mesh != 0)
                    parts.Add(new(
                        mesh.ToString(CultureInfo.InvariantCulture),
                        (tex != 0 ? tex : mesh).ToString(CultureInfo.InvariantCulture),
                        asb,
                        adb));
            }
            if (id > 0 && parts.Count > 0)
                target[id] = parts.ToImmutable();
        }
    }

    private static void ReadMeshTableIni(byte[] data, Dictionary<long, ImmutableArray<ActorMeshPart>> target)
    {
        long? currentId = null;
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (string raw in GameText.Encoding.GetString(data).Split('\n'))
        {
            string line = StripComment(raw).Trim();
            if (line.Length == 0)
                continue;
            if (line.StartsWith('['))
            {
                Flush();
                int end = line.IndexOf(']');
                string sec = (end < 0 ? line[1..] : line[1..end]).Trim();
                currentId = long.TryParse(sec, NumberStyles.Integer, CultureInfo.InvariantCulture, out long full) && full > 0
                    ? full : null;
                continue;
            }
            if (currentId is null)
                continue;
            int eq = line.IndexOf('=');
            if (eq > 0)
                fields[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        Flush();

        void Flush()
        {
            if (currentId is { } id)
            {
                int count = Math.Clamp(IntField(fields, 1, "Part", "PartAmount"), 1, 16);
                var parts = ImmutableArray.CreateBuilder<ActorMeshPart>();
                for (int i = 0; i < count; i++)
                {
                    string? mesh = StringField(fields, $"Mesh{i}", $"Part{i}");
                    if (string.IsNullOrWhiteSpace(mesh))
                        continue;
                    string tex = StringField(fields, $"Texture{i}", $"Tex{i}") ?? mesh;
                    int asb = IntField(fields, 5, $"Asb{i}", "Asb");
                    int adb = IntField(fields, 6, $"Adb{i}", "Adb");
                    parts.Add(new(NormalizeId(mesh), NormalizeId(tex), asb, adb));
                }
                if (parts.Count > 0)
                    target[id] = parts.ToImmutable();
            }
            fields.Clear();
        }
    }

    private static void ReadNpcXIni(
        byte[] data,
        Dictionary<long, ImmutableArray<ActorMeshPart>> armorTable,
        Dictionary<long, ImmutableArray<ActorMeshPart>> armetTable,
        Dictionary<long, ImmutableArray<ActorMeshPart>> headTable,
        NpcTable table,
        HashSet<int> npcXLooks)
    {
        int? currentType = null;
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (string raw in GameText.Encoding.GetString(data).Split('\n'))
        {
            string line = StripComment(raw).Trim();
            if (line.Length == 0)
                continue;
            if (line.StartsWith('['))
            {
                Flush();
                int end = line.IndexOf(']');
                string sec = (end < 0 ? line[1..] : line[1..end]).Trim();
                currentType = ParseTrailingInt(sec, "NpcType")
                    ?? (int.TryParse(sec, NumberStyles.Integer, CultureInfo.InvariantCulture, out int direct) ? direct : null);
                continue;
            }
            if (currentType is null)
                continue;
            int eq = line.IndexOf('=');
            if (eq > 0)
                fields[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        Flush();

        void Flush()
        {
            if (currentType is { } typeId && !table.npcsByType.ContainsKey(typeId))
            {
                int look = IntField(fields, 0, "Look", "Lookface");
                if (look > 0)
                    npcXLooks.Add(look);

                var parts = ImmutableArray.CreateBuilder<ActorMeshPart>();
                int armor = IntField(fields, 0, "Armor");
                int armet = IntField(fields, 0, "Armet");
                int head = IntField(fields, 0, "Head", "Hair");

                AddEquipmentParts(armorTable, look, armor, allowZeroItem: true, parts);
                if (armet > 0)
                    AddEquipmentParts(armetTable, look, armet, allowZeroItem: false, parts);
                else if (head > 0)
                    AddEquipmentParts(headTable, look, head, allowZeroItem: false, parts);

                string? effect = CleanEffectName(StringField(fields, "Effect"));
                if (parts.Count > 0 || effect is not null)
                {
                    string name = CleanDisplayName(StringField(fields, "Name"), $"NPC {typeId}");
                    int zoom = Math.Clamp(IntField(fields, 100, "Scale", "ZoomPercent"), 25, 300);
                    string? standby = ResolveNpcXStandbyMotion(look, parts, table);
                    table.npcsByType[typeId] = new(typeId, name, 0, standby, zoom, EffectName: effect, CustomParts: parts.ToImmutable());
                }
            }
            fields.Clear();
        }

        static void AddEquipmentParts(
            Dictionary<long, ImmutableArray<ActorMeshPart>> equip,
            int look,
            int itemType,
            bool allowZeroItem,
            ImmutableArray<ActorMeshPart>.Builder into)
        {
            if (look <= 0 || (!allowZeroItem && itemType <= 0))
                return;
            int baseItem = (itemType / 10) * 10;
            int bodySex = look % 10;
            ReadOnlySpan<long> candidates =
            [
                look * 1_000_000L + itemType,
                look * 1_000_000L + baseItem,
                bodySex * 1_000_000L + itemType,
                bodySex * 1_000_000L + baseItem,
                look * 1_000_000L,
            ];
            foreach (long key in candidates)
                if (key > 0 && equip.TryGetValue(key, out var found))
                {
                    into.AddRange(found);
                    return;
                }
        }

        static string? ResolveNpcXStandbyMotion(int look, ImmutableArray<ActorMeshPart>.Builder parts, NpcTable table)
        {
            int sex = look % 10;
            if (parts.Count > 0 && long.TryParse(parts[0].ShapeId, NumberStyles.Integer, CultureInfo.InvariantCulture, out long firstShape)
                && firstShape >= 1_000_000L && firstShape < 10_000_000L)
                sex = (int)(firstShape / 1_000_000L);

            ReadOnlySpan<long> candidates =
            [
                look * 1_000_000L + 100L,
                sex * 1_000_000_000L + 100L,
                sex * 10_000_000L + 100L,
                sex * 10_000_000L + 1L,
            ];
            foreach (long cand in candidates)
            {
                string key = cand.ToString(CultureInfo.InvariantCulture);
                if (table.FindMotion(key) is not null)
                    return key;
            }
            return null;
        }
    }

    private static void ReadSimpleObjIni(byte[] data, Dictionary<int, ImmutableArray<ActorMeshPart>> target)
    {
        int? currentId = null;
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (string raw in GameText.Encoding.GetString(data).Split('\n'))
        {
            string line = StripComment(raw).Trim();
            if (line.Length == 0)
                continue;
            if (line.StartsWith('['))
            {
                Flush();
                int end = line.IndexOf(']');
                string sec = (end < 0 ? line[1..] : line[1..end]).Trim();
                currentId = ParseTrailingInt(sec, "ObjIDType") ?? (int.TryParse(sec, out int direct) ? direct : null);
                continue;
            }
            int eq = line.IndexOf('=');
            if (eq > 0)
                fields[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        Flush();

        void Flush()
        {
            if (currentId is { } id)
            {
                int count = Math.Clamp(IntField(fields, 1, "PartAmount", "Part", "Amount"), 1, 16);
                var parts = ImmutableArray.CreateBuilder<ActorMeshPart>();
                for (int i = 0; i < count; i++)
                {
                    string? shape = StringField(fields, $"Part{i}", $"Mesh{i}");
                    if (string.IsNullOrWhiteSpace(shape))
                        continue;
                    string tex = StringField(fields, $"Texture{i}", $"Tex{i}") ?? shape;
                    parts.Add(new(NormalizeId(shape), NormalizeId(tex)));
                }
                if (parts.Count > 0)
                    target[id] = parts.ToImmutable();
            }
            fields.Clear();
        }
    }

    private static void ReadSimpleObjJson(byte[] data, Dictionary<int, ImmutableArray<ActorMeshPart>> target)
    {
        try
        {
            using var doc = JsonDocument.Parse(GameText.WithoutByteOrderMark(data));
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;
                int id = GetInt(item, -1, "id", "Id", "type", "ObjIDType");
                if (id < 0)
                    continue;
                var parts = ImmutableArray.CreateBuilder<ActorMeshPart>();
                if (TryProp(item, "parts", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var p in arr.EnumerateArray())
                    {
                        string? shape = GetString(p, "part", "mesh", "shape");
                        if (!string.IsNullOrWhiteSpace(shape))
                            parts.Add(new(NormalizeId(shape), NormalizeId(GetString(p, "texture", "tex") ?? shape)));
                    }
                }
                else if (GetString(item, "part0", "Part0", "mesh0") is { Length: > 0 } p0)
                {
                    parts.Add(new(NormalizeId(p0), NormalizeId(GetString(item, "texture0", "Texture0") ?? p0)));
                }
                if (parts.Count > 0)
                    target[id] = parts.ToImmutable();
            }
        }
        catch (JsonException)
        {
        }
    }

    private static void ReadNpcIni(byte[] data, Dictionary<int, NpcDefinition> target)
    {
        int? currentType = null;
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (string raw in GameText.Encoding.GetString(data).Split('\n'))
        {
            string line = StripComment(raw).Trim();
            if (line.Length == 0)
                continue;
            if (line.StartsWith('['))
            {
                Flush();
                int end = line.IndexOf(']');
                string sec = (end < 0 ? line[1..] : line[1..end]).Trim();
                currentType = ParseTrailingInt(sec, "NpcType");
                continue;
            }
            int eq = line.IndexOf('=');
            if (eq > 0)
                fields[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        Flush();

        void Flush()
        {
            if (currentType is { } typeId)
            {
                int simpleObj = IntField(fields, 0, "SimpleObjID", "3DSimpleObjID", "SimpleObject");
                string? effect = CleanEffectName(StringField(fields, "Effect", "3DEffect"));
                if (simpleObj > 0 || effect is not null)
                {
                    string name = StringField(fields, "Name") ?? $"NPC {typeId}";
                    string? standby = StringField(fields, "StandByMotion", "3DStandByMotion");
                    int zoom = Math.Clamp(IntField(fields, 100, "ZoomPercent"), 25, 300);
                    target[typeId] = new(typeId, CleanDisplayName(name, $"NPC {typeId}"), simpleObj,
                        standby is not null ? NormalizeId(standby) : null, zoom, EffectName: effect);
                }
            }
            fields.Clear();
        }
    }

    private static void ReadNpcJson(byte[] data, Dictionary<int, NpcDefinition> target)
    {
        try
        {
            using var doc = JsonDocument.Parse(GameText.WithoutByteOrderMark(data));
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;
                int typeId = GetInt(item, -1, "type", "id", "npcType");
                int simpleObj = GetInt(item, 0, "simple_object", "simpleObjId", "SimpleObjID");
                string? effect = CleanEffectName(GetString(item, "effect", "Effect", "3DEffect"));
                if (typeId < 0 || (simpleObj <= 0 && effect is null))
                    continue;
                string rawName = GetString(item, "name", "Name") ?? $"NPC {typeId}";
                string? standby = GetString(item, "standby_motion", "standbyMotion", "StandByMotion");
                int zoom = Math.Clamp(GetInt(item, 100, "zoomPercent", "zoom_percent"), 25, 300);
                target[typeId] = new(typeId, CleanDisplayName(rawName, $"NPC {typeId}"), simpleObj,
                    standby is not null ? NormalizeId(standby) : null, zoom, EffectName: effect);
            }
        }
        catch (JsonException)
        {
        }
    }

    private static void ReadTerrainNpcIni(byte[] data, Dictionary<int, NpcDefinition> target)
    {
        int? currentType = null;
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (string raw in GameText.Encoding.GetString(data).Split('\n'))
        {
            string line = StripComment(raw).Trim();
            if (line.Length == 0)
                continue;
            if (line.StartsWith('['))
            {
                Flush();
                int end = line.IndexOf(']');
                string sec = (end < 0 ? line[1..] : line[1..end]).Trim();
                currentType = ParseTrailingInt(sec, "TerrainNpc") ?? ParseTrailingInt(sec, "NpcType");
                continue;
            }
            int eq = line.IndexOf('=');
            if (eq > 0)
                fields[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        Flush();

        void Flush()
        {
            if (currentType is { } typeId)
            {
                var dirs = ImmutableArray.CreateBuilder<string>();
                for (int d = 0; d < 8; d++)
                    if (StringField(fields, $"Dir{d}", $"Direction{d}") is { } scene)
                        dirs.Add(CleanPath(scene));
                if (dirs.Count > 0)
                {
                    string fallback = Path.GetFileNameWithoutExtension(dirs[0]);
                    string name = CleanDisplayName(StringField(fields, "Name"), $"Structure {fallback}");
                    target[typeId] = new(typeId, name, 0, null, 100, dirs.ToImmutable());
                }
            }
            fields.Clear();
        }
    }

    private static void ReadTerrainNpcJson(byte[] data, Dictionary<int, NpcDefinition> target)
    {
        try
        {
            using var doc = JsonDocument.Parse(GameText.WithoutByteOrderMark(data));
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;
                int typeId = GetInt(item, -1, "type", "id");
                if (typeId < 0 || !TryProp(item, "directions", out var arr) || arr.ValueKind != JsonValueKind.Array)
                    continue;
                var dirs = ImmutableArray.CreateBuilder<string>();
                foreach (var el in arr.EnumerateArray())
                    if (el.ValueKind == JsonValueKind.String && el.GetString() is { Length: > 0 } s)
                        dirs.Add(CleanPath(s));
                if (dirs.Count > 0)
                {
                    string fallback = $"Structure {Path.GetFileNameWithoutExtension(dirs[0])}";
                    string name = CleanDisplayName(GetString(item, "name"), fallback);
                    target[typeId] = new(typeId, name, 0, null, 100, dirs.ToImmutable());
                }
            }
        }
        catch (JsonException)
        {
        }
    }

    private static void ReadMonsterInfoIni(byte[] data, Dictionary<int, (string Name, int Level, int Zoom)> target)
    {
        int? currentType = null;
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (string raw in GameText.Encoding.GetString(data).Split('\n'))
        {
            string line = StripComment(raw).Trim();
            if (line.Length == 0)
                continue;
            if (line.StartsWith('['))
            {
                Flush();
                int end = line.IndexOf(']');
                string sec = (end < 0 ? line[1..] : line[1..end]).Trim();
                currentType = ParseTrailingInt(sec, "Monster") ?? (int.TryParse(sec, out int direct) ? direct : null);
                continue;
            }
            int eq = line.IndexOf('=');
            if (eq > 0)
                fields[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        Flush();

        void Flush()
        {
            if (currentType is { } t)
            {
                string name = CleanDisplayName(StringField(fields, "Name"), $"Monster {t}");
                int level = Math.Max(1, IntField(fields, 1, "Level"));
                int zoom = Math.Clamp(IntField(fields, 100, "ZoomPercent"), 25, 300);
                target[t] = (name, level, zoom);
            }
            fields.Clear();
        }
    }

    private static void ReadMonsterInfoJson(byte[] data, Dictionary<int, (string Name, int Level, int Zoom)> target)
    {
        try
        {
            using var doc = JsonDocument.Parse(GameText.WithoutByteOrderMark(data));
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;
                int t = GetInt(item, -1, "type", "id");
                if (t <= 0)
                    continue;
                string name = CleanDisplayName(GetString(item, "name", "Name"), $"Monster {t}");
                int level = Math.Max(1, GetInt(item, 1, "level", "Level"));
                int zoom = Math.Clamp(GetInt(item, 100, "zoomPercent", "ZoomPercent"), 25, 300);
                target[t] = (name, level, zoom);
            }
        }
        catch (JsonException)
        {
        }
    }

    private static string? CleanEffectName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        string trimmed = raw.Trim();
        return trimmed is "0" or "." or "-" || trimmed.Equals("none", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("null", StringComparison.OrdinalIgnoreCase)
            ? null
            : trimmed;
    }

    private static string CleanDisplayName(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;
        string trimmed = raw.Trim();
        if (trimmed is "." or "-" or "_" || trimmed.Equals("none", StringComparison.OrdinalIgnoreCase))
            return fallback;
        int questionCount = trimmed.Count(c => c is '?' or '\uFFFD');
        if (questionCount > 0 && questionCount * 2 >= trimmed.Length)
            return fallback;
        return trimmed;
    }

    private static int? ParseTrailingInt(string section, string prefix) =>
        section.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
        && int.TryParse(section.AsSpan(prefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)
            ? v
            : null;

    private static string NormalizeId(string raw)
    {
        string trimmed = raw.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && long.TryParse(trimmed.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long hex))
            return hex.ToString(CultureInfo.InvariantCulture);
        if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out long num))
            return num.ToString(CultureInfo.InvariantCulture);
        return trimmed;
    }

    private static void ReadIdMap(byte[] data, bool isJson, Dictionary<string, string> target)
    {
        if (isJson)
        {
            try
            {
                using var doc = JsonDocument.Parse(GameText.WithoutByteOrderMark(data));
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in doc.RootElement.EnumerateObject())
                        if (prop.Value.ValueKind == JsonValueKind.String && prop.Value.GetString() is { Length: > 0 } val)
                            target[NormalizeId(prop.Name)] = CleanPath(val);
                }
                else if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object)
                            continue;
                        string? id = GetString(item, "Id", "ID", "ShapeId", "TextureId", "MotionId");
                        string? file = GetString(item, "File", "FileName", "Path", "Value");
                        if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(file))
                            target[NormalizeId(id)] = CleanPath(file);
                    }
                }
            }
            catch (JsonException)
            {
            }
            return;
        }

        foreach (string raw in GameText.Encoding.GetString(data).Split('\n'))
        {
            string line = StripComment(raw).Trim();
            if (line.Length == 0 || line.StartsWith('['))
                continue;
            int eq = line.IndexOf('=');
            if (eq <= 0)
                continue;
            string key = line[..eq].Trim();
            string val = CleanPath(line[(eq + 1)..]);
            if (key.Length > 0 && val.Length > 0)
                target[NormalizeId(key)] = val;
        }
    }

    private static bool TryProp(JsonElement obj, string wanted, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
            if (prop.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        value = default;
        return false;
    }

    private static string? GetString(JsonElement obj, params ReadOnlySpan<string> names)
    {
        foreach (string name in names)
            if (TryProp(obj, name, out var val))
            {
                if (val.ValueKind == JsonValueKind.String)
                    return val.GetString()?.Trim();
                if (val.ValueKind == JsonValueKind.Number)
                    return val.ToString();
            }
        return null;
    }

    private static int GetInt(JsonElement obj, int fallback, params ReadOnlySpan<string> names) =>
        GetString(obj, names) is { } s && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;

    private static string? StringField(Dictionary<string, string> fields, params ReadOnlySpan<string> keys)
    {
        foreach (string k in keys)
            if (fields.TryGetValue(k, out string? v) && !string.IsNullOrWhiteSpace(v))
                return v;
        return null;
    }

    private static int IntField(Dictionary<string, string> fields, int fallback, params ReadOnlySpan<string> keys) =>
        StringField(fields, keys) is { } s && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)
            ? v : fallback;

    private static string StripComment(string line)
    {
        int semi = line.IndexOf(';');
        if (semi >= 0)
            line = line[..semi];
        int slash = line.IndexOf("//", StringComparison.Ordinal);
        return slash >= 0 ? line[..slash] : line;
    }

    private static string CleanPath(string path) => path.Trim().Trim('"').Replace('\\', '/');
}
