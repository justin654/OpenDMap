using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Rendering;

/// <summary>Blue, green, red, alpha, the colours multiplied by the alpha; not a Skia object, so any window can use it.</summary>
public sealed record Thumbnail(int Width, int Height, byte[] Pixels);

/// <summary>
/// Made in the background. What was asked for last comes first, since that is what the list shows now. Any thread may use it.
/// </summary>
public sealed partial class Thumbnails(GameFiles files) : IDisposable
{
    /// <summary>The longer side at most; smaller pictures keep their size.</summary>
    public const int Size = 96, Large = 2 * Size;
    private const int Workers = 2;
    /// <summary>In pixels, so that large ones don't take more memory: a thousand small ones.</summary>
    private const long Kept = 1000 * Size * Size;

    private sealed record Request(object Key, Func<Thumbnail?> Make, TaskCompletionSource<Thumbnail?> Answer);

    private readonly Lock gate = new();
    private readonly Stack<Request> waiting = new();
    private readonly Dictionary<object, (Thumbnail Picture, long Used)> kept = [];
    private readonly HashSet<Task> workers = [];
    private long uses, pixels;
    private bool closed;

    /// <summary>Goes only by the item's Kind, Table and Name. Null if it can't be shown.</summary>
    public Task<Thumbnail?> Get(LibraryItem item, CancellationToken stop, int size = Size) =>
        Ask((item.Kind, GameText.PathKey(item.Table), GameText.PathKey(item.Name), size), () => Make(item, size), stop);

    public Task<Thumbnail?> GetPicture(string path, CancellationToken stop, int size = Size) =>
        Ask((GameText.PathKey(path), size), () => MakePicture(path, size), stop);

    /// <summary>A whole .pul or .pux, clear where nothing lies.</summary>
    public Task<Thumbnail?> GetGround(string path, int pieceSize, CancellationToken stop) =>
        Ask((GameText.PathKey(path), pieceSize), () => MakeGround(path, pieceSize), stop);

    private Task<Thumbnail?> Ask(object key, Func<Thumbnail?> make, CancellationToken stop)
    {
        var answer = new TaskCompletionSource<Thumbnail?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            if (closed || stop.IsCancellationRequested)
                return Task.FromCanceled<Thumbnail?>(closed ? new(true) : stop);
            if (Known(key) is { } known)
                return Task.FromResult<Thumbnail?>(known);
            waiting.Push(new(key, make, answer));
            if (workers.Count < Workers)
            {
                Task worker = null!;
                worker = new(() => Work(worker));
                workers.Add(worker);
                worker.Start(TaskScheduler.Default);
            }
        }
        var cancel = stop.Register(() => answer.TrySetCanceled(stop));
        answer.Task.ContinueWith(_ => cancel.Dispose(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        return answer.Task;
    }

    private Thumbnail? Known(object key)
    {
        if (!kept.TryGetValue(key, out var known))
            return null;
        kept[key] = known with { Used = ++uses };
        return known.Picture;
    }

    private void Keep(object key, Thumbnail picture)
    {
        Drop(key); // two may have made the same
        kept[key] = (picture, ++uses);
        pixels += picture.Width * picture.Height;
        while (pixels > Kept)
            Drop(kept.MinBy(k => k.Value.Used).Key);
    }

    private void Drop(object key)
    {
        if (kept.Remove(key, out var old))
            pixels -= old.Picture.Width * old.Picture.Height;
    }

    private void Work(Task self)
    {
        while (true)
        {
            Request next;
            Thumbnail? picture;
            lock (gate)
            {
                if (closed || !waiting.TryPop(out next!))
                {
                    workers.Remove(self);
                    return;
                }
                picture = Known(next.Key); // two may have asked for the same
            }
            if (next.Answer.Task.IsCompleted)
                continue; // scrolled past
            try
            {
                picture ??= next.Make();
            }
            catch (Exception e) when (FileProblems.Is(e))
            {
                // it can't be shown now; it isn't remembered, so the next time it is tried again
            }
            catch (Exception e)
            {
                next.Answer.TrySetException(e);
                continue;
            }
            if (picture is not null)
                lock (gate)
                    Keep(next.Key, picture);
            next.Answer.TrySetResult(picture);
        }
    }

    /// <summary>Waits for the pictures being made; nothing reads from the files afterwards. Those still waiting are cancelled.</summary>
    public void Dispose()
    {
        Task[] last;
        Request[] left;
        lock (gate)
        {
            closed = true;
            last = [.. workers];
            left = [.. waiting];
            waiting.Clear();
            kept.Clear();
        }
        foreach (var request in left)
            request.Answer.TrySetCanceled();
        Task.WaitAll(last);
    }
}
