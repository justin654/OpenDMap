using System.IO.Compression;

namespace OpenDMap.Formats;

/// <summary>A .tpi list with its .tpd contents, used by later clients. See docs/formats/packages.md.</summary>
public sealed class TpiPackage : IPackage
{
    private readonly record struct Block(uint PackedSize, uint Size, uint Offset);
    private readonly record struct Entry(uint Size, Block[] Blocks);

    private readonly FileStream file;
    private readonly Dictionary<string, Entry> index = [];

    public TpiPackage(string tpiPath)
    {
        string name = Path.GetFileName(tpiPath);
        byte[] list = File.ReadAllBytes(tpiPath);
        var r = new ByteReader(list, name);
        if (!r.Take(15).SequenceEqual("NetDragonDatPkg"u8))
            throw r.Error("it is not a .tpi list");
        r.Take(0x20 - 15);
        int start = r.I32(), count = r.I32();
        r.Take(start - r.Position);
        for (int i = 0; i < count; i++)
        {
            string path = GameText.PathKey(GameText.Encoding.GetString(r.Take(r.U8())));
            var blocks = new Block[r.U16()];
            uint size = r.U32();
            r.U32();
            for (int n = 0; n < blocks.Length; n++)
                blocks[n] = new(r.U32(), r.U32(), r.U32());
            index[path] = new(size, blocks);
        }
        file = File.OpenRead(Path.ChangeExtension(tpiPath, ".tpd"));
    }

    public int Count => index.Count;
    public bool Contains(string path) => index.ContainsKey(GameText.PathKey(path));
    public void Dispose() => file.Dispose();

    public byte[]? Read(string path)
    {
        if (!index.TryGetValue(GameText.PathKey(path), out var entry))
            return null;
        if (entry.Size > Array.MaxLength || entry.Blocks.Any(b => b.Offset + (long)b.PackedSize > file.Length))
            throw new GameFileException($"{path}: the package ends too early.");
        var result = new MemoryStream((int)Math.Min(entry.Size, 64u << 20)); // a damaged list can ask for any size
        foreach (var block in entry.Blocks)
            Unpack(block, result, path);
        if (result.Length != entry.Size)
            throw new GameFileException($"{path}: it unpacked to {result.Length} bytes, not {entry.Size}.");
        return result.ToArray();
    }

    private void Unpack(Block block, MemoryStream to, string path)
    {
        byte[] data = new byte[block.PackedSize];
        if (!file.TryReadAt(block.Offset, data))
            throw new GameFileException($"{path}: the package ends too early.");
        if (block.PackedSize == block.Size && data is not [0x78, ..]) // the first byte of packed data
        {
            to.Write(data);
            return;
        }
        try
        {
            using var unpack = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
            unpack.CopyTo(to);
        }
        catch (InvalidDataException e)
        {
            throw new GameFileException($"{path}: it is damaged in the package ({e.Message})");
        }
    }
}
