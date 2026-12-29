namespace OpenDMap.Formats;

/// <summary>
/// Text in a field of fixed size; it never changes. Bytes after the end of the text are often leftovers; they are kept,
/// so a file that wasn't changed is written back exactly. Two are equal if all their bytes are.
/// </summary>
public sealed class FixedText : IEquatable<FixedText>
{
    private readonly byte[] raw;

    /// <summary>
    /// Throws <see cref="ArgumentException"/>, with words for the user, if the text is too long or can't be written in GBK.
    /// </summary>
    public FixedText(int size, string value = "")
    {
        byte[] text = GameText.Bytes(value);
        if (text.Length >= size)
            throw new ArgumentException($"\"{value}\" is too long; the game allows {size - 1} bytes here.");
        raw = new byte[size];
        text.CopyTo(raw, 0);
        Value = Decode(raw);
    }

    internal FixedText(byte[] bytes)
    {
        raw = bytes;
        Value = Decode(raw);
    }

    public string Value { get; }

    /// <summary>The same field with another text. With the same text it is the same object, leftovers and all.</summary>
    public FixedText With(string value) => value == Value ? this : new(raw.Length, value);

    internal ReadOnlySpan<byte> Raw => raw;

    private static string Decode(byte[] bytes)
    {
        int end = Array.IndexOf(bytes, (byte)0);
        return GameText.Encoding.GetString(bytes, 0, end < 0 ? bytes.Length : end);
    }

    public bool Equals(FixedText? other) => other is not null && raw.AsSpan().SequenceEqual(other.raw);
    public override bool Equals(object? other) => Equals(other as FixedText);
    public override int GetHashCode() => HashCode.Combine(raw.Length, Value);
    public override string ToString() => Value;
}
