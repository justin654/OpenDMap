namespace OpenDMap.Formats;

/// <summary>A texture of a painted ground. <see cref="Settings"/> are the blending numbers, the same in every file seen so far.</summary>
public sealed record GroundTexture(byte[] Label, string Ani, string Key, int[] Settings);

/// <summary>One texture on one block. Bit x + y * 5 of <see cref="Corners"/> says it is painted at that corner.</summary>
public readonly record struct PaintedPart(ushort Texture, uint Corners);

/// <summary>A .pux file: blocks of 256 pixels, each with textures blended between 5 x 5 corners. See docs/formats/pux.md.</summary>
public sealed class PaintedGround : GroundFile
{
    public const int BlockSize = 256;
    public const int Corners = 5;
    private byte[] head = [];
    private byte[] tail = [];
    private int version, textureVersion, secondVersion;

    public List<GroundTexture> Textures { get; private init; } = [];
    /// <summary>A second list of textures, empty in most files. No block seen so far points at one of these.</summary>
    public List<GroundTexture> SecondTextures { get; private init; } = [];
    public PaintedPart[][] Blocks { get; private init; } = [];

    /// <summary>The same ground with more textures behind the first list, and other blocks; every other byte stays.</summary>
    public PaintedGround With(IEnumerable<GroundTexture> added, PaintedPart[][] blocks)
    {
        if (blocks.Length != Blocks.Length)
            throw new ArgumentException($"{blocks.Length} blocks are not {Columns} x {Rows}.");
        return new()
        {
            head = head, version = version, Columns = Columns, Rows = Rows,
            textureVersion = textureVersion, Textures = [.. Textures, .. added],
            secondVersion = secondVersion, SecondTextures = SecondTextures, Blocks = blocks, tail = tail,
        };
    }

    internal static PaintedGround ReadPainted(byte[] data, string name)
    {
        var r = new ByteReader(data, name);
        byte[] head = r.Take(16).ToArray();
        int version = r.I32(), columns = r.I32(), rows = r.I32();
        if (columns is < 1 or > 4096 || rows is < 1 or > 4096)
            throw r.Error($"a size of {columns} x {rows} blocks is not possible");
        int textureVersion = r.I32();
        var textures = ReadTextures(r);
        int secondVersion = r.I32();
        var second = ReadTextures(r);
        int count = r.Count(1, "blocks");
        if (count != columns * rows)
            throw r.Error($"it has {count} blocks, not {columns} x {rows}");
        var blocks = new PaintedPart[count][];
        for (int i = 0; i < count; i++)
        {
            blocks[i] = new PaintedPart[r.U8()];
            for (int n = 0; n < blocks[i].Length; n++)
                blocks[i][n] = new(r.U16(), r.U32());
        }
        return new()
        {
            head = head, version = version, Columns = columns, Rows = rows, textureVersion = textureVersion, Textures = textures,
            secondVersion = secondVersion, SecondTextures = second, Blocks = blocks, tail = r.Rest(),
        };
    }

    private static List<GroundTexture> ReadTextures(ByteReader r)
    {
        var list = new List<GroundTexture>();
        for (int n = r.U16(); n > 0; n--)
            list.Add(new(r.Take(r.U16()).ToArray(), Text(r), Text(r), [r.I32(), r.I32(), r.I32(), r.I32(), r.I32()]));
        return list;
    }

    private static string Text(ByteReader r) => GameText.Encoding.GetString(r.Take(r.U16()));

    private static void WriteTextures(ByteWriter w, List<GroundTexture> list)
    {
        w.U16(checked((ushort)list.Count));
        foreach (var texture in list)
        {
            WriteText(texture.Label);
            WriteText(GameText.Encoding.GetBytes(texture.Ani));
            WriteText(GameText.Encoding.GetBytes(texture.Key));
            foreach (int value in texture.Settings)
                w.I32(value);
        }

        void WriteText(byte[] text)
        {
            w.U16(checked((ushort)text.Length));
            w.Bytes(text);
        }
    }

    public override byte[] Write()
    {
        var w = new ByteWriter();
        w.Bytes(head);
        w.I32(version);
        w.I32(Columns);
        w.I32(Rows);
        w.I32(textureVersion);
        WriteTextures(w, Textures);
        w.I32(secondVersion);
        WriteTextures(w, SecondTextures);
        w.I32(Blocks.Length);
        foreach (var block in Blocks)
        {
            w.U8(checked((byte)block.Length));
            foreach (var part in block)
            {
                w.U16(part.Texture);
                w.U32(part.Corners);
            }
        }
        w.Bytes(tail);
        return w.ToArray();
    }
}
