using Avalonia.Controls;

namespace OpenDMap.App;

/// <summary>
/// Runs the window's commands, such as saving or a dialog, one at a time. The window closes after the last one, if the user
/// doesn't want to keep unsaved work.
/// </summary>
internal sealed class Commands
{
    private readonly MainWindow window;
    private Task? working;

    public Commands(MainWindow window)
    {
        this.window = window;
        window.Closing += (_, e) =>
        {
            // when Windows shuts down there is no time to ask; the autosave keeps the work
            if (!e.Cancel && !MayClose && e.CloseReason != WindowCloseReason.OSShutdown)
                e.Cancel = !CanCloseNow();
        };
    }

    public bool AtWork => working is not null;
    /// <summary>The window waits for the last command, or asks about unsaved work.</summary>
    public bool Closing { get; private set; }
    public bool Busy => AtWork || Closing || window.Slow.Runs;
    /// <summary>There is no unsaved work, or the user doesn't want it.</summary>
    public bool MayClose { get; private set; }

    /// <summary>Runs a command unless another one is at work. If a file can't be read or written, the user is told.</summary>
    /// <param name="evenLoading">Also while a map is being read, which stops that.</param>
    public async Task Do(Func<Task> command, bool evenLoading = false)
    {
        if (Busy || window.Projects.Loading && !evenLoading)
        {
            window.Hint(ActList.StillBusy);
            return;
        }
        var done = new TaskCompletionSource();
        working = done.Task;
        window.Projects.StopLoading();
        window.Finish();
        window.UpdateState();
        try
        {
            await command();
        }
        catch (Exception e) when (Problems.ForUser(e))
        {
            window.Hint(null);
            if (e is not OperationCanceledException)
                await window.ShowInfo(e.GetBaseException().Message);
        }
        finally
        {
            working = null;
            done.SetResult();
            window.UpdateState();
        }
    }

    /// <summary>For event handlers. It is async void so that a mistake in the program isn't hidden in a forgotten task.</summary>
    public async void Run(Func<Task> command, bool evenLoading = false) => await Do(command, evenLoading);

    private bool CanCloseNow()
    {
        window.Finish();
        if (!AtWork && window.Open?.Editor.Unsaved != true)
            return MayClose = true;
        if (!Closing)
            Leave();
        return false;
    }

    /// <summary>Waits for what is at work, asks about unsaved changes, and closes.</summary>
    private async void Leave()
    {
        Closing = true;
        try
        {
            window.Slow.Stop();
            if (working is { } last)
            {
                window.Hint("Closing…", stay: true);
                await last;
                window.Hint(null);
            }
            window.Projects.StopLoading();
            if (!await window.Projects.MayLeave())
                return;
            MayClose = true;
            window.Close();
        }
        finally
        {
            Closing = false;
            window.UpdateState();
        }
    }
}
