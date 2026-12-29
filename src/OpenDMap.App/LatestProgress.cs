using Avalonia.Threading;

namespace OpenDMap.App;

/// <summary>
/// Shows the progress of background work. The work may report from any thread and as often as it likes: the window only gets the
/// latest value, when it has time.
/// </summary>
internal sealed class LatestProgress(Action<double> show) : IProgress<double>
{
    private double part;
    private int told;

    public void Report(double value)
    {
        Interlocked.Exchange(ref part, value);
        if (Interlocked.Exchange(ref told, 1) == 0)
            Dispatcher.UIThread.Post(() =>
            {
                Interlocked.Exchange(ref told, 0);
                show(Volatile.Read(ref part));
            });
    }
}
