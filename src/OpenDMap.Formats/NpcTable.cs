using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using static OpenDMap.Formats.EffectTable;

namespace OpenDMap.Formats;

/// <summary>One 3D mesh + texture part of a Conquer Online NPC or Monster.</summary>
public sealed record ActorMeshPart(string ShapeId, string TextureId, int Asb = 5, int Adb = 6);

/// <summary>A Conquer Online NPC definition from ini/npc (.ini/.json), ini/NpcX.ini, or ini/TerrainNpc (.ini/.json).</summary>
public sealed record NpcDefinition(
    int TypeId, string Name, int SimpleObjId, string? StandbyMotionId, int ZoomPercent = 100,
    ImmutableArray<string> TerrainScenes = default, string? EffectName = null, ImmutableArray<ActorMeshPart> CustomParts = default)
{
    public bool IsTerrainScene => !TerrainScenes.IsDefaultOrEmpty;
    public bool IsDummyClickBox => SimpleObjId is 9970 or 9971;
}

/// <summary>A Conquer Online 3D Monster model definition correlated from ini/armor (.ini/.dbc) and ini/monster (.ini/.json).</summary>
public sealed record MonsterDefinition(
    int MonsterTypeId, int Lookface, string Name, int Level, int ZoomPercent, ImmutableArray<ActorMeshPart> Parts, string? StandbyMotionId);

/// <summary>Reads Conquer Online's 3D NPC and Monster mesh catalogs across classic (.ini), modern (.dbc: RSDB/SIMO/MESH), and JSON clients.</summary>
public sealed class NpcTable
{
    private readonly Dictionary<int, NpcDefinition> npcsByType = [], npcsBySimpleObj = [], terrainNpcs = [];
    private readonly Dictionary<int, MonsterDefinition> monstersByType = [], monstersByLook = [];
    private readonly Dictionary<int, ImmutableArray<ActorMeshPart>> simpleObjs = [];
    private readonly Dictionary<string, string> shapes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> textures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> motions = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<NpcDefinition> Npcs { get; private set; } = [];
    public IReadOnlyList<MonsterDefinition> Monsters { get; private set; } = [];

    public string? FindShape(string id) => shapes.GetValueOrDefault(NormalizeId(id));
    public string? FindTexture(string id) => textures.GetValueOrDefault(NormalizeId(id));
    public string? FindMotion(string? id) => string.IsNullOrWhiteSpace(id) ? null : motions.GetValueOrDefault(NormalizeId(id));
    public ImmutableArray<ActorMeshPart> FindSimpleObjParts(int simpleObjId) => simpleObjs.TryGetValue(simpleObjId, out var parts) ? parts : [];

    /// <summary>Resolves an NPC by its NpcType ID (or TerrainNpc negative/offset ID, or raw SimpleObjID fallback).</summary>
    public NpcDefinition? FindNpc(int typeOrLook, int subType = 0)
    {
        if (typeOrLook < 0 && terrainNpcs.TryGetValue(-typeOrLook, out var neg)) return neg;
        if (subType is 16 or 17 or 21 or 26 && terrainNpcs.TryGetValue(typeOrLook, out var sub)) return sub;
        if (npcsByType.TryGetValue(typeOrLook, out var direct)) return direct;
        if (typeOrLook >= 10 && npcsByType.TryGetValue(typeOrLook / 10, out var fromLook)) return fromLook;
        return npcsBySimpleObj.GetValueOrDefault(typeOrLook) ?? terrainNpcs.GetValueOrDefault(typeOrLook);
    }

    /// <summary>Resolves a Monster by either its cq_monstertype ID or its 3-digit Lookface.</summary>
    public MonsterDefinition? FindMonster(int typeOrLook) =>
        monstersByType.GetValueOrDefault(typeOrLook)
        ?? monstersByLook.GetValueOrDefault(typeOrLook)
        ?? (typeOrLook is > 0 and < 100 ? monstersByLook.GetValueOrDefault(200 + typeOrLook) : null);

    public static NpcTable Read(Func<string, byte[]?> read)
    {
        var table = new NpcTable();
        ReadCatalog(read, ["ini/3DObj.ini", "ini/3DObj.dbc", "ini/3DObj.json"], table.shapes);
        ReadCatalog(read, ["ini/3DTexture.ini", "ini/3DTexture.dbc", "ini/3DTexture.json"], table.textures);
        ReadCatalog(read, ["ini/3DMotion.ini", "ini/3DMotion.dbc", "ini/3DMotion.json"], table.motions);
        ReadSimpleObjs(read, table.simpleObjs);
        ReadNpcs(read, table.npcsByType);

        Dictionary<long, ImmutableArray<ActorMeshPart>> armor = [], armet = [], head = [];
        ReadMeshTable(read, "ini/armor", armor);
        if (read("ini/c3.wdb") is { } wdb)
            WdbArchive.ReadForActors(wdb, table.shapes, table.textures, table.motions, table.simpleObjs, armor, armet, head);

        var npcXLooks = ReadNpcX(read, table, armor, armet, head);
        foreach (var npc in table.npcsByType.Values)
            if (npc.SimpleObjId > 0 && !npc.IsDummyClickBox)
                table.npcsBySimpleObj.TryAdd(npc.SimpleObjId, npc);

        ReadTerrainNpcs(read, table.terrainNpcs);
        table.Npcs =
        [
            .. table.npcsByType.Values.OrderBy(n => n.TypeId),
            .. table.terrainNpcs.Values.OrderBy(t => t.TypeId).Select(tn => table.npcsByType.ContainsKey(tn.TypeId) ? tn with { TypeId = -tn.TypeId } : tn),
        ];
        table.Monsters = BuildMonsters(read, table, armor, npcXLooks);
        return table;
    }

    /// <summary>Reads Conquer Online RSDB binary string tables, auto-detecting 8-byte vs 12-byte entry strides.</summary>
    public static void ReadRsdb(byte[] data, Dictionary<string, string> target) =>
        WdbArchive.TryReadRsdbBlock(data, 0, data.Length, forceWide: false, target, out _, out _, strictOffset: false);

    private static void ReadSimpleObjs(Func<string, byte[]?> read, Dictionary<int, ImmutableArray<ActorMeshPart>> target)
    {
        if (read("ini/3DSimpleObj.ini") is { } ini)
            foreach (var (sec, fields) in ReadIniSections(ini))
                if ((ParseTrailingInt(sec, "ObjIDType") ?? ParseBareInt(sec)) is { } id
                    && ReadPartsFromIni(fields, ["PartAmount", "Part", "Amount"], "Part", "Mesh", "Texture", "Tex", false) is { IsEmpty: false } parts)
                    target[id] = parts;
        if (read("ini/3DSimpleObj.dbc") is { } dbc && dbc.Length >= 8 && dbc.AsSpan(0, 4).SequenceEqual("SIMO"u8))
            WdbArchive.TryReadSimoBlock(dbc, 0, dbc.Length, target, out _, strict: false);
        if (read("ini/3DSimpleObj.json") is { } json)
            ReadSimpleObjJson(json, target);
    }

    private static void ReadSimpleObjJson(byte[] data, Dictionary<int, ImmutableArray<ActorMeshPart>> target) => ForEachJsonObject(data, item =>
    {
        int id = JsonInt(item, -1, "id", "Id", "type", "ObjIDType");
        if (id < 0) return;
        var parts = ImmutableArray.CreateBuilder<ActorMeshPart>();
        if (TryProp(item, "parts", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var p in arr.EnumerateArray())
                if (JsonStr(p, "part", "mesh", "shape") is { Length: > 0 } shape)
                    parts.Add(new(NormalizeId(shape), NormalizeId(JsonStr(p, "texture", "tex") ?? shape)));
        else if (JsonStr(item, "part0", "Part0", "mesh0") is { Length: > 0 } p0)
            parts.Add(new(NormalizeId(p0), NormalizeId(JsonStr(item, "texture0", "Texture0") ?? p0)));
        if (parts.Count > 0) target[id] = parts.ToImmutable();
    });

    private static void ReadNpcs(Func<string, byte[]?> read, Dictionary<int, NpcDefinition> target)
    {
        if (read("ini/npc.ini") is { } ini)
            foreach (var (sec, f) in ReadIniSections(ini))
                if (ParseTrailingInt(sec, "NpcType") is { } id)
                    AddNpc(target, id, Int(f, 0, "SimpleObjID", "3DSimpleObjID", "SimpleObject"), Field(f, "Effect", "3DEffect"),
                        Field(f, "Name"), Field(f, "StandByMotion", "3DStandByMotion"), Int(f, 100, "ZoomPercent"));
        if (read("ini/npc.json") is { } json)
            ForEachJsonObject(json, i => AddNpc(target, JsonInt(i, -1, "type", "id", "npcType"),
                JsonInt(i, 0, "simple_object", "simpleObjId", "SimpleObjID"), JsonStr(i, "effect", "Effect", "3DEffect"),
                JsonStr(i, "name", "Name"), JsonStr(i, "standby_motion", "standbyMotion", "StandByMotion"), JsonInt(i, 100, "zoomPercent", "zoom_percent")));
    }

    private static void AddNpc(Dictionary<int, NpcDefinition> target, int id, int simpleObj, string? rawEffect, string? rawName, string? standby, int zoom)
    {
        string? effect = CleanEffectName(rawEffect);
        if (id < 0 || (simpleObj <= 0 && effect is null)) return;
        target[id] = new(id, CleanDisplayName(rawName, $"NPC {id}"), simpleObj, standby is not null ? NormalizeId(standby) : null, Math.Clamp(zoom, 25, 300), EffectName: effect);
    }

    private static void ReadMeshTable(Func<string, byte[]?> read, string basePath, Dictionary<long, ImmutableArray<ActorMeshPart>> target)
    {
        if (read($"{basePath}.ini") is { } ini)
            foreach (var (sec, fields) in ReadIniSections(ini))
                if (long.TryParse(sec, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id) && id > 0
                    && ReadPartsFromIni(fields, ["Part", "PartAmount"], "Mesh", "Part", "Texture", "Tex", true) is { IsEmpty: false } parts)
                    target[id] = parts;
        if (read($"{basePath}.dbc") is { } dbc && dbc.Length >= 8 && dbc.AsSpan(0, 4).SequenceEqual("MESH"u8))
            WdbArchive.TryReadMeshBlock(dbc, 0, dbc.Length, 16, target, out _, out _, out _, strict: false);
    }

    private static ImmutableArray<ActorMeshPart> ReadPartsFromIni(
        Dictionary<string, string> f, ReadOnlySpan<string> countKeys, string s0, string s1, string t0, string t1, bool blend)
    {
        var parts = ImmutableArray.CreateBuilder<ActorMeshPart>();
        for (int i = 0, count = Math.Clamp(Int(f, 1, countKeys), 1, 16); i < count; i++)
        {
            if (Field(f, $"{s0}{i}", $"{s1}{i}") is not { } shape || string.IsNullOrWhiteSpace(shape)) continue;
            string tex = Field(f, $"{t0}{i}", $"{t1}{i}") ?? shape;
            parts.Add(new(NormalizeId(shape), NormalizeId(tex), blend ? Int(f, 5, $"Asb{i}", "Asb") : 5, blend ? Int(f, 6, $"Adb{i}", "Adb") : 6));
        }
        return parts.ToImmutable();
    }

    private static HashSet<int> ReadNpcX(
        Func<string, byte[]?> read, NpcTable table,
        Dictionary<long, ImmutableArray<ActorMeshPart>> armor, Dictionary<long, ImmutableArray<ActorMeshPart>> armet, Dictionary<long, ImmutableArray<ActorMeshPart>> head)
    {
        var looks = new HashSet<int>();
        if (read("ini/NpcX.ini") is not { } npcXIni) return looks;
        ReadMeshTable(read, "ini/armet", armet);
        ReadMeshTable(read, "ini/head", head);
        foreach (var (sec, f) in ReadIniSections(npcXIni))
        {
            if ((ParseTrailingInt(sec, "NpcType") ?? ParseBareInt(sec)) is not { } typeId || table.npcsByType.ContainsKey(typeId)) continue;
            int look = Int(f, 0, "Look", "Lookface");
            if (look > 0) looks.Add(look);
            var parts = ImmutableArray.CreateBuilder<ActorMeshPart>();
            AddEquip(armor, look, Int(f, 0, "Armor"), allowZero: true, parts);
            if (Int(f, 0, "Armet") is > 0 and var armetId) AddEquip(armet, look, armetId, false, parts);
            else if (Int(f, 0, "Head", "Hair") is > 0 and var headId) AddEquip(head, look, headId, false, parts);
            string? effect = CleanEffectName(Field(f, "Effect"));
            if (parts.Count == 0 && effect is null) continue;
            table.npcsByType[typeId] = new(typeId, CleanDisplayName(Field(f, "Name"), $"NPC {typeId}"), 0,
                ResolveNpcXStandby(look, parts, table), Math.Clamp(Int(f, 100, "Scale", "ZoomPercent"), 25, 300), EffectName: effect, CustomParts: parts.ToImmutable());
        }
        return looks;
    }

    private static void AddEquip(Dictionary<long, ImmutableArray<ActorMeshPart>> equip, int look, int item, bool allowZero, ImmutableArray<ActorMeshPart>.Builder into)
    {
        if (look <= 0 || (!allowZero && item <= 0)) return;
        int baseItem = item / 10 * 10, sex = look % 10;
        foreach (long k in (ReadOnlySpan<long>)[look * 1_000_000L + item, look * 1_000_000L + baseItem, sex * 1_000_000L + item, sex * 1_000_000L + baseItem, look * 1_000_000L])
            if (k > 0 && equip.TryGetValue(k, out var found))
            {
                into.AddRange(found);
                return;
            }
    }

    private static string? ResolveNpcXStandby(int look, ImmutableArray<ActorMeshPart>.Builder parts, NpcTable table)
    {
        int sex = parts.Count > 0 && long.TryParse(parts[0].ShapeId, NumberStyles.Integer, CultureInfo.InvariantCulture, out long s)
            && s is >= 1_000_000L and < 10_000_000L ? (int)(s / 1_000_000L) : look % 10;
        foreach (long k in (ReadOnlySpan<long>)[look * 1_000_000L + 100L, sex * 1_000_000_000L + 100L, sex * 10_000_000L + 100L, sex * 10_000_000L + 1L])
            if (k.ToString(CultureInfo.InvariantCulture) is var key && table.FindMotion(key) is not null)
                return key;
        return null;
    }

    private static void ReadTerrainNpcs(Func<string, byte[]?> read, Dictionary<int, NpcDefinition> target)
    {
        if (read("ini/TerrainNpc.ini") is { } ini) ReadTerrainNpcIni(ini, target);
        if (read("ini/TerrainNpc.json") is { } json) ReadTerrainNpcJson(json, target);
    }

    private static void ReadTerrainNpcIni(byte[] ini, Dictionary<int, NpcDefinition> target)
    {
        foreach (var (sec, f) in ReadIniSections(ini))
            if ((ParseTrailingInt(sec, "TerrainNpc") ?? ParseTrailingInt(sec, "NpcType")) is { } id)
            {
                var dirs = Enumerable.Range(0, 8).Select(d => Field(f, $"Dir{d}", $"Direction{d}")).OfType<string>().Select(CleanPath).ToImmutableArray();
                if (!dirs.IsEmpty)
                    target[id] = new(id, CleanDisplayName(Field(f, "Name"), $"Structure {Path.GetFileNameWithoutExtension(dirs[0])}"), 0, null, 100, dirs);
            }
    }

    private static void ReadTerrainNpcJson(byte[] json, Dictionary<int, NpcDefinition> target) => ForEachJsonObject(json, item =>
    {
        int id = JsonInt(item, -1, "type", "id");
        if (id < 0 || !TryProp(item, "directions", out var arr) || arr.ValueKind != JsonValueKind.Array) return;
        var dirs = arr.EnumerateArray().Where(el => el.ValueKind == JsonValueKind.String && el.GetString() is { Length: > 0 })
            .Select(el => CleanPath(el.GetString()!)).ToImmutableArray();
        if (!dirs.IsEmpty)
            target[id] = new(id, CleanDisplayName(JsonStr(item, "name"), $"Structure {Path.GetFileNameWithoutExtension(dirs[0])}"), 0, null, 100, dirs);
    });

    private static List<MonsterDefinition> BuildMonsters(Func<string, byte[]?> read, NpcTable table, Dictionary<long, ImmutableArray<ActorMeshPart>> armor, HashSet<int> npcXLooks)
    {
        var byLook = armor.Where(kv => kv.Key >= 100_000_000L && kv.Key % 1_000_000L == 0).ToDictionary(kv => (int)(kv.Key / 1_000_000L), kv => kv.Value);
        foreach (var (key, path) in table.shapes)
            if (key.Length == 9 && key.EndsWith("000000", StringComparison.Ordinal)
                && long.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out long fullId) && fullId >= 100_000_000L
                && path.Contains("monster", StringComparison.OrdinalIgnoreCase))
                byLook.TryAdd((int)(fullId / 1_000_000L), [new(key, key)]);

        var infos = ReadMonsterInfos(read);
        var list = new List<MonsterDefinition>(byLook.Count);
        foreach (var (look, parts) in byLook.OrderBy(kv => kv.Key))
        {
            if (IsSkippedMonster(table, npcXLooks, infos, look, parts)) continue;
            var (typeId, name, level, zoom) = ResolveMonsterInfo(infos, look);
            string standbyKey = (look * 1_000_000L + 100L).ToString(CultureInfo.InvariantCulture);
            var def = new MonsterDefinition(typeId, look, name, level, Math.Clamp(zoom, 25, 300), parts, table.FindMotion(standbyKey) is not null ? standbyKey : null);
            list.Add(def);
            table.monstersByLook[look] = def;
            table.monstersByType.TryAdd(typeId, def);
        }
        return list;
    }

    private static (int TypeId, string Name, int Level, int Zoom) ResolveMonsterInfo(Dictionary<int, (string Name, int Level, int Zoom)> infos, int look) =>
        infos.TryGetValue(look, out var direct) ? (look, direct.Name, direct.Level, direct.Zoom)
        : look is > 200 and < 300 && !infos.ContainsKey(200) && infos.TryGetValue(look - 200, out var classic)
            ? (look - 200, classic.Name, classic.Level, classic.Zoom) : (look, $"Monster {look}", 1, 100);

    private static bool IsSkippedMonster(NpcTable table, HashSet<int> npcXLooks, Dictionary<int, (string Name, int Level, int Zoom)> infos, int look, ImmutableArray<ActorMeshPart> parts) =>
        !parts.Any(p => table.FindShape(p.ShapeId) is not null)
        || (npcXLooks.Contains(look) && !infos.ContainsKey(look)
            && !parts.Any(p => table.FindShape(p.ShapeId) is { } sp && (sp.Contains("monster", StringComparison.OrdinalIgnoreCase) || sp.Contains("ghost", StringComparison.OrdinalIgnoreCase))));

    private static Dictionary<int, (string Name, int Level, int Zoom)> ReadMonsterInfos(Func<string, byte[]?> read)
    {
        var infos = new Dictionary<int, (string Name, int Level, int Zoom)>();
        if (read("ini/Monster.ini") is { } ini)
            foreach (var (sec, f) in ReadIniSections(ini))
                if ((ParseTrailingInt(sec, "Monster") ?? ParseBareInt(sec)) is { } id)
                    infos[id] = (CleanDisplayName(Field(f, "Name"), $"Monster {id}"), Math.Max(1, Int(f, 1, "Level")), Math.Clamp(Int(f, 100, "ZoomPercent"), 25, 300));
        if (read("ini/monster.json") is { } json)
            ForEachJsonObject(json, i =>
            {
                int id = JsonInt(i, -1, "type", "id");
                if (id > 0) infos[id] = (CleanDisplayName(JsonStr(i, "name", "Name"), $"Monster {id}"), Math.Max(1, JsonInt(i, 1, "level", "Level")), Math.Clamp(JsonInt(i, 100, "zoomPercent", "ZoomPercent"), 25, 300));
            });
        return infos;
    }

    private static string? CleanEffectName(string? raw)
    {
        string t = raw?.Trim() ?? "";
        return t.Length == 0 || t is "0" or "." or "-" || t.Equals("none", StringComparison.OrdinalIgnoreCase) || t.Equals("null", StringComparison.OrdinalIgnoreCase) ? null : t;
    }

    private static string CleanDisplayName(string? raw, string fallback)
    {
        string t = raw?.Trim() ?? "";
        if (t.Length == 0 || t is "." or "-" or "_" || t.Equals("none", StringComparison.OrdinalIgnoreCase)) return fallback;
        int q = t.Count(c => c is '?' or '\uFFFD');
        return q > 0 && q * 2 >= t.Length ? fallback : t;
    }

    private static int? ParseTrailingInt(string section, string prefix) =>
        section.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && int.TryParse(section.AsSpan(prefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;
    private static int? ParseBareInt(string section) => int.TryParse(section, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;
}
