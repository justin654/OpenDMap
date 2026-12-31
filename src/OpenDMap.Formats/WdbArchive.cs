using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;

namespace OpenDMap.Formats;

/// <summary>
/// Reads Conquer Online 7000+ master 3D database archives (ini/c3.wdb, magic "BDMG"),
/// containing contiguous RSDB/RSDC string catalogs, EFFE/FE32 3D effect definitions,
/// SIMO simple-object tables, and MESZ equipment &amp; monster mesh tables.
/// </summary>
public static class WdbArchive
{
    public static void ReadForEffects(
        byte[] data,
        Dictionary<string, string> shapes,
        Dictionary<string, string> textures,
        Dictionary<string, EffectDefinition> effects)
    {
        if (!TryGetPayloadEnd(data, out int end))
            return;

        int pos = 16, rsdb32Seen = 0;
        while (pos + 8 <= end)
        {
            ReadOnlySpan<byte> tag = data.AsSpan(pos, 4);
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 4));

            if ((tag.SequenceEqual("RSDB"u8) || tag.SequenceEqual("RSDC"u8)) && TryReadRsdbBlock(data, pos, end, tag.SequenceEqual("RSDC"u8),
                rsdb32Seen < 2 && !tag.SequenceEqual("RSDC"u8) ? shapes : tag.SequenceEqual("RSDC"u8) ? textures : null,
                out int nextPos, out bool wasWide))
            {
                if (!wasWide && count > 0)
                    rsdb32Seen++;
                pos = nextPos;
            }
            else if (tag.SequenceEqual("EFFE"u8) && TryReadEffeBlock(data, pos, end, partStride: 16, effects, out nextPos))
                pos = nextPos;
            else if (tag.SequenceEqual("FE32"u8) && TryReadEffeBlock(data, pos, end, partStride: 80, effects, out nextPos))
                pos = nextPos;
            else if (tag.SequenceEqual("SIMO"u8) && TrySkipSimo(data, pos, end, null, out nextPos))
                pos = nextPos;
            else if ((tag.SequenceEqual("MESZ"u8) || tag.SequenceEqual("MESH"u8))
                && TryReadMeszBlock(data, pos, end, tag.SequenceEqual("MESZ"u8) ? 48 : 16, null, out nextPos, out _, out _))
                pos = nextPos;
            else
                pos++;
        }
    }

    public static void ReadForActors(
        byte[] data,
        Dictionary<string, string> shapes,
        Dictionary<string, string> textures,
        Dictionary<string, string> motions,
        Dictionary<int, ImmutableArray<ActorMeshPart>> simpleObjs,
        Dictionary<long, ImmutableArray<ActorMeshPart>> armorTable,
        Dictionary<long, ImmutableArray<ActorMeshPart>> armetTable,
        Dictionary<long, ImmutableArray<ActorMeshPart>> headTable)
    {
        if (!TryGetPayloadEnd(data, out int end))
            return;

        int pos = 16, rsdb32Seen = 0;
        while (pos + 8 <= end)
        {
            ReadOnlySpan<byte> tag = data.AsSpan(pos, 4);
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 4));

            if ((tag.SequenceEqual("RSDB"u8) || tag.SequenceEqual("RSDC"u8)))
            {
                bool forceWide = tag.SequenceEqual("RSDC"u8);
                // Peek whether this RSDB is 32-bit (3DObj / 3DEffectObj) vs 64-bit (RSDC textures or 3DMotion)
                bool isWide = forceWide || (count > 0 && pos + 20 <= end
                    && BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 16)) == 8u + count * 12u);
                Dictionary<string, string>? target = forceWide ? textures
                    : !isWide && rsdb32Seen == 0 ? shapes
                    : !isWide ? null // 2nd RSDB32 is 3DEffectObj; keep 3DObj IDs clean unless missing
                    : motions;

                if (TryReadRsdbBlock(data, pos, end, forceWide, target, out int nextPos, out _))
                {
                    if (!isWide && count > 0)
                        rsdb32Seen++;
                    pos = nextPos;
                    continue;
                }
            }
            else if (tag.SequenceEqual("EFFE"u8) && TryReadEffeBlock(data, pos, end, partStride: 16, null, out int nextPos))
            {
                pos = nextPos;
                continue;
            }
            else if (tag.SequenceEqual("FE32"u8) && TryReadEffeBlock(data, pos, end, partStride: 80, null, out nextPos))
            {
                pos = nextPos;
                continue;
            }
            else if (tag.SequenceEqual("SIMO"u8) && TrySkipSimo(data, pos, end, simpleObjs, out nextPos))
            {
                pos = nextPos;
                continue;
            }
            else if ((tag.SequenceEqual("MESZ"u8) || tag.SequenceEqual("MESH"u8)))
            {
                int stride = tag.SequenceEqual("MESZ"u8) ? 48 : 16;
                var scratch = new Dictionary<long, ImmutableArray<ActorMeshPart>>();
                if (TryReadMeszBlock(data, pos, end, stride, scratch, out nextPos, out long minId, out long maxId))
                {
                    if (scratch.Count > 0)
                    {
                        var dest = maxId >= 100_000_000L && maxId <= 999_000_000L && minId <= 8_000_001L ? armorTable
                            : minId is >= 5_000_000L and <= 8_000_001L && maxId <= 8_000_001L ? armorTable
                            : minId is >= 5_100_000L and <= 5_200_000L ? armetTable
                            : minId is >= 7_100_000L and <= 7_105_000L && scratch.Count < 1000 ? headTable
                            : null;
                        if (dest is not null)
                            foreach (var kv in scratch)
                                dest[kv.Key] = kv.Value;
                    }
                    pos = nextPos;
                    continue;
                }
            }
            pos++;
        }
    }

    private static bool TryGetPayloadEnd(byte[] data, out int end)
    {
        end = 0;
        if (data.Length < 24 || !data.AsSpan(0, 4).SequenceEqual("BDMG"u8))
            return false;
        uint idxOff = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8));
        end = idxOff > 16 && idxOff <= (uint)data.Length ? (int)idxOff : data.Length;
        return true;
    }

    internal static bool TryReadRsdbBlock(
        byte[] data,
        int start,
        int limit,
        bool forceWide,
        Dictionary<string, string>? target,
        out int nextPos,
        out bool wide64)
    {
        nextPos = start;
        wide64 = forceWide;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(start + 4));
        if (count == 0)
        {
            nextPos = start + 8;
            return true;
        }
        if (count > 2_000_000)
            return false;

        long table8 = 8L + (long)count * 8L;
        long table12 = 8L + (long)count * 12L;
        if (!forceWide)
        {
            if (start + 20 <= limit && start + table12 <= limit
                && BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(start + 16)) == (uint)table12)
                wide64 = true;
            else if (start + 16 <= limit && start + table8 <= limit
                && BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(start + 12)) == (uint)table8)
                wide64 = false;
            else
                return false;
        }
        else if (start + table12 > limit
            || BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(start + 16)) != (uint)table12)
        {
            return false;
        }

        int stride = wide64 ? 12 : 8;
        int maxEnd = start + (int)(wide64 ? table12 : table8);
        int pos = start + 8;

        for (uint i = 0; i < count; i++, pos += stride)
        {
            ulong id = wide64
                ? BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(pos))
                : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos));
            uint relOff = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + (wide64 ? 8 : 4)));
            long absStartLong = (long)start + relOff;
            if (absStartLong < start || absStartLong >= limit)
                continue;
            int absStart = (int)absStartLong;
            int nul = Array.IndexOf(data, (byte)0, absStart, limit - absStart);
            int strEnd = nul < 0 ? limit : nul;
            if (strEnd + 1 > maxEnd)
                maxEnd = strEnd + 1;

            if (target is not null && strEnd > absStart && strEnd - absStart <= 512)
            {
                string path = GameText.Encoding.GetString(data, absStart, strEnd - absStart).Trim().Trim('"').Replace('\\', '/');
                if (path.Length > 0)
                    target[id.ToString(CultureInfo.InvariantCulture)] = path;
            }
        }

        nextPos = Math.Min(limit, maxEnd);
        return true;
    }

    private static bool TryReadEffeBlock(
        byte[] data,
        int start,
        int limit,
        int partStride,
        Dictionary<string, EffectDefinition>? target,
        out int nextPos)
    {
        nextPos = start;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(start + 4));
        if (count == 0 || count > 200_000 || start + 8 + 66 > limit)
            return false;
        // First effect name must start with a printable ASCII character
        byte firstChar = data[start + 8];
        if (firstChar is < 33 or > 126)
            return false;

        int pos = start + 8;
        for (uint i = 0; i < count; i++)
        {
            if (pos + 66 > limit)
                return false;
            ushort partCount = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos + 32));
            long recBytes = 66L + (long)partCount * partStride;
            if (partCount > 256 || pos + recBytes > limit)
                return false;

            if (target is not null)
            {
                int nul = Array.IndexOf(data, (byte)0, pos, 32);
                int nameLen = nul < 0 ? 32 : nul - pos;
                string name = GameText.Encoding.GetString(data, pos, nameLen).Trim();
                int delay = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 34));
                int frameInt = Math.Clamp((int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 42)), 10, 1000);
                int loopInt = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 46));
                float ox = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(pos + 50));
                float oy = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(pos + 54));
                float oz = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(pos + 58));

                var parts = ImmutableArray.CreateBuilder<EffectPart>(partCount);
                int pOff = pos + 66;
                for (int p = 0; p < partCount; p++, pOff += partStride)
                {
                    uint shapeId = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pOff));
                    uint texId = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pOff + 4));
                    float pox = ox, poy = oy, poz = oz;
                    if (partStride == 80)
                    {
                        float dx = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(pOff + 8));
                        float dy = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(pOff + 12));
                        float dz = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(pOff + 16));
                        if (float.IsFinite(dx)) pox += dx;
                        if (float.IsFinite(dy)) poy += dy;
                        if (float.IsFinite(dz)) poz += dz;
                    }
                    int asbOffset = partStride == 80 ? 36 : 12;
                    int asb = data[pOff + asbOffset] > 0 ? data[pOff + asbOffset] : 5;
                    int adb = data[pOff + asbOffset + 1] > 0 ? data[pOff + asbOffset + 1] : 6;
                    if (shapeId != 0)
                        parts.Add(new(
                            shapeId.ToString(CultureInfo.InvariantCulture),
                            texId.ToString(CultureInfo.InvariantCulture),
                            asb,
                            adb,
                            float.IsFinite(pox) ? pox : 0f,
                            float.IsFinite(poy) ? poy : 0f,
                            float.IsFinite(poz) ? poz : 0f));
                }

                if (name.Length > 0 && parts.Count > 0)
                    target[name] = new(name, parts.ToImmutable(), frameInt, Math.Max(0, delay), Math.Max(0, loopInt));
            }

            pos += (int)recBytes;
        }

        nextPos = pos;
        return true;
    }

    private static bool TrySkipSimo(
        byte[] data,
        int start,
        int limit,
        Dictionary<int, ImmutableArray<ActorMeshPart>>? target,
        out int nextPos)
    {
        nextPos = start;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(start + 4));
        if (count > 100_000)
            return false;
        int pos = start + 8;
        for (uint i = 0; i < count; i++)
        {
            if (pos + 8 > limit)
                return false;
            int objId = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos));
            uint partCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 4));
            if (partCount > 32 || pos + 8L + (long)partCount * 8L > limit)
                return false;
            pos += 8;
            if (target is not null)
            {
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
            else
            {
                pos += (int)partCount * 8;
            }
        }
        nextPos = pos;
        return true;
    }

    private static bool TryReadMeszBlock(
        byte[] data,
        int start,
        int limit,
        int partStride,
        Dictionary<long, ImmutableArray<ActorMeshPart>>? target,
        out int nextPos,
        out long minId,
        out long maxId)
    {
        nextPos = start;
        minId = long.MaxValue;
        maxId = long.MinValue;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(start + 4));
        if (count == 0)
        {
            nextPos = start + 8;
            return true;
        }
        if (count > 200_000)
            return false;

        int pos = start + 8;
        for (uint i = 0; i < count; i++)
        {
            if (pos + 8 > limit)
                return false;
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos));
            uint partCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 4));
            if (id == 0 || partCount == 0 || partCount > 32 || pos + 8L + (long)partCount * partStride > limit)
                return false;
            pos += 8;
            if (id < minId) minId = id;
            if (id > maxId) maxId = id;

            if (target is not null)
            {
                var parts = ImmutableArray.CreateBuilder<ActorMeshPart>((int)partCount);
                for (uint p = 0; p < partCount; p++, pos += partStride)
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
                if (parts.Count > 0)
                    target[id] = parts.ToImmutable();
            }
            else
            {
                pos += (int)partCount * partStride;
            }
        }
        nextPos = pos;
        return true;
    }
}
