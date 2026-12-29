using OpenDMap.Editing;
using OpenDMap.Rendering;

namespace OpenDMap.Tests;

public sealed class UpdaterTests : LiveMap
{
    [Fact]
    public void The_newest_state_wins_and_none_is_built_after_the_end()
    {
        var files = new FailingFiles(client);
        var state = State();
        var ready = new List<MapScene>();
        using var gate = new SemaphoreSlim(0);
        using var entered = new SemaphoreSlim(0);
        using var done = new SemaphoreSlim(0);
        var updater = new SceneUpdater(files, MapScene.Build(state, files, 256));
        updater.Ready += scene =>
        {
            ready.Add(scene);
            entered.Release();
            gate.Wait(Long, Stop);
            done.Release();
        };
        MapState[] steps = [.. Enumerable.Range(1, 5).Select(i => Move(state, state.Objects[0].Id, i, 0))];
        updater.Show(steps[0]);
        Assert.True(entered.Wait(Long, Stop));
        foreach (var step in steps[1..])
            updater.Show(step); // the worker is held up meanwhile
        gate.Release(2);
        Assert.True(done.Wait(Long, Stop) && done.Wait(Long, Stop));
        Assert.Equal([steps[0], steps[4]], ready.Select(s => s.State), ReferenceEqualityComparer.Instance);
        // only cells are different: the scene is still good, and it is told again
        gate.Release();
        updater.Show(SetCell(steps[4], 1, 1, new(1, 0, 0)));
        Assert.True(done.Wait(Long, Stop));
        Assert.Same(ready[1], ready[2]);
        updater.Dispose();
        updater.Show(steps[1]);
        updater.Dispose();
        Assert.Equal(3, ready.Count);
    }

    [Fact]
    public void Only_a_mistake_of_ours_fails_and_the_next_state_is_tried_again()
    {
        var files = new FailingFiles(client);
        var state = State();
        using var answers = new System.Collections.Concurrent.BlockingCollection<object>();
        using var updater = new SceneUpdater(files, MapScene.Build(state, files, 256));
        updater.Ready += answers.Add;
        updater.Failed += answers.Add;
        object Next(MapState wanted)
        {
            updater.Show(wanted);
            Assert.True(answers.TryTake(out object? answer, (int)Long.TotalMilliseconds, Stop));
            return answer;
        }

        files.Fail = _ => new InvalidOperationException("ours");
        Assert.Equal("ours", Assert.IsType<InvalidOperationException>(Next(Objects(state, TinyClient.Picture("Bush", 1, 1)))).Message);
        files.Fail = _ => new IOException("theirs");
        Assert.Contains("theirs", Assert.IsType<MapScene>(Next(Objects(state, TinyClient.Picture("Bush", 1, 1)))).Missing.Keys);
        files.Fail = _ => null;
        Assert.Empty(Assert.IsType<MapScene>(Next(Objects(state, TinyClient.Picture("Bush", 1, 1)))).Missing);
    }

    /// <summary>One thread edits and makes frames, the updater builds, and one draws whatever frame is there, as in the window.</summary>
    [Fact]
    public async Task Drawing_goes_on_while_the_map_is_edited()
    {
        var state = State(1006, true);
        var maker = new FrameMaker(MapScene.Build(state, client, 256));
        var arrived = new System.Collections.Concurrent.ConcurrentQueue<MapScene>();
        using var updater = new SceneUpdater(client, maker.Scene);
        updater.Ready += arrived.Enqueue;
        Exception? failed = null;
        updater.Failed += e => failed = e;
        var frame = maker.Make(state, [], ToolPreview.None);
        bool stop = false;
        int drawn = 0;
        using var pictures = new PictureStore(client);
        using var painter = new MapPainter(pictures);
        var drawing = Task.Run(() =>
        {
            while (!Volatile.Read(ref stop))
            {
                Draw(painter, Volatile.Read(ref frame), All, new(200, 0, 0.5, 400, 300));
                drawn++;
            }
        }, Stop);
        var random = new Random(5);
        for (int i = 0; i < 400 || drawn < 20 && !drawing.IsCompleted; i++)
        {
            state = random.Next(3) switch
            {
                0 => SetCell(state, random.Next(20), random.Next(16), new((ushort)random.Next(2), 1, (short)random.Next(200))),
                1 when state.Objects.Length < 40 =>
                    state with { Objects = state.Objects.Insert(0,
                    New(random.Next(2) == 0 ? TinyClient.Picture("Tree", random.Next(20), random.Next(16))
                    : TinyClient.House(random.Next(20), random.Next(16)))) },
                _ => Move(state, state.Objects[random.Next(state.Objects.Length)].Id, random.Next(-1, 2), random.Next(-1, 2)),
            };
            while (arrived.TryDequeue(out var scene))
                maker.Arrived(scene);
            Volatile.Write(ref frame, maker.Make(state, [state.Objects[0].Id],
                ToolPreview.None with { Ghosts = [TinyClient.House(i % 20, 3)] }));
            if (!maker.Scene.FitsObjectsOf(state))
                updater.Show(state);
        }
        BlockUntil(() =>
        {
            while (arrived.TryDequeue(out var scene))
                maker.Arrived(scene);
            if (maker.Scene.FitsObjectsOf(state))
                return true;
            updater.Show(state);
            Thread.Sleep(5);
            return false;
        });
        Volatile.Write(ref stop, true);
        await drawing.WaitAsync(Long, Stop);
        Assert.True(drawing.IsCompletedSuccessfully && drawn > 0);
        Assert.Null(failed);
        Assert.Equal(Draw(Still(MapScene.Build(state, client, 256)), MapLayers.Pictures),
            Draw(Still(maker.Scene, state), MapLayers.Pictures));
    }
}
