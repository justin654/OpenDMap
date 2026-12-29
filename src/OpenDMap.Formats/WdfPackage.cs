using System.Buffers.Binary;
using System.Numerics;

namespace OpenDMap.Formats;

/// <summary>A .wdf package. It holds no names, only a number worked out from each name. See docs/formats/packages.md.</summary>
public sealed class WdfPackage : IPackage
{
    private readonly record struct Entry(uint Offset, uint Size);

    private readonly FileStream file;
    private readonly Dictionary<uint, Entry> index = [];

    public WdfPackage(string path)
    {
        file = File.OpenRead(path);
        try
        {
            var r = new ByteReader(ReadAt(0, 12), Path.GetFileName(path));
            if (!r.Take(4).SequenceEqual("PFDW"u8))
                throw r.Error("it is not a .wdf package");
            uint count = r.U32(), offset = r.U32();
            if (offset + count * 16L > file.Length)
                throw r.Error("its list of files is cut off");
            r = new ByteReader(ReadAt(offset, checked((int)(count * 16))), Path.GetFileName(path));
            for (uint i = 0; i < count; i++)
            {
                uint id = r.U32(), start = r.U32(), size = r.U32();
                r.U32();
                index.TryAdd(id, new(start, size));
            }
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public int Count => index.Count;
    public bool Contains(string path) => index.ContainsKey(NameNumber(path));
    public void Dispose() => file.Dispose();

    public byte[]? Read(string path)
    {
        if (!index.TryGetValue(NameNumber(path), out var entry))
            return null;
        if (entry.Offset + (long)entry.Size > file.Length || entry.Size > Array.MaxLength)
            throw new GameFileException($"{Path.GetFileName(file.Name)}: the file {path} in it is cut off.");
        return ReadAt(entry.Offset, (int)entry.Size);
    }

    private byte[] ReadAt(long offset, int size)
    {
        byte[] data = new byte[size];
        return file.TryReadAt(offset, data) ? data
            : throw new GameFileException($"{Path.GetFileName(file.Name)}: it ends too early.");
    }

    /// <summary>
    /// The number a name gets in the package. The format sets every step of it, see docs/formats/packages.md.
    /// </summary>
    public static uint NameNumber(string path)
    {
        byte[] text = GameText.Encoding.GetBytes(GameText.PathKey(path));
        byte[] padded = new byte[(text.Length + 3) / 4 * 4 + 8];
        text.CopyTo(padded, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(padded.AsSpan(padded.Length - 8), 0x9BE74448);
        BinaryPrimitives.WriteUInt32LittleEndian(padded.AsSpan(padded.Length - 4), 0x66F42C48);
        uint turning = 0xF4FA8928, a = 0x37A8470E, b = 0x7758B42B;
        for (int i = 0; i < padded.Length; i += 4)
        {
            uint word = BinaryPrimitives.ReadUInt32LittleEndian(padded.AsSpan(i));
            turning = BitOperations.RotateLeft(turning, 1);
            uint salt = turning ^ 0x267B0B11;
            a ^= word;
            b ^= word;
            ulong first = (ulong)(((b + salt) | 0x02040801) & 0xBFEF7FDF) * a;
            ulong second = (ulong)(((a + salt) | 0x00804021) & 0x7DFEFBFF) * b;
            uint high = (uint)(first >> 32);
            ulong sum = (ulong)high + (uint)first + (high != 0 ? 1u : 0u);
            a = unchecked((uint)sum + (uint)(sum >> 32));
            ulong twice = second >> 32 << 1;
            sum = (ulong)(uint)twice + (uint)second;
            b = unchecked((uint)sum + 2 * (uint)(sum >> 32));
        }
        return a ^ b;
    }
}
