using System.Text;

namespace OpenDMap.Formats;

/// <summary>Text in the game's files is GBK.</summary>
public static class GameText
{
    public static Encoding Encoding { get; } = Create();

    private static Encoding Create()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936);
    }

    /// <summary>
    /// The bytes of a text for a game file. Throws <see cref="ArgumentException"/> if GBK lacks one of its letters, which would
    /// become a '?', or if a zero in it would end it early.
    /// </summary>
    public static byte[] Bytes(string text)
    {
        byte[] bytes = Encoding.GetBytes(text);
        return Encoding.GetString(bytes) == text && !text.Contains('\0') ? bytes
            : throw new ArgumentException($"\"{text}\" has a letter that the game's files can't hold.");
    }

    /// <summary>The form used to compare paths: lower case with forward slashes.</summary>
    public static string PathKey(string path) => path.Trim().Replace('\\', '/').TrimStart('/').ToLowerInvariant();

    /// <summary>The name of a file of the game without its folder and its ending.</summary>
    public static string NameOf(string path) => Path.GetFileNameWithoutExtension(path.Replace('\\', '/'));

    /// <summary>JSON as the parser takes it: some clients' files begin with a byte order mark.</summary>
    internal static ReadOnlyMemory<byte> WithoutByteOrderMark(byte[] json) =>
        json.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? json.AsMemory(3) : json;
}
