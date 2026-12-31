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

    /// <summary>Finds any cliff base texture, drop height, and style near <paramref name="nearBox"/> (or anywhere on <paramref name="paint"/> when <paramref name="globalFallback"/> is true).</summary>
    public static (PaintSource Material, int DropPx, CliffStyle Style)? ExistingCliffInfo(
        GroundPaint? paint, PixelRect? nearBox = null, bool globalFallback = true)
    {
        if (paint is null)
            return null;

        if (nearBox is { } box)
        {
            int minTc = Math.Clamp((box.Left - 48) / TileSize, 0, paint.Columns - 1);
            int maxTc = Math.Clamp((box.Right + 48) / TileSize, 0, paint.Columns - 1);
            int minTr = Math.Clamp((box.Top - 48) / TileSize, 0, paint.Rows - 1);
            int maxTr = Math.Clamp((box.Bottom + 180) / TileSize, 0, paint.Rows - 1);
            for (int tr = minTr; tr <= maxTr; tr++)
                for (int tc = minTc; tc <= maxTc; tc++)
                    if (paint.Tile(tc, tr) is { } tile)
                        foreach (var part in tile.Parts)
                            if (paint.Sources[part.Source] is { IsCliff: true, Paths.IsEmpty: false } local)
                                return DecodeInfo(local);
        }

        if (!globalFallback)
            return null;

        return paint.Sources.FirstOrDefault(s => s.IsCliff) is { Paths.IsEmpty: false } found
            ? DecodeInfo(found)
            : null;

        static (PaintSource, int, CliffStyle) DecodeInfo(PaintSource s) =>
            (s with { Width = 0, Height = 0 }, s.Width > 0 ? s.Width : 48, PaintSource.DecodeCliffHeight(s.Height).Style);
    }

    public static PaintSource? ExistingCliffMaterial(GroundPaint? paint, PixelRect? nearBox = null) =>
        ExistingCliffInfo(paint, nearBox)?.Material;

    public static GroundPaint ExtrudeOverSky(
        GroundPaint paint,
        GroundPixels pixels,
        PixelRect touchedBox,
        PaintSource? cliffMaterial,
        int edgeCells,
        bool organic,
        CliffStyle style = CliffStyle.Rocky,
        GroundPaint? beforePaint = null)
    {
        if (style == CliffStyle.Flat)
            return paint;

        var localExisting = ExistingCliffInfo(paint, touchedBox, globalFallback: cliffMaterial is null);
        var baseMat = cliffMaterial is { Kind: PaintKind.Texture, Paths.IsEmpty: false }
            ? cliffMaterial with { Width = 0, Height = 0 }
            : localExisting?.Material;
        if (baseMat is null)
            return paint;

        CliffStyle activeStyle = localExisting is { } exStyle && exStyle.Material.Equals(baseMat) && cliffMaterial is null
            ? exStyle.Style
            : (!organic && style == CliffStyle.Rocky ? CliffStyle.Podium : style);

        int gw = paint.Columns * TileSize, gh = paint.Rows * TileSize;
        int baseScale = activeStyle == CliffStyle.Spire ? 32 : 24;
        int cliffDropPx = localExisting is { } ex && ex.Material.Equals(baseMat) && ex.Style == activeStyle
            ? ex.DropPx
            : Math.Clamp(edgeCells * baseScale, 20, 150);
        int maxDrop = (int)Math.Ceiling(cliffDropPx * (activeStyle == CliffStyle.Spire ? 1.85 : 1.45)) + 10;

        int updLeft = Math.Clamp(touchedBox.Left - 10, 0, gw);
        int updRight = Math.Clamp(touchedBox.Right + 10, 0, gw);
        int updTop = Math.Clamp(touchedBox.Top - 10, 0, gh);
        int updBottom = Math.Clamp(touchedBox.Bottom + maxDrop, 0, gh);
        int uw = updRight - updLeft, uh = updBottom - updTop;
        if (uw <= 0 || uh <= 0)
            return paint;

        int readLeft = Math.Max(0, updLeft - 8);
        int readRight = Math.Min(gw, updRight + 8);
        int readTop = Math.Max(0, updTop - maxDrop);
        int readBottom = updBottom;
        int rw = readRight - readLeft, rh = readBottom - readTop;

        byte[] topLandArr = ArrayPool<byte>.Shared.Rent(rw * rh);
        byte[]? changedArr = beforePaint is not null ? ArrayPool<byte>.Shared.Rent(rw * rh) : null;
        try
        {
            var topLand = topLandArr.AsSpan(0, rw * rh);
            topLand.Clear();
            var changed = changedArr is not null ? changedArr.AsSpan(0, rw * rh) : Span<byte>.Empty;
            if (!changed.IsEmpty)
                changed.Clear();

            bool anySky = false, anyLand = false, anyExistingCliff = false;
            int minTc = readLeft / TileSize, maxTc = (readRight - 1) / TileSize;
            int minTr = readTop / TileSize, maxTr = (readBottom - 1) / TileSize;

            using var partBuf = new RentedBytes(TileCount);
            using var sumBuf = new RentedBytes(TileCount);
            using var allBuf = new RentedBytes(TileCount);
            using var prevSumBuf = new RentedBytes(TileCount);

            for (int tr = minTr; tr <= maxTr; tr++)
            {
                for (int tc = minTc; tc <= maxTc; tc++)
                {
                    bool baseSolid = IsBasePieceSolid(pixels.Base, tc, tr);
                    var tile = paint.Tile(tc, tr);
                    var prevTile = beforePaint?.Tile(tc, tr);

                    int tx0 = Math.Max(readLeft, tc * TileSize), tx1 = Math.Min(readRight, (tc + 1) * TileSize);
                    int ty0 = Math.Max(readTop, tr * TileSize), ty1 = Math.Min(readBottom, (tr + 1) * TileSize);
                    if (tx0 >= tx1 || ty0 >= ty1)
                        continue;

                    if (tile is null)
                    {
                        byte fill = baseSolid ? (byte)255 : (byte)0;
                        if (baseSolid) anyLand = true; else anySky = true;
                        for (int gy = ty0; gy < ty1; gy++)
                            topLand.Slice((gy - readTop) * rw + (tx0 - readLeft), tx1 - tx0).Fill(fill);
                        if (!changed.IsEmpty && prevTile is not null)
                            for (int gy = ty0; gy < ty1; gy++)
                                changed.Slice((gy - readTop) * rw + (tx0 - readLeft), tx1 - tx0).Fill(1);
                        continue;
                    }

                    ReadTopLandSum(paint, tile, baseSolid, sumBuf.Span, allBuf.Span, partBuf.Span, ref anyExistingCliff);
                    bool diffTile = !changed.IsEmpty && !ReferenceEquals(tile, prevTile);
                    if (diffTile)
                    {
                        if (prevTile is null)
                            prevSumBuf.Span.Fill(baseSolid ? (byte)255 : (byte)0);
                        else
                        {
                            bool dummy = false;
                            ReadTopLandSum(beforePaint!, prevTile, baseSolid, prevSumBuf.Span, allBuf.Span, partBuf.Span, ref dummy);
                        }
                    }

                    for (int gy = ty0; gy < ty1; gy++)
                    {
                        int localY = gy - tr * TileSize;
                        int tileOff = localY * TileSize + (tx0 - tc * TileSize);
                        int spanLen = tx1 - tx0;
                        var srcRow = sumBuf.Span.Slice(tileOff, spanLen);
                        int rowOff = (gy - readTop) * rw + (tx0 - readLeft);
                        var dstRow = topLand.Slice(rowOff, spanLen);
                        srcRow.CopyTo(dstRow);
                        if (!anyLand && srcRow.ContainsAnyExcept((byte)0))
                            anyLand = true;
                        if (!anySky && srcRow.ContainsAnyExcept((byte)255))
                            anySky = true;

                        if (diffTile)
                        {
                            var prevRow = prevSumBuf.Span.Slice(tileOff, spanLen);
                            var chgRow = changed.Slice(rowOff, spanLen);
                            for (int k = 0; k < spanLen; k++)
                            {
                                int sNow = srcRow[k], sPrev = prevRow[k];
                                if (Math.Abs(sNow - sPrev) >= 32 || (sNow >= 135) != (sPrev >= 135))
                                    chgRow[k] = 1;
                            }
                        }
                    }
                }
            }

            if (!anySky || (!anyLand && !anyExistingCliff))
                return paint;

            (paint, int litIdx) = PaintEdits.With(paint, baseMat with { Width = cliffDropPx, Height = PaintSource.EncodeCliffHeight(activeStyle, CliffFace.Lit) });
            (paint, int shdIdx) = PaintEdits.With(paint, baseMat with { Width = cliffDropPx, Height = PaintSource.EncodeCliffHeight(activeStyle, CliffFace.Shadow) });
            (paint, int ovhIdx) = PaintEdits.With(paint, baseMat with { Width = cliffDropPx, Height = PaintSource.EncodeCliffHeight(activeStyle, CliffFace.Overhang) });
            int holeIdx = -1;

            int uCount = uw * uh;
            byte[] litArr = ArrayPool<byte>.Shared.Rent(uCount);
            byte[] shdArr = ArrayPool<byte>.Shared.Rent(uCount);
            byte[] ovhArr = ArrayPool<byte>.Shared.Rent(uCount);
            byte[] maskArr = ArrayPool<byte>.Shared.Rent(uCount);
            try
            {
                var litSpan = litArr.AsSpan(0, uCount);
                var shdSpan = shdArr.AsSpan(0, uCount);
                var ovhSpan = ovhArr.AsSpan(0, uCount);
                var maskSpan = maskArr.AsSpan(0, uCount);
                litSpan.Clear();
                shdSpan.Clear();
                ovhSpan.Clear();
                if (changed.IsEmpty)
                    maskSpan.Fill(1);
                else
                {
                    maskSpan.Clear();
                    // Any pixel whose topLand changed clears old cliffs at that pixel (e.g. island expanded over old cliff)
                    for (int py = updTop; py < updBottom; py++)
                    {
                        var chgSrc = changed.Slice((py - readTop) * rw + (updLeft - readLeft), uw);
                        var mDst = maskSpan.Slice((py - updTop) * uw, uw);
                        chgSrc.CopyTo(mDst);
                    }
                }

                for (int gx = updLeft; gx < updRight; gx++)
                {
                    int rx = gx - readLeft;
                    for (int gy = readTop + 1; gy < updBottom; gy++)
                    {
                        byte above = topLand[(gy - 1 - readTop) * rw + rx];
                        byte here = topLand[(gy - readTop) * rw + rx];
                        if (above < 135 || here >= 135)
                            continue;

                        // If we have beforePaint, only re-extrude brinks where the stroke actually modified land/sky nearby!
                        if (!changed.IsEmpty && !WasBrinkTouched(changed, rw, rh, rx, gy - readTop))
                            continue;

                        int brinkY = gy - 1;
                        int rxL = Math.Max(0, rx - 6), rxR = Math.Min(rw - 1, rx + 6);
                        int brinkL = FindNearestBrink(topLand, rw, rh, rxL, gy - readTop);
                        int brinkR = FindNearestBrink(topLand, rw, rh, rxR, gy - readTop);
                        double slope = (double)(brinkR - brinkL) / Math.Max(1, rxR - rxL);
                        // slope > 0 => down-right (\) SW cliff wall (faces NW sunlight); slope < 0 => up-right (/) SE cliff wall (shadowed)
                        double litShare = PaintStroke.Smooth(0.5 + slope * 0.95);

                        int dropH = ComputeDropHeight(activeStyle, organic, cliffDropPx, gx, brinkY);

                        // Mark the entire vertical column below this touched brink (out to maxDrop) as owned by this extrusion
                        // so old longer cliffs from a reshaped brink are cleanly replaced too.
                        int clearEnd = Math.Min(updBottom, gy + maxDrop);
                        for (int cy = Math.Max(updTop, gy - 8); cy < clearEnd; cy++)
                            maskSpan[(cy - updTop) * uw + (gx - updLeft)] = 1;

                        // Seal any partial-alpha anti-aliased sky fringe in the 1..8 pixels right above gy so sky blue
                        // never bleeds between the top land brink and the top of the vertical cliff wall!
                        for (int up = 1; up <= 8 && gy - up >= Math.Max(readTop, updTop); up++)
                        {
                            int uy = gy - up;
                            byte landAbove = topLand[(uy - readTop) * rw + rx];
                            if (landAbove == 255)
                                break;
                            int seal = 255 - landAbove;
                            int uUpIdx = (uy - updTop) * uw + (gx - updLeft);
                            ovhSpan[uUpIdx] = (byte)Math.Max(ovhSpan[uUpIdx], seal);
                        }

                        int dy = 0;
                        for (; dy < dropH && gy + dy < updBottom; dy++)
                        {
                            int py = gy + dy;
                            byte landAt = topLand[(py - readTop) * rw + rx];
                            if (landAt >= 225)
                                break; // Hit a lower solid terrace below!

                            if (py < updTop)
                                continue;

                            int tipAlpha = dy == dropH - 1 ? 110 : dy == dropH - 2 ? 210 : 255;
                            int avail = Math.Min(tipAlpha, 255 - landAt);
                            if (avail <= 0)
                                continue;

                            double topUndercut = dy < 5 ? (5 - dy) / 5.0 * 0.74 : 0.0;
                            double botRoot = dy > dropH - 5 ? (dy - (dropH - 5)) / 5.0 * 0.30 : 0.0;
                            double ovhFrac = Math.Clamp(topUndercut + botRoot, 0.0, 0.84);

                            int ovhW = (int)Math.Round(avail * ovhFrac);
                            int rem = avail - ovhW;
                            int litW = (int)Math.Round(rem * litShare);
                            int shdW = rem - litW;

                            int uIdx = (py - updTop) * uw + (gx - updLeft);
                            ovhSpan[uIdx] = (byte)ovhW;
                            litSpan[uIdx] = (byte)litW;
                            shdSpan[uIdx] = (byte)shdW;
                        }
                        gy += Math.Max(0, dy - 1);
                    }
                }

                // Ensure PaintSource.Hole is registered if any baseSolid tile needs sky behind a cliff
                for (int tr = updTop / TileSize; tr <= (updBottom - 1) / TileSize && holeIdx < 0; tr++)
                    for (int tc = updLeft / TileSize; tc <= (updRight - 1) / TileSize; tc++)
                        if (IsBasePieceSolid(pixels.Base, tc, tr))
                        {
                            (paint, holeIdx) = PaintEdits.With(paint, PaintSource.Hole);
                            break;
                        }

                var updateRect = new PixelRect(updLeft, updTop, updRight, updBottom);
                return PaintTiles.Change(paint, updateRect, (tc, tr, tile) =>
                {
                    int tx0 = Math.Max(updLeft, tc * TileSize), tx1 = Math.Min(updRight, (tc + 1) * TileSize);
                    int ty0 = Math.Max(updTop, tr * TileSize), ty1 = Math.Min(updBottom, (tr + 1) * TileSize);
                    if (tx0 >= tx1 || ty0 >= ty1)
                        return tile;

                    bool anyMasked = false;
                    for (int gy = ty0; gy < ty1 && !anyMasked; gy++)
                    {
                        int uOff = (gy - updTop) * uw + (tx0 - updLeft);
                        if (maskArr.AsSpan(uOff, tx1 - tx0).ContainsAnyExcept((byte)0))
                            anyMasked = true;
                    }
                    if (!anyMasked)
                        return tile;

                    bool hasNewCliff = false;
                    for (int gy = ty0; gy < ty1 && !hasNewCliff; gy++)
                    {
                        int uOff = (gy - updTop) * uw + (tx0 - updLeft);
                        int spanLen = tx1 - tx0;
                        if (ovhArr.AsSpan(uOff, spanLen).ContainsAnyExcept((byte)0)
                            || litArr.AsSpan(uOff, spanLen).ContainsAnyExcept((byte)0)
                            || shdArr.AsSpan(uOff, spanLen).ContainsAnyExcept((byte)0))
                            hasNewCliff = true;
                    }

                    bool tileHadCliff = tile?.Parts.Any(p => paint.Sources[p.Source].IsCliff) == true;
                    if (!hasNewCliff && !tileHadCliff)
                        return tile;

                    bool baseSolid = IsBasePieceSolid(pixels.Base, tc, tr);
                    var weights = new Dictionary<int, byte[]>();
                    byte[] GetPlane(int src)
                    {
                        if (!weights.TryGetValue(src, out var arr))
                        {
                            arr = ArrayPool<byte>.Shared.Rent(TileCount);
                            arr.AsSpan(0, TileCount).Clear();
                            weights[src] = arr;
                        }
                        return arr;
                    }

                    try
                    {
                        if (tile is not null)
                            foreach (var part in tile.Parts)
                                part.Weight.Read(GetPlane(part.Source).AsSpan(0, TileCount));

                        var ovhPlane = GetPlane(ovhIdx);
                        var litPlane = GetPlane(litIdx);
                        var shdPlane = GetPlane(shdIdx);
                        byte[]? holePlane = baseSolid && holeIdx >= 0 ? GetPlane(holeIdx) : null;

                        var cliffKeys = weights.Keys.Where(k => paint.Sources[k].IsCliff).ToArray();
                        var landKeys = weights.Keys.Where(k => !paint.Sources[k].IsCliff && paint.Sources[k].Kind != PaintKind.Empty).ToArray();
                        var emptyKeys = weights.Keys.Where(k => paint.Sources[k].Kind == PaintKind.Empty).ToArray();

                        for (int gy = ty0; gy < ty1; gy++)
                        {
                            int pyLocal = gy - tr * TileSize;
                            for (int gx = tx0; gx < tx1; gx++)
                            {
                                int uIdx = (gy - updTop) * uw + (gx - updLeft);
                                if (maskArr[uIdx] == 0)
                                    continue;

                                int pxLocal = gx - tc * TileSize;
                                int p = pyLocal * TileSize + pxLocal;

                                int landSum = 0;
                                foreach (int lk in landKeys)
                                    landSum += weights[lk][p];

                                // Clear all previous cliff weights at this touched pixel
                                int oldCliffSum = 0;
                                foreach (int ck in cliffKeys)
                                {
                                    oldCliffSum += weights[ck][p];
                                    weights[ck][p] = 0;
                                }

                                int emptySum = 0;
                                foreach (int ek in emptyKeys)
                                {
                                    emptySum += weights[ek][p];
                                    weights[ek][p] = 0;
                                }

                                // Available sky budget (guaranteed <= 255 - landSum so total pixel weight NEVER exceeds 255!)
                                int maxAvail = Math.Max(0, 255 - landSum);
                                int skyRoom = baseSolid
                                    ? Math.Min(maxAvail, emptySum + oldCliffSum)
                                    : maxAvail;

                                int wantOvh = ovhArr[uIdx], wantLit = litArr[uIdx], wantShd = shdArr[uIdx];
                                int wantTotal = wantOvh + wantLit + wantShd;
                                if (wantTotal > skyRoom && wantTotal > 0)
                                {
                                    wantOvh = wantOvh * skyRoom / wantTotal;
                                    wantLit = wantLit * skyRoom / wantTotal;
                                    wantShd = Math.Max(0, skyRoom - wantOvh - wantLit);
                                    wantTotal = wantOvh + wantLit + wantShd;
                                }

                                ovhPlane[p] = (byte)wantOvh;
                                litPlane[p] = (byte)wantLit;
                                shdPlane[p] = (byte)wantShd;

                                if (baseSolid && holePlane is not null)
                                    holePlane[p] = (byte)Math.Max(0, skyRoom - wantTotal);
                                else if (!baseSolid && emptyKeys.Length > 0 && emptySum > wantTotal)
                                    weights[emptyKeys[0]][p] = (byte)Math.Min(maxAvail - wantTotal, emptySum - wantTotal);
                            }
                        }

                        var parts = ImmutableArray.CreateBuilder<PaintPart>();
                        foreach (var (src, arr) in weights.OrderBy(kv => kv.Key))
                            if (PaintPlane.Of(arr.AsSpan(0, TileCount)) is { } plane)
                                parts.Add(new(src, plane));
                        return parts.Count == 0 ? null : new PaintTile(parts.ToImmutable());
                    }
                    finally
                    {
                        foreach (var arr in weights.Values)
                            ArrayPool<byte>.Shared.Return(arr);
                    }
                }, default);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(maskArr);
                ArrayPool<byte>.Shared.Return(litArr);
                ArrayPool<byte>.Shared.Return(shdArr);
                ArrayPool<byte>.Shared.Return(ovhArr);
            }
        }
        finally
        {
            if (changedArr is not null)
                ArrayPool<byte>.Shared.Return(changedArr);
            ArrayPool<byte>.Shared.Return(topLandArr);
        }
    }

    private static void ReadTopLandSum(
        GroundPaint paint,
        PaintTile tile,
        bool baseSolid,
        Span<byte> sumSpan,
        Span<byte> allSpan,
        Span<byte> partSpan,
        ref bool anyExistingCliff)
    {
        sumSpan.Clear();
        allSpan.Clear();
        foreach (var part in tile.Parts)
        {
            var src = paint.Sources[part.Source];
            if (src.IsCliff)
                anyExistingCliff = true;
            part.Weight.Read(partSpan);
            TileBytes.Add(allSpan, partSpan);
            if (src.Kind != PaintKind.Empty && !src.IsCliff)
                TileBytes.Add(sumSpan, partSpan);
        }
        if (baseSolid)
        {
            for (int i = 0; i < TileCount; i++)
            {
                int rest = 255 - allSpan[i];
                sumSpan[i] = (byte)Math.Min(255, sumSpan[i] + rest);
            }
        }
    }

    private static bool WasBrinkTouched(ReadOnlySpan<byte> changed, int rw, int rh, int rx, int ry)
    {
        int x0 = Math.Max(0, rx - 8), x1 = Math.Min(rw - 1, rx + 8);
        int y0 = Math.Max(0, ry - 10), y1 = Math.Min(rh - 1, ry + 10);
        int spanLen = x1 - x0 + 1;
        for (int y = y0; y <= y1; y++)
            if (changed.Slice(y * rw + x0, spanLen).ContainsAnyExcept((byte)0))
                return true;
        return false;
    }

    private static int ComputeDropHeight(CliffStyle style, bool organic, int cliffDropPx, int gx, int brinkY)
    {
        if (style == CliffStyle.Podium || !organic)
            return cliffDropPx;

        if (style == CliffStyle.Spire)
        {
            // Dramatic V-tapered floating sky-island stalactites & hanging rock roots!
            double cluster = 0.72 + 0.42 * PaintStroke.EdgeNoise(gx * 0.45, brinkY * 0.20, 811);
            double spireCone = 1.0 - Math.Abs(PaintStroke.EdgeNoise(gx * 1.65, brinkY * 0.35, 911)); // sharp V-peaks at 1.0
            double sharpTooth = 1.0 - Math.Abs(PaintStroke.EdgeNoise(gx * 4.2, brinkY * 0.50, 977));
            double factor = Math.Clamp(0.32 + cluster * (spireCone * 0.95 + sharpTooth * 0.32), 0.28, 1.78);
            return Math.Max(10, (int)Math.Round(cliffDropPx * factor));
        }

        if (style == CliffStyle.Mesa)
        {
            // Quantized horizontal mesa terraces / stepped canyon shelves
            double raw = 0.85 + 0.30 * PaintStroke.EdgeNoise(gx * 0.65, brinkY * 0.25, 911);
            double quantized = Math.Round(raw * 4.0) / 4.0;
            return Math.Max(14, (int)Math.Round(cliffDropPx * Math.Clamp(quantized, 0.50, 1.25)));
        }

        // CliffStyle.Rocky
        double buttress = PaintStroke.EdgeNoise(gx * 0.95, brinkY * 0.30, 911);
        double crag = PaintStroke.EdgeNoise(gx * 2.75, brinkY * 0.50, 977);
        double rockyFactor = Math.Clamp(0.84 + buttress * 0.30 + crag * 0.17, 0.44, 1.38);
        return Math.Max(12, (int)Math.Round(cliffDropPx * rockyFactor));
    }

    private static int FindNearestBrink(ReadOnlySpan<byte> topLand, int rw, int rh, int rx, int centerRy)
    {
        int bestRy = centerRy - 1;
        int bestDist = int.MaxValue;
        int minRy = Math.Max(1, centerRy - 18), maxRy = Math.Min(rh - 1, centerRy + 18);
        for (int ry = minRy; ry <= maxRy; ry++)
        {
            if (topLand[(ry - 1) * rw + rx] >= 135 && topLand[ry * rw + rx] < 135)
            {
                int dist = Math.Abs(ry - centerRy);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestRy = ry - 1;
                }
            }
        }
        return bestRy;
    }

    internal static bool IsBasePieceSolid(PaintBase ground, int tileCol, int tileRow)
    {
        if (ground.File is not PieceGround pg)
            return true;
        int pSize = Math.Max(1, ground.Stamp.PieceSize);
        int pc = tileCol * TileSize / pSize, pr = tileRow * TileSize / pSize;
        return pc >= 0 && pc < pg.Columns && pr >= 0 && pr < pg.Rows && pg.Pieces[pr * pg.Columns + pc] != PieceGround.Empty;
    }
}
