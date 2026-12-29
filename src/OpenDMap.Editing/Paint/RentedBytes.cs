using System.Buffers;

namespace OpenDMap.Editing;

/// <summary>A buffer for a short time, with exactly this many bytes. What is in it at first is left over from others.</summary>
internal readonly ref struct RentedBytes(int count)
{
    private readonly byte[] array = ArrayPool<byte>.Shared.Rent(count);

    public Span<byte> Span => array.AsSpan(0, count);
    public void Dispose() => ArrayPool<byte>.Shared.Return(array);
}
