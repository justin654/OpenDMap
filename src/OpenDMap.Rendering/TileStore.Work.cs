using System.Buffers;
using OpenDMap.Editing;
using OpenDMap.Formats;
using SkiaSharp;

namespace OpenDMap.Rendering;

/// <summary>The workers that make the pictures, and the room these take.</summary>
public sealed partial class TileStore
{
    private sealed record Job(Entry Entry, Look Look, int Level, GroundPixels Pixels, GroundPaint? Paint);

    private void TakeIn(Entry entry)
    {
        if (entry.Arrived is not var (look, level, image))
            return;
        entry.Arrived = null;
        if (look != entry.Shown)
            Drop(entry);
        entry.Shown = look;
        entry.Clear = image is null;
        Drop(ref entry.Images[level]);
        entry.Images[level] = image;
    }

    private void Work()
    {
        byte[] colours = ArrayPool<byte>.Shared.Rent(PaintPlane.Count * 4);
        for (Entry? last = null; Next(last) is var (entry, look, level, from, painted); last = entry)
        {
            bool read = false;
            SKImage? image = null;
            try
            {
                int before = from.Held, side = Size >> level;
                from.Tile(painted, entry.Column, entry.Row, colours, level);
                read = from.Held == before;
                if (read && colours.AsSpan(0, side * side * 4).ContainsAnyExcept((byte)0))
                    image = Images.ToImage(side, side, colours);
            }
            catch (Exception e) when (FileProblems.Is(e))
            {
                // the table of the ground is in use
            }
            lock (gate)
            {
                entry.Working = false;
                if (!ReferenceEquals(from.Whole, pixels?.Whole))
                    image?.Dispose(); // another ground is shown by now
                else if (read)
                {
                    Drop(entry.Arrived?.Image);
                    entry.Arrived = (look, level, image);
                    bytes += image?.Info.BytesSize64 ?? 0;
                }
                else
                    entry.Again = Environment.TickCount64 + Pause;
            }
            Loaded?.Invoke();
        }
        ArrayPool<byte>.Shared.Return(colours);
    }

    /// <summary>The same tile once more if it was painted on meanwhile. Null if none is left; then this worker ends.</summary>
    private Job? Next(Entry? last)
    {
        lock (gate)
        {
            var next = last?.Frame == frame && last.Again <= Environment.TickCount64 ? last : null;
            while (next is null || next.Working || Has(next))
                if (closed || !queue.TryDequeue(out next))
                {
                    workers--;
                    return null;
                }
            next.Working = true;
            return new(next, next.Wanted!, level, pixels!, paint);
        }
    }

    private void MakeRoom()
    {
        lock (gate)
            if (bytes > Budget)
                foreach (var entry in entries.Values.OrderBy(e => e.Frame).TakeWhile(e => e.Frame < frame).ToList())
                {
                    TakeIn(entry);
                    Drop(entry, Coarse);
                    if (bytes <= Budget * 3 / 4)
                        return;
                }
    }

    private void Empty(Entry entry)
    {
        TakeIn(entry);
        Drop(entry);
        entry.Shown = null;
        entry.Clear = false;
    }

    private void Drop(Entry entry, int levels = PictureStore.Levels)
    {
        for (int i = 0; i < levels; i++)
            Drop(ref entry.Images[i]);
    }

    private void Drop(ref SKImage? image)
    {
        Drop(image);
        image = null;
    }

    private void Drop(SKImage? image)
    {
        bytes -= image?.Info.BytesSize64 ?? 0;
        image?.Dispose();
    }

    private void Forget()
    {
        foreach (var entry in entries.Values)
            Empty(entry);
        entries.Clear();
        queue.Clear();
    }
}
