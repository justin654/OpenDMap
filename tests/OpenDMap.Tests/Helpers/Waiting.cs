using System.Diagnostics;

namespace OpenDMap.Tests;

/// <summary>Waiting for work on other threads. The limit only ends a test that hangs, so it is far longer than any work takes.</summary>
internal static class Waiting
{
    public static readonly TimeSpan Long = TimeSpan.FromSeconds(60);
    public static CancellationToken Stop => TestContext.Current.CancellationToken;

    /// <param name="pause">Between two looks, in milliseconds; for a look at files that are being written, which it would hold up.</param>
    public static async Task Until(Func<bool> done, string what = "", int pause = 0)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(clock.Elapsed < Long, "Waited in vain for: " + what);
            // Windows makes 15 ms out of the shortest delay, and this waits hundreds of times
            await (pause > 0 ? Task.Delay(pause) : Task.Run(Thread.Yield));
        }
    }

    /// <summary>The same without giving the thread away.</summary>
    public static void BlockUntil(Func<bool> done) => Assert.True(SpinWait.SpinUntil(done, Long));

    /// <summary>What a dialog gives, which is about to close.</summary>
    public static Task<T> End<T>(Task<T> result) => result.WaitAsync(Long);
}

/// <summary>Unlike <see cref="Progress{T}"/> it tells at once, one after the other.</summary>
internal sealed class Told(Action<double> tell) : IProgress<double>
{
    private readonly Lock one = new();

    public void Report(double value)
    {
        lock (one)
            tell(value);
    }
}
