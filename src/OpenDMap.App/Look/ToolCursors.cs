using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using OpenDMap.Editing;
using OpenDMap.Formats;
using SkiaSharp;

namespace OpenDMap.App;

internal enum CursorGlyph
{
    None,
    Brush,
    Fine,
    Erase,
    Area,
    Fill,
    Stamp,
    Spline,
    Pick,
    Block,
    Raise,
    Lower,
    Set,
    Types,
    Place,
    Scatter,
    Line,
    Path,
    Room,
    Exit,
}

/// <summary>Sub-badge drawn neatly inside Area or Fill icons when combined with Block / Raise / Lower / Water.</summary>
internal enum CursorSubCue
{
    None,
    WaterDrop,
    BlockSlash,
    RaiseUp,
    LowerDown,
    TypeDots,
}

internal readonly record struct CursorSpec(
    StandardCursorType Fallback,
    CursorGlyph Glyph,
    CursorSubCue SubCue,
    uint AccentRgb)
{
    public bool IsStandard => Glyph == CursorGlyph.None;
}

/// <summary>
/// Generates crisp, high-contrast, Photoshop-style icon cursors (triple-layered dark casing + bright white rim + vivid tool color) with
/// exact pinpoint hotspots and zero hanging text banners obscuring the map.
/// </summary>
internal static class ToolCursors
{
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private static readonly Cursor ArrowCursor = new(StandardCursorType.Arrow);
    private static readonly Cursor BusyCursor = new(StandardCursorType.AppStarting);

    private static readonly ConcurrentDictionary<(CursorSpec Spec, int ScalePct), Cursor> Cache = new();

    // High-visibility tool signature colors (RGB)
    private const uint WaterRgb = 0x38BDF8;   // Vivid Aqua
    private const uint PaintRgb = 0xF59E0B;   // Warm Gold
    private const uint EraseRgb = 0xFB7185;   // Eraser Rose Pink
    private const uint BlockRgb = 0xFF5C5C;   // Vivid Coral Red
    private const uint HeightRgb = 0x34D399;  // Emerald Mint
    private const uint TypeRgb = 0xC084FC;    // Vivid Lavender
    private const uint PlaceRgb = 0xF59E0B;   // Warm Gold
    private const uint KitRgb = 0xFBBF24;     // Bright Gold
    private const uint ScatterRgb = 0x4ADE80; // Foliage Green

    public static CursorSpec Describe(OpenMap? map, bool spaceHeld, bool isWater, KeyModifiers held)
    {
        if (map is null || spaceHeld || map.Tools.Kind == ToolKind.View)
            return new(StandardCursorType.Hand, CursorGlyph.None, CursorSubCue.None, 0);

        if (map.Tools.Wait())
            return new(StandardCursorType.AppStarting, CursorGlyph.None, CursorSubCue.None, 0);

        bool alt = held.HasFlag(KeyModifiers.Alt);

        switch (map.Tools.Kind)
        {
            case ToolKind.Select:
                return new(StandardCursorType.Arrow, CursorGlyph.None, CursorSubCue.None, 0);

            case ToolKind.Paint:
            {
                var p = map.Tools.Paint;
                bool water = isWater || p.Source is { Kind: PaintKind.Water };
                uint col = water ? WaterRgb : PaintRgb;
                CursorSubCue cue = water ? CursorSubCue.WaterDrop : CursorSubCue.None;

                if (alt && p.Shape != PaintShape.Stamp)
                    return new(StandardCursorType.Cross, CursorGlyph.Pick, cue, col);

                if (p.Erase && p.Shape != PaintShape.Stamp)
                {
                    uint eraseCol = water ? WaterRgb : EraseRgb;
                    return p.Shape switch
                    {
                        PaintShape.Area => new(StandardCursorType.Cross, CursorGlyph.Area, CursorSubCue.BlockSlash, eraseCol),
                        PaintShape.Fill => new(StandardCursorType.Cross, CursorGlyph.Fill, CursorSubCue.BlockSlash, eraseCol),
                        PaintShape.Spline => new(StandardCursorType.Cross, CursorGlyph.Spline, CursorSubCue.BlockSlash, eraseCol),
                        _ => new(StandardCursorType.Cross, CursorGlyph.Erase, cue, eraseCol),
                    };
                }

                return p.Shape switch
                {
                    PaintShape.Area => new(StandardCursorType.Cross, CursorGlyph.Area, cue, col),
                    PaintShape.Fill => new(StandardCursorType.Cross, CursorGlyph.Fill, cue, col),
                    PaintShape.Stamp => new(StandardCursorType.Cross, CursorGlyph.Stamp, cue, col),
                    PaintShape.Spline => new(StandardCursorType.Cross, CursorGlyph.Spline, cue, col),
                    _ when !water && p.Blended && p.Fine => new(StandardCursorType.Cross, CursorGlyph.Fine, CursorSubCue.None, col),
                    _ => new(StandardCursorType.Cross, CursorGlyph.Brush, cue, col),
                };
            }

            case ToolKind.Blocked:
            {
                var c = map.Tools.Cells;
                if (c.Erase)
                {
                    return c.Shape switch
                    {
                        CellShape.Area => new(StandardCursorType.Cross, CursorGlyph.Area, CursorSubCue.None, EraseRgb),
                        CellShape.Fill => new(StandardCursorType.Cross, CursorGlyph.Fill, CursorSubCue.None, EraseRgb),
                        _ => new(StandardCursorType.Cross, CursorGlyph.Erase, CursorSubCue.None, EraseRgb),
                    };
                }
                return c.Shape switch
                {
                    CellShape.Area => new(StandardCursorType.Cross, CursorGlyph.Area, CursorSubCue.BlockSlash, BlockRgb),
                    CellShape.Fill => new(StandardCursorType.Cross, CursorGlyph.Fill, CursorSubCue.BlockSlash, BlockRgb),
                    _ => new(StandardCursorType.Cross, CursorGlyph.Block, CursorSubCue.None, BlockRgb),
                };
            }

            case ToolKind.Heights:
            {
                var c = map.Tools.Cells;
                if (alt)
                    return new(StandardCursorType.Cross, CursorGlyph.Pick, CursorSubCue.None, HeightRgb);

                CursorSubCue heightCue = c.Mode switch
                {
                    HeightMode.Raise => CursorSubCue.RaiseUp,
                    HeightMode.Lower => CursorSubCue.LowerDown,
                    _ => CursorSubCue.None,
                };
                CursorGlyph modeGlyph = c.Mode switch
                {
                    HeightMode.Raise => CursorGlyph.Raise,
                    HeightMode.Lower => CursorGlyph.Lower,
                    _ => CursorGlyph.Set,
                };
                return c.Shape switch
                {
                    CellShape.Area => new(StandardCursorType.Cross, CursorGlyph.Area, heightCue, HeightRgb),
                    CellShape.Fill => new(StandardCursorType.Cross, CursorGlyph.Fill, heightCue, HeightRgb),
                    _ => new(StandardCursorType.Cross, modeGlyph, CursorSubCue.None, HeightRgb),
                };
            }

            case ToolKind.GroundTypes:
            {
                var c = map.Tools.Cells;
                if (alt)
                    return new(StandardCursorType.Cross, CursorGlyph.Pick, CursorSubCue.None, TypeRgb);
                if (c.Erase)
                    return new(StandardCursorType.Cross, CursorGlyph.Erase, CursorSubCue.TypeDots, EraseRgb);

                return c.Shape switch
                {
                    CellShape.Area => new(StandardCursorType.Cross, CursorGlyph.Area, CursorSubCue.TypeDots, TypeRgb),
                    CellShape.Fill => new(StandardCursorType.Cross, CursorGlyph.Fill, CursorSubCue.TypeDots, TypeRgb),
                    _ => new(StandardCursorType.Cross, CursorGlyph.Types, CursorSubCue.None, TypeRgb),
                };
            }

            case ToolKind.Place:
            {
                var pl = map.Tools.Place;
                if (pl.Thing is Exit)
                    return new(StandardCursorType.Cross, CursorGlyph.Exit, CursorSubCue.None, WaterRgb);

                if (pl.IsScattering)
                    return new(StandardCursorType.Cross, CursorGlyph.Scatter, CursorSubCue.None, ScatterRgb);

                if (pl.Preset is { } preset)
                {
                    if (preset.Kind == PresetKind.Prefab)
                        return new(StandardCursorType.Cross, CursorGlyph.Place, CursorSubCue.None, KitRgb);

                    return pl.Shape switch
                    {
                        KitShape.Path => new(StandardCursorType.Cross, CursorGlyph.Path, CursorSubCue.None, KitRgb),
                        KitShape.Room => new(StandardCursorType.Cross, CursorGlyph.Room, CursorSubCue.None, KitRgb),
                        _ => new(StandardCursorType.Cross, CursorGlyph.Line, CursorSubCue.None, KitRgb),
                    };
                }

                if (pl.Thing is not null)
                    return new(StandardCursorType.Cross, CursorGlyph.Place, CursorSubCue.None, PlaceRgb);

                return new(StandardCursorType.Arrow, CursorGlyph.None, CursorSubCue.None, 0);
            }

            default:
                return new(StandardCursorType.Arrow, CursorGlyph.None, CursorSubCue.None, 0);
        }
    }

    public static Cursor For(CursorSpec spec, double renderScale)
    {
        if (spec.IsStandard)
        {
            return spec.Fallback switch
            {
                StandardCursorType.Hand => HandCursor,
                StandardCursorType.AppStarting => BusyCursor,
                _ => ArrowCursor,
            };
        }

        double clampedScale = Math.Clamp(renderScale, 1.0, 3.0);
        int scalePct = (int)Math.Round(clampedScale * 100);
        return Cache.GetOrAdd((spec, scalePct), static key => BuildCursor(key.Spec, key.ScalePct / 100.0));
    }

    private static Cursor BuildCursor(CursorSpec spec, double scale)
    {
        try
        {
            var (skBitmap, hotX, hotY) = RenderSkia(spec, scale);
            using (skBitmap)
            {
                using var image = SKImage.FromBitmap(skBitmap);
                using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                using var stream = new MemoryStream(data.ToArray());
                var avBitmap = new Bitmap(stream);
                return new Cursor(avBitmap, new PixelPoint(hotX, hotY));
            }
        }
        catch
        {
            return new Cursor(spec.Fallback);
        }
    }

    /// <summary>
    /// Renders a compact 32x32 (scaled by DPI) icon-only cursor with a bold dark outer casing, bright white inner contrast rim,
    /// vivid tool color fill, and exact pinpoint hotspot.
    /// </summary>
    internal static (SKBitmap Bitmap, int HotX, int HotY) RenderSkia(CursorSpec spec, double scale = 1.0)
    {
        float s = (float)Math.Clamp(scale, 1.0, 3.0);
        int side = Math.Max(28, (int)Math.Round(28.0 * s));

        var bitmap = new SKBitmap(new SKImageInfo(side, side, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);

        SKColor accent = new(
            (byte)((spec.AccentRgb >> 16) & 0xFF),
            (byte)((spec.AccentRgb >> 8) & 0xFF),
            (byte)(spec.AccentRgb & 0xFF),
            255);

        var (hotLogicalX, hotLogicalY) = DrawCursorIcon(canvas, spec.Glyph, spec.SubCue, s, accent);

        int hotX = Math.Clamp((int)Math.Round(hotLogicalX * s), 1, side - 2);
        int hotY = Math.Clamp((int)Math.Round(hotLogicalY * s), 1, side - 2);
        return (bitmap, hotX, hotY);
    }

    private static (float HotX, float HotY) DrawCursorIcon(
        SKCanvas canvas,
        CursorGlyph glyph,
        CursorSubCue cue,
        float s,
        SKColor accent)
    {
        // Helper paints for triple-contrast rendering (readable over white snow, black void, red/green debug tiles, and blue water)
        void DrawFilledShape(SKPath path, SKColor fillCol, float darkWidth = 3.2f, float whiteRimWidth = 0f)
        {
            using var shadow = new SKPaint
            {
                Color = new SKColor(0, 0, 0, 110),
                IsAntialias = true,
                Style = SKPaintStyle.StrokeAndFill,
                StrokeWidth = darkWidth * s,
                StrokeJoin = SKStrokeJoin.Round,
                StrokeCap = SKStrokeCap.Round,
                MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 0.9f * s),
            };
            canvas.Save();
            canvas.Translate(0.4f * s, 0.8f * s);
            canvas.DrawPath(path, shadow);
            canvas.Restore();

            using var darkOutline = new SKPaint
            {
                Color = new SKColor(12, 13, 16, 248),
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = darkWidth * s,
                StrokeJoin = SKStrokeJoin.Round,
                StrokeCap = SKStrokeCap.Round,
            };
            canvas.DrawPath(path, darkOutline);

            if (whiteRimWidth > 0)
            {
                using var whiteRim = new SKPaint
                {
                    Color = SKColors.White,
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = whiteRimWidth * s,
                    StrokeJoin = SKStrokeJoin.Round,
                    StrokeCap = SKStrokeCap.Round,
                };
                canvas.DrawPath(path, whiteRim);
            }

            using var fill = new SKPaint
            {
                Color = fillCol,
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
            };
            canvas.DrawPath(path, fill);
        }

        void DrawStrokedPath(SKPath path, SKColor lineCol, float innerWidth = 2.0f, float darkWidth = 4.6f)
        {
            using var dark = new SKPaint
            {
                Color = new SKColor(12, 13, 16, 248),
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = darkWidth * s,
                StrokeJoin = SKStrokeJoin.Round,
                StrokeCap = SKStrokeCap.Round,
            };
            canvas.DrawPath(path, dark);

            using var inner = new SKPaint
            {
                Color = lineCol,
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = innerWidth * s,
                StrokeJoin = SKStrokeJoin.Round,
                StrokeCap = SKStrokeCap.Round,
            };
            canvas.DrawPath(innerWidth < 2.2f ? path : path, inner);
        }

        void DrawCrosshair(float cx, float cy, float arm = 4.2f, float gap = 1.4f)
        {
            using var cross = new SKPath();
            cross.MoveTo((cx - arm) * s, cy * s);
            cross.LineTo((cx - gap) * s, cy * s);
            cross.MoveTo((cx + gap) * s, cy * s);
            cross.LineTo((cx + arm) * s, cy * s);
            cross.MoveTo(cx * s, (cy - arm) * s);
            cross.LineTo(cx * s, (cy - gap) * s);
            cross.MoveTo(cx * s, (cy + gap) * s);
            cross.LineTo(cx * s, (cy + arm) * s);
            DrawStrokedPath(cross, SKColors.White, innerWidth: 1.6f, darkWidth: 3.8f);
        }

        void DrawWaterDroplet(float dx, float dy, float size = 3.3f)
        {
            using var drop = new SKPath();
            drop.MoveTo(dx * s, (dy - size * 1.35f) * s);
            drop.CubicTo((dx + size * 1.2f) * s, (dy - size * 0.1f) * s,
                (dx + size * 1.05f) * s, (dy + size) * s,
                dx * s, (dy + size) * s);
            drop.CubicTo((dx - size * 1.05f) * s, (dy + size) * s,
                (dx - size * 1.2f) * s, (dy - size * 0.1f) * s,
                dx * s, (dy - size * 1.35f) * s);
            drop.Close();
            DrawFilledShape(drop, WaterCol(), darkWidth: 2.4f, whiteRimWidth: 0.9f);
        }

        SKColor WaterCol() => new(56, 189, 248);

        switch (glyph)
        {
            case CursorGlyph.Brush:
            {
                // Classic angled artist's paintbrush pointing down-left to (3.5, 24.5)
                using var handle = new SKPath();
                handle.MoveTo(22.5f * s, 3.5f * s);
                handle.LineTo(24.5f * s, 5.5f * s);
                handle.LineTo(14.0f * s, 16.8f * s);
                handle.LineTo(11.2f * s, 14.0f * s);
                handle.Close();
                DrawFilledShape(handle, SKColors.White, darkWidth: 3.0f);

                // Ferrule collar
                using var ferrule = new SKPath();
                ferrule.MoveTo(11.2f * s, 14.0f * s);
                ferrule.LineTo(14.0f * s, 16.8f * s);
                ferrule.LineTo(11.8f * s, 19.0f * s);
                ferrule.LineTo(9.0f * s, 16.2f * s);
                ferrule.Close();
                DrawFilledShape(ferrule, new SKColor(215, 220, 228), darkWidth: 2.8f);

                // Colored bristle tip tapering precisely to (3.5, 24.5)
                using var tip = new SKPath();
                tip.MoveTo(9.0f * s, 16.2f * s);
                tip.CubicTo(6.2f * s, 17.5f * s, 4.8f * s, 21.2f * s, 3.5f * s, 24.5f * s);
                tip.CubicTo(6.8f * s, 23.2f * s, 10.5f * s, 21.8f * s, 11.8f * s, 19.0f * s);
                tip.Close();
                DrawFilledShape(tip, accent, darkWidth: 3.0f, whiteRimWidth: 1.1f);

                if (cue == CursorSubCue.WaterDrop)
                    DrawWaterDroplet(21.5f, 19.5f, 2.7f);

                return (3.5f, 24.5f);
            }

            case CursorGlyph.Fine:
            {
                // Crisp precision fountain/stylus pen nib pointing down-left to (3.5, 24.5)
                using var body = new SKPath();
                body.MoveTo(22.0f * s, 3.5f * s);
                body.LineTo(24.5f * s, 6.0f * s);
                body.LineTo(14.2f * s, 16.3f * s);
                body.LineTo(11.7f * s, 13.8f * s);
                body.Close();
                DrawFilledShape(body, accent, darkWidth: 3.0f, whiteRimWidth: 1.0f);

                using var nib = new SKPath();
                nib.MoveTo(11.7f * s, 13.8f * s);
                nib.LineTo(14.2f * s, 16.3f * s);
                nib.LineTo(3.5f * s, 24.5f * s);
                nib.Close();
                DrawFilledShape(nib, SKColors.White, darkWidth: 3.0f);

                return (3.5f, 24.5f);
            }

            case CursorGlyph.Erase:
            {
                // Classic two-tone 45° angled Block Eraser (white sleeve + vivid rose/aqua rubber tip at bottom-left 4.5, 23.0)
                using var sleeve = new SKPath();
                sleeve.MoveTo(17.2f * s, 4.8f * s);
                sleeve.LineTo(23.2f * s, 10.8f * s);
                sleeve.LineTo(16.2f * s, 17.8f * s);
                sleeve.LineTo(10.2f * s, 11.8f * s);
                sleeve.Close();
                DrawFilledShape(sleeve, SKColors.White, darkWidth: 3.2f);

                using var rubber = new SKPath();
                rubber.MoveTo(10.2f * s, 11.8f * s);
                rubber.LineTo(16.2f * s, 17.8f * s);
                rubber.LineTo(11.0f * s, 23.0f * s);
                rubber.LineTo(5.0f * s, 23.0f * s);
                rubber.LineTo(5.0f * s, 17.0f * s);
                rubber.Close();
                DrawFilledShape(rubber, accent, darkWidth: 3.2f, whiteRimWidth: 1.1f);

                // Clean ground wipe line under the eraser tip
                using var wipe = new SKPath();
                wipe.MoveTo(11.5f * s, 23.0f * s);
                wipe.LineTo(21.5f * s, 23.0f * s);
                DrawStrokedPath(wipe, SKColors.White, innerWidth: 1.8f, darkWidth: 3.8f);

                if (cue == CursorSubCue.WaterDrop)
                    DrawWaterDroplet(22.2f, 17.5f, 2.5f);

                return (5.0f, 23.0f);
            }

            case CursorGlyph.Fill:
            {
                // Classic Photoshop tilted paint bucket pouring a crisp droplet on the left at (4.5, 22.0)!
                // Pouring droplet (hotspot right at tip of pouring stream!)
                using var pour = new SKPath();
                pour.MoveTo(8.5f * s, 12.2f * s);
                pour.CubicTo(5.2f * s, 15.2f * s, 3.2f * s, 19.2f * s, 4.5f * s, 22.5f * s);
                pour.CubicTo(6.8f * s, 22.5f * s, 7.6f * s, 18.0f * s, 9.6f * s, 14.5f * s);
                pour.Close();
                DrawFilledShape(pour, accent, darkWidth: 2.8f, whiteRimWidth: 1.0f);

                // Tilted bucket body
                using var bucket = new SKPath();
                bucket.MoveTo(15.2f * s, 5.8f * s);
                bucket.LineTo(23.8f * s, 14.4f * s);
                bucket.LineTo(16.6f * s, 21.6f * s);
                bucket.LineTo(8.0f * s, 13.0f * s);
                bucket.Close();
                DrawFilledShape(bucket, accent, darkWidth: 3.2f, whiteRimWidth: 1.3f);

                // Bucket rim highlight & wire bail handle
                using var rim = new SKPath();
                rim.MoveTo(8.2f * s, 12.8f * s);
                rim.LineTo(15.4f * s, 5.6f * s);
                DrawStrokedPath(rim, SKColors.White, innerWidth: 2.1f, darkWidth: 4.2f);

                using var bail = new SKPath();
                bail.MoveTo(13.5f * s, 7.5f * s);
                bail.CubicTo(15.0f * s, 2.5f * s, 21.5f * s, 3.5f * s, 20.5f * s, 9.0f * s);
                DrawStrokedPath(bail, SKColors.White, innerWidth: 1.5f, darkWidth: 3.4f);

                // Optional sub-cue mark right on the bucket side (Block X, Raise ↑, Lower ↓)
                DrawSubCueInside(canvas, cue, 16.2f, 14.0f, s, invertOnFill: true);

                return (4.5f, 22.0f);
            }

            case CursorGlyph.Stamp:
            {
                // Bold classic Rubber Clone Stamp — hotspot at center of stamp foot (14, 22.5)
                using var stamp = new SKPath();
                // Round top handle + neck + flared bell
                stamp.AddCircle(14.0f * s, 6.2f * s, 3.2f * s);
                stamp.MoveTo(12.3f * s, 8.8f * s);
                stamp.LineTo(15.7f * s, 8.8f * s);
                stamp.LineTo(16.8f * s, 14.2f * s);
                stamp.LineTo(22.2f * s, 16.8f * s);
                stamp.LineTo(22.2f * s, 19.5f * s);
                stamp.LineTo(5.8f * s, 19.5f * s);
                stamp.LineTo(5.8f * s, 16.8f * s);
                stamp.LineTo(11.2f * s, 14.2f * s);
                stamp.Close();
                DrawFilledShape(stamp, accent, darkWidth: 3.1f, whiteRimWidth: 1.2f);

                // Crisp white stamp rubber pad + precision center tick at (14, 23)
                using var pad = new SKPath();
                pad.MoveTo(6.8f * s, 21.2f * s);
                pad.LineTo(21.2f * s, 21.2f * s);
                pad.MoveTo(14.0f * s, 21.2f * s);
                pad.LineTo(14.0f * s, 24.5f * s);
                DrawStrokedPath(pad, SKColors.White, innerWidth: 1.8f, darkWidth: 3.8f);

                if (cue == CursorSubCue.WaterDrop)
                    DrawWaterDroplet(22.8f, 8.5f, 2.5f);

                return (14.0f, 23.0f);
            }

            case CursorGlyph.Spline:
            {
                // Precision target crosshair at (6, 6) + smooth S-curve road/river spline with two white control nodes
                DrawCrosshair(6.0f, 6.0f, arm: 4.3f, gap: 1.2f);
                using var curve = new SKPath();
                curve.MoveTo(10.5f * s, 22.5f * s);
                curve.CubicTo(10.5f * s, 13.5f * s, 23.0f * s, 18.5f * s, 23.0f * s, 9.5f * s);
                DrawStrokedPath(curve, SKColors.White, innerWidth: 3.4f, darkWidth: 5.8f);
                DrawStrokedPath(curve, accent, innerWidth: 2.2f, darkWidth: 0f);

                foreach (var (nx, ny) in (ReadOnlySpan<(float, float)>)[(10.5f, 22.5f), (23.0f, 9.5f)])
                {
                    using var node = new SKPath();
                    node.AddCircle(nx * s, ny * s, 2.4f * s);
                    DrawFilledShape(node, SKColors.White, darkWidth: 2.2f);
                }
                if (cue == CursorSubCue.WaterDrop)
                    DrawWaterDroplet(22.5f, 20.5f, 2.4f);

                return (6.0f, 6.0f);
            }

            case CursorGlyph.Area:
            {
                // Precision corner crosshair at (6, 6) + crisp colored Area marquee box at (10..24, 10..23)
                DrawCrosshair(6.0f, 6.0f, arm: 4.4f, gap: 1.2f);

                var rect = new SKRect(10.5f * s, 10.5f * s, 24.5f * s, 23.5f * s);
                using var boxPath = new SKPath();
                boxPath.AddRoundRect(rect, 1.8f * s, 1.8f * s);

                // Semi-transparent tinted interior so you see the tool color clearly without blocking terrain
                using (var tint = new SKPaint { Color = accent.WithAlpha(95), IsAntialias = true, Style = SKPaintStyle.Fill })
                    canvas.DrawPath(boxPath, tint);

                DrawStrokedPath(boxPath, accent, innerWidth: 2.2f, darkWidth: 4.6f);

                using (var innerWhite = new SKPaint
                {
                    Color = SKColors.White.WithAlpha(220),
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = 0.9f * s,
                })
                {
                    var inset = rect;
                    inset.Inflate(-1.1f * s, -1.1f * s);
                    canvas.DrawRect(inset, innerWhite);
                }

                DrawSubCueInside(canvas, cue, 17.5f, 17.0f, s, invertOnFill: false);
                return (6.0f, 6.0f);
            }

            case CursorGlyph.Pick:
            {
                // Classic Photoshop 45° Eyedropper Pipette — hotspot at glass tip (3.5, 24.5)
                // Glass tube pointing to (3.5, 24.5)
                using var tube = new SKPath();
                tube.MoveTo(14.5f * s, 10.5f * s);
                tube.LineTo(17.5f * s, 13.5f * s);
                tube.LineTo(8.5f * s, 22.5f * s);
                tube.LineTo(3.5f * s, 24.5f * s);
                tube.LineTo(5.5f * s, 19.5f * s);
                tube.Close();
                DrawFilledShape(tube, SKColors.White, darkWidth: 3.0f);

                // Colored liquid sample inside lower half of pipette
                using var sample = new SKPath();
                sample.MoveTo(11.0f * s, 14.0f * s);
                sample.LineTo(14.0f * s, 17.0f * s);
                sample.LineTo(8.5f * s, 22.5f * s);
                sample.LineTo(3.5f * s, 24.5f * s);
                sample.LineTo(5.5f * s, 19.5f * s);
                sample.Close();
                using (var sampleFill = new SKPaint { Color = accent, IsAntialias = true, Style = SKPaintStyle.Fill })
                    canvas.DrawPath(sample, sampleFill);

                // Cross guard + squeeze bulb at top-right
                using var bulb = new SKPath();
                bulb.MoveTo(13.0f * s, 9.0f * s);
                bulb.LineTo(19.0f * s, 15.0f * s);
                DrawStrokedPath(bulb, SKColors.White, innerWidth: 2.4f, darkWidth: 4.8f);

                using var topBulb = new SKPath();
                topBulb.MoveTo(15.2f * s, 9.8f * s);
                topBulb.CubicTo(18.5f * s, 4.0f * s, 24.0f * s, 4.0f * s, 24.0f * s, 8.5f * s);
                topBulb.CubicTo(24.0f * s, 10.5f * s, 20.5f * s, 12.2f * s, 18.2f * s, 12.8f * s);
                topBulb.Close();
                DrawFilledShape(topBulb, accent, darkWidth: 3.0f, whiteRimWidth: 1.1f);

                return (3.5f, 24.5f);
            }

            case CursorGlyph.Block:
            {
                // Bold prohibition ring + diagonal slash centered at (14, 14)
                using var ring = new SKPath();
                ring.AddCircle(14.0f * s, 14.0f * s, 8.8f * s);
                ring.MoveTo(8.0f * s, 8.0f * s);
                ring.LineTo(20.0f * s, 20.0f * s);
                DrawStrokedPath(ring, SKColors.White, innerWidth: 3.4f, darkWidth: 5.8f);
                DrawStrokedPath(ring, accent, innerWidth: 2.1f, darkWidth: 0f);
                return (14.0f, 14.0f);
            }

            case CursorGlyph.Raise:
            {
                // Bold upward elevation arrow + horizon base centered at (14, 14)
                using var up = new SKPath();
                up.MoveTo(14.0f * s, 4.5f * s);
                up.LineTo(21.5f * s, 12.5f * s);
                up.LineTo(16.8f * s, 12.5f * s);
                up.LineTo(16.8f * s, 19.2f * s);
                up.LineTo(11.2f * s, 19.2f * s);
                up.LineTo(11.2f * s, 12.5f * s);
                up.LineTo(6.5f * s, 12.5f * s);
                up.Close();
                DrawFilledShape(up, accent, darkWidth: 3.2f, whiteRimWidth: 1.2f);

                using var baseBar = new SKPath();
                baseBar.MoveTo(7.0f * s, 22.8f * s);
                baseBar.LineTo(21.0f * s, 22.8f * s);
                DrawStrokedPath(baseBar, SKColors.White, innerWidth: 2.0f, darkWidth: 4.2f);

                return (14.0f, 14.0f);
            }

            case CursorGlyph.Lower:
            {
                // Bold downward elevation arrow + horizon base centered at (14, 14)
                using var down = new SKPath();
                down.MoveTo(14.0f * s, 19.8f * s);
                down.LineTo(21.5f * s, 11.8f * s);
                down.LineTo(16.8f * s, 11.8f * s);
                down.LineTo(16.8f * s, 5.0f * s);
                down.LineTo(11.2f * s, 5.0f * s);
                down.LineTo(11.2f * s, 11.8f * s);
                down.LineTo(6.5f * s, 11.8f * s);
                down.Close();
                DrawFilledShape(down, accent, darkWidth: 3.2f, whiteRimWidth: 1.2f);

                using var baseBar = new SKPath();
                baseBar.MoveTo(7.0f * s, 22.8f * s);
                baseBar.LineTo(21.0f * s, 22.8f * s);
                DrawStrokedPath(baseBar, SKColors.White, innerWidth: 2.0f, darkWidth: 4.2f);

                return (14.0f, 14.0f);
            }

            case CursorGlyph.Set:
            {
                // Precision center crosshair + elevation level bars (=)
                DrawCrosshair(14.0f, 14.0f, arm: 6.5f, gap: 2.2f);
                using var bars = new SKPath();
                bars.MoveTo(7.0f * s, 22.5f * s);
                bars.LineTo(21.0f * s, 22.5f * s);
                DrawStrokedPath(bars, accent, innerWidth: 2.4f, darkWidth: 4.6f);
                return (14.0f, 14.0f);
            }

            case CursorGlyph.Types:
            {
                // Precision center crosshair + 4 colored corner squares (2x2 ground types)
                DrawCrosshair(14.0f, 14.0f, arm: 5.0f, gap: 1.6f);
                foreach (var (qx, qy) in (ReadOnlySpan<(float, float)>)[(6.5f, 6.5f), (17.5f, 6.5f), (6.5f, 17.5f), (17.5f, 17.5f)])
                {
                    using var sq = new SKPath();
                    sq.AddRoundRect(new SKRect(qx * s, qy * s, (qx + 4.0f) * s, (qy + 4.0f) * s), 1.0f * s, 1.0f * s);
                    DrawFilledShape(sq, accent, darkWidth: 2.2f, whiteRimWidth: 0.8f);
                }
                return (14.0f, 14.0f);
            }

            case CursorGlyph.Place:
            {
                // Precision target crosshair at (7, 7) + isometric 3D object cube at (12..24, 12..24)
                DrawCrosshair(7.0f, 7.0f, arm: 4.5f, gap: 1.2f);
                using var cube = new SKPath();
                cube.MoveTo(18.0f * s, 11.5f * s);
                cube.LineTo(24.0f * s, 14.8f * s);
                cube.LineTo(24.0f * s, 21.2f * s);
                cube.LineTo(18.0f * s, 24.5f * s);
                cube.LineTo(12.0f * s, 21.2f * s);
                cube.LineTo(12.0f * s, 14.8f * s);
                cube.Close();
                DrawFilledShape(cube, accent, darkWidth: 2.8f, whiteRimWidth: 1.0f);

                using var edges = new SKPath();
                edges.MoveTo(12.5f * s, 15.0f * s);
                edges.LineTo(18.0f * s, 18.0f * s);
                edges.LineTo(23.5f * s, 15.0f * s);
                edges.MoveTo(18.0f * s, 18.0f * s);
                edges.LineTo(18.0f * s, 24.0f * s);
                DrawStrokedPath(edges, new SKColor(18, 18, 22), innerWidth: 1.3f, darkWidth: 0f);

                return (7.0f, 7.0f);
            }

            case CursorGlyph.Scatter:
            {
                // Precision center crosshair at (14, 14) surrounded by 4 vivid foliage cluster dots
                DrawCrosshair(14.0f, 14.0f, arm: 4.5f, gap: 1.4f);
                foreach (var (dx, dy, rad) in (ReadOnlySpan<(float, float, float)>)
                    [(7.2f, 8.0f, 2.5f), (20.8f, 7.5f, 2.2f), (7.8f, 20.5f, 2.2f), (20.5f, 20.0f, 2.6f)])
                {
                    using var dot = new SKPath();
                    dot.AddCircle(dx * s, dy * s, rad * s);
                    DrawFilledShape(dot, accent, darkWidth: 2.4f, whiteRimWidth: 0.9f);
                }
                return (14.0f, 14.0f);
            }

            case CursorGlyph.Line:
            {
                // Precision crosshair at (6, 21) + bold isometric wall segment with posts up-right to (23, 8)
                DrawCrosshair(6.0f, 21.0f, arm: 4.2f, gap: 1.2f);
                using var seg = new SKPath();
                seg.MoveTo(10.5f * s, 18.0f * s);
                seg.LineTo(22.5f * s, 9.0f * s);
                DrawStrokedPath(seg, SKColors.White, innerWidth: 3.4f, darkWidth: 5.8f);
                DrawStrokedPath(seg, accent, innerWidth: 2.2f, darkWidth: 0f);

                foreach (var (px, py) in (ReadOnlySpan<(float, float)>)[(10.5f, 18.0f), (22.5f, 9.0f)])
                {
                    using var post = new SKPath();
                    post.AddCircle(px * s, py * s, 2.4f * s);
                    DrawFilledShape(post, SKColors.White, darkWidth: 2.2f);
                }
                return (6.0f, 21.0f);
            }

            case CursorGlyph.Path:
            {
                // Precision crosshair at (6, 21) + multi-corner connected wall polyline
                DrawCrosshair(6.0f, 21.0f, arm: 4.2f, gap: 1.2f);
                using var poly = new SKPath();
                poly.MoveTo(10.0f * s, 19.0f * s);
                poly.LineTo(15.5f * s, 9.5f * s);
                poly.LineTo(23.5f * s, 15.5f * s);
                DrawStrokedPath(poly, SKColors.White, innerWidth: 3.2f, darkWidth: 5.6f);
                DrawStrokedPath(poly, accent, innerWidth: 2.0f, darkWidth: 0f);

                using var corner = new SKPath();
                corner.AddCircle(15.5f * s, 9.5f * s, 2.5f * s);
                DrawFilledShape(corner, SKColors.White, darkWidth: 2.2f);
                return (6.0f, 21.0f);
            }

            case CursorGlyph.Room:
            {
                // Precision crosshair at (6, 6) + bold isometric diamond walled room at (10..25, 11..23)
                DrawCrosshair(6.0f, 6.0f, arm: 4.2f, gap: 1.2f);
                using var diamond = new SKPath();
                diamond.MoveTo(17.5f * s, 11.0f * s);
                diamond.LineTo(25.0f * s, 17.0f * s);
                diamond.LineTo(17.5f * s, 23.0f * s);
                diamond.LineTo(10.0f * s, 17.0f * s);
                diamond.Close();
                using (var tint = new SKPaint { Color = accent.WithAlpha(90), IsAntialias = true, Style = SKPaintStyle.Fill })
                    canvas.DrawPath(diamond, tint);
                DrawStrokedPath(diamond, SKColors.White, innerWidth: 3.2f, darkWidth: 5.4f);
                DrawStrokedPath(diamond, accent, innerWidth: 2.0f, darkWidth: 0f);
                return (6.0f, 6.0f);
            }

            case CursorGlyph.Exit:
            {
                // Glowing Portal Archway + entry arrow, hotspot at threshold center (14, 21)
                using var arch = new SKPath();
                arch.MoveTo(7.5f * s, 22.0f * s);
                arch.LineTo(7.5f * s, 11.5f * s);
                arch.ArcTo(new SKRect(7.5f * s, 5.0f * s, 20.5f * s, 18.0f * s), 180, 180, false);
                arch.LineTo(20.5f * s, 22.0f * s);
                arch.MoveTo(5.5f * s, 22.0f * s);
                arch.LineTo(22.5f * s, 22.0f * s);
                DrawStrokedPath(arch, SKColors.White, innerWidth: 3.4f, darkWidth: 5.8f);
                DrawStrokedPath(arch, accent, innerWidth: 2.1f, darkWidth: 0f);

                using var orb = new SKPath();
                orb.AddCircle(14.0f * s, 14.0f * s, 2.5f * s);
                DrawFilledShape(orb, SKColors.White, darkWidth: 2.2f);
                return (14.0f, 21.0f);
            }

            default:
                DrawCrosshair(14.0f, 14.0f, arm: 6.5f, gap: 2.0f);
                return (14.0f, 14.0f);
        }
    }

    private static void DrawSubCueInside(SKCanvas canvas, CursorSubCue cue, float cx, float cy, float s, bool invertOnFill)
    {
        if (cue == CursorSubCue.None)
            return;

        if (cue == CursorSubCue.WaterDrop && !invertOnFill)
        {
            // Tiny wave line inside Water · Area
            using var wave = new SKPath();
            wave.MoveTo((cx - 3.6f) * s, cy * s);
            wave.CubicTo((cx - 1.5f) * s, (cy - 2.2f) * s, (cx + 1.5f) * s, (cy + 2.2f) * s, (cx + 3.6f) * s, cy * s);
            using var dark = new SKPaint
            {
                Color = new SKColor(12, 13, 16, 230), IsAntialias = true, Style = SKPaintStyle.Stroke,
                StrokeWidth = 3.2f * s, StrokeCap = SKStrokeCap.Round,
            };
            using var light = new SKPaint
            {
                Color = SKColors.White, IsAntialias = true, Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.6f * s, StrokeCap = SKStrokeCap.Round,
            };
            canvas.DrawPath(wave, dark);
            canvas.DrawPath(wave, light);
            return;
        }

        using var path = new SKPath();
        switch (cue)
        {
            case CursorSubCue.BlockSlash:
                path.MoveTo((cx - 2.6f) * s, (cy - 2.6f) * s);
                path.LineTo((cx + 2.6f) * s, (cy + 2.6f) * s);
                path.MoveTo((cx + 2.6f) * s, (cy - 2.6f) * s);
                path.LineTo((cx - 2.6f) * s, (cy + 2.6f) * s);
                break;

            case CursorSubCue.RaiseUp:
                path.MoveTo(cx * s, (cy + 3.0f) * s);
                path.LineTo(cx * s, (cy - 3.0f) * s);
                path.MoveTo((cx - 2.5f) * s, (cy - 0.5f) * s);
                path.LineTo(cx * s, (cy - 3.0f) * s);
                path.LineTo((cx + 2.5f) * s, (cy - 0.5f) * s);
                break;

            case CursorSubCue.LowerDown:
                path.MoveTo(cx * s, (cy - 3.0f) * s);
                path.LineTo(cx * s, (cy + 3.0f) * s);
                path.MoveTo((cx - 2.5f) * s, (cy + 0.5f) * s);
                path.LineTo(cx * s, (cy + 3.0f) * s);
                path.LineTo((cx + 2.5f) * s, (cy + 0.5f) * s);
                break;

            case CursorSubCue.TypeDots:
                path.AddCircle((cx - 1.7f) * s, (cy - 1.7f) * s, 0.9f * s);
                path.AddCircle((cx + 1.7f) * s, (cy + 1.7f) * s, 0.9f * s);
                break;

            default:
                return;
        }

        using var outline = new SKPaint
        {
            Color = new SKColor(12, 13, 16, 235),
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 3.2f * s,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
        };
        using var fg = new SKPaint
        {
            Color = SKColors.White,
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.6f * s,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
        };
        canvas.DrawPath(path, outline);
        canvas.DrawPath(path, fg);
    }
}
