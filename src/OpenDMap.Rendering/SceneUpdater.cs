using OpenDMap.Client;
using OpenDMap.Editing;

namespace OpenDMap.Rendering;

/// <summary>
/// Builds scenes one at a time; of the states it was given meanwhile only the newest counts. Listeners must not wait for the UI thread,
/// since that one may be waiting in <see cref="Dispose"/>.
/// </summary>
public sealed class SceneUpdater(GameFiles files, MapScene first) : IDisposable
{
    private readonly Lock gate = new();
    private Task worker = Task.CompletedTask;
    private MapScene newest = first;
    private MapState? wanted;
    private bool working;
    private volatile bool closed;

    /// <summary>After each call comes <see cref="Ready"/> or <see cref="Failed"/>, unless a newer call overtakes it.</summary>
    public void Show(MapState state)
    {
        lock (gate)
        {
            if (closed)
                return;
            wanted = state;
            if (working)
                return;
            working = true;
            worker = Task.Run(Work);
        }
    }

    public event Action<MapScene>? Ready;
    /// <summary>Something other than a missing or broken file went wrong. The next <see cref="Show"/> tries again.</summary>
    public event Action<Exception>? Failed;

    private void Work()
    {
        while (true)
        {
            MapState state;
            lock (gate)
            {
                if (closed || wanted is null)
                {
                    working = false;
                    return;
                }
                state = wanted;
                wanted = null;
            }
            try
            {
                // when only cells were painted meanwhile, the newest one still fits
                if (newest.InUse || !newest.FitsObjectsOf(state))
                    newest = MapScene.Build(state, files, newest.PieceSize, newest);
                if (!closed)
                    Ready?.Invoke(newest);
            }
            catch (Exception e)
            {
                if (!closed)
                    Failed?.Invoke(e);
            }
        }
    }

    /// <summary>Nothing is raised afterwards.</summary>
    public void Dispose()
    {
        lock (gate)
            closed = true;
        worker.Wait();
    }
}
