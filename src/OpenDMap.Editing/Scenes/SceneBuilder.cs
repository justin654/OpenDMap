using System.Collections.Immutable;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// Builds a Conquer Online .scene file (building, walkable bridge, or raised platform) from selected map CoverObjects / SceneObjects
/// and the map's underlying Blocked, GroundType, and Height cells.
/// </summary>
public static class SceneBuilder
{
    /// <summary>
    /// Compiles selected <paramref name="placed"/> objects and underlying map cells into a <see cref="SceneFile"/> anchored at
    /// <paramref name="anchorCell"/>. When <paramref name="includeArea"/> is true, captures the full bounding rectangle of map cells
    /// (ideal for walkable bridges and raised platforms).
    /// </summary>
    public static (SceneFile Scene, (int X, int Y) Anchor) Build(
        MapState state,
        IReadOnlyList<Placed> placed,
        Func<string, SceneFile?>? readScene = null,
        bool includeArea = true)
    {
        var covers = new List<(CoverObject Cover, bool IncludeFeetCells)>();
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;

        foreach (var item in placed)
        {
            if (item.Thing is CoverObject c)
            {
                covers.Add((c, true));
                var feet = MapGeometry.Feet(c);
                minX = Math.Min(minX, feet.Left);
                minY = Math.Min(minY, feet.Top);
                maxX = Math.Max(maxX, feet.Right);
                maxY = Math.Max(maxY, feet.Bottom);
            }
            else if (item.Thing is SceneObject existing && readScene?.Invoke(existing.File.Value) is { } existingFile)
            {
                foreach (var p in existingFile.Parts)
                {
                    int px = existing.X + p.CellX, py = existing.Y + p.CellY;
                    covers.Add((new CoverObject
                    {
                        Ani = new(260, p.Ani.Value),
                        Key = new(128, p.Key.Value),
                        X = px,
                        Y = py,
                        BaseWidth = Math.Max(1, p.Width),
                        BaseHeight = Math.Max(1, p.Height),
                        OffsetX = -p.PixelX,
                        OffsetY = -p.PixelY,
                        FrameInterval = p.FrameInterval,
                    }, true));
                    minX = Math.Min(minX, px - Math.Max(1, p.Width) + 1);
                    minY = Math.Min(minY, py - Math.Max(1, p.Height) + 1);
                    maxX = Math.Max(maxX, px);
                    maxY = Math.Max(maxY, py);
                }
            }
        }

        if (covers.Count == 0)
            throw new InvalidOperationException("Select at least one picture or scene on the map first.");

        // Anchor at the front-most (bottom-right-most) cell so cells run backwards cleanly as Conquer scenes expect
        int anchorX = maxX, anchorY = maxY;
        var scene = new SceneFile();

        for (int idx = 0; idx < covers.Count; idx++)
        {
            var (c, _) = covers[idx];
            // If includeArea is true, the first part carries the entire bounding rectangle's walkable/blocked/height deck cells!
            int partCellX = includeArea && idx == 0 ? maxX : c.X;
            int partCellY = includeArea && idx == 0 ? maxY : c.Y;
            int partW = includeArea && idx == 0 ? Math.Clamp(maxX - minX + 1, 1, 256) : Math.Clamp(c.BaseWidth, 1, 128);
            int partH = includeArea && idx == 0 ? Math.Clamp(maxY - minY + 1, 1, 256) : Math.Clamp(c.BaseHeight, 1, 128);

            // Adjust pixel offset if partCell shifted from c.X, c.Y to (maxX, maxY)
            var (origMidX, origMidY) = state.Places.CellMiddle(c.X, c.Y);
            var (partMidX, partMidY) = state.Places.CellMiddle(partCellX, partCellY);
            int pixelX = (origMidX - c.OffsetX) - partMidX;
            int pixelY = (origMidY - c.OffsetY) - partMidY;

            var cells = new SceneCell[partW * partH];
            for (int j = 0; j < partH; j++)
                for (int i = 0; i < partW; i++)
                {
                    // Conquer .scene cells run backwards: (partCellX - i, partCellY - j)
                    int mapX = partCellX - i, mapY = partCellY - j;
                    if (state.Places.Contains(mapX, mapY))
                    {
                        var mc = state.Cells[mapX, mapY];
                        cells[j * partW + i] = new(mc.Blocked, mc.GroundType, mc.Height);
                    }
                    else
                    {
                        cells[j * partW + i] = new(1, 0, 0);
                    }
                }

            scene.Parts.Add(new ScenePart
            {
                Ani = FitText(256, c.Ani.Value),
                Key = FitText(64, c.Key.Value),
                PixelX = pixelX,
                PixelY = pixelY,
                FrameInterval = c.FrameInterval,
                Width = partW,
                Height = partH,
                CellX = partCellX - anchorX,
                CellY = partCellY - anchorY,
                Cells = cells,
            });
        }

        return (scene, (anchorX, anchorY));
    }

    /// <summary>Registers a compiled <see cref="SceneFile"/> into OpenDMap's content-addressed project files and returns its SceneObject.</summary>
    public static (SceneObject Object, string Path, byte[] Bytes) PackageAsOwn(SceneFile scene, int anchorX, int anchorY)
    {
        byte[] bytes = scene.Write();
        string path = OwnFiles.Scene(bytes);
        var obj = new SceneObject
        {
            File = new(260, OwnFiles.InMaps(path)),
            X = anchorX,
            Y = anchorY,
        };
        return (obj, path, bytes);
    }

    private static FixedText FitText(int size, string value)
    {
        byte[] raw = GameText.Bytes(value);
        return raw.Length < size ? new(size, value)
            : new(size, GameText.Encoding.GetString(raw, 0, size - 1));
    }
}
