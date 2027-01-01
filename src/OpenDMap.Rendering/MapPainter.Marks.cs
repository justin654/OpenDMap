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
        if (layers.HasFlag(MapLayers.Standing) && !frame.Actors.IsDefaultOrEmpty)
            foreach (var actor in frame.Actors)
                if (shown.Contains(actor.Id))
                {
                    var box = ActorPainter.TightScreenBox(actor.Model, actor.Facing);
                    var place = new SKRectI(
                        actor.WorldX + (int)MathF.Floor(box.Left),
                        actor.WorldY + (int)MathF.Floor(box.Top),
                        actor.WorldX + (int)MathF.Ceiling(box.Right),
                        actor.WorldY + (int)MathF.Ceiling(box.Bottom));
                    frames[actor.Id] = place;
                }
        foreach (var place in frames.Values)
            if (window.Sees(place))
                DrawFrame(canvas, window, window.Screen(place), Selected);
    }

    private static void DrawFrame(SKCanvas canvas, MapWindow window, SKRect at, SKColor colour)
    {
        using var line = new SKPath();
        line.AddRect(at);
        Outline.Draw(canvas, line, window.Line, colour, smooth: false);
    }

    private void DrawCells(SKCanvas canvas, MapWindow window, ImmutableArray<(int X, int Y)> cells)
    {
        using var paint = new SKPaint { Color = SKColors.White.WithAlpha(110) };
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
            DrawCells(canvas, window, preview.Cells);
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
        var (hidden, selected) = (frame.Preview.Hidden, frame.Selection);
        if (layers.HasFlag(MapLayers.Exits))
            foreach (var item in frame.Exits)
                if (!hidden.Contains(item.Id))
                    MarkThing(item.Thing, selected.Contains(item.Id));
        if (layers.HasFlag(MapLayers.Sounds))
            DrawSoundRanges(canvas, window, selected, hidden);
        foreach (var (kind, colour) in (ReadOnlySpan<(MapLayers, SKColor)>)
            [(MapLayers.Effects, EffectColour), (MapLayers.Sounds, SoundColour)])
            if (layers.HasFlag(kind))
                foreach (var marker in scene.Markers)
                    if (marker.Kind == kind && !hidden.Contains(marker.Id))
                        Mark(new(marker.X, marker.Y, colour, marker.Text), selected.Contains(marker.Id));
        if (layers.HasFlag(MapLayers.Edge))
            foreach (var marker in scene.Markers)
                if (marker.Kind is MapLayers.Lying or MapLayers.Standing && layers.HasFlag(marker.Kind) && !hidden.Contains(marker.Id))
                    Mark(new(marker.X, marker.Y, Missing, marker.Text, Box: true), selected.Contains(marker.Id));
        if (frame.Preview.Ghosts.IsEmpty)
            return;
        foreach (var ghostThing in frame.Preview.Ghosts)
            if (ghostThing is SoundObject { Range: > 0 } ghostSound)
                DrawSoundRangeRing(canvas, window, ghostSound);
        var pictured = frame.Ghosts.Select(g => g.Id).Concat(
            frame.GhostActors.IsDefaultOrEmpty ? [] : frame.GhostActors.Select(a => a.Id)).ToHashSet();
        for (int i = 0; i < frame.Preview.Ghosts.Length; i++)
            if (!pictured.Contains(i))
                MarkThing(frame.Preview.Ghosts[i], false);

        void MarkThing(MapThing thing, bool isSelected)
        {
            if (SignOf(thing) is { } sign)
                Mark(sign, isSelected);
        }

        void Mark(Sign sign, bool isSelected)
        {
            float atX = window.ScreenX(sign.X), atY = window.ScreenY(sign.Y), size = names ? 4.5f : 3;
            if (atX < -200 || atY < -20 || atX > window.Width + 20 || atY > window.Height + 20)
                return;
            if (isSelected)
                Dot(Selected, size + 4);
            Dot(SKColors.Black, size + (names ? 1.5f : 1));
            Dot(sign.Colour, size);
            if (!names)
                return;
            paint.Color = SKColors.Black;
            canvas.DrawText(sign.Name, atX + 10, atY + 5, font, paint);
            paint.Color = sign.Colour;
            canvas.DrawText(sign.Name, atX + 9, atY + 4, font, paint);

            void Dot(SKColor with, float half)
            {
                paint.Color = with;
                if (sign.Box)
                    canvas.DrawRect(new SKRect(atX - half, atY - half, atX + half, atY + half), paint);
                else
                    canvas.DrawCircle(atX, atY, half, paint);
            }
        }
    }

    private Sign? SignOf(MapThing thing)
    {
        return thing switch
        {
            Exit exit => OnCell(exit.X, exit.Y, ExitColour, DescribeExit(exit), false),
            EffectObject effect => new(effect.X, effect.Y, EffectColour, effect.Name.Value),
            SoundObject sound => new(sound.X, sound.Y, SoundColour, MapScene.NameOf(sound.File.Value)),
            CoverObject picture => OnCell(picture.X, picture.Y, Missing, picture.Key.Value, true),
            SceneObject building => OnCell(building.X, building.Y, Missing, MapScene.NameOf(building.File.Value), true),
            ServerSpawn spawn => OnCell(spawn.X, spawn.Y, spawn.Kind == ServerSpawnKind.Generator ? MonsterColour : NpcColour, spawn.Name, false),
            _ => null,
        };

        Sign OnCell(int x, int y, SKColor colour, string name, bool box)
        {
            var (atX, atY) = places.CellMiddle(x, y);
            return new(atX, atY, colour, name, box);
        }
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

    private static void DrawSoundRangeRing(SKCanvas canvas, MapWindow window, SoundObject sound)
    {
        float r = sound.Range * (float)window.Zoom;
        if (r < 4f)
            return;
        float cx = window.ScreenX(sound.X), cy = window.ScreenY(sound.Y);
        if (cx + r < 0 || cy + r < 0 || cx - r > window.Width || cy - r > window.Height)
            return;
        using var fill = new SKPaint { Style = SKPaintStyle.Fill, Color = SoundColour.WithAlpha(30), IsAntialias = true };
        canvas.DrawCircle(cx, cy, r, fill);

        // Dark contrast halo + bright dashed perimeter so the audible boundary reads clearly over bright stone, grass, or snow
        using var dash = SKPathEffect.CreateDash([7f * window.Line, 4.5f * window.Line], 0);
        using var halo = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(3f, window.Line * 2.6f),
            Color = new SKColor(0, 0, 0, 145),
            PathEffect = dash,
            IsAntialias = true,
        };
        canvas.DrawCircle(cx, cy, r, halo);

        using var stroke = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(1.6f, window.Line * 1.5f),
            Color = SoundColour.WithAlpha(235),
            PathEffect = dash,
            IsAntialias = true,
        };
        canvas.DrawCircle(cx, cy, r, stroke);
    }

    private void DrawSymmetryAxes(SKCanvas canvas, MapWindow window)
    {
        var mode = frame.Symmetry;
        if (mode == SymmetryMode.Off)
            return;
        using var dash = SKPathEffect.CreateDash([8f * window.Line, 5f * window.Line], 0);
        using var paint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(1.25f, window.Line),
            Color = new SKColor(80, 220, 255, 165),
            PathEffect = dash,
            IsAntialias = true,
        };
        var mat = window.CellMatrix(places);
        if (mode is SymmetryMode.MirrorX or SymmetryMode.FourWay or SymmetryMode.Rotational)
        {
            using var axisX = new SKPath();
            float midX = places.Width * 0.5f;
            axisX.MoveTo(midX, 0);
            axisX.LineTo(midX, places.Height);
            axisX.Transform(mat);
            canvas.DrawPath(axisX, paint);
        }
        if (mode is SymmetryMode.MirrorY or SymmetryMode.FourWay or SymmetryMode.Rotational)
        {
            using var axisY = new SKPath();
            float midY = places.Height * 0.5f;
            axisY.MoveTo(0, midY);
            axisY.LineTo(places.Width, midY);
            axisY.Transform(mat);
            canvas.DrawPath(axisY, paint);
        }
    }

    private void DrawJumpReach(SKCanvas canvas, MapWindow window)
    {
        if (frame.JumpReach is not { } reach)
            return;

        if (!reach.WalkedCells.IsEmpty)
            DrawTintedCells(canvas, window, reach.WalkedCells, new SKColor(40, 210, 165, 78));
        if (!reach.JumpOnlyCells.IsEmpty)
            DrawTintedCells(canvas, window, reach.JumpOnlyCells, new SKColor(255, 105, 35, 138));

        // Draw 16-cell Euclidean jump radius boundary in cell space around Start
        using var ringPath = new SKPath();
        const int segs = 48;
        float cx = reach.Start.X + 0.5f, cy = reach.Start.Y + 0.5f;
        for (int i = 0; i <= segs; i++)
        {
            float a = i * MathF.Tau / segs;
            float px = cx + MathF.Cos(a) * JumpChecker.MaxJumpCells;
            float py = cy + MathF.Sin(a) * JumpChecker.MaxJumpCells;
            if (i == 0)
                ringPath.MoveTo(px, py);
            else
                ringPath.LineTo(px, py);
        }
        ringPath.Transform(window.CellMatrix(places));
        using var ringDash = SKPathEffect.CreateDash([6f * window.Line, 4f * window.Line], 0);
        using var ringPaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(1.25f, window.Line),
            Color = new SKColor(80, 240, 190, 190),
            PathEffect = ringDash,
            IsAntialias = true,
        };
        canvas.DrawPath(ringPath, ringPaint);

        // Draw jump-leak arcs from inside the walked area over barriers into leaked zones
        using var leakPaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(1.75f, window.Line * 1.5f),
            Color = new SKColor(255, 190, 50, 230),
            IsAntialias = true,
        };
        using var dotPaint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true };
        foreach (var leak in reach.Leaks)
        {
            var (fx, fy) = places.CellMiddle(leak.From.X, leak.From.Y);
            var (tx, ty) = places.CellMiddle(leak.To.X, leak.To.Y);
            float sx0 = window.ScreenX(fx), sy0 = window.ScreenY(fy);
            float sx1 = window.ScreenX(tx), sy1 = window.ScreenY(ty);
            float midX = (sx0 + sx1) * 0.5f, midY = (sy0 + sy1) * 0.5f - Math.Clamp(MathF.Abs(sx1 - sx0) * 0.25f + 18f, 16f, 64f);
            using var arc = new SKPath();
            arc.MoveTo(sx0, sy0);
            arc.QuadTo(midX, midY, sx1, sy1);
            canvas.DrawPath(arc, leakPaint);

            dotPaint.Color = new SKColor(255, 90, 30, 240);
            canvas.DrawCircle(sx1, sy1, 4.5f * window.Line, dotPaint);
        }
    }

    private void DrawTintedCells(SKCanvas canvas, MapWindow window, ImmutableArray<(int X, int Y)> cellList, SKColor colour)
    {
        using var paint = new SKPaint { Color = colour };
        canvas.Save();
        canvas.Concat(window.CellMatrix(places));
        for (int i = 0, next; i < cellList.Length; i = next)
        {
            var (x, y) = cellList[i];
            for (next = i + 1; next < cellList.Length && cellList[next] == (x + next - i, y);)
                next++;
            canvas.DrawRect(new SKRect(x, y, x + next - i, y + 1), paint);
        }
        canvas.Restore();
    }

    private void DrawServerSpawns(SKCanvas canvas, MapWindow window, MapLayers layers)
    {
        var placedSpawns = frame.Spawns.IsDefault ? scene.State.PlacedSpawns : frame.Spawns;
        if (placedSpawns.IsEmpty || !layers.HasFlag(MapLayers.Exits))
            return;

        var hidden = frame.Preview.Hidden;
        var selected = frame.Selection;
        var actorIds = frame.Actors.IsDefaultOrEmpty ? [] : frame.Actors.Select(a => a.Id).ToHashSet();

        using var font = new SKFont(SKTypeface.Default, 11.5f);
        using var paint = new SKPaint { IsAntialias = true };
        bool showLabels = window.Zoom >= 0.22;

        foreach (var item in placedSpawns)
        {
            if (hidden.Contains(item.Id) || item.Thing is not ServerSpawn s)
                continue;
            bool isSelected = selected.Contains(item.Id);

            SKColor col = s.Kind switch
            {
                ServerSpawnKind.Npc => NpcColour,
                ServerSpawnKind.Generator => MonsterColour,
                ServerSpawnKind.Passway => new(95, 215, 255),
                _ => new(120, 245, 155),
            };

            if (s.Kind == ServerSpawnKind.Generator && (s.Width > 1 || s.Height > 1))
            {
                var rect = new CellRect(s.X, s.Y, s.X + s.Width - 1, s.Y + s.Height - 1);
                using var zonePath = Around(window, rect);
                paint.Style = SKPaintStyle.Fill;
                paint.Color = col.WithAlpha(isSelected ? (byte)52 : (byte)34);
                canvas.DrawPath(zonePath, paint);
                paint.Style = SKPaintStyle.Stroke;
                paint.StrokeWidth = isSelected ? window.Line * 1.6f : window.Line;
                paint.Color = isSelected ? Selected : col.WithAlpha(175);
                canvas.DrawPath(zonePath, paint);
            }

            var (wx, wy) = places.CellMiddle(s.X, s.Y);
            float sx = window.ScreenX(wx), sy = window.ScreenY(wy);
            if (sx < -220 || sy < -30 || sx > window.Width + 30 || sy > window.Height + 30)
                continue;

            bool has3dBody = layers.HasFlag(MapLayers.Standing) && actorIds.Contains(item.Id);
            if (!has3dBody || isSelected)
            {
                paint.Style = SKPaintStyle.Fill;
                if (isSelected)
                {
                    paint.Color = Selected;
                    canvas.DrawCircle(sx, sy, 7.5f, paint);
                }
                paint.Color = SKColors.Black;
                canvas.DrawCircle(sx, sy, 5.5f, paint);
                paint.Color = col;
                canvas.DrawCircle(sx, sy, 4f, paint);
            }

            if (!showLabels)
                continue;
            string tag = s.Kind switch
            {
                ServerSpawnKind.Npc => $"[NPC] {s.Name}",
                ServerSpawnKind.Generator => $"[Spawn] {s.Name} ×{s.SubTypeOrCount}",
                ServerSpawnKind.Passway => $"[→{s.TargetMapId}:{s.TargetX},{s.TargetY}] {s.Name}",
                _ => $"[Revive] {s.Name}",
            };
            float labelY = has3dBody ? sy + 14f : sy + 4f;
            paint.Style = SKPaintStyle.Fill;
            paint.Color = SKColors.Black;
            canvas.DrawText(tag, sx + 9, labelY + 1, font, paint);
            paint.Color = isSelected ? Selected : col;
            canvas.DrawText(tag, sx + 8, labelY, font, paint);
        }
    }
}
