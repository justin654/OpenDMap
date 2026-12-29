using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;

namespace OpenDMap.Editing;

/// <summary>256 x 256 strengths, 0 to 255, kept packed. It never changes; any thread may read it.</summary>
public sealed class PaintPlane
{
    public const int Size = 256, Count = Size * Size;
    /// <summary>255 everywhere: one shared object that takes no memory.</summary>
    public static readonly PaintPlane Full = new([]);

    private PaintPlane(byte[] packed) => Packed = packed;

    /// <summary>As it is kept, and written into a project; empty for <see cref="Full"/>. Don't write into the array.</summary>
    internal byte[] Packed { get; }
    public int Bytes => Packed.Length;

    /// <summary>Null if there is nothing but 0; <see cref="Full"/> if there is nothing but 255.</summary>
    public static PaintPlane? Of(ReadOnlySpan<byte> raw)
    {
        if (raw.Length != Count)
            throw new ArgumentException($"A plane has {Count} strengths, not {raw.Length}.");
        if (!raw.ContainsAnyExcept((byte)0))
            return null;
        if (!raw.ContainsAnyExcept((byte)255))
            return Full;
        var packed = new MemoryStream();
        using (var deflate = new DeflateStream(packed, CompressionLevel.Fastest))
            deflate.Write(raw);
        return new(packed.ToArray());
    }

    /// <summary>
    /// As <see cref="Of"/>, but keeps the bytes as they are. Throws <see cref="InvalidDataException"/> if they don't unpack to exactly
    /// <see cref="Count"/> strengths.
    /// </summary>
    internal static PaintPlane? FromPacked(byte[] packed, out byte most)
    {
        most = 255;
        if (packed.Length == 0)
            return Full;
        var plane = new PaintPlane(packed);
        byte[] raw = new byte[Count];
        plane.Read(raw);
        most = Largest(raw);
        if (most == 0)
            return null;
        return raw.AsSpan().ContainsAnyExcept((byte)255) ? plane : Full;
    }

    private static byte Largest(ReadOnlySpan<byte> raw)
    {
        var largest = Vector<byte>.Zero;
        foreach (var some in MemoryMarshal.Cast<byte, Vector<byte>>(raw))
            largest = Vector.Max(largest, some);
        byte most = 0;
        for (int i = 0; i < Vector<byte>.Count; i++)
            most = Math.Max(most, largest[i]);
        return most;
    }

    /// <param name="to">Exactly <see cref="Count"/> bytes.</param>
    public void Read(Span<byte> to)
    {
        if (to.Length != Count)
            throw new ArgumentException($"A plane has {Count} strengths, not {to.Length}.");
        if (Packed.Length == 0)
        {
            to.Fill(255);
            return;
        }
        using var deflate = new DeflateStream(new MemoryStream(Packed), CompressionMode.Decompress);
        if (deflate.ReadAtLeast(to, Count, throwOnEndOfStream: false) < Count || deflate.ReadByte() >= 0)
            throw new InvalidDataException("The strengths of the paint are damaged.");
    }
}
