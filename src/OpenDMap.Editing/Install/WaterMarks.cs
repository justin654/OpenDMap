using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// Tells a client where the painted water is, to draw waves on it for example: beside the row Puzzle5 of a table stands Water5, a small
/// grey picture of the same place, white where all is water. Programs that don't know these rows never ask for them.
/// </summary>
internal sealed class WaterMarks(BakedFiles made, int size)
{
    private const int Step = 4;

    private readonly Lazy<string> white = new(() => made.AddPicture(Draw(Enumerable.Repeat((byte)255, PaintPlane.Count).ToArray(), 0, 0,
        size), isPiece: false));

    public static string KeyOf(int piece) => $"Water{piece}";

    /// <param name="cover">Of the piece, as in <see cref="PaintPlaces"/>.</param>
    /// <param name="weights">Of the water on the whole tile, in which the piece begins at <paramref name="left"/>,
    /// <paramref name="top"/>.</param>
    public string Of(int cover, ReadOnlySpan<byte> weights, int left, int top) =>
        cover == PaintPlaces.Mixed ? made.AddPicture(Draw(weights, left, top, size), isPiece: false) : white.Value;

    /// <summary>Bytes of one, a quarter as wide and high as its piece.</summary>
    public static int BytesFor(int size) => 128 + size / Step * (size / Step) / 2;

    private static byte[] Draw(ReadOnlySpan<byte> weights, int left, int top, int size)
    {
        int side = size / Step;
        byte[] pixels = new byte[side * side * 4];
        for (int i = 0; i < side * side; i++)
        {
            int sum = 0;
            for (int line = 0; line < Step; line++)
                foreach (byte weight in weights.Slice((top + i / side * Step + line) * PaintPlane.Size + left + i % side * Step, Step))
                    sum += weight;
            pixels.AsSpan(i * 4, 3).Fill((byte)(sum / (Step * Step)));
            pixels[i * 4 + 3] = 255;
        }
        return DdsWriter.Write(new(side, side, pixels));
    }
}
