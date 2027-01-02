using System.Collections.Immutable;
using OpenDMap.Editing;
using OpenDMap.Formats;
using SkiaSharp;

namespace OpenDMap.Rendering;

/// <summary>What is drawn over the map: ghosts, the selection, signs with names, and what a tool shows.</summary>
public sealed partial class MapPainter
{
    /// <param name="Box">A square instead of a dot.</param>
    private readonly record struct Sign(double X, double Y, SKColor Colour, string Name, bool Box = false);

    /// <summary>Things on their way, over everything else: behind a house one could not see what one is placing.</summary>
    private void DrawGhosts(SKCanvas canvas, MapWindow window, long time)
    {
        if (!frame.Ghosts.IsEmpty)
        {
            DrawFeet(canvas, window, frame.Ghosts, _ => true, SKColors.White.WithAlpha(70));
            using var paint = new SKPaint { Color = SKColors.White.WithAlpha(200) };
            foreach (var ghost in frame.Ghosts)
                if (window.Sees(ghost.Place) && window.Screen(ghost.Place) is { Width: > 0, Height: > 0 } to)
                    pictures.Draw(canvas, ghost.Frames[0], to, window.Zoom, paint);
        }
        if (!frame.GhostEffects.IsDefaultOrEmpty)
            foreach (var ghostEffect in frame.GhostEffects)
                if (window.Sees(ghostEffect.Bounds))
                    EffectPainter.Draw(canvas, window, pictures, ghostEffect, time, opacity: 0.88f);
        if (!frame.GhostActors.IsDefaultOrEmpty)
            foreach (var ghostActor in frame.GhostActors)
                if (window.Sees(ghostActor.Bounds))
                    ActorPainter.Draw(canvas, window, pictures, ghostActor, time, opacity: 0.88f);
    }

    private void DrawFeet(SKCanvas canvas, MapWindow window, IEnumerable<Sprite> sprites, Func<int, bool> of, SKColor colour)
    {
        using var paint = new SKPaint { Color = colour };
        canvas.Save();
        canvas.Concat(window.CellMatrix(places));
        foreach (var sprite in sprites)
            if (of(sprite.Id) && window.SeesCells(places, sprite.Feet.Left, sprite.Feet.Top, sprite.Feet.Right + 1, sprite.Feet.Bottom + 1))
                canvas.DrawRect(new SKRect(sprite.Feet.Left, sprite.Feet.Top, sprite.Feet.Right + 1, sprite.Feet.Bottom + 1), paint);
        canvas.Restore();
    }

    /// <summary>Signs get their mark in <see cref="DrawMarkers"/>.</summary>
    private void DrawSelection(SKCanvas canvas, MapWindow window, MapLayers layers)
    {
        if (frame.Selection.IsEmpty)
            return;
        var shown = frame.Selection.Except(frame.Preview.Hidden);
        var frames = new Dictionary<int, SKRectI>();
        CollectSpriteSelection(canvas, window, layers, shown, frames);
        CollectActorSelection(layers, shown, frames);
        foreach (var place in frames.Values)
            if (window.Sees(place))
                DrawFrame(canvas, window, window.Screen(place), Selected);
    }

    private void CollectSpriteSelection(SKCanvas canvas, MapWindow window, MapLayers layers,
        ImmutableHashSet<int> shown, Dictionary<int, SKRectI> frames)
    {
        foreach (var (kind, sprites) in (ReadOnlySpan<(MapLayers, ImmutableArray<Sprite>)>)
            [(MapLayers.Lying, scene.Lying), (MapLayers.Standing, scene.Standing),
                (MapLayers.Standing, frame.SpawnSprites.IsDefault ? [] : frame.SpawnSprites)])
        {
            if (sprites.IsEmpty || !layers.HasFlag(kind))
                continue;
            DrawFeet(canvas, window, sprites, shown.Contains, Selected.WithAlpha(70));
            foreach (var sprite in sprites)
                if (shown.Contains(sprite.Id))
                {
                    var place = pictures.Visible(sprite.Frames[0], sprite.Place);
                    frames[sprite.Id] = frames.TryGetValue(sprite.Id, out var other) ? SKRectI.Union(other, place) : place;
                }
        }
    }

    private void CollectActorSelection(MapLayers layers, ImmutableHashSet<int> shown, Dictionary<int, SKRectI> frames)
    {
        if (!layers.HasFlag(MapLayers.Standing) || frame.Actors.IsDefaultOrEmpty)
            return;
        foreach (var actor in frame.Actors)
            if (shown.Contains(actor.Id))
            {
                var box = ActorPainter.TightScreenBox(actor.Model, actor.Facing);
                frames[actor.Id] = new(
                    actor.WorldX + (int)MathF.Floor(box.Left),
                    actor.WorldY + (int)MathF.Floor(box.Top),
                    actor.WorldX + (int)MathF.Ceiling(box.Right),
                    actor.WorldY + (int)MathF.Ceiling(box.Bottom));
            }
    }

    private static void DrawFrame(SKCanvas canvas, MapWindow window, SKRect at, SKColor colour)
    {
        using var line = new SKPath();
        line.AddRect(at);
        Outline.Draw(canvas, line, window.Line, colour, smooth: false);
    }

    private void DrawCells(SKCanvas canvas, MapWindow window, ImmutableArray<(int X, int Y)> cells, SKColor colour)
    {
        using var paint = new SKPaint { Color = colour };
        canvas.Save();
        canvas.Concat(window.CellMatrix(places));
        for (int i = 0, next; i < cells.Length; i = next)
        {
            var (x, y) = cells[i];
            for (next = i + 1; next < cells.Length && cells[next] == (x + next - i, y);)
                next++;
            canvas.DrawRect(new SKRect(x, y, x + next - i, y + 1), paint);
        }
        canvas.Restore();
    }

    private void DrawPreview(SKCanvas canvas, MapWindow window)
    {
        var preview = frame.Preview;
        if (!preview.Cells.IsEmpty)
            DrawCells(canvas, window, preview.Cells, SKColors.White.WithAlpha(110));
        if (preview.Stamp is var (pick, cellX, cellY))
        {
            using var line = Around(window, new(cellX, cellY, cellX + pick.CellsX - 1, cellY + pick.CellsY - 1));
            Outline.Draw(canvas, line, window.Line, SKColors.White);
        }
        if (preview.Brush is { } brush && scene.Pixels?.Base is { } ground)
            PaintPreview.DrawBrush(canvas, window, ground.Place, brush);
        if (preview.Spline is { } spline && scene.Pixels?.Base is { } splineGround)
            PaintPreview.DrawSpline(canvas, window, places, splineGround.Place, spline);
        if (preview.Area is { } area)
        {
            using var paint = new SKPaint { Color = SKColors.White.WithAlpha(60), IsAntialias = true };
            using var line = Around(window, area);
            canvas.DrawPath(line, paint);
            Outline.Draw(canvas, line, window.Line, SKColors.White);
        }
        if (preview.Box is { } box)
            DrawFrame(canvas, window, window.Screen(box.Left, box.Top, box.Right, box.Bottom), SKColors.White);
    }

    private void DrawMarkers(SKCanvas canvas, MapWindow window, MapLayers layers)
    {
        using var font = new SKFont(SKTypeface.Default, 12);
        using var paint = new SKPaint { IsAntialias = true };
        bool names = window.Zoom >= 0.25;
        DrawLayerMarkers(canvas, window, layers, names, font, paint);
        if (!frame.Preview.Ghosts.IsEmpty)
            DrawGhostMarkers(canvas, window, names, font, paint);
    }

    private void DrawLayerMarkers(SKCanvas canvas, MapWindow window, MapLayers layers, bool names, SKFont font, SKPaint paint)
    {
        var (hidden, selected) = (frame.Preview.Hidden, frame.Selection);
        if (layers.HasFlag(MapLayers.Exits))
            foreach (var item in frame.Exits)
                if (!hidden.Contains(item.Id) && SignOf(item.Thing) is { } exitSign)
                    DrawMarker(canvas, window, exitSign, selected.Contains(item.Id), names, font, paint);
        if (layers.HasFlag(MapLayers.Sounds))
        {
            DrawMusicRegions(canvas, window, font, paint);
            DrawSoundRanges(canvas, window, selected, hidden);
        }
        if (layers.HasFlag(MapLayers.Regions))
            DrawMapRegions(canvas, window, font, paint);
        DrawSceneMarkers(canvas, window, layers, names, font, paint, hidden, selected);
    }

    private void DrawSceneMarkers(SKCanvas canvas, MapWindow window, MapLayers layers, bool names, SKFont font, SKPaint paint,
        ImmutableHashSet<int> hidden, ImmutableHashSet<int> selected)
    {
        foreach (var m in scene.Markers)
        {
            if (hidden.Contains(m.Id) || !layers.HasFlag(m.Kind))
                continue;
            Sign? sign = m.Kind == MapLayers.Effects ? new(m.X, m.Y, EffectColour, m.Text)
                : m.Kind == MapLayers.Sounds ? new(m.X, m.Y, SoundColour, m.Text)
                : m.Kind is MapLayers.Lying or MapLayers.Standing && layers.HasFlag(MapLayers.Edge) ? new(m.X, m.Y, Missing, m.Text, Box: true)
                : null;
            if (sign is { } s)
                DrawMarker(canvas, window.Parallax(places, m.RateX, m.RateY), s, selected.Contains(m.Id), names, font, paint);
        }
    }

    private void DrawGhostMarkers(SKCanvas canvas, MapWindow window, bool names, SKFont font, SKPaint paint)
    {
        foreach (var ghostThing in frame.Preview.Ghosts)
            if (ghostThing is SoundObject { Range: > 0 } ghostSound)
                DrawSoundRangeRing(canvas, window, ghostSound);
        var pictured = frame.Ghosts.Select(g => g.Id).Concat(
            frame.GhostActors.IsDefaultOrEmpty ? [] : frame.GhostActors.Select(a => a.Id)).ToHashSet();
        for (int i = 0; i < frame.Preview.Ghosts.Length; i++)
            if (!pictured.Contains(i) && SignOf(frame.Preview.Ghosts[i]) is { } sign)
                DrawMarker(canvas, window, sign, false, names, font, paint);
    }

    private static bool OnScreen(MapWindow w, float x, float y, float leftPad, float pad) =>
        x >= -leftPad && y >= -pad && x <= w.Width + pad && y <= w.Height + pad;

    private static void DrawMarker(SKCanvas canvas, MapWindow window, Sign sign, bool isSelected, bool names, SKFont font, SKPaint paint)
    {
        float atX = window.ScreenX(sign.X), atY = window.ScreenY(sign.Y), size = names ? 4.5f : 3f;
        if (!OnScreen(window, atX, atY, 200, 20))
            return;
        DrawDot(canvas, paint, atX, atY, size, names ? 1.5f : 1f, sign.Colour, isSelected, 4f, sign.Box);
        if (names)
            DrawLabel(canvas, paint, font, sign.Name, atX + 9, atY + 4, sign.Colour);
    }

    private static void DrawDot(SKCanvas canvas, SKPaint paint, float x, float y, float radius, float border,
        SKColor colour, bool isSelected, float selectedPad, bool box = false)
    {
        paint.Style = SKPaintStyle.Fill;
        if (isSelected) Shape(Selected, radius + selectedPad);
        Shape(SKColors.Black, radius + border);
        Shape(colour, radius);

        void Shape(SKColor with, float half)
        {
            paint.Color = with;
            if (box) canvas.DrawRect(new SKRect(x - half, y - half, x + half, y + half), paint);
            else canvas.DrawCircle(x, y, half, paint);
        }
    }

    private static void DrawLabel(SKCanvas canvas, SKPaint paint, SKFont font, string text, float x, float y, SKColor colour)
    {
        paint.Style = SKPaintStyle.Fill;
        paint.Color = SKColors.Black;
        canvas.DrawText(text, x + 1, y + 1, font, paint);
        paint.Color = colour;
        canvas.DrawText(text, x, y, font, paint);
    }

    private Sign? SignOf(MapThing thing) => thing switch
    {
        Exit exit => CellSign(exit.X, exit.Y, ExitColour, DescribeExit(exit), false),
        EffectObject effect => new(effect.X, effect.Y, EffectColour, effect.Name.Value),
        SoundObject sound => new(sound.X, sound.Y, SoundColour, MapScene.NameOf(sound.File.Value)),
        CoverObject picture => CellSign(picture.X, picture.Y, Missing, picture.Key.Value, true),
        SceneObject building => CellSign(building.X, building.Y, Missing, MapScene.NameOf(building.File.Value), true),
        ServerSpawn spawn => CellSign(spawn.X, spawn.Y, spawn.Kind == ServerSpawnKind.Generator ? MonsterColour : NpcColour, spawn.Name, false),
        _ => null,
    };

    private Sign CellSign(int x, int y, SKColor colour, string name, bool box)
    {
        var (atX, atY) = places.CellMiddle(x, y);
        return new(atX, atY, colour, name, box);
    }

    private string DescribeExit(Exit exit)
    {
        if (frame.ExitTargets?.TryGetValue(exit.Number, out string? targetText) == true && !string.IsNullOrEmpty(targetText))
            return $"Exit {exit.Number} → {targetText}";
        var spawns = frame.Spawns.IsDefault ? scene.State.PlacedSpawns : frame.Spawns;
        foreach (var item in spawns)
            if (item.Thing is ServerSpawn { Kind: ServerSpawnKind.Passway } sp && sp.TypeOrLook == exit.Number)
                return $"Exit {exit.Number} → {sp.TargetMapId} ({sp.TargetX}, {sp.TargetY})";
        return $"Exit {exit.Number}";
    }

    private void DrawSoundRanges(SKCanvas canvas, MapWindow window, ImmutableHashSet<int> selected, ImmutableHashSet<int> hidden)
    {
        if (selected.IsEmpty)
            return;
        foreach (var item in scene.State.Objects)
            if (selected.Contains(item.Id) && !hidden.Contains(item.Id) && item.Thing is SoundObject { Range: > 0 } sound)
                DrawSoundRangeRing(canvas, window, sound);
    }

    private void DrawMusicRegions(SKCanvas canvas, MapWindow window, SKFont font, SKPaint paint)
    {
        if (frame.MusicRegions.IsDefaultOrEmpty)
            return;
        using var dash = SKPathEffect.CreateDash([8f * window.Line, 5f * window.Line], 0);
        using var fill = new SKPaint { Style = SKPaintStyle.Fill, Color = SoundColour.WithAlpha(16), IsAntialias = true };
        using var ring = new SKPaint { Style = SKPaintStyle.Stroke, PathEffect = dash, IsAntialias = true };
        foreach (var region in frame.MusicRegions)
            DrawSingleMusicRegion(canvas, window, region, fill, ring, font, paint);
        DrawActiveMusicHud(canvas, window, font, paint);
    }

    private void DrawSingleMusicRegion(SKCanvas canvas, MapWindow window, MusicRegion region, SKPaint fill, SKPaint ring,
        SKFont font, SKPaint paint)
    {
        int left = Math.Clamp(region.X, 0, places.Width - 1), top = Math.Clamp(region.Y, 0, places.Height - 1);
        int right = Math.Clamp(region.X + region.Width - 1, left, places.Width - 1);
        int bottom = Math.Clamp(region.Y + region.Height - 1, top, places.Height - 1);
        bool wholeMap = left == 0 && top == 0 && right >= places.Width - 2 && bottom >= places.Height - 2;
        if (!wholeMap && window.SeesCells(places, left, top, right + 1, bottom + 1))
        {
            using var zone = Around(window, new(left, top, right, bottom));
            canvas.DrawPath(zone, fill);
            ring.StrokeWidth = Math.Max(2.5f, window.Line * 2.2f);
            ring.Color = new SKColor(0, 0, 0, 140);
            canvas.DrawPath(zone, ring);
            ring.StrokeWidth = Math.Max(1.4f, window.Line * 1.3f);
            ring.Color = SoundColour.WithAlpha(215);
            canvas.DrawPath(zone, ring);
        }
        string label = $"♪ {MusicLabel(region)}";
        DrawMarker(canvas, window, CellSign((left + right) / 2, (top + bottom) / 2, SoundColour, label, false), false,
            window.Zoom >= 0.12, font, paint);
    }

    private void DrawActiveMusicHud(SKCanvas canvas, MapWindow window, SKFont font, SKPaint paint)
    {
        var (midCellX, midCellY) = places.CellAt(window.X + window.Width / (2.0 * window.Zoom),
            window.Y + window.Height / (2.0 * window.Zoom));
        var active = frame.MusicRegions.Where(r => r.ContainsCell(midCellX, midCellY)).MinBy(r => r.Area);
        string text = active is not null
            ? $"♪ MusicRegion: {MusicLabel(active)} ({active.Section})"
            : $"♪ {frame.MusicRegions.Length} MusicRegion {(frame.MusicRegions.Length == 1 ? "zone" : "zones")} on map";
        float width = font.MeasureText(text) + 20f;
        using var pill = new SKRoundRect(new SKRect(12f, 12f, 12f + width, 36f), 6f);
        paint.Style = SKPaintStyle.Fill;
        paint.Color = new SKColor(16, 18, 24, 210);
        canvas.DrawRoundRect(pill, paint);
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = 1f;
        paint.Color = SoundColour.WithAlpha(160);
        canvas.DrawRoundRect(pill, paint);
        DrawLabel(canvas, paint, font, text, 22f, 28f, SoundColour);
    }

    private static string MusicLabel(MusicRegion region) =>
        region.TitleMusic is { } intro && !region.Tracks.IsEmpty && !intro.Equals(region.Tracks[0], StringComparison.OrdinalIgnoreCase)
            ? $"{MapScene.NameOf(intro)} → {MapScene.NameOf(region.Tracks[0])}"
            : MapScene.NameOf(region.PrimaryTrack);

    private static void DrawSoundRangeRing(SKCanvas canvas, MapWindow window, SoundObject sound)
    {
        float r = sound.Range * (float)window.Zoom;
        float cx = window.ScreenX(sound.X), cy = window.ScreenY(sound.Y);
        if (r < 4f || cx + r < 0 || cy + r < 0 || cx - r > window.Width || cy - r > window.Height)
            return;
        using var fill = new SKPaint { Style = SKPaintStyle.Fill, Color = SoundColour.WithAlpha(30), IsAntialias = true };
        canvas.DrawCircle(cx, cy, r, fill);
        using var dash = SKPathEffect.CreateDash([7f * window.Line, 4.5f * window.Line], 0);
        // Dark contrast halo + bright dashed perimeter so the audible boundary reads over light ground.
        using var ring = new SKPaint { Style = SKPaintStyle.Stroke, PathEffect = dash, IsAntialias = true };
        ring.StrokeWidth = Math.Max(3f, window.Line * 2.6f);
        ring.Color = new SKColor(0, 0, 0, 145);
        canvas.DrawCircle(cx, cy, r, ring);
        ring.StrokeWidth = Math.Max(1.6f, window.Line * 1.5f);
        ring.Color = SoundColour.WithAlpha(235);
        canvas.DrawCircle(cx, cy, r, ring);
    }

    private void DrawMapRegions(SKCanvas canvas, MapWindow window, SKFont font, SKPaint paint)
    {
        if (frame.MapRegions.IsDefaultOrEmpty)
            return;
        using var dash = SKPathEffect.CreateDash([6f * window.Line, 4f * window.Line], 0);
        using var fill = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true };
        using var ring = new SKPaint { Style = SKPaintStyle.Stroke, PathEffect = dash, IsAntialias = true };
        foreach (var r in frame.MapRegions)
            DrawSingleMapRegion(canvas, window, r, fill, ring, font, paint);
    }

    private void DrawSingleMapRegion(SKCanvas canvas, MapWindow window, MapRegion r, SKPaint fill, SKPaint ring,
        SKFont font, SKPaint paint)
    {
        if (r.Width <= 0 || r.Height <= 0)
            return;
        var col = RegionColour(r.RegionType);
        int left = Math.Clamp(r.X, 0, places.Width - 1), top = Math.Clamp(r.Y, 0, places.Height - 1);
        int right = Math.Clamp(r.X + r.Width - 1, left, places.Width - 1);
        int bottom = Math.Clamp(r.Y + r.Height - 1, top, places.Height - 1);
        bool wholeMap = left == 0 && top == 0 && right >= places.Width - 2 && bottom >= places.Height - 2;
        if (!wholeMap && window.SeesCells(places, left, top, right + 1, bottom + 1))
        {
            using var zone = Around(window, new(left, top, right, bottom));
            fill.Color = col.WithAlpha(20);
            canvas.DrawPath(zone, fill);
            ring.StrokeWidth = Math.Max(2.2f, window.Line * 2f);
            ring.Color = new SKColor(0, 0, 0, 140);
            canvas.DrawPath(zone, ring);
            ring.StrokeWidth = Math.Max(1.3f, window.Line * 1.25f);
            ring.Color = col.WithAlpha(215);
            canvas.DrawPath(zone, ring);
        }
        string label = $"[{r.KindName}] {r.DisplayLabel}";
        DrawMarker(canvas, window, CellSign((left + right) / 2, (top + bottom) / 2, col, label, box: true), false,
            window.Zoom >= 0.14, font, paint);
    }

    private static SKColor RegionColour(int regionType) => regionType switch
    {
        6 => new(110, 235, 160), // Safe / PK
        8 => new(255, 200, 85),  // Booth
        1 or 2 => new(120, 195, 255), // Weather
        24 or 25 => new(255, 115, 130), // CTF
        _ => new(235, 175, 255), // City/Area Banners & Callouts
    };

    private void DrawSymmetryAxes(SKCanvas canvas, MapWindow window)
    {
        var mode = frame.Symmetry;
        if (mode == SymmetryMode.Off)
            return;
        using var dash = SKPathEffect.CreateDash([8f * window.Line, 5f * window.Line], 0);
        using var paint = new SKPaint
        {
            Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1.25f, window.Line),
            Color = new SKColor(80, 220, 255, 165), PathEffect = dash, IsAntialias = true,
        };
        var mat = window.CellMatrix(places);
        if (mode is SymmetryMode.MirrorX or SymmetryMode.FourWay or SymmetryMode.Rotational)
            DrawAxis(places.Width * 0.5f, 0, places.Width * 0.5f, places.Height);
        if (mode is SymmetryMode.MirrorY or SymmetryMode.FourWay or SymmetryMode.Rotational)
            DrawAxis(0, places.Height * 0.5f, places.Width, places.Height * 0.5f);

        void DrawAxis(float x0, float y0, float x1, float y1)
        {
            using var axis = new SKPath();
            axis.MoveTo(x0, y0);
            axis.LineTo(x1, y1);
            axis.Transform(mat);
            canvas.DrawPath(axis, paint);
        }
    }

    private void DrawJumpReach(SKCanvas canvas, MapWindow window)
    {
        if (frame.JumpReach is not { } reach)
            return;
        if (!reach.WalkedCells.IsEmpty)
            DrawCells(canvas, window, reach.WalkedCells, new SKColor(40, 210, 165, 78));
        if (!reach.JumpOnlyCells.IsEmpty)
            DrawCells(canvas, window, reach.JumpOnlyCells, new SKColor(255, 105, 35, 138));
        DrawJumpRing(canvas, window, reach.Start);
        DrawJumpLeaks(canvas, window, reach.Leaks);
    }

    private void DrawJumpRing(SKCanvas canvas, MapWindow window, (int X, int Y) start)
    {
        const int segs = 48;
        using var ringPath = new SKPath();
        float cx = start.X + 0.5f, cy = start.Y + 0.5f;
        for (int i = 0; i <= segs; i++)
        {
            float a = i * MathF.Tau / segs;
            float px = cx + MathF.Cos(a) * JumpChecker.MaxJumpCells;
            float py = cy + MathF.Sin(a) * JumpChecker.MaxJumpCells;
            if (i == 0) ringPath.MoveTo(px, py);
            else ringPath.LineTo(px, py);
        }
        ringPath.Transform(window.CellMatrix(places));
        using var dash = SKPathEffect.CreateDash([6f * window.Line, 4f * window.Line], 0);
        using var paint = new SKPaint
        {
            Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1.25f, window.Line),
            Color = new SKColor(80, 240, 190, 190), PathEffect = dash, IsAntialias = true,
        };
        canvas.DrawPath(ringPath, paint);
    }

    private void DrawJumpLeaks(SKCanvas canvas, MapWindow window, ImmutableArray<JumpLeak> leaks)
    {
        using var arcPaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1.75f, window.Line * 1.5f),
            Color = new SKColor(255, 190, 50, 230), IsAntialias = true,
        };
        using var dotPaint = new SKPaint { Style = SKPaintStyle.Fill, Color = new SKColor(255, 90, 30, 240), IsAntialias = true };
        foreach (var leak in leaks)
        {
            var (fx, fy) = places.CellMiddle(leak.From.X, leak.From.Y);
            var (tx, ty) = places.CellMiddle(leak.To.X, leak.To.Y);
            float sx0 = window.ScreenX(fx), sy0 = window.ScreenY(fy), sx1 = window.ScreenX(tx), sy1 = window.ScreenY(ty);
            using var arc = new SKPath();
            arc.MoveTo(sx0, sy0);
            arc.QuadTo((sx0 + sx1) * 0.5f, (sy0 + sy1) * 0.5f - Math.Clamp(MathF.Abs(sx1 - sx0) * 0.25f + 18f, 16f, 64f), sx1, sy1);
            canvas.DrawPath(arc, arcPaint);
            canvas.DrawCircle(sx1, sy1, 4.5f * window.Line, dotPaint);
        }
    }

    private void DrawServerSpawns(SKCanvas canvas, MapWindow window, MapLayers layers)
    {
        var placedSpawns = frame.Spawns.IsDefault ? scene.State.PlacedSpawns : frame.Spawns;
        if (placedSpawns.IsEmpty || !layers.HasFlag(MapLayers.Exits))
            return;
        var (hidden, selected) = (frame.Preview.Hidden, frame.Selection);
        var actorIds = frame.Actors.IsDefaultOrEmpty ? [] : frame.Actors.Select(a => a.Id).ToHashSet();
        using var font = new SKFont(SKTypeface.Default, 11.5f);
        using var paint = new SKPaint { IsAntialias = true };
        bool showLabels = window.Zoom >= 0.22;

        foreach (var item in placedSpawns)
            if (!hidden.Contains(item.Id) && item.Thing is ServerSpawn s)
                DrawServerSpawn(canvas, window, s, selected.Contains(item.Id),
                    layers.HasFlag(MapLayers.Standing) && actorIds.Contains(item.Id), showLabels, font, paint);
    }

    private void DrawServerSpawn(SKCanvas canvas, MapWindow window, ServerSpawn s, bool isSelected, bool has3dBody,
        bool showLabels, SKFont font, SKPaint paint)
    {
        var (col, tag) = SpawnStyle(s);
        if (s.Kind == ServerSpawnKind.Generator && (s.Width > 1 || s.Height > 1))
            DrawSpawnZone(canvas, window, s, col, isSelected, paint);
        var (wx, wy) = places.CellMiddle(s.X, s.Y);
        float sx = window.ScreenX(wx), sy = window.ScreenY(wy);
        if (!OnScreen(window, sx, sy, 220, 30))
            return;
        if (!has3dBody || isSelected)
            DrawDot(canvas, paint, sx, sy, 4f, 1.5f, col, isSelected, 3.5f);
        if (showLabels)
            DrawLabel(canvas, paint, font, tag, sx + 8, has3dBody ? sy + 14f : sy + 4f, isSelected ? Selected : col);
    }

    private void DrawSpawnZone(SKCanvas canvas, MapWindow window, ServerSpawn s, SKColor col, bool isSelected, SKPaint paint)
    {
        using var zonePath = Around(window, new(s.X, s.Y, s.X + s.Width - 1, s.Y + s.Height - 1));
        paint.Style = SKPaintStyle.Fill;
        paint.Color = col.WithAlpha(isSelected ? (byte)52 : (byte)34);
        canvas.DrawPath(zonePath, paint);
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = isSelected ? window.Line * 1.6f : window.Line;
        paint.Color = isSelected ? Selected : col.WithAlpha(175);
        canvas.DrawPath(zonePath, paint);
    }

    private static (SKColor Colour, string Tag) SpawnStyle(ServerSpawn s) => s.Kind switch
    {
        ServerSpawnKind.Npc => (NpcColour, $"[NPC] {s.Name}"),
        ServerSpawnKind.Generator => (MonsterColour, $"[Spawn] {s.Name} ×{s.SubTypeOrCount}"),
        ServerSpawnKind.Passway => (new(95, 215, 255), $"[→{s.TargetMapId}:{s.TargetX},{s.TargetY}] {s.Name}"),
        ServerSpawnKind.Revive => (new(120, 245, 155), $"[Revive] {s.Name}"),
        _ => throw new ArgumentOutOfRangeException(nameof(s), s.Kind, null),
    };
}
