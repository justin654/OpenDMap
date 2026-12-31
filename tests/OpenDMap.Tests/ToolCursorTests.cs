using Avalonia.Input;
using OpenDMap.App;
using OpenDMap.Editing;
using SkiaSharp;

namespace OpenDMap.Tests;

/// <summary>Verifies compact Photoshop-style icon cursors across Water, Paint, Cells, Kits, Scatter, Exits, and Alt-Pick.</summary>
public sealed class ToolCursorTests
{
    [Fact]
    public Task Tool_cursor_becomes_the_mode_icon_itself_across_all_tools_and_modifiers() =>
        PaintWindow.With("blend", (b, _) =>
        {
            var specs = new List<(string Title, CursorSpec Spec)>();

            // 1. Move view (H) & Select (V) use standard Hand / Arrow cursors
            b.Key(Key.H);
            Assert.True(b.View.CursorSpec.IsStandard);
            Assert.Equal(StandardCursorType.Hand, b.View.CursorSpec.Fallback);

            b.Key(Key.V);
            Assert.True(b.View.CursorSpec.IsStandard);
            Assert.Equal(StandardCursorType.Arrow, b.View.CursorSpec.Fallback);

            // 2. Water tool (W): Brush -> Area -> Fill -> Alt Pick -> Stamp (distinct aqua color + water drop cue)
            b.Key(Key.W);
            uint waterRgb = b.View.CursorSpec.AccentRgb;
            Assert.Equal((CursorGlyph.Brush, CursorSubCue.WaterDrop), (b.View.CursorSpec.Glyph, b.View.CursorSpec.SubCue));
            specs.Add(("Water Brush", b.View.CursorSpec));

            b.Key(Key.D2);
            Assert.Equal((CursorGlyph.Area, CursorSubCue.WaterDrop), (b.View.CursorSpec.Glyph, b.View.CursorSpec.SubCue));
            specs.Add(("Water Area", b.View.CursorSpec));

            b.Key(Key.D3);
            Assert.Equal((CursorGlyph.Fill, CursorSubCue.WaterDrop), (b.View.CursorSpec.Glyph, b.View.CursorSpec.SubCue));
            specs.Add(("Water Fill", b.View.CursorSpec));

            b.View.MoveTool(KeyModifiers.Alt);
            Assert.Equal(CursorGlyph.Pick, b.View.CursorSpec.Glyph);
            specs.Add(("Water Pick", b.View.CursorSpec));
            b.View.MoveTool(KeyModifiers.None);

            b.Key(Key.D4);
            Assert.Equal((CursorGlyph.Stamp, CursorSubCue.WaterDrop), (b.View.CursorSpec.Glyph, b.View.CursorSpec.SubCue));
            specs.Add(("Water Stamp", b.View.CursorSpec));

            b.Key(Key.D1);
            b.Key(Key.D7); // Water Erase!
            Assert.Equal((CursorGlyph.Erase, CursorSubCue.WaterDrop), (b.View.CursorSpec.Glyph, b.View.CursorSpec.SubCue));
            specs.Add(("Water Erase", b.View.CursorSpec));
            b.Key(Key.D7);

            // 3. Land Paint tool (T): Brush -> Fine -> Area -> Fill -> Alt Pick -> Stamp (warm gold, distinct from water)
            b.Key(Key.T);
            b.Key(Key.D1);
            Assert.NotEqual(waterRgb, b.View.CursorSpec.AccentRgb);
            Assert.Equal(CursorGlyph.Brush, b.View.CursorSpec.Glyph);
            specs.Add(("Paint Brush", b.View.CursorSpec));

            b.Key(Key.D5); // Fine stylus nib
            Assert.Equal(CursorGlyph.Fine, b.View.CursorSpec.Glyph);
            specs.Add(("Paint Fine", b.View.CursorSpec));
            b.Key(Key.D5);

            b.Key(Key.D2);
            Assert.Equal(CursorGlyph.Area, b.View.CursorSpec.Glyph);
            specs.Add(("Paint Area", b.View.CursorSpec));

            b.Key(Key.D3);
            Assert.Equal(CursorGlyph.Fill, b.View.CursorSpec.Glyph);
            specs.Add(("Paint Fill", b.View.CursorSpec));

            b.View.MoveTool(KeyModifiers.Alt);
            Assert.Equal(CursorGlyph.Pick, b.View.CursorSpec.Glyph);
            specs.Add(("Paint Pick", b.View.CursorSpec));
            b.View.MoveTool(KeyModifiers.None);

            b.Key(Key.D4);
            Assert.Equal(CursorGlyph.Stamp, b.View.CursorSpec.Glyph);
            specs.Add(("Paint Stamp", b.View.CursorSpec));

            b.Key(Key.D1);
            b.Key(Key.D7); // Land Paint Erase!
            Assert.Equal(CursorGlyph.Erase, b.View.CursorSpec.Glyph);
            specs.Add(("Paint Erase", b.View.CursorSpec));
            b.Key(Key.D7);

            // 4. Blocked cells (B): Block -> Area -> Fill
            b.Key(Key.B);
            b.Key(Key.D1);
            Assert.Equal(CursorGlyph.Block, b.View.CursorSpec.Glyph);
            specs.Add(("Block Brush", b.View.CursorSpec));
            b.Key(Key.D2);
            Assert.Equal((CursorGlyph.Area, CursorSubCue.BlockSlash), (b.View.CursorSpec.Glyph, b.View.CursorSpec.SubCue));
            specs.Add(("Block Area", b.View.CursorSpec));
            b.Key(Key.D3);
            Assert.Equal((CursorGlyph.Fill, CursorSubCue.BlockSlash), (b.View.CursorSpec.Glyph, b.View.CursorSpec.SubCue));
            specs.Add(("Block Fill", b.View.CursorSpec));

            // 5. Heights (E): Set -> Raise -> Lower -> Area · Raise -> Fill · Lower
            b.Key(Key.E);
            b.Key(Key.D1);
            b.Key(Key.D4);
            Assert.Equal(CursorGlyph.Set, b.View.CursorSpec.Glyph);
            specs.Add(("Height Set", b.View.CursorSpec));
            b.Key(Key.D5);
            Assert.Equal(CursorGlyph.Raise, b.View.CursorSpec.Glyph);
            specs.Add(("Height Raise", b.View.CursorSpec));
            b.Key(Key.D6);
            Assert.Equal(CursorGlyph.Lower, b.View.CursorSpec.Glyph);
            specs.Add(("Height Lower", b.View.CursorSpec));
            b.Key(Key.D2);
            Assert.Equal((CursorGlyph.Area, CursorSubCue.LowerDown), (b.View.CursorSpec.Glyph, b.View.CursorSpec.SubCue));
            specs.Add(("Height Area↓", b.View.CursorSpec));
            b.Key(Key.D3);
            b.Key(Key.D5);
            Assert.Equal((CursorGlyph.Fill, CursorSubCue.RaiseUp), (b.View.CursorSpec.Glyph, b.View.CursorSpec.SubCue));
            specs.Add(("Height Fill↑", b.View.CursorSpec));

            // 6. Ground types (G): Brush -> Fill
            b.Key(Key.G);
            b.Key(Key.D1);
            Assert.Equal(CursorGlyph.Types, b.View.CursorSpec.Glyph);
            specs.Add(("Ground Type", b.View.CursorSpec));
            b.Key(Key.D3);
            Assert.Equal((CursorGlyph.Fill, CursorSubCue.TypeDots), (b.View.CursorSpec.Glyph, b.View.CursorSpec.SubCue));
            specs.Add(("Type Fill", b.View.CursorSpec));

            // 7. Place tool: Object -> Scatter -> Autotile Kit (Line / Path / Room) -> Exit
            b.Window.ToolChoice.Place(TinyClient.Picture("A", 0, 0));
            Assert.Equal(CursorGlyph.Place, b.View.CursorSpec.Glyph);
            specs.Add(("Place Object", b.View.CursorSpec));

            b.Key(Key.D4);
            Assert.Equal(CursorGlyph.Scatter, b.View.CursorSpec.Glyph);
            specs.Add(("Scatter", b.View.CursorSpec));
            b.Key(Key.D4);

            var sampleKit = new Preset
            {
                Name = "Wall",
                Kind = PresetKind.Kit,
                AlongX = PresetUnit.OfSingle(TinyClient.Picture("A", 0, 0)),
            };
            b.Window.ToolChoice.PlacePreset(sampleKit);
            b.Key(Key.D1);
            Assert.Equal(CursorGlyph.Line, b.View.CursorSpec.Glyph);
            specs.Add(("Kit Line", b.View.CursorSpec));
            b.Key(Key.D2);
            Assert.Equal(CursorGlyph.Path, b.View.CursorSpec.Glyph);
            specs.Add(("Kit Path", b.View.CursorSpec));
            b.Key(Key.D3);
            Assert.Equal(CursorGlyph.Room, b.View.CursorSpec.Glyph);
            specs.Add(("Kit Room", b.View.CursorSpec));

            b.Key(Key.X);
            Assert.Equal(CursorGlyph.Exit, b.View.CursorSpec.Glyph);
            specs.Add(("Place Exit", b.View.CursorSpec));

            RenderContactSheet(specs);
            return Task.CompletedTask;
        });

    [Fact]
    public Task Erase_mode_soft_erases_painted_terrain_water_and_blocked_cells_with_left_click() =>
        PaintWindow.With("mud", async (b, _) =>
        {
            // 1. Paint a road stroke, then toggle Erase (Key.D7) and Left-click to erase it back to original ground!
            b.Key(Key.T);
            b.Key(Key.D1);
            await b.Texture("road000");
            Assert.False(b.Get< PaintStrip >("PaintOptions").EraseMode);
            b.Click(b.At(6, 12));
            Assert.NotNull(PaintWindow.Shows(b, 6, 12));

            b.Key(Key.D7); // Toggle Erase ON
            Assert.True(b.Get<PaintStrip>("PaintOptions").EraseMode);
            Assert.Equal(CursorGlyph.Erase, b.View.CursorSpec.Glyph);
            b.Click(b.At(6, 12)); // Left-click erases!
            Assert.Null(PaintWindow.Shows(b, 6, 12));

            // Picking a new texture automatically clears Erase mode so painting resumes immediately
            await b.Texture("road000");
            Assert.False(b.Get<PaintStrip>("PaintOptions").EraseMode);

            // 2.Blocked cells (Key.B): block cell (8, 12), toggle Erase (Key.D4), and Left-click to free it!
            b.Key(Key.B);
            b.Key(Key.D1);
            b.Click(b.At(8, 12));
            Assert.True(b.State.Cells[8, 12].IsBlocked);

            b.Key(Key.D4); // Toggle Cell Erase ON
            Assert.Equal(CursorGlyph.Erase, b.View.CursorSpec.Glyph);
            b.Click(b.At(8, 12));
            Assert.False(b.State.Cells[8, 12].IsBlocked);
        });

    private static void RenderContactSheet(IReadOnlyList<(string Title, CursorSpec Spec)> specs)
    {
        const int cols = 5, cellW = 164, cellH = 110;
        int rows = (specs.Count + cols - 1) / cols;
        using var sheet = new SKBitmap(cols * cellW, rows * cellH, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(sheet);
        using var font = new SKFont(SKTypeface.Default, 11.5f) { Edging = SKFontEdging.Antialias };
        using var labelPaint = new SKPaint { Color = SKColors.White, IsAntialias = true };

        for (int i = 0; i < specs.Count; i++)
        {
            int col = i % cols, row = i / cols;
            float x0 = col * cellW, y0 = row * cellH;

            // 4-quadrant terrain test backdrop (dark void, bright snow/sand, blue water, green grass) around the cursor!
            using (var q1 = new SKPaint { Color = new SKColor(24, 26, 30) })
                canvas.DrawRect(x0, y0, cellW * 0.5f, (cellH - 22) * 0.5f, q1);
            using (var q2 = new SKPaint { Color = new SKColor(225, 212, 184) })
                canvas.DrawRect(x0 + cellW * 0.5f, y0, cellW * 0.5f, (cellH - 22) * 0.5f, q2);
            using (var q3 = new SKPaint { Color = new SKColor(28, 108, 148) })
                canvas.DrawRect(x0, y0 + (cellH - 22) * 0.5f, cellW * 0.5f, (cellH - 22) * 0.5f, q3);
            using (var q4 = new SKPaint { Color = new SKColor(68, 118, 56) })
                canvas.DrawRect(x0 + cellW * 0.5f, y0 + (cellH - 22) * 0.5f, cellW * 0.5f, (cellH - 22) * 0.5f, q4);

            using (var footer = new SKPaint { Color = new SKColor(16, 16, 18) })
                canvas.DrawRect(x0, y0 + cellH - 22, cellW, 22, footer);

            var (bmp, hotX, hotY) = ToolCursors.RenderSkia(specs[i].Spec, scale: 2.0);
            using (bmp)
            {
                Assert.Equal(56, bmp.Width);
                Assert.Equal(56, bmp.Height);
                float drawX = x0 + (cellW - bmp.Width) * 0.5f;
                float drawY = y0 + (cellH - 22 - bmp.Height) * 0.5f;
                canvas.DrawBitmap(bmp, drawX, drawY);

                // Tiny magenta 1px dot marking exact click hotspot in the preview sheet
                using var hotPaint = new SKPaint { Color = new SKColor(255, 60, 220, 220), IsAntialias = true };
                canvas.DrawCircle(drawX + hotX, drawY + hotY, 2.0f, hotPaint);
            }

            canvas.DrawText(specs[i].Title, x0 + cellW * 0.5f, y0 + cellH - 7, SKTextAlign.Center, font, labelPaint);
        }

        if (Environment.GetEnvironmentVariable("OPENDMAP_PICTURES") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            using var img = SKImage.FromBitmap(sheet);
            using var png = img.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(folder, "tool-cursors-icons.png"), png.ToArray());
        }
    }
}
