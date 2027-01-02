namespace OpenDMap.Formats;

public record struct SceneCell(int Blocked, int GroundType, int Height)
{
    public readonly bool IsBlocked => (Blocked & MapCell.BlockedBit) != 0;
    public readonly bool HasSurfaceFlag => (Blocked & MapCell.SurfaceBit) != 0;
}

/// <summary>One picture of a scene with the cells it covers. Cells run backwards from the part's own cell.</summary>
public sealed class ScenePart
{
    public FixedText Ani { get; init; } = new(256);
    public FixedText Key { get; init; } = new(64);
    public int PixelX { get; set; }
    public int PixelY { get; set; }
    public int FrameInterval { get; set; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int Thickness { get; set; }
    public int CellX { get; set; }
    public int CellY { get; set; }
    public int Raise { get; set; }
    public SceneCell[] Cells { get; init; } = [];
}

/// <summary>A .scene file. See docs/formats/scene.md.</summary>
public sealed class SceneFile
{
    private byte[] tail = [];
    public List<ScenePart> Parts { get; } = [];

    public static SceneFile Read(byte[] data, string name = "scene")
    {
        var r = new ByteReader(data, name);
        var scene = new SceneFile();
        for (int n = r.Count(356, "parts"); n > 0; n--)
        {
            FixedText ani = r.Text(256), key = r.Text(64);
            int pixelX = r.I32(), pixelY = r.I32(), interval = r.I32(), width = r.I32(), height = r.I32();
            int thickness = r.I32(), cellX = r.I32(), cellY = r.I32(), raise = r.I32();
            if (width < 0 || height < 0 || (long)width * height * 12 > r.Remaining)
                throw r.Error($"a part of {width} x {height} cells doesn't fit in the file");
            var cells = new SceneCell[width * height];
            for (int i = 0; i < cells.Length; i++)
                cells[i] = new(r.I32(), r.I32(), r.I32());
            scene.Parts.Add(new()
            {
                Ani = ani, Key = key, PixelX = pixelX, PixelY = pixelY, FrameInterval = interval, Width = width, Height = height,
                Thickness = thickness, CellX = cellX, CellY = cellY, Raise = raise, Cells = cells,
            });
        }
        scene.tail = r.Rest();
        return scene;
    }

    public byte[] Write()
    {
        var w = new ByteWriter();
        w.I32(Parts.Count);
        foreach (var part in Parts)
        {
            w.Text(part.Ani, 256);
            w.Text(part.Key, 64);
            foreach (int value in (ReadOnlySpan<int>)[part.PixelX, part.PixelY, part.FrameInterval, part.Width, part.Height, part.Thickness,
                part.CellX, part.CellY, part.Raise])
                w.I32(value);
            foreach (var cell in part.Cells)
            {
                w.I32(cell.Blocked);
                w.I32(cell.GroundType);
                w.I32(cell.Height);
            }
        }
        w.Bytes(tail);
        return w.ToArray();
    }
}
