using System.Buffers.Binary;

namespace OpenDMap.Formats;

/// <summary>Reads little-endian values and refuses to run past the end.</summary>
public sealed class ByteReader(byte[] data, string name)
{
    public int Position { get; private set; }
    public int Remaining => data.Length - Position;

    public ReadOnlySpan<byte> Take(int count)
    {
        if (count < 0 || count > Remaining)
            throw Error($"it ends at byte {data.Length}, {count} more were needed at {Position}");
        var span = data.AsSpan(Position, count);
        Position += count;
        return span;
    }

    public byte U8() => Take(1)[0];
    public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
    public int I32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
    public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    public float F32() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));
    public byte[] Rest() => Take(Remaining).ToArray();
    public FixedText Text(int size) => new(Take(size).ToArray());

    /// <summary>A count of records of at least <paramref name="recordSize"/> bytes, checked against what is left.</summary>
    public int Count(int recordSize, string what)
    {
        int count = I32();
        if (count < 0 || (long)count * recordSize > Remaining)
            throw Error($"{count} {what} don't fit in the {Remaining} bytes left");
        return count;
    }

    public GameFileException Error(string message) => new($"{name}: {message}.");
}

/// <summary>Writes little-endian values.</summary>
public sealed class ByteWriter
{
    private readonly MemoryStream stream = new();

    public void Bytes(ReadOnlySpan<byte> bytes) => stream.Write(bytes);
    public void U8(byte value) => stream.WriteByte(value);

    public void U16(ushort value)
    {
        Span<byte> bytes = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    public void U32(uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    public void I32(int value) => U32(unchecked((uint)value));
    public void F32(float value) => U32(BitConverter.SingleToUInt32Bits(value));

    /// <summary>A text into a field of <paramref name="size"/> bytes. One made for another size would shift all that follows.</summary>
    public void Text(FixedText text, int size) => stream.Write(text.Raw.Length == size ? text.Raw
        : throw new InvalidOperationException($"\"{text}\" was made for a field of {text.Raw.Length} bytes, but this one has {size}."));

    public byte[] ToArray() => stream.ToArray();
}
