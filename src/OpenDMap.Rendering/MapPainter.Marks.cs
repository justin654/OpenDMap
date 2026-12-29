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
    private void DrawGhosts(SKCanvas canvas, MapWindow window)
    {
        if (frame.Ghosts.IsEmpty)
            return;
        DrawFeet(canvas, window, frame.Ghosts, _ => true, SKColors.White.WithAlpha(70));
        using var paint = new SKPaint { Color = SKColors.White.WithAlpha(200) };
        foreach (var ghost in frame.Ghosts)
            if (window.Sees(ghost.Place) && window.Screen(ghost.Place) is { Width: > 0, Height: > 0 } to)
                pictures.Draw(canvas, ghost.Frames[0], to, window.Zoom, paint);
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
            [(MapLayers.Lying, scene.Lying), (MapLayers.Standing, scene.Standing)])
        {
            if (!layers.HasFlag(kind))
                continue;
            DrawFeet(canvas, window, sprites, shown.Contains, Selected.WithAlpha(70));
            foreach (var sprite in sprites)
                if (shown.Contains(sprite.Id))
                {
                    var place = pictures.Visible(sprite.Frames[0], sprite.Place);
                    frames[sprite.Id] = frames.TryGetValue(sprite.Id, out var other) ? SKRectI.Union(other, place) : place;
                }
        }
        foreach (var place in frames.Values)
            if (window.Sees(place))
                DrawFrame(canvas, window.Screen(place), Selected);
    }

    /// <summary>Light on dark, so it is seen on any ground.</summary>
    private static void DrawFrame(SKCanvas canvas, SKRect at, SKColor colour)
    {
        using var paint = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 3, Color = SKColors.Black.WithAlpha(160) };
        canvas.DrawRect(at, paint);
        paint.StrokeWidth = 1;
        paint.Color = colour;
        canvas.DrawRect(at, paint);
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
            using var paint = new SKPaint { Style = SKPaintStyle.Stroke, Color = SKColors.White, IsAntialias = true };
            DrawOutline(canvas, window, new(cellX, cellY, cellX + pick.CellsX - 1, cellY + pick.CellsY - 1), paint);
        }
        if (preview.Brush is { } brush && scene.Pixels?.Base is { } ground)
            PaintPreview.DrawBrush(canvas, window, ground.Place, brush);
        if (preview.Area is { } area)
        {
            using var paint = new SKPaint { Color = SKColors.White.WithAlpha(60), IsAntialias = true };
            DrawOutline(canvas, window, area, paint);
            paint.Style = SKPaintStyle.Stroke;
            paint.Color = SKColors.White;
            DrawOutline(canvas, window, area, paint);
        }
        if (preview.Box is { } box)
            DrawFrame(canvas, window.Screen(box.Left, box.Top, box.Right, box.Bottom), SKColors.White);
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
        var pictured = frame.Ghosts.Select(g => g.Id).ToHashSet();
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
            Exit exit => OnCell(exit.X, exit.Y, ExitColour, $"Exit {exit.Number}", false),
            EffectObject effect => new(effect.X, effect.Y, EffectColour, effect.Name.Value),
            SoundObject sound => new(sound.X, sound.Y, SoundColour, MapScene.NameOf(sound.File.Value)),
            CoverObject picture => OnCell(picture.X, picture.Y, Missing, picture.Key.Value, true),
            SceneObject building => OnCell(building.X, building.Y, Missing, MapScene.NameOf(building.File.Value), true),
            _ => null,
        };

        Sign OnCell(int x, int y, SKColor colour, string name, bool box)
        {
            var (atX, atY) = places.CellMiddle(x, y);
            return new(atX, atY, colour, name, box);
        }
    }
}
