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
    None, Brush, Fine, Erase, Area, Fill, Stamp, Spline, Pick,
    Block, Raise, Lower, Set, Types, Place, Scatter, Line, Path, Room, Exit,
}

/// <summary>Sub-badge drawn neatly inside Area or Fill icons when combined with Block / Raise / Lower / Water.</summary>
internal enum CursorSubCue { None, WaterDrop, BlockSlash, RaiseUp, LowerDown, TypeDots }

internal readonly record struct CursorSpec(
    StandardCursorType Fallback, CursorGlyph Glyph, CursorSubCue SubCue, uint AccentRgb)
{
    public bool IsStandard => Glyph == CursorGlyph.None;
}

/// <summary>
/// Generates crisp, high-contrast, Photoshop-style icon cursors (triple-layered dark casing + bright white rim + vivid tool color) with
/// exact pinpoint hotspots and zero hanging text banners obscuring the map.
/// </summary>
internal static class ToolCursors
{
    private enum Mode { Fill, Flat, Tint, Stroke }

    private abstract record Cmd
    {
        public sealed record Svg(string D, Mode Mode = Mode.Fill, uint? Rgb = null, float W1 = 3.2f, float W2 = 0f, byte Alpha = 255) : Cmd;
        public sealed record Circle(float Cx, float Cy, float R, uint? Rgb = null, float Dark = 2.2f, float Rim = 0f, Mode Mode = Mode.Fill, string? ExtraSvg = null) : Cmd;
        public sealed record RoundRect(float L, float T, float R, float B, float Rad, Mode Mode = Mode.Fill, uint? Rgb = null, float W1 = 2.2f, float W2 = 0f, byte Alpha = 255) : Cmd;
        public sealed record Cross(float Cx, float Cy, float Arm = 4.2f, float Gap = 1.2f) : Cmd;
        public sealed record Cue(float Cx, float Cy, bool InvertOnFill) : Cmd;
        public sealed record Drop(float Dx, float Dy, float Size = 2.5f) : Cmd;
    }

    private sealed record GlyphDef(float HotX, float HotY, Cmd[] Cmds);

    private const uint White = 0xFFFFFF, Ferrule = 0xD7DCE4, DarkEdge = 0x121216;
    private const uint WaterRgb = 0x38BDF8, PaintRgb = 0xF59E0B, EraseRgb = 0xFB7185, BlockRgb = 0xFF5C5C;
    private const uint HeightRgb = 0x34D399, TypeRgb = 0xC084FC, PlaceRgb = 0xF59E0B, KitRgb = 0xFBBF24, ScatterRgb = 0x4ADE80;

    private static class StdCursors
    {
        public static readonly Cursor Hand = new(StandardCursorType.Hand);
        public static readonly Cursor Arrow = new(StandardCursorType.Arrow);
        public static readonly Cursor Busy = new(StandardCursorType.AppStarting);
    }
    private static readonly SKColor DarkCasing = new(12, 13, 16, 248);
    private static readonly ConcurrentDictionary<(CursorSpec Spec, int ScalePct), Cursor> Cache = new();

    private static Cmd.Svg FillS(string d, uint? rgb = null, float dark = 3.2f, float rim = 0f) => new(d, Mode.Fill, rgb, dark, rim);
    private static Cmd.Svg StrokeS(string d, uint? rgb = null, float inner = 2.0f, float dark = 4.6f) => new(d, Mode.Stroke, rgb, inner, dark);

    private static readonly Dictionary<CursorGlyph, GlyphDef> Glyphs = new()
    {
        [CursorGlyph.Brush] = new(3.5f, 24.5f, [
            FillS("M22.5 3.5L24.5 5.5L14 16.8L11.2 14Z", White, 3.0f),
            FillS("M11.2 14L14 16.8L11.8 19L9 16.2Z", Ferrule, 2.8f),
            FillS("M9 16.2C6.2 17.5 4.8 21.2 3.5 24.5C6.8 23.2 10.5 21.8 11.8 19Z", null, 3.0f, 1.1f),
            new Cmd.Drop(21.5f, 19.5f, 2.7f),
        ]),
        [CursorGlyph.Fine] = new(3.5f, 24.5f, [
            FillS("M22 3.5L24.5 6L14.2 16.3L11.7 13.8Z", null, 3.0f, 1.0f),
            FillS("M11.7 13.8L14.2 16.3L3.5 24.5Z", White, 3.0f),
        ]),
        [CursorGlyph.Erase] = new(5.0f, 23.0f, [
            FillS("M17.2 4.8L23.2 10.8L16.2 17.8L10.2 11.8Z", White, 3.2f),
            FillS("M10.2 11.8L16.2 17.8L11 23L5 23L5 17Z", null, 3.2f, 1.1f),
            StrokeS("M11.5 23L21.5 23", White, 1.8f, 3.8f),
            new Cmd.Drop(22.2f, 17.5f, 2.5f),
        ]),
        [CursorGlyph.Fill] = new(4.5f, 22.0f, [
            FillS("M8.5 12.2C5.2 15.2 3.2 19.2 4.5 22.5C6.8 22.5 7.6 18 9.6 14.5Z", null, 2.8f, 1.0f),
            FillS("M15.2 5.8L23.8 14.4L16.6 21.6L8 13Z", null, 3.2f, 1.3f),
            StrokeS("M8.2 12.8L15.4 5.6", White, 2.1f, 4.2f),
            StrokeS("M13.5 7.5C15 2.5 21.5 3.5 20.5 9", White, 1.5f, 3.4f),
            new Cmd.Cue(16.2f, 14.0f, true),
        ]),
        [CursorGlyph.Stamp] = new(14.0f, 23.0f, [
            FillS("M17.2 6.2A3.2 3.2 0 1 1 10.8 6.2A3.2 3.2 0 1 1 17.2 6.2ZM12.3 8.8L15.7 8.8L16.8 14.2L22.2 16.8L22.2 19.5L5.8 19.5L5.8 16.8L11.2 14.2Z", null, 3.1f, 1.2f),
            StrokeS("M6.8 21.2L21.2 21.2M14 21.2L14 24.5", White, 1.8f, 3.8f),
            new Cmd.Drop(22.8f, 8.5f, 2.5f),
        ]),
        [CursorGlyph.Spline] = new(6.0f, 6.0f, [
            new Cmd.Cross(6, 6, 4.3f, 1.2f),
            StrokeS("M10.5 22.5C10.5 13.5 23 18.5 23 9.5", White, 3.4f, 5.8f),
            StrokeS("M10.5 22.5C10.5 13.5 23 18.5 23 9.5", null, 2.2f, 0f),
            new Cmd.Circle(10.5f, 22.5f, 2.4f, White),
            new Cmd.Circle(23.0f, 9.5f, 2.4f, White),
            new Cmd.Drop(22.5f, 20.5f, 2.4f),
        ]),
        [CursorGlyph.Area] = new(6.0f, 6.0f, [
            new Cmd.Cross(6, 6, 4.4f, 1.2f),
            new Cmd.RoundRect(10.5f, 10.5f, 24.5f, 23.5f, 1.8f, Mode.Tint, Alpha: 95),
            new Cmd.RoundRect(10.5f, 10.5f, 24.5f, 23.5f, 1.8f, Mode.Stroke, null, 2.2f, 4.6f),
            new Cmd.RoundRect(11.6f, 11.6f, 23.4f, 22.4f, -1f, Mode.Stroke, White, 0.9f, 0f, 220),
            new Cmd.Cue(17.5f, 17.0f, false),
        ]),
        [CursorGlyph.Pick] = new(3.5f, 24.5f, [
            FillS("M14.5 10.5L17.5 13.5L8.5 22.5L3.5 24.5L5.5 19.5Z", White, 3.0f),
            new Cmd.Svg("M11 14L14 17L8.5 22.5L3.5 24.5L5.5 19.5Z", Mode.Flat),
            StrokeS("M13 9L19 15", White, 2.4f, 4.8f),
            FillS("M15.2 9.8C18.5 4 24 4 24 8.5C24 10.5 20.5 12.2 18.2 12.8Z", null, 3.0f, 1.1f),
        ]),
        [CursorGlyph.Block] = new(14.0f, 14.0f, [
            new Cmd.Circle(14, 14, 8.8f, White, 3.4f, 5.8f, Mode.Stroke, "M8 8L20 20"),
            new Cmd.Circle(14, 14, 8.8f, null, 2.1f, 0f, Mode.Stroke, "M8 8L20 20"),
        ]),
        [CursorGlyph.Raise] = new(14.0f, 14.0f, [
            FillS("M14 4.5L21.5 12.5L16.8 12.5L16.8 19.2L11.2 19.2L11.2 12.5L6.5 12.5Z", null, 3.2f, 1.2f),
            StrokeS("M7 22.8L21 22.8", White, 2.0f, 4.2f),
        ]),
        [CursorGlyph.Lower] = new(14.0f, 14.0f, [
            FillS("M14 19.8L21.5 11.8L16.8 11.8L16.8 5L11.2 5L11.2 11.8L6.5 11.8Z", null, 3.2f, 1.2f),
            StrokeS("M7 22.8L21 22.8", White, 2.0f, 4.2f),
        ]),
        [CursorGlyph.Set] = new(14.0f, 14.0f, [
            new Cmd.Cross(14, 14, 6.5f, 2.2f),
            StrokeS("M7 22.5L21 22.5", null, 2.4f, 4.6f),
        ]),
        [CursorGlyph.Types] = new(14.0f, 14.0f, [
            new Cmd.Cross(14, 14, 5.0f, 1.6f),
            new Cmd.RoundRect(6.5f, 6.5f, 10.5f, 10.5f, 1.0f, W1: 2.2f, W2: 0.8f),
            new Cmd.RoundRect(17.5f, 6.5f, 21.5f, 10.5f, 1.0f, W1: 2.2f, W2: 0.8f),
            new Cmd.RoundRect(6.5f, 17.5f, 10.5f, 21.5f, 1.0f, W1: 2.2f, W2: 0.8f),
            new Cmd.RoundRect(17.5f, 17.5f, 21.5f, 21.5f, 1.0f, W1: 2.2f, W2: 0.8f),
        ]),
        [CursorGlyph.Place] = new(7.0f, 7.0f, [
            new Cmd.Cross(7, 7, 4.5f, 1.2f),
            FillS("M18 11.5L24 14.8L24 21.2L18 24.5L12 21.2L12 14.8Z", null, 2.8f, 1.0f),
            StrokeS("M12.5 15L18 18L23.5 15M18 18L18 24", DarkEdge, 1.3f, 0f),
        ]),
        [CursorGlyph.Scatter] = new(14.0f, 14.0f, [
            new Cmd.Cross(14, 14, 4.5f, 1.4f),
            new Cmd.Circle(7.2f, 8.0f, 2.5f, null, 2.4f, 0.9f),
            new Cmd.Circle(20.8f, 7.5f, 2.2f, null, 2.4f, 0.9f),
            new Cmd.Circle(7.8f, 20.5f, 2.2f, null, 2.4f, 0.9f),
            new Cmd.Circle(20.5f, 20.0f, 2.6f, null, 2.4f, 0.9f),
        ]),
        [CursorGlyph.Line] = new(6.0f, 21.0f, [
            new Cmd.Cross(6, 21, 4.2f, 1.2f),
            StrokeS("M10.5 18L22.5 9", White, 3.4f, 5.8f),
            StrokeS("M10.5 18L22.5 9", null, 2.2f, 0f),
            new Cmd.Circle(10.5f, 18.0f, 2.4f, White),
            new Cmd.Circle(22.5f, 9.0f, 2.4f, White),
        ]),
        [CursorGlyph.Path] = new(6.0f, 21.0f, [
            new Cmd.Cross(6, 21, 4.2f, 1.2f),
            StrokeS("M10 19L15.5 9.5L23.5 15.5", White, 3.2f, 5.6f),
            StrokeS("M10 19L15.5 9.5L23.5 15.5", null, 2.0f, 0f),
            new Cmd.Circle(15.5f, 9.5f, 2.5f, White),
        ]),
        [CursorGlyph.Room] = new(6.0f, 6.0f, [
            new Cmd.Cross(6, 6, 4.2f, 1.2f),
            new Cmd.Svg("M17.5 11L25 17L17.5 23L10 17Z", Mode.Tint, Alpha: 90),
            StrokeS("M17.5 11L25 17L17.5 23L10 17Z", White, 3.2f, 5.4f),
            StrokeS("M17.5 11L25 17L17.5 23L10 17Z", null, 2.0f, 0f),
        ]),
        [CursorGlyph.Exit] = new(14.0f, 21.0f, [
            StrokeS("M7.5 22V11.5A6.5 6.5 0 0 1 20.5 11.5V22M5.5 22H22.5", White, 3.4f, 5.8f),
            StrokeS("M7.5 22V11.5A6.5 6.5 0 0 1 20.5 11.5V22M5.5 22H22.5", null, 2.1f, 0f),
            new Cmd.Circle(14, 14, 2.5f, White),
        ]),
    };

    private static CursorSpec Std(StandardCursorType t) => new(t, CursorGlyph.None, CursorSubCue.None, 0);
    private static CursorSpec Icon(CursorGlyph g, uint rgb, CursorSubCue cue = CursorSubCue.None) =>
        new(StandardCursorType.Cross, g, cue, rgb);

    public static CursorSpec Describe(OpenMap? map, bool spaceHeld, bool isWater, KeyModifiers held)
    {
        if (map is null || spaceHeld || map.Tools.Kind == ToolKind.View) return Std(StandardCursorType.Hand);
        if (map.Tools.Wait()) return Std(StandardCursorType.AppStarting);
        bool alt = held.HasFlag(KeyModifiers.Alt);
        return map.Tools.Kind switch
        {
            ToolKind.View => Std(StandardCursorType.Hand),
            ToolKind.Select => Std(StandardCursorType.Arrow),
            ToolKind.Paint => DescribePaint(map.Tools.Paint, isWater, alt),
            ToolKind.Blocked => DescribeBlocked(map.Tools.Cells),
            ToolKind.Heights => DescribeHeights(map.Tools.Cells, alt),
            ToolKind.GroundTypes => DescribeTypes(map.Tools.Cells, alt),
            ToolKind.Place => DescribePlace(map.Tools.Place),
            _ => Std(StandardCursorType.Arrow),
        };
    }

    private static CursorSpec DescribePaint(PaintTool p, bool isWater, bool alt)
    {
        bool water = isWater || p.Source is { Kind: PaintKind.Water };
        uint col = water ? WaterRgb : PaintRgb;
        var cue = water ? CursorSubCue.WaterDrop : CursorSubCue.None;
        if (alt && p.Shape != PaintShape.Stamp) return Icon(CursorGlyph.Pick, col, cue);
        if (p.Erase && p.Shape != PaintShape.Stamp)
        {
            uint eCol = water ? WaterRgb : EraseRgb;
            return p.Shape switch
            {
                PaintShape.Area => Icon(CursorGlyph.Area, eCol, CursorSubCue.BlockSlash),
                PaintShape.Fill => Icon(CursorGlyph.Fill, eCol, CursorSubCue.BlockSlash),
                PaintShape.Spline => Icon(CursorGlyph.Spline, eCol, CursorSubCue.BlockSlash),
                PaintShape.Brush or PaintShape.Stamp or _ => Icon(CursorGlyph.Erase, eCol, cue),
            };
        }
        return p.Shape switch
        {
            PaintShape.Area => Icon(CursorGlyph.Area, col, cue),
            PaintShape.Fill => Icon(CursorGlyph.Fill, col, cue),
            PaintShape.Stamp => Icon(CursorGlyph.Stamp, col, cue),
            PaintShape.Spline => Icon(CursorGlyph.Spline, col, cue),
            PaintShape.Brush when !water && p.Blended && p.Fine => Icon(CursorGlyph.Fine, col),
            PaintShape.Brush or _ => Icon(CursorGlyph.Brush, col, cue),
        };
    }

    private static CursorSpec DescribeBlocked(CellTool c) => c.Erase
        ? Icon(ShapeGlyph(c.Shape, CursorGlyph.Erase), EraseRgb)
        : Icon(ShapeGlyph(c.Shape, CursorGlyph.Block), BlockRgb, c.Shape == CellShape.Brush ? CursorSubCue.None : CursorSubCue.BlockSlash);

    private static CursorSpec DescribeHeights(CellTool c, bool alt)
    {
        if (alt) return Icon(CursorGlyph.Pick, HeightRgb);
        var (g, cue) = c.Mode switch
        {
            HeightMode.Raise => (CursorGlyph.Raise, CursorSubCue.RaiseUp),
            HeightMode.Lower => (CursorGlyph.Lower, CursorSubCue.LowerDown),
            HeightMode.Set or _ => (CursorGlyph.Set, CursorSubCue.None),
        };
        return Icon(ShapeGlyph(c.Shape, g), HeightRgb, c.Shape == CellShape.Brush ? CursorSubCue.None : cue);
    }

    private static CursorSpec DescribeTypes(CellTool c, bool alt) => alt
        ? Icon(CursorGlyph.Pick, TypeRgb)
        : c.Erase ? Icon(CursorGlyph.Erase, EraseRgb, CursorSubCue.TypeDots)
        : Icon(ShapeGlyph(c.Shape, CursorGlyph.Types), TypeRgb, c.Shape == CellShape.Brush ? CursorSubCue.None : CursorSubCue.TypeDots);

    private static CursorSpec DescribePlace(PlaceTool pl) => pl switch
    {
        { Thing: Exit } => Icon(CursorGlyph.Exit, WaterRgb),
        { IsScattering: true } => Icon(CursorGlyph.Scatter, ScatterRgb),
        { Preset.Kind: PresetKind.Prefab } => Icon(CursorGlyph.Place, KitRgb),
        { Preset: not null } => Icon(pl.Shape switch { KitShape.Path => CursorGlyph.Path, KitShape.Room => CursorGlyph.Room, KitShape.Line or _ => CursorGlyph.Line }, KitRgb),
        { Thing: not null } => Icon(CursorGlyph.Place, PlaceRgb),
        _ => Std(StandardCursorType.Arrow),
    };

    private static CursorGlyph ShapeGlyph(CellShape shape, CursorGlyph brushGlyph) =>
        shape switch { CellShape.Area => CursorGlyph.Area, CellShape.Fill => CursorGlyph.Fill, CellShape.Brush or _ => brushGlyph };

    public static Cursor For(CursorSpec spec, double renderScale) => spec.IsStandard
        ? spec.Fallback == StandardCursorType.Hand ? StdCursors.Hand
            : spec.Fallback == StandardCursorType.AppStarting ? StdCursors.Busy : StdCursors.Arrow
        : Cache.GetOrAdd((spec, (int)Math.Round(Math.Clamp(renderScale, 1.0, 3.0) * 100)),
            static k => BuildCursor(k.Spec, k.ScalePct / 100.0));

    private static Cursor BuildCursor(CursorSpec spec, double scale)
    {
        Bitmap? avBitmap = null;
        try
        {
            var (skBitmap, hotX, hotY) = RenderSkia(spec, scale);
            using (skBitmap)
            {
                using var image = SKImage.FromBitmap(skBitmap);
                using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                using var stream = new MemoryStream(data.ToArray());
                avBitmap = new Bitmap(stream);
                var cursor = new Cursor(avBitmap, new PixelPoint(hotX, hotY));
                avBitmap = null;
                return cursor;
            }
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            return new Cursor(spec.Fallback);
        }
        finally { avBitmap?.Dispose(); }
    }

    internal static (SKBitmap Bitmap, int HotX, int HotY) RenderSkia(CursorSpec spec, double scale = 1.0)
    {
        float s = (float)Math.Clamp(scale, 1.0, 3.0);
        int side = Math.Max(28, (int)Math.Round(28.0 * s));
        SKBitmap? bitmap = new(new SKImageInfo(side, side, SKColorType.Bgra8888, SKAlphaType.Premul));
        try
        {
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(s, s);
            var accent = ToColor(spec.AccentRgb);
            var def = Glyphs.GetValueOrDefault(spec.Glyph) ?? new(14f, 14f, [new Cmd.Cross(14, 14, 6.5f, 2.0f)]);
            foreach (var cmd in def.Cmds) DrawCmd(canvas, cmd, accent, spec.SubCue);
            var result = bitmap;
            bitmap = null;
            return (result, Math.Clamp((int)Math.Round(def.HotX * s), 1, side - 2), Math.Clamp((int)Math.Round(def.HotY * s), 1, side - 2));
        }
        finally { bitmap?.Dispose(); }
    }

    private static void DrawCmd(SKCanvas canvas, Cmd cmd, SKColor accent, CursorSubCue cue)
    {
        switch (cmd)
        {
            case Cmd.Svg svg:
                using (var p = SKPath.ParseSvgPathData(svg.D)) Paint(canvas, p, svg.Mode, Pick(svg.Rgb, accent).WithAlpha(svg.Alpha), svg.W1, svg.W2);
                break;
            case Cmd.Circle c:
                using (var p = c.ExtraSvg is { } d ? SKPath.ParseSvgPathData(d) : new SKPath())
                {
                    if (c.ExtraSvg is not null) { using var cp = new SKPath(); cp.AddCircle(c.Cx, c.Cy, c.R); cp.AddPath(p); Paint(canvas, cp, c.Mode, Pick(c.Rgb, accent), c.Dark, c.Rim); }
                    else { p.AddCircle(c.Cx, c.Cy, c.R); Paint(canvas, p, c.Mode, Pick(c.Rgb, accent), c.Dark, c.Rim); }
                }
                break;
            case Cmd.RoundRect r when r.Rad < 0:
                using (var p = new SKPaint { Color = Pick(r.Rgb, accent).WithAlpha(r.Alpha), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = r.W1 })
                    canvas.DrawRect(new SKRect(r.L, r.T, r.R, r.B), p);
                break;
            case Cmd.RoundRect r:
                using (var p = new SKPath())
                {
                    var rect = new SKRect(r.L, r.T, r.R, r.B);
                    if (r.Rad > 0) p.AddRoundRect(rect, r.Rad, r.Rad); else p.AddRect(rect);
                    Paint(canvas, p, r.Mode, Pick(r.Rgb, accent).WithAlpha(r.Alpha), r.W1, r.W2);
                }
                break;
            case Cmd.Cross c:
                DrawCross(canvas, c);
                break;
            case Cmd.Drop d when cue == CursorSubCue.WaterDrop:
                DrawDrop(canvas, d);
                break;
            case Cmd.Cue q:
                DrawSubCue(canvas, cue, q.Cx, q.Cy, q.InvertOnFill);
                break;
        }
    }

    private static void Paint(SKCanvas canvas, SKPath path, Mode mode, SKColor col, float w1, float w2)
    {
        switch (mode)
        {
            case Mode.Fill: Fill(canvas, path, col, w1, w2); break;
            case Mode.Stroke: Stroke(canvas, path, col, w1, w2); break;
            case Mode.Flat or Mode.Tint:
                using (var p = new SKPaint { Color = col, IsAntialias = true, Style = SKPaintStyle.Fill }) canvas.DrawPath(path, p);
                break;
        }
    }

    private static void DrawCross(SKCanvas canvas, Cmd.Cross c)
    {
        using var p = new SKPath();
        p.MoveTo(c.Cx - c.Arm, c.Cy); p.LineTo(c.Cx - c.Gap, c.Cy);
        p.MoveTo(c.Cx + c.Gap, c.Cy); p.LineTo(c.Cx + c.Arm, c.Cy);
        p.MoveTo(c.Cx, c.Cy - c.Arm); p.LineTo(c.Cx, c.Cy - c.Gap);
        p.MoveTo(c.Cx, c.Cy + c.Gap); p.LineTo(c.Cx, c.Cy + c.Arm);
        Stroke(canvas, p, SKColors.White, 1.6f, 3.8f);
    }

    private static void DrawDrop(SKCanvas canvas, Cmd.Drop d)
    {
        using var p = new SKPath();
        float z = d.Size;
        p.MoveTo(d.Dx, d.Dy - z * 1.35f);
        p.CubicTo(d.Dx + z * 1.2f, d.Dy - z * 0.1f, d.Dx + z * 1.05f, d.Dy + z, d.Dx, d.Dy + z);
        p.CubicTo(d.Dx - z * 1.05f, d.Dy + z, d.Dx - z * 1.2f, d.Dy - z * 0.1f, d.Dx, d.Dy - z * 1.35f);
        p.Close();
        Fill(canvas, p, ToColor(WaterRgb), 2.4f, 0.9f);
    }

    private static void DrawSubCue(SKCanvas canvas, CursorSubCue cue, float cx, float cy, bool invertOnFill)
    {
        if (cue == CursorSubCue.None || (cue == CursorSubCue.WaterDrop && invertOnFill)) return;
        using var p = new SKPath();
        switch (cue)
        {
            case CursorSubCue.WaterDrop: p.MoveTo(cx - 3.6f, cy); p.CubicTo(cx - 1.5f, cy - 2.2f, cx + 1.5f, cy + 2.2f, cx + 3.6f, cy); break;
            case CursorSubCue.BlockSlash: p.MoveTo(cx - 2.6f, cy - 2.6f); p.LineTo(cx + 2.6f, cy + 2.6f); p.MoveTo(cx + 2.6f, cy - 2.6f); p.LineTo(cx - 2.6f, cy + 2.6f); break;
            case CursorSubCue.RaiseUp: p.MoveTo(cx, cy + 3f); p.LineTo(cx, cy - 3f); p.MoveTo(cx - 2.5f, cy - 0.5f); p.LineTo(cx, cy - 3f); p.LineTo(cx + 2.5f, cy - 0.5f); break;
            case CursorSubCue.LowerDown: p.MoveTo(cx, cy - 3f); p.LineTo(cx, cy + 3f); p.MoveTo(cx - 2.5f, cy + 0.5f); p.LineTo(cx, cy + 3f); p.LineTo(cx + 2.5f, cy + 0.5f); break;
            case CursorSubCue.TypeDots: p.AddCircle(cx - 1.7f, cy - 1.7f, 0.9f); p.AddCircle(cx + 1.7f, cy + 1.7f, 0.9f); break;
            case CursorSubCue.None: return;
        }
        Stroke(canvas, p, SKColors.White, 1.6f, 3.2f, cue == CursorSubCue.WaterDrop ? (byte)230 : (byte)235);
    }

    private static SKPaint Pen(SKColor col, float width, SKPaintStyle style = SKPaintStyle.Stroke, SKMaskFilter? mask = null) =>
        new() { Color = col, IsAntialias = true, Style = style, StrokeWidth = width, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round, MaskFilter = mask };

    private static void Fill(SKCanvas canvas, SKPath path, SKColor col, float darkWidth, float rimWidth)
    {
        using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 0.9f);
        using var shadow = Pen(new(0, 0, 0, 110), darkWidth, SKPaintStyle.StrokeAndFill, blur);
        canvas.Save(); canvas.Translate(0.4f, 0.8f); canvas.DrawPath(path, shadow); canvas.Restore();
        using var dark = Pen(DarkCasing, darkWidth);
        canvas.DrawPath(path, dark);
        if (rimWidth > 0) { using var rim = Pen(SKColors.White, rimWidth); canvas.DrawPath(path, rim); }
        using var fill = Pen(col, 0, SKPaintStyle.Fill);
        canvas.DrawPath(path, fill);
    }

    private static void Stroke(SKCanvas canvas, SKPath path, SKColor col, float innerWidth, float darkWidth, byte darkAlpha = 248)
    {
        if (darkWidth > 0) { using var dark = Pen(DarkCasing.WithAlpha(darkAlpha), darkWidth); canvas.DrawPath(path, dark); }
        using var inner = Pen(col, innerWidth);
        canvas.DrawPath(path, inner);
    }

    private static SKColor Pick(uint? rgb, SKColor accent) => rgb is { } v ? ToColor(v) : accent;
    private static SKColor ToColor(uint rgb) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
}
