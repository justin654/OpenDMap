using System.Collections.Concurrent;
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
    private readonly Lazy<EffectTable> effectTable = new(() => EffectTable.Read(p =>
    {
        try { return files.Read(p); }
        catch { return null; }
    }));
    private readonly Lazy<NpcTable> npcTable = new(() => NpcTable.Read(p =>
    {
        try { return files.Read(p); }
        catch { return null; }
    }));
    private readonly ConcurrentDictionary<string, C3File?> c3Cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ResolvedEffect?> resolvedEffects = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ResolvedActor?> resolvedActors = new(StringComparer.OrdinalIgnoreCase);
    [ThreadStatic]
    private static PictureStore? workerPictures;
    private long uses, pixels;
    private bool closed;

    /// <summary>Goes only by the item's Kind, Table and Name (or the preset's contents). Null if it can't be shown.</summary>
    public Task<Thumbnail?> Get(LibraryItem item, CancellationToken stop, int size = Size) =>
        item.Preset is { } preset ? GetPreset(preset, stop, size)
        : Ask((item.Kind, GameText.PathKey(item.Table), GameText.PathKey(item.Name), size), () => Make(item, size), stop);

    /// <summary>Renders a 3D .c3 / particle preview for an Effect library tile, or null if the effect has no renderable geometry.</summary>
    public Task<Thumbnail?> GetEffectPreview(LibraryItem item, CancellationToken stop, int size = Size) =>
        Ask(("effect-preview", GameText.PathKey(item.Name), size),
            () => item.Example is EffectObject effect ? MakeEffect(effect, size) : null, stop);

    public Task<Thumbnail?> GetPicture(string path, CancellationToken stop, int size = Size) =>
        Ask((GameText.PathKey(path), size), () => MakePicture(path, size), stop);

    /// <summary>A whole multi-piece prefab or a sample room of an autotile kit.</summary>
    public Task<Thumbnail?> GetPreset(Preset preset, CancellationToken stop, int size = Size) =>
        Ask(("preset", OwnFiles.Hash(PresetStore.WriteBytes([preset])), size), () => MakePreset(preset, size), stop);

    /// <summary>One slot of a kit (which may hold stacked slices).</summary>
    public Task<Thumbnail?> GetUnit(PresetUnit unit, CancellationToken stop, int size = Size) =>
        Ask(("unit", OwnFiles.Hash(PresetStore.WriteBytes([new() { Name = "u", Kind = PresetKind.Prefab, Prefab = unit }])), size),
            () => MakeUnit(unit, size), stop);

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
        using var localPictures = new PictureStore(files) { Wait = true, Budget = 24L << 20 };
        workerPictures = localPictures;
        try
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
                    localPictures.EndFrame();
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
        finally
        {
            workerPictures = null;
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
        c3Cache.Clear();
        resolvedEffects.Clear();
        resolvedActors.Clear();
    }
}
