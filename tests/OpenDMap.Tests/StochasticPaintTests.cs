using System.Text.Json.Nodes;
using Avalonia.Input;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using static OpenDMap.Tests.PaintWindow;

namespace OpenDMap.Tests;

public sealed class StochasticPaintTests
{
    private static Picture MakeOrganicTurf(int side = 256)
    {
        byte[] px = new byte[side * side * 4];
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                uint h = (uint)(x * 73856093 ^ y * 19349663);
                h = (h ^ h >> 15) * 0x85EBCA6Bu;
                int grain = (int)(h >> 24 & 0x3F) - 32;
                double patch = 22.0 * Math.Sin(2.0 * Math.PI * x / side) * Math.Cos(2.0 * Math.PI * y / side)
                    + 14.0 * Math.Sin(6.0 * Math.PI * (x + y) / side);
                int g = Math.Clamp((int)Math.Round(112 + patch + grain), 18, 235);
                int r = Math.Clamp(g - 26 + grain / 3, 10, 220);
                int b = Math.Clamp(g - 48, 8, 190);
                int i = (y * side + x) * 4;
                (px[i], px[i + 1], px[i + 2], px[i + 3]) = ((byte)b, (byte)g, (byte)r, 255);
            }
        return new(side, side, px);
    }

    private static Picture MakeIsometricPavers(int side = 256)
    {
        byte[] px = new byte[side * side * 4];
        const int Period = 64;
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                int u = ((x + 2 * y) % Period + Period) % Period;
                int v = ((x - 2 * y) % Period + Period) % Period;
                bool mortar = u < 4 || v < 4;
                int cellU = (x + 2 * y) >= 0 ? (x + 2 * y) / Period : (x + 2 * y - Period + 1) / Period;
                int cellV = (x - 2 * y) >= 0 ? (x - 2 * y) / Period : (x - 2 * y - Period + 1) / Period;
                uint stoneHash = (uint)((cellU & 3) * 73856093 ^ (cellV & 3) * 19349663) * 2654435761u;
                int tone = mortar ? 36 : 135 + (int)(stoneHash >> 26) - 32;
                int i = (y * side + x) * 4;
                (px[i], px[i + 1], px[i + 2], px[i + 3]) = ((byte)(tone - 8), (byte)tone, (byte)Math.Min(255, tone + 6), 255);
            }
        return new(side, side, px);
    }

    [Fact]
    public void StochasticTile_preserves_contrast_wraps_periodically_at_1024_and_breaks_256_grid_repetition()
    {
        var turf = MakeOrganicTurf();
        var synth = StochasticTile.Synthesize(turf);
        var again = StochasticTile.Synthesize(turf);

        Assert.Equal((StochasticTile.Size, StochasticTile.Size), (synth.Width, synth.Height));
        Assert.Equal(synth.Pixels, again.Pixels);
        for (int i = 3; i < synth.Pixels.Length; i += 4)
            Assert.Equal(255, synth.Pixels[i]);

        var (srcMean, srcStd) = GreenStats(turf);
        var (outMean, outStd) = GreenStats(synth);
        Assert.InRange(Math.Abs(outMean - srcMean), 0.0, 4.0);
        Assert.True(outStd >= srcStd * 0.80, $"Expected histogram-preserved std >= 80% of {srcStd:F2}, got {outStd:F2}");

        // Periodic wrap across 1024->0 edges matches normal adjacent pixel gradient (no hard wrap seam)
        double wrapDiff = 0, innerDiff = 0;
        int n = StochasticTile.Size;
        for (int i = 0; i < n; i++)
        {
            wrapDiff += Math.Abs(synth.Pixels[(i * n + 0) * 4 + 1] - synth.Pixels[(i * n + n - 1) * 4 + 1]);
            wrapDiff += Math.Abs(synth.Pixels[(0 * n + i) * 4 + 1] - synth.Pixels[((n - 1) * n + i) * 4 + 1]);
            innerDiff += Math.Abs(synth.Pixels[(i * n + 501) * 4 + 1] - synth.Pixels[(i * n + 500) * 4 + 1]);
            innerDiff += Math.Abs(synth.Pixels[(501 * n + i) * 4 + 1] - synth.Pixels[(500 * n + i) * 4 + 1]);
        }
        Assert.True(wrapDiff <= innerDiff * 1.35, $"Wrap seam {wrapDiff / (2 * n):F2} exceeded interior {innerDiff / (2 * n):F2}");

        // 256x256 sub-tiles inside the 1024x1024 super-tile are NOT identical copies
        double quadDiff = 0;
        for (int y = 0; y < 256; y++)
            for (int x = 0; x < 256; x++)
                quadDiff += Math.Abs(synth.Pixels[(y * n + x) * 4 + 1] - synth.Pixels[(y * n + x + 256) * 4 + 1]);
        Assert.True(quadDiff / (256 * 256) > 8.0);
    }

    [Fact]
    public void StochasticTile_detects_isometric_paver_lattice_and_keeps_mortar_lines_aligned()
    {
        var pavers = MakeIsometricPavers();
        var synth = StochasticTile.Synthesize(pavers);
        int n = StochasticTile.Size;

        double mortarSum = 0, stoneSum = 0;
        int mortarCount = 0, stoneCount = 0;
        for (int y = 0; y < n; y += 2)
            for (int x = 0; x < n; x += 2)
            {
                int u = (x + 2 * y) & 63, v = ((x - 2 * y) % 64 + 64) & 63;
                byte g = synth.Pixels[(y * n + x) * 4 + 1];
                if (u < 4 || v < 4)
                {
                    mortarSum += g;
                    mortarCount++;
                }
                else if (u is >= 20 and <= 44 && v is >= 20 and <= 44)
                {
                    stoneSum += g;
                    stoneCount++;
                }
            }

        double mortarMean = mortarSum / mortarCount, stoneMean = stoneSum / stoneCount;
        Assert.True(mortarMean < 65.0, $"Expected dark continuous mortar lines (< 65), got {mortarMean:F1}");
        Assert.True(stoneMean > 115.0, $"Expected bright stone faces (> 115), got {stoneMean:F1}");
    }

    [Theory]
    [InlineData("mud", true)]
    [InlineData("blend", false)]
    [InlineData("blend", true)]
    public void Stochastic_paint_round_trips_renders_non_repeating_tiles_and_bakes_pul_and_pux(string mapName, bool fine)
    {
        using var f = new PaintFixture(mapName, pieceSize: mapName == "blend" ? 256 : 128);
        string customTex = "data/map/puzzle/grass/turf_stoch.dds";
        f.Tiny.Write(customTex, DdsWriter.Write(MakeOrganicTurf()));

        var editor = new MapEditor(f.State);
        var tool = new PaintTool(editor)
        {
            Pixels = f.Pixels,
            Shape = PaintShape.Area,
            Source = new(PaintKind.Texture, [customTex]),
            SourceName = "turf_stoch",
            Fine = fine,
            Stochastic = true,
            Soft = 0,
            Strength = 100,
        };

        var p0 = f.State.Places.CellMiddle(2, 2);
        var p1 = f.State.Places.CellMiddle(f.State.Cells.Width - 2, f.State.Cells.Height - 2);
        tool.Down(new(p0.X, p0.Y, false, false, false, false));
        tool.Up(new(p1.X, p1.Y, false, false, false, false));

        var painted = editor.State.Paint!;
        Assert.Contains(painted.Sources, s => s.Stochastic);

        // Adjacent 256x256 rendered tiles are non-identical even under 100% solid coverage
        byte[] t00 = f.Tile(painted, 0, 0);
        byte[] t10 = f.Tile(painted, 1, 0);
        Assert.NotEqual(t00, t10);

        // Round-trip through .odmap PaintFile serialization preserves Stochastic flag and exact pixels
        var ct = TestContext.Current.CancellationToken;
        var reloaded = PaintFile.Of(painted).Read(ct);
        Assert.Contains(reloaded.Sources, s => s.Stochastic);
        f.AssertLooksSame(painted, reloaded);

        // Estimate upper-bounds actual GroundBaker output and Bake produces valid client files
        var (estRows, estBytes) = GroundBaker.Estimate(f.Ground, painted, f.Files);
        var baked = GroundBaker.Bake(f.Ground, painted, f.Files, null, ct);
        long actualPicBytes = baked.Files.Where(kv => kv.Key.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)).Sum(kv => (long)kv.Value.Length);
        Assert.True(actualPicBytes > 0);
        Assert.True(estBytes >= actualPicBytes, $"Estimated {estBytes} bytes < actual {actualPicBytes} bytes");
        Assert.True(estRows >= 1);
    }

    [Fact]
    public Task Shortcut_9_and_MCP_paint_ground_apply_stochastic_tiling() => With("mud", async (b, _) =>
    {
        var ct = TestContext.Current.CancellationToken;
        b.Key(Key.T);
        Assert.False(Tool(b).Stochastic);
        b.Key(Key.D9);
        Assert.True(Tool(b).Stochastic);
        Assert.True(b.Window.PaintOptions.Settings.PaintStochastic);
        b.Key(Key.D9);
        Assert.False(Tool(b).Stochastic);

        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        var settings = Settings.Load(Path.Combine(tiny.Folder, "stoch-mcp.json"));
        settings.McpAllowEdits = true;
        var opts = new McpCommand.McpOptions(tiny.Folder, null, ForceHeadless: true, null, null, null);
        using var target = new HeadlessMcpTarget(opts, settings);
        var exec = new McpToolExecutor(target);

        var openReply = await exec.CallToolAsync("open_map", new JsonObject { ["mapNameOrId"] = "mud" }, ct);
        Assert.False(openReply.IsError, openReply.Content.FirstOrDefault()?.Text);

        var texReply = await exec.CallToolAsync("search_textures", new JsonObject(), ct);
        Assert.False(texReply.IsError);
        string firstTex = JsonNode.Parse(texReply.Content[0].Text!)!["textures"]![0]!["name"]!.GetValue<string>();

        var paintReply = await exec.CallToolAsync("paint_ground", new JsonObject
        {
            ["textureName"] = firstTex,
            ["stochastic"] = true,
            ["rect"] = new JsonObject { ["left"] = 2, ["top"] = 2, ["right"] = 8, ["bottom"] = 8 },
        }, ct);
        Assert.False(paintReply.IsError, paintReply.Content.FirstOrDefault()?.Text);
        Assert.True(JsonNode.Parse(paintReply.Content[0].Text!)!["stochastic"]!.GetValue<bool>());

        var snap = await target.GetMapAsync();
        Assert.NotNull(snap?.State.Paint);
        Assert.Contains(snap!.State.Paint!.Sources, s => s.Stochastic);
    });

    [Fact]
    public Task Stochastic_tooltip_disabled_state_and_retroactive_map_conversion_work() => With("blend", async (b, _) =>
    {
        b.Key(Key.T);
        var box = b.Get<Avalonia.Controls.CheckBox>("PaintStochastic");
        Assert.True(box.IsEffectivelyVisible);
        Assert.True(box.IsEffectivelyEnabled);
        Assert.Contains("1024×1024", Avalonia.Controls.ToolTip.GetTip(box)?.ToString());

        // Switching to Original disables Stochastic with a clear reason
        await b.Texture("Original");
        Assert.False(box.IsEffectivelyEnabled);
        Assert.Equal("Choose a texture", Avalonia.Controls.ToolTip.GetTip(box)?.ToString());

        // Paint standard first, then paint stochastic with the same texture, then merge/convert via PaintEdits.WithStochastic
        using var f = new PaintFixture("blend", pieceSize: 256);
        var editor = new MapEditor(f.State);
        var tool = new PaintTool(editor)
        {
            Pixels = f.Pixels, Shape = PaintShape.Brush, Source = PaintFixture.Grass, SourceName = "grass",
            Fine = true, Size = 4, Soft = 0, Strength = 100, Stochastic = false,
        };
        var p1 = f.State.Places.CellMiddle(4, 4);
        var p2 = f.State.Places.CellMiddle(8, 8);
        tool.Down(new(p1.X, p1.Y, false, false, false, false));
        tool.Up(new(p1.X, p1.Y, false, false, false, false));
        Assert.Equal(false, PaintEdits.StochasticOnMap(editor.State.Paint, PaintFixture.Grass));

        var converted = PaintEdits.WithStochastic(editor.State.Paint!, PaintFixture.Grass, true);
        Assert.Equal(true, PaintEdits.StochasticOnMap(converted, PaintFixture.Grass));

        // Add a non-stochastic stroke on top and verify WithStochastic merges duplicate sources cleanly
        editor.Apply("Paint", s => PaintEdits.SetPaint(s, converted));
        tool.Down(new(p2.X, p2.Y, false, false, false, false));
        tool.Up(new(p2.X, p2.Y, false, false, false, false));
        var merged = PaintEdits.WithStochastic(editor.State.Paint!, PaintFixture.Grass, true);
        Assert.DoesNotContain(merged.Sources.Where((_, i) => merged.Tiles.SelectMany(r => r).Any(t => t?.Parts.Any(p => p.Source == i) == true)),
            s => !s.Stochastic);
    });

    private static (double Mean, double Std) GreenStats(Picture pic)
    {
        int count = pic.Width * pic.Height;
        double sum = 0, sumSq = 0;
        for (int i = 1; i < pic.Pixels.Length; i += 4)
        {
            double g = pic.Pixels[i];
            sum += g;
            sumSq += g * g;
        }
        double mean = sum / count;
        return (mean, Math.Sqrt(Math.Max(0.0, sumSq / count - mean * mean)));
    }
}
