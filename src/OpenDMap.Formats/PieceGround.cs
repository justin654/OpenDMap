namespace OpenDMap.Formats;

/// <summary>A .pul file: a grid of numbers, each naming a picture "Puzzle&lt;number&gt;" in one table. See docs/formats/pul.md.</summary>
public sealed class PieceGround : GroundFile
{
    public const ushort Empty = 0xFFFF;
    private byte[] head = [];
    private byte[] tail = [];

    public FixedText Ani { get; private init; } = new(256);
    public ushort[] Pieces { get; private init; } = [];
    public bool Rolls => head.AsSpan().StartsWith("PUZZLE2"u8);
    public int RollX { get; private init; }
    public int RollY { get; private init; }

    public static PieceGround Create(int columns, int rows, string ani)
    {
        var pieces = new ushort[checked(columns * rows)];
        Array.Fill(pieces, Empty);
        return new() { head = "PUZZLE2\0"u8.ToArray(), Columns = columns, Rows = rows, Ani = new(256, ani), Pieces = pieces };
    }

    /// <summary>The same ground with another table and other pieces, as many as before; every other byte stays.</summary>
    public PieceGround With(string ani, ushort[] pieces) =>
        pieces.Length == Pieces.Length ? Copy(head, Ani.With(ani), pieces, RollX, RollY)
            : throw new ArgumentException($"{pieces.Length} pieces are not {Columns} x {Rows}.");

    /// <summary>
    /// The same ground with another movement; 0 and 0 give the kind without one. The movement it has already changes nothing, not
    /// even the kind.
    /// </summary>
    public PieceGround WithRoll(int across, int down) => (across, down) == (RollX, RollY) ? this
        : Copy(across == 0 && down == 0 ? "PUZZLE\0\0"u8.ToArray() : "PUZZLE2\0"u8.ToArray(), Ani, Pieces, across, down);

    private PieceGround Copy(byte[] head, FixedText ani, ushort[] pieces, int across, int down) =>
        new() { head = head, Ani = ani, Columns = Columns, Rows = Rows, Pieces = pieces, RollX = across, RollY = down, tail = tail };

    internal static PieceGround ReadPieces(byte[] data, string name)
    {
        var r = new ByteReader(data, name);
        byte[] head = r.Take(8).ToArray();
        if (!head.AsSpan().StartsWith("PUZZLE"u8))
            throw r.Error("it is not a ground file");
        var ani = r.Text(256);
        int columns = r.I32(), rows = r.I32();
        if (columns < 0 || rows < 0 || (long)columns * rows * 2 > r.Remaining)
            throw r.Error($"{columns} x {rows} pieces don't fit in the file");
        var pieces = new ushort[columns * rows];
        for (int i = 0; i < pieces.Length; i++)
            pieces[i] = r.U16();
        bool rolls = head.AsSpan().StartsWith("PUZZLE2"u8);
        return new()
        {
            head = head, Ani = ani, Columns = columns, Rows = rows, Pieces = pieces,
            RollX = rolls ? r.I32() : 0, RollY = rolls ? r.I32() : 0, tail = r.Rest(),
        };
    }

    public override byte[] Write()
    {
        var w = new ByteWriter();
        w.Bytes(head);
        w.Text(Ani, 256);
        w.I32(Columns);
        w.I32(Rows);
        foreach (ushort piece in Pieces)
            w.U16(piece);
        if (Rolls)
        {
            w.I32(RollX);
            w.I32(RollY);
        }
        w.Bytes(tail);
        return w.ToArray();
    }
}
