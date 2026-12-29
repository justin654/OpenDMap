namespace OpenDMap.Editing;

/// <summary>Sums of two rows of strengths, which never leave 0 to 255.</summary>
internal static class TileBytes
{
    public static void Add(Span<byte> to, ReadOnlySpan<byte> added)
    {
        for (int i = 0; i < added.Length; i++)
            to[i] += added[i];
    }

    public static void Subtract(Span<byte> from, ReadOnlySpan<byte> taken)
    {
        for (int i = 0; i < from.Length; i++)
            from[i] -= taken[i];
    }
}
