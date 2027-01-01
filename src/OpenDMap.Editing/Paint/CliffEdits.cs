using System.Buffers;
using System.Collections.Immutable;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// Extrudes 2.5D vertical shaded cliff walls (<see cref="CliffPixels"/>) straight downward (+Y) into empty sky/hole regions
/// below south-facing world brinks, and self-heals/cleans cliffs as islands are expanded or sky chasms are carved.
/// </summary>
public static class CliffEdits
{
    private const int TileSize = PaintPlane.Size;
    private const int TileCount = PaintPlane.Count;

    private readonly record struct Bounds(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    private sealed class Extruder(
        GroundPaint paint, GroundPaint? beforePaint, PaintBase ground, PaintSource baseMat,
        CliffStyle style, int dropPx, int maxDrop, bool organic, Bounds upd, Bounds read) : IDisposable
    {
        private readonly int updCount = upd.Width * upd.Height;
        private readonly byte[] topLand = Rent(read.Width * read.Height);
        private readonly byte[] changed = beforePaint is not null ? Rent(read.Width * read.Height) : [];
        private readonly byte[] lit = Rent(upd.Width * upd.Height);
        private readonly byte[] shd = Rent(upd.Width * upd.Height);
        private readonly byte[] ovh = Rent(upd.Width * upd.Height);
        private readonly byte[] mask = Rent(upd.Width * upd.Height);
        private GroundPaint outPaint = paint;
        private int litSlot, shdSlot, ovhSlot, holeSlot = -1;

        private static byte[] Rent(int n)
        {
            var a = ArrayPool<byte>.Shared.Rent(n);
            a.AsSpan(0, n).Clear();
            return a;
        }

        public void Dispose()
        {
            ArrayPool<byte>.Shared.Return(topLand);
            if (changed.Length > 0) ArrayPool<byte>.Shared.Return(changed);
            ArrayPool<byte>.Shared.Return(lit);
            ArrayPool<byte>.Shared.Return(shd);
            ArrayPool<byte>.Shared.Return(ovh);
            ArrayPool<byte>.Shared.Return(mask);
        }

        public GroundPaint Run()
        {
            if (!SampleLand())
                return outPaint;
            RegisterSlots();
            SeedMask();
            ExtrudeColumns();
            return ApplyToTiles();
        }

        private bool SampleLand()
        {
            bool anySky = false, anyLand = false, anyCliff = false;
            using var part = new RentedBytes(TileCount);
            using var sum = new RentedBytes(TileCount);
            using var all = new RentedBytes(TileCount);
            using var prev = new RentedBytes(TileCount);
            for (int tr = read.Top / TileSize; tr <= (read.Bottom - 1) / TileSize; tr++)
                for (int tc = read.Left / TileSize; tc <= (read.Right - 1) / TileSize; tc++)
                    SampleTile(IsBasePieceSolid(ground, tc, tr), tc, tr, sum.Span, all.Span, part.Span, prev.Span,
                        ref anySky, ref anyLand, ref anyCliff);
            return anySky && (anyLand || anyCliff);
        }

        private void SampleTile(
            bool solid, int tc, int tr, Span<byte> sum, Span<byte> all, Span<byte> part, Span<byte> prevSum,
            ref bool anySky, ref bool anyLand, ref bool anyCliff)
        {
            int tx0 = Math.Max(read.Left, tc * TileSize), tx1 = Math.Min(read.Right, (tc + 1) * TileSize);
            int ty0 = Math.Max(read.Top, tr * TileSize), ty1 = Math.Min(read.Bottom, (tr + 1) * TileSize);
            if (tx0 >= tx1 || ty0 >= ty1) return;
            var tile = outPaint.Tile(tc, tr);
            var prevTile = beforePaint?.Tile(tc, tr);
            if (tile is null)
            {
                FillNullTile(solid, prevTile is not null, tx0, tx1, ty0, ty1, ref anySky, ref anyLand);
                return;
            }
            ReadTopLandSum(outPaint, tile, solid, sum, all, part, ref anyCliff);
            bool diff = changed.Length > 0 && !ReferenceEquals(tile, prevTile);
            if (diff)
            {
                if (prevTile is null) prevSum.Fill(solid ? (byte)255 : (byte)0);
                else { bool d = false; ReadTopLandSum(beforePaint!, prevTile, solid, prevSum, all, part, ref d); }
            }
            CopyTileRows(tx0, tx1, ty0, ty1, tc, tr, diff, sum, prevSum, ref anySky, ref anyLand);
        }

        private void FillNullTile(bool solid, bool hadPrev, int tx0, int tx1, int ty0, int ty1, ref bool anySky, ref bool anyLand)
        {
            if (solid) anyLand = true; else anySky = true;
            for (int gy = ty0; gy < ty1; gy++)
            {
                int off = (gy - read.Top) * read.Width + (tx0 - read.Left);
                topLand.AsSpan(off, tx1 - tx0).Fill(solid ? (byte)255 : (byte)0);
                if (changed.Length > 0 && hadPrev) changed.AsSpan(off, tx1 - tx0).Fill(1);
            }
        }

        private void CopyTileRows(
            int tx0, int tx1, int ty0, int ty1, int tc, int tr, bool diff,
            ReadOnlySpan<byte> sum, ReadOnlySpan<byte> prevSum, ref bool anySky, ref bool anyLand)
        {
            int len = tx1 - tx0;
            for (int gy = ty0; gy < ty1; gy++)
            {
                int tOff = (gy - tr * TileSize) * TileSize + (tx0 - tc * TileSize);
                int rOff = (gy - read.Top) * read.Width + (tx0 - read.Left);
                var src = sum.Slice(tOff, len);
                src.CopyTo(topLand.AsSpan(rOff, len));
                anyLand |= src.ContainsAnyExcept((byte)0);
                anySky |= src.ContainsAnyExcept((byte)255);
                if (!diff) continue;
                var pRow = prevSum.Slice(tOff, len);
                for (int k = 0; k < len; k++)
                    if (Math.Abs(src[k] - pRow[k]) >= 32 || (src[k] >= 135) != (pRow[k] >= 135))
                        changed[rOff + k] = 1;
            }
        }

        private void RegisterSlots()
        {
            (outPaint, litSlot) = PaintEdits.With(outPaint, baseMat with { Width = dropPx, Height = PaintSource.EncodeCliffHeight(style, CliffFace.Lit) });
            (outPaint, shdSlot) = PaintEdits.With(outPaint, baseMat with { Width = dropPx, Height = PaintSource.EncodeCliffHeight(style, CliffFace.Shadow) });
            (outPaint, ovhSlot) = PaintEdits.With(outPaint, baseMat with { Width = dropPx, Height = PaintSource.EncodeCliffHeight(style, CliffFace.Overhang) });
            for (int tr = upd.Top / TileSize; tr <= (upd.Bottom - 1) / TileSize && holeSlot < 0; tr++)
                for (int tc = upd.Left / TileSize; tc <= (upd.Right - 1) / TileSize; tc++)
                    if (IsBasePieceSolid(ground, tc, tr)) { (outPaint, holeSlot) = PaintEdits.With(outPaint, PaintSource.Hole); break; }
        }

        private void SeedMask()
        {
            if (changed.Length == 0) { mask.AsSpan(0, updCount).Fill(1); return; }
            for (int py = upd.Top; py < upd.Bottom; py++)
                changed.AsSpan((py - read.Top) * read.Width + (upd.Left - read.Left), upd.Width)
                    .CopyTo(mask.AsSpan((py - upd.Top) * upd.Width, upd.Width));
        }

        private void ExtrudeColumns()
        {
            for (int gx = upd.Left; gx < upd.Right; gx++)
            {
                int rx = gx - read.Left;
                for (int gy = read.Top + 1; gy < upd.Bottom; gy++)
                {
                    int ry = gy - read.Top;
                    if (topLand[(ry - 1) * read.Width + rx] < 135 || topLand[ry * read.Width + rx] >= 135) continue;
                    if (changed.Length > 0 && !WasBrinkTouched(rx, ry)) continue;
                    gy += Math.Max(0, ExtrudeBrink(gx, gy, rx, ry) - 1);
                }
            }
        }

        private int ExtrudeBrink(int gx, int gy, int rx, int ry)
        {
            int ux = gx - upd.Left, rxL = Math.Max(0, rx - 6), rxR = Math.Min(read.Width - 1, rx + 6);
            double slope = (double)(FindNearestBrink(rxR, ry) - FindNearestBrink(rxL, ry)) / Math.Max(1, rxR - rxL);
            double litShare = PaintStroke.Smooth(0.5 + slope * 0.95);
            int dropH = ComputeDropHeight(style, organic, dropPx, gx, gy - 1);
            for (int cy = Math.Max(upd.Top, gy - 8); cy < Math.Min(upd.Bottom, gy + maxDrop); cy++)
                mask[(cy - upd.Top) * upd.Width + ux] = 1;
            SealFringe(gy, rx, ux);
            int dy = 0;
            for (; dy < dropH && gy + dy < upd.Bottom; dy++)
            {
                int py = gy + dy;
                byte landAt = topLand[(py - read.Top) * read.Width + rx];
                if (landAt >= 225) break;
                if (py >= upd.Top) WriteCliffPixel(dy, dropH, landAt, litShare, (py - upd.Top) * upd.Width + ux);
            }
            return dy;
        }

        private void SealFringe(int gy, int rx, int ux)
        {
            for (int up = 1; up <= 8 && gy - up >= Math.Max(read.Top, upd.Top); up++)
            {
                byte landAbove = topLand[(gy - up - read.Top) * read.Width + rx];
                if (landAbove == 255) break;
                int idx = (gy - up - upd.Top) * upd.Width + ux;
                ovh[idx] = (byte)Math.Max(ovh[idx], 255 - landAbove);
            }
        }

        private void WriteCliffPixel(int dy, int dropH, byte landAt, double litShare, int idx)
        {
            int avail = Math.Min(dy == dropH - 1 ? 110 : dy == dropH - 2 ? 210 : 255, 255 - landAt);
            if (avail <= 0) return;
            double ovhFrac = Math.Clamp(
                (dy < 5 ? (5 - dy) / 5.0 * 0.74 : 0.0) + (dy > dropH - 5 ? (dy - (dropH - 5)) / 5.0 * 0.30 : 0.0), 0.0, 0.84);
            int ovhW = (int)Math.Round(avail * ovhFrac), rem = avail - ovhW, litW = (int)Math.Round(rem * litShare);
            (ovh[idx], lit[idx], shd[idx]) = ((byte)ovhW, (byte)litW, (byte)(rem - litW));
        }

        private GroundPaint ApplyToTiles() =>
            PaintTiles.Change(outPaint, new(upd.Left, upd.Top, upd.Right, upd.Bottom), (tc, tr, tile) =>
            {
                int tx0 = Math.Max(upd.Left, tc * TileSize), tx1 = Math.Min(upd.Right, (tc + 1) * TileSize);
                int ty0 = Math.Max(upd.Top, tr * TileSize), ty1 = Math.Min(upd.Bottom, (tr + 1) * TileSize);
                if (tx0 >= tx1 || ty0 >= ty1 || !AnyNonZero(mask, tx0, tx1, ty0, ty1)) return tile;
                bool hasNew = AnyNonZero(ovh, tx0, tx1, ty0, ty1) || AnyNonZero(lit, tx0, tx1, ty0, ty1) || AnyNonZero(shd, tx0, tx1, ty0, ty1);
                return !hasNew && tile?.Parts.Any(p => outPaint.Sources[p.Source].IsCliff) != true
                    ? tile : BlendTile(tile, IsBasePieceSolid(ground, tc, tr), tc, tr, tx0, tx1, ty0, ty1);
            }, default);

        private bool AnyNonZero(byte[] buf, int tx0, int tx1, int ty0, int ty1)
        {
            for (int gy = ty0; gy < ty1; gy++)
                if (buf.AsSpan((gy - upd.Top) * upd.Width + (tx0 - upd.Left), tx1 - tx0).ContainsAnyExcept((byte)0)) return true;
            return false;
        }

        private PaintTile? BlendTile(PaintTile? tile, bool solid, int tc, int tr, int tx0, int tx1, int ty0, int ty1)
        {
            var w = new Dictionary<int, byte[]>();
            byte[] Plane(int src) => w.TryGetValue(src, out var a) ? a : w[src] = Rent(TileCount);
            try
            {
                if (tile is not null) foreach (var part in tile.Parts) part.Weight.Read(Plane(part.Source).AsSpan(0, TileCount));
                BlendRows(w, Plane(ovhSlot), Plane(litSlot), Plane(shdSlot), solid && holeSlot >= 0 ? Plane(holeSlot) : null, solid, tc, tr, tx0, tx1, ty0, ty1);
                var parts = ImmutableArray.CreateBuilder<PaintPart>();
                foreach (var (src, arr) in w.OrderBy(kv => kv.Key))
                    if (PaintPlane.Of(arr.AsSpan(0, TileCount)) is { } plane) parts.Add(new(src, plane));
                return parts.Count == 0 ? null : new PaintTile(parts.ToImmutable());
            }
            finally { foreach (var arr in w.Values) ArrayPool<byte>.Shared.Return(arr); }
        }

        private void BlendRows(Dictionary<int, byte[]> w, byte[] ovhP, byte[] litP, byte[] shdP, byte[]? holeP, bool solid, int tc, int tr, int tx0, int tx1, int ty0, int ty1)
        {
            int[] cliffK = [.. w.Keys.Where(k => outPaint.Sources[k].IsCliff)];
            int[] landK = [.. w.Keys.Where(k => !outPaint.Sources[k].IsCliff && outPaint.Sources[k].Kind != PaintKind.Empty)];
            int[] emptyK = [.. w.Keys.Where(k => outPaint.Sources[k].Kind == PaintKind.Empty)];
            for (int gy = ty0; gy < ty1; gy++)
                for (int gx = tx0; gx < tx1; gx++)
                {
                    int u = (gy - upd.Top) * upd.Width + (gx - upd.Left);
                    if (mask[u] != 0)
                        BlendPixel(w, cliffK, landK, emptyK, ovhP, litP, shdP, holeP, solid, (gy - tr * TileSize) * TileSize + (gx - tc * TileSize), ovh[u], lit[u], shd[u]);
                }
        }

        private bool WasBrinkTouched(int rx, int ry)
        {
            int x0 = Math.Max(0, rx - 8), len = Math.Min(read.Width - 1, rx + 8) - x0 + 1;
            for (int y = Math.Max(0, ry - 10); y <= Math.Min(read.Height - 1, ry + 10); y++)
                if (changed.AsSpan(y * read.Width + x0, len).ContainsAnyExcept((byte)0)) return true;
            return false;
        }

        private int FindNearestBrink(int rx, int centerRy)
        {
            int bestRy = centerRy - 1, bestDist = int.MaxValue;
            for (int ry = Math.Max(1, centerRy - 18); ry <= Math.Min(read.Height - 1, centerRy + 18); ry++)
            {
                if (topLand[(ry - 1) * read.Width + rx] < 135 || topLand[ry * read.Width + rx] >= 135) continue;
                int dist = Math.Abs(ry - centerRy);
                if (dist < bestDist) { bestDist = dist; bestRy = ry - 1; }
            }
            return bestRy;
        }
    }

    /// <summary>Finds any cliff base texture, drop height, and style near <paramref name="nearBox"/> (or anywhere on <paramref name="paint"/> when <paramref name="globalFallback"/> is true).</summary>
    public static (PaintSource Material, int DropPx, CliffStyle Style)? ExistingCliffInfo(
        GroundPaint? paint, PixelRect? nearBox = null, bool globalFallback = true)
    {
        if (paint is null) return null;
        if (nearBox is { } box && FindLocalCliff(paint, box) is { } local) return Decode(local);
        return globalFallback && paint.Sources.FirstOrDefault(s => s.IsCliff) is { Paths.IsEmpty: false } found ? Decode(found) : null;

        static (PaintSource, int, CliffStyle) Decode(PaintSource s) =>
            (s with { Width = 0, Height = 0 }, s.Width > 0 ? s.Width : 48, PaintSource.DecodeCliffHeight(s.Height).Style);
    }

    public static PaintSource? ExistingCliffMaterial(GroundPaint? paint, PixelRect? nearBox = null) =>
        ExistingCliffInfo(paint, nearBox)?.Material;

    public static GroundPaint ExtrudeOverSky(
        GroundPaint paint, GroundPixels pixels, PixelRect touchedBox, PaintSource? cliffMaterial,
        int edgeCells, bool organic, CliffStyle style = CliffStyle.Rocky, GroundPaint? beforePaint = null)
    {
        if (style == CliffStyle.Flat) return paint;
        var existing = ExistingCliffInfo(paint, touchedBox, globalFallback: cliffMaterial is null);
        var baseMat = cliffMaterial is { Kind: PaintKind.Texture, Paths.IsEmpty: false }
            ? cliffMaterial with { Width = 0, Height = 0 } : existing?.Material;
        if (baseMat is null) return paint;
        var (active, dropPx, maxDrop) = ResolveDrop(existing, baseMat, cliffMaterial is null, edgeCells, organic, style);
        int gw = paint.Columns * TileSize, gh = paint.Rows * TileSize;
        var upd = new Bounds(Math.Clamp(touchedBox.Left - 10, 0, gw), Math.Clamp(touchedBox.Top - 10, 0, gh),
            Math.Clamp(touchedBox.Right + 10, 0, gw), Math.Clamp(touchedBox.Bottom + maxDrop, 0, gh));
        if (upd.Width <= 0 || upd.Height <= 0) return paint;
        var read = new Bounds(Math.Max(0, upd.Left - 8), Math.Max(0, upd.Top - maxDrop), Math.Min(gw, upd.Right + 8), upd.Bottom);
        using var extruder = new Extruder(paint, beforePaint, pixels.Base, baseMat, active, dropPx, maxDrop, organic, upd, read);
        return extruder.Run();
    }

    internal static bool IsBasePieceSolid(PaintBase ground, int tileCol, int tileRow)
    {
        if (ground.File is not PieceGround pg) return true;
        int pSize = Math.Max(1, ground.Stamp.PieceSize);
        int pc = tileCol * TileSize / pSize, pr = tileRow * TileSize / pSize;
        return pc >= 0 && pc < pg.Columns && pr >= 0 && pr < pg.Rows && pg.Pieces[pr * pg.Columns + pc] != PieceGround.Empty;
    }

    private static (CliffStyle Style, int DropPx, int MaxDrop) ResolveDrop(
        (PaintSource Material, int DropPx, CliffStyle Style)? existing, PaintSource baseMat, bool noOverride,
        int edgeCells, bool organic, CliffStyle style)
    {
        var active = existing is { } ex && ex.Material.Equals(baseMat) && noOverride
            ? ex.Style : !organic && style == CliffStyle.Rocky ? CliffStyle.Podium : style;
        int scale = active == CliffStyle.Spire ? 32 : 24;
        double mul = active == CliffStyle.Spire ? 1.85 : 1.45;
        int dropPx = existing is { } m && m.Material.Equals(baseMat) && m.Style == active
            ? m.DropPx : Math.Clamp(edgeCells * scale, 20, 150);
        return (active, dropPx, (int)Math.Ceiling(dropPx * mul) + 10);
    }

    private static PaintSource? FindLocalCliff(GroundPaint paint, PixelRect box)
    {
        int minTc = Math.Clamp((box.Left - 48) / TileSize, 0, paint.Columns - 1), maxTc = Math.Clamp((box.Right + 48) / TileSize, 0, paint.Columns - 1);
        int minTr = Math.Clamp((box.Top - 48) / TileSize, 0, paint.Rows - 1), maxTr = Math.Clamp((box.Bottom + 180) / TileSize, 0, paint.Rows - 1);
        for (int tr = minTr; tr <= maxTr; tr++)
            for (int tc = minTc; tc <= maxTc; tc++)
                if (paint.Tile(tc, tr) is { } tile)
                    foreach (var part in tile.Parts)
                        if (paint.Sources[part.Source] is { IsCliff: true, Paths.IsEmpty: false } local) return local;
        return null;
    }

    private static void BlendPixel(
        Dictionary<int, byte[]> w, int[] cliffK, int[] landK, int[] emptyK,
        byte[] ovh, byte[] lit, byte[] shd, byte[]? hole, bool solid, int p, int wOvh, int wLit, int wShd)
    {
        int landSum = Sum(w, landK, p, false), oldCliff = Sum(w, cliffK, p, true), emptySum = Sum(w, emptyK, p, true);
        int maxAvail = Math.Max(0, 255 - landSum), skyRoom = solid ? Math.Min(maxAvail, emptySum + oldCliff) : maxAvail;
        int total = wOvh + wLit + wShd;
        if (total > skyRoom && total > 0)
        {
            wOvh = wOvh * skyRoom / total;
            wLit = wLit * skyRoom / total;
            wShd = Math.Max(0, skyRoom - wOvh - wLit);
            total = wOvh + wLit + wShd;
        }
        (ovh[p], lit[p], shd[p]) = ((byte)wOvh, (byte)wLit, (byte)wShd);
        if (hole is not null) hole[p] = (byte)Math.Max(0, skyRoom - total);
        else if (!solid && emptyK.Length > 0 && emptySum > total) w[emptyK[0]][p] = (byte)Math.Min(maxAvail - total, emptySum - total);

        static int Sum(Dictionary<int, byte[]> d, int[] keys, int idx, bool clear)
        {
            int s = 0;
            foreach (int k in keys) { s += d[k][idx]; if (clear) d[k][idx] = 0; }
            return s;
        }
    }

    private static void ReadTopLandSum(
        GroundPaint paint, PaintTile tile, bool solid, Span<byte> sum, Span<byte> all, Span<byte> part, ref bool anyCliff)
    {
        sum.Clear();
        all.Clear();
        foreach (var pt in tile.Parts)
        {
            var src = paint.Sources[pt.Source];
            anyCliff |= src.IsCliff;
            pt.Weight.Read(part);
            TileBytes.Add(all, part);
            if (src.Kind != PaintKind.Empty && !src.IsCliff) TileBytes.Add(sum, part);
        }
        if (!solid) return;
        for (int i = 0; i < TileCount; i++) sum[i] = (byte)Math.Min(255, sum[i] + (255 - all[i]));
    }

    private static int ComputeDropHeight(CliffStyle style, bool organic, int dropPx, int gx, int brinkY) =>
        !organic ? dropPx : style switch
        {
            CliffStyle.Spire => Math.Max(10, (int)Math.Round(dropPx * Math.Clamp(
                0.32 + (0.72 + 0.42 * PaintStroke.EdgeNoise(gx * 0.45, brinkY * 0.20, 811))
                * ((1.0 - Math.Abs(PaintStroke.EdgeNoise(gx * 1.65, brinkY * 0.35, 911))) * 0.95
                   + (1.0 - Math.Abs(PaintStroke.EdgeNoise(gx * 4.2, brinkY * 0.50, 977))) * 0.32), 0.28, 1.78))),
            CliffStyle.Mesa => Math.Max(14, (int)Math.Round(dropPx * Math.Clamp(
                Math.Round((0.85 + 0.30 * PaintStroke.EdgeNoise(gx * 0.65, brinkY * 0.25, 911)) * 4.0) / 4.0, 0.50, 1.25))),
            CliffStyle.Rocky => Math.Max(12, (int)Math.Round(dropPx * Math.Clamp(
                0.84 + PaintStroke.EdgeNoise(gx * 0.95, brinkY * 0.30, 911) * 0.30
                     + PaintStroke.EdgeNoise(gx * 2.75, brinkY * 0.50, 977) * 0.17, 0.44, 1.38))),
            CliffStyle.Podium or CliffStyle.Flat or _ => dropPx,
        };
}
