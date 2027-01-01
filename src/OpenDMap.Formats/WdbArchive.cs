using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;

namespace OpenDMap.Formats;

/// <summary>
/// Reads Conquer Online 7000+ master 3D archives (ini/c3.wdb, magic "BDMG") and shares
/// the RSDB/SIMO/MESH binary table readers used for standalone .dbc files.
/// </summary>
public static class WdbArchive
{
    private abstract record WdbSink;
    private sealed record EffectsSink(Dictionary<string, string> Shapes, Dictionary<string, string> Textures, Dictionary<string, EffectDefinition> Effects) : WdbSink;
    private sealed record ActorsSink(
        Dictionary<string, string> Shapes, Dictionary<string, string> Textures, Dictionary<string, string> Motions,
        Dictionary<int, ImmutableArray<ActorMeshPart>> SimpleObjs,
        Dictionary<long, ImmutableArray<ActorMeshPart>> Armor,
        Dictionary<long, ImmutableArray<ActorMeshPart>> Armet,
        Dictionary<long, ImmutableArray<ActorMeshPart>> Head) : WdbSink;

    public static void ReadForEffects(byte[] data, Dictionary<string, string> shapes, Dictionary<string, string> textures, Dictionary<string, EffectDefinition> effects) =>
        Scan(data, new EffectsSink(shapes, textures, effects));

    public static void ReadForActors(
        byte[] data, Dictionary<string, string> shapes, Dictionary<string, string> textures, Dictionary<string, string> motions,
        Dictionary<int, ImmutableArray<ActorMeshPart>> simpleObjs,
        Dictionary<long, ImmutableArray<ActorMeshPart>> armorTable,
        Dictionary<long, ImmutableArray<ActorMeshPart>> armetTable,
        Dictionary<long, ImmutableArray<ActorMeshPart>> headTable) =>
        Scan(data, new ActorsSink(shapes, textures, motions, simpleObjs, armorTable, armetTable, headTable));

    private static void Scan(byte[] data, WdbSink sink)
    {
        if (data.Length < 24 || !data.AsSpan(0, 4).SequenceEqual("BDMG"u8))
            return;
        uint idxOff = U32(data, 8);
        int end = idxOff > 16 && idxOff <= (uint)data.Length ? (int)idxOff : data.Length;
        for (int pos = 16, rsdb32Seen = 0; pos + 8 <= end;)
            pos = TryReadNextBlock(data, pos, end, sink, ref rsdb32Seen, out int next) ? next : pos + 1;
    }

    private static bool TryReadNextBlock(byte[] data, int pos, int end, WdbSink sink, ref int rsdb32Seen, out int nextPos) => U32(data, pos) switch
    {
        0x42445352u => TryHandleRsdb(data, pos, end, false, sink, ref rsdb32Seen, out nextPos), // RSDB
        0x43445352u => TryHandleRsdb(data, pos, end, true, sink, ref rsdb32Seen, out nextPos),  // RSDC
        0x45464645u => TryReadEffeBlock(data, pos, end, 16, sink is EffectsSink e ? e.Effects : null, out nextPos), // EFFE
        0x32334546u => TryReadEffeBlock(data, pos, end, 80, sink is EffectsSink e ? e.Effects : null, out nextPos), // FE32
        0x4F4D4953u => TryReadSimoBlock(data, pos, end, sink is ActorsSink a ? a.SimpleObjs : null, out nextPos),    // SIMO
        0x5A53454Du => TryHandleMesh(data, pos, end, 48, sink, out nextPos), // MESZ
        0x4853454Du => TryHandleMesh(data, pos, end, 16, sink, out nextPos), // MESH
        _ => Fail(pos, out nextPos),
    };

    private static bool TryHandleRsdb(byte[] data, int pos, int end, bool forceWide, WdbSink sink, ref int rsdb32Seen, out int nextPos)
    {
        uint count = U32(data, pos + 4);
        bool isWide = forceWide || (count > 0 && pos + 20 <= end && U32(data, pos + 16) == 8u + count * 12u);
        if (!TryReadRsdbBlock(data, pos, end, forceWide, SelectRsdbTarget(sink, forceWide, isWide, rsdb32Seen), out nextPos, out bool wasWide))
            return false;
        if (!wasWide && count > 0) rsdb32Seen++;
        return true;
    }

    private static Dictionary<string, string>? SelectRsdbTarget(WdbSink sink, bool forceWide, bool isWide, int rsdb32Seen) => sink switch
    {
        EffectsSink e => forceWide ? e.Textures : !isWide && rsdb32Seen < 2 ? e.Shapes : null,
        ActorsSink a => forceWide ? a.Textures : !isWide ? (rsdb32Seen == 0 ? a.Shapes : null) : a.Motions,
        _ => throw new ArgumentOutOfRangeException(nameof(sink)),
    };

    private static bool TryHandleMesh(byte[] data, int pos, int end, int stride, WdbSink sink, out int nextPos)
    {
        if (sink is not ActorsSink a)
            return TryReadMeshBlock(data, pos, end, stride, null, out nextPos, out _, out _);
        var scratch = new Dictionary<long, ImmutableArray<ActorMeshPart>>();
        if (!TryReadMeshBlock(data, pos, end, stride, scratch, out nextPos, out long minId, out long maxId))
            return false;
        if (RouteMeshTable(a, minId, maxId, scratch.Count) is { } dest)
            foreach (var kv in scratch) dest[kv.Key] = kv.Value;
        return true;
    }

    private static Dictionary<long, ImmutableArray<ActorMeshPart>>? RouteMeshTable(ActorsSink a, long minId, long maxId, int count) =>
        count == 0 ? null
        : maxId is >= 100_000_000L and <= 999_000_000L && minId <= 8_000_001L ? a.Armor
        : minId is >= 5_000_000L and <= 8_000_001L && maxId <= 8_000_001L ? a.Armor
        : minId is >= 5_100_000L and <= 5_200_000L ? a.Armet
        : minId is >= 7_100_000L and <= 7_105_000L && count < 1000 ? a.Head : null;

    internal static bool TryReadRsdbBlock(byte[] data, int start, int limit, bool forceWide, Dictionary<string, string>? target, out int nextPos, out bool wide64, bool strictOffset = true)
    {
        (nextPos, wide64) = (start, forceWide);
        if (start + 8 > limit) return false;
        uint count = U32(data, start + 4);
        if (count == 0) { nextPos = start + 8; return true; }
        if (count > 2_000_000 || !DetectRsdbWidth(data, start, limit, count, forceWide, strictOffset, out wide64, out long tableBytes)) return false;

        int stride = wide64 ? 12 : 8, maxEnd = start + (int)tableBytes;
        for (uint i = 0, pos = (uint)(start + 8); i < count; i++, pos += (uint)stride)
            maxEnd = Math.Max(maxEnd, ReadRsdbEntry(data, start, limit, (int)pos, wide64, target));
        nextPos = Math.Min(limit, maxEnd);
        return true;
    }

    private static int ReadRsdbEntry(byte[] data, int start, int limit, int pos, bool wide64, Dictionary<string, string>? target)
    {
        ulong id = wide64 ? BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(pos)) : U32(data, pos);
        long absLong = (long)start + U32(data, pos + (wide64 ? 8 : 4));
        if (absLong < start || absLong >= limit) return 0;
        int abs = (int)absLong, nul = Array.IndexOf(data, (byte)0, abs, limit - abs);
        int strEnd = nul < 0 ? limit : nul;
        if (target is not null && strEnd > abs && strEnd - abs <= 512
            && EffectTable.CleanPath(GameText.Encoding.GetString(data, abs, strEnd - abs)) is { Length: > 0 } path)
            target[id.ToString(CultureInfo.InvariantCulture)] = path;
        return strEnd + 1;
    }

    private static bool DetectRsdbWidth(byte[] data, int start, int limit, uint count, bool forceWide, bool strict, out bool wide64, out long tableBytes)
    {
        long t8 = 8L + (long)count * 8L, t12 = 8L + (long)count * 12L;
        if (start + 20 <= limit && start + t12 <= limit && U32(data, start + 16) == (uint)t12)
        {
            (wide64, tableBytes) = (true, t12);
            return true;
        }
        if (!forceWide && start + t8 <= limit && (!strict || (start + 16 <= limit && U32(data, start + 12) == (uint)t8)))
        {
            (wide64, tableBytes) = (false, t8);
            return true;
        }
        (wide64, tableBytes) = (false, 0);
        return false;
    }

    private static bool TryReadEffeBlock(byte[] data, int start, int limit, int partStride, Dictionary<string, EffectDefinition>? target, out int nextPos)
    {
        nextPos = start;
        uint count = U32(data, start + 4);
        if (count == 0 || count > 200_000 || start + 74 > limit || data[start + 8] is < 33 or > 126) return false;
        int pos = start + 8;
        for (uint i = 0; i < count; i++)
        {
            if (pos + 66 > limit) return false;
            ushort partCount = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos + 32));
            long recBytes = 66L + (long)partCount * partStride;
            if (partCount > 256 || pos + recBytes > limit) return false;
            if (target is not null && ReadEffeRecord(data, pos, partCount, partStride) is { } def)
                target[def.Name] = def;
            pos += (int)recBytes;
        }
        nextPos = pos;
        return true;
    }

    private static EffectDefinition? ReadEffeRecord(byte[] data, int pos, ushort partCount, int stride)
    {
        int nul = Array.IndexOf(data, (byte)0, pos, 32);
        string name = GameText.Encoding.GetString(data, pos, nul < 0 ? 32 : nul - pos).Trim();
        float ox = F32(data, pos + 50), oy = F32(data, pos + 54), oz = F32(data, pos + 58);
        var parts = ImmutableArray.CreateBuilder<EffectPart>(partCount);
        for (int p = 0, pOff = pos + 66; p < partCount; p++, pOff += stride)
            if (ReadEffePart(data, pOff, stride, ox, oy, oz) is { } part)
                parts.Add(part);
        return name.Length > 0 && parts.Count > 0
            ? new(name, parts.ToImmutable(), Math.Clamp((int)U32(data, pos + 42), 10, 1000),
                Math.Max(0, (int)U32(data, pos + 34)), Math.Max(0, (int)U32(data, pos + 46)))
            : null;
    }

    private static EffectPart? ReadEffePart(byte[] data, int pOff, int stride, float ox, float oy, float oz)
    {
        uint shapeId = U32(data, pOff);
        if (shapeId == 0) return null;
        if (stride == 80)
            (ox, oy, oz) = (AddFinite(ox, F32(data, pOff + 8)), AddFinite(oy, F32(data, pOff + 12)), AddFinite(oz, F32(data, pOff + 16)));
        int asbOff = stride == 80 ? 36 : 12;
        return new(shapeId.ToString(CultureInfo.InvariantCulture), U32(data, pOff + 4).ToString(CultureInfo.InvariantCulture),
            data[pOff + asbOff] > 0 ? data[pOff + asbOff] : 5, data[pOff + asbOff + 1] > 0 ? data[pOff + asbOff + 1] : 6,
            float.IsFinite(ox) ? ox : 0f, float.IsFinite(oy) ? oy : 0f, float.IsFinite(oz) ? oz : 0f);
    }

    internal static bool TryReadSimoBlock(byte[] data, int start, int limit, Dictionary<int, ImmutableArray<ActorMeshPart>>? target, out int nextPos, bool strict = true)
    {
        nextPos = start;
        uint count = U32(data, start + 4);
        if (strict && count > 100_000) return false;
        int pos = start + 8;
        for (uint i = 0; i < count && pos + 8 <= limit; i++)
        {
            int objId = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos));
            uint partCount = U32(data, pos + 4);
            if (partCount > 32 || pos + 8L + (long)partCount * 8L > limit) return !strict;
            if (target is not null) AddMeshParts(data, pos + 8, partCount, 8, false, objId, target);
            pos += 8 + (int)partCount * 8;
        }
        nextPos = pos;
        return !strict || count == 0 || pos > start + 8;
    }

    internal static bool TryReadMeshBlock(byte[] data, int start, int limit, int partStride, Dictionary<long, ImmutableArray<ActorMeshPart>>? target, out int nextPos, out long minId, out long maxId, bool strict = true)
    {
        (nextPos, minId, maxId) = (start, long.MaxValue, long.MinValue);
        uint count = U32(data, start + 4);
        if (count == 0) { nextPos = start + 8; return true; }
        if (strict && count > 200_000) return false;
        int pos = start + 8;
        for (uint i = 0; i < count && pos + 8 <= limit; i++)
        {
            uint id = U32(data, pos), partCount = U32(data, pos + 4);
            if (partCount > 32 || pos + 8L + (long)partCount * partStride > limit || (strict && (id == 0 || partCount == 0))) return !strict;
            (minId, maxId) = (Math.Min(minId, id), Math.Max(maxId, id));
            if (target is not null) AddMeshParts(data, pos + 8, partCount, partStride, true, id, target);
            pos += 8 + (int)partCount * partStride;
        }
        nextPos = pos;
        return true;
    }

    private static void AddMeshParts<TKey>(byte[] data, int pos, uint partCount, int stride, bool readBlend, TKey id, Dictionary<TKey, ImmutableArray<ActorMeshPart>> target)
        where TKey : struct, IComparable<TKey>
    {
        var parts = ImmutableArray.CreateBuilder<ActorMeshPart>((int)partCount);
        for (uint p = 0; p < partCount; p++, pos += stride)
        {
            uint mesh = U32(data, pos);
            if (mesh == 0) continue;
            uint tex = U32(data, pos + 4);
            parts.Add(new(mesh.ToString(CultureInfo.InvariantCulture), (tex != 0 ? tex : mesh).ToString(CultureInfo.InvariantCulture),
                readBlend && data[pos + 13] > 0 ? data[pos + 13] : 5, readBlend && data[pos + 14] > 0 ? data[pos + 14] : 6));
        }
        if (id.CompareTo(default) > 0 && parts.Count > 0) target[id] = parts.ToImmutable();
    }

    private static uint U32(byte[] d, int off) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(off));
    private static float F32(byte[] d, int off) => BinaryPrimitives.ReadSingleLittleEndian(d.AsSpan(off));
    private static float AddFinite(float b, float d) => float.IsFinite(d) ? b + d : b;
    private static bool Fail(int pos, out int next) { next = pos; return false; }
}
