using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.App;
using OpenDMap.Editing;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>What all dialogs do while they work.</summary>
public sealed class WorkDialogTests
{
    /// <summary>A dialog whose button does what the test wants, and which keeps what came out.</summary>
    private sealed class Worker : Dialog
    {
        public readonly List<string?> Given = [];
        public string? Wrong => Problem;

        public Worker(Func<IProgress<double>, CancellationToken, Action, string> work, bool writes, bool canStop) : base("Work", "Close")
        {
            (Width, Height, Page) = (400, 200, new TextBox { Name = "Field" });
            Action("Go", async () => Given.Add(await Run("Working…", (progress, stop) => work(progress, stop, KeepOn), writes, canStop)),
                enter: true);
        }

        public ProgressBar Bar => this.GetVisualDescendants().OfType<ProgressBar>().Single();
        public bool Field => Named<TextBox>(this, "Field").IsEffectivelyEnabled;
    }

    /// <summary>Work that begins with the dialog still finds the focus in the window below.</summary>
    [Fact]
    public Task Escape_closes_only_the_upper_dialog() => Headless.Run(async () =>
    {
        using var end = new SemaphoreSlim(0);
        var below = new Worker((_, _, _) => "", false, false);
        below.Show();
        Named<TextBox>(below, "Field").Focus();
        var above = new Worker((_, _, _) => end.Wait(Long) ? "" : "late", false, false);
        above.Opened += (_, _) => Find(above, "Go")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var closed = above.ShowDialog(below);
        Dispatcher.UIThread.RunJobs();
        end.Release();
        await Until(() => above.Given.Count > 0, "the end of the work");
        Dispatcher.UIThread.RunJobs();
        Assert.True(above.IsKeyboardFocusWithin);
        Press(above, Key.Escape);
        await closed;
        Assert.True(below.IsVisible);
        below.Close();
    });

    [Fact]
    public Task The_bar_shows_how_far_the_work_is() => Headless.Run(async () =>
    {
        using var next = new SemaphoreSlim(0);
        IProgress<double>? old = null;
        var dialog = new Worker((progress, _, _) =>
        {
            old?.Report(0.9); // of work that is over: nobody looks at it
            next.Wait();
            progress.Report(0.25);
            next.Wait();
            for (int i = 0; i <= 100_000; i++)
                progress.Report(i / 200_000.0);
            next.Wait();
            old = progress;
            return "done";
        }, writes: false, canStop: false);
        dialog.Show(Owner());
        for (int time = 1; time <= 2; time++)
        {
            await Click(dialog, "Go");
            await Task.Delay(30);
            Assert.True(dialog.Bar is { IsVisible: true, IsIndeterminate: true }); // it hasn't told yet
            Assert.True(dialog.Field && Works(dialog, "Close"));
            next.Release();
            await Until(() => dialog.Bar is { IsIndeterminate: false, Value: 0.25 }, "a quarter");
            Headless.Shoot(dialog, "work-quarter");
            next.Release();
            await Until(() => dialog.Bar.Value == 0.5, "a half");
            next.Release();
            await Until(() => dialog.Given.Count == time, "the end");
            Assert.False(dialog.Bar.IsVisible);
        }
        Assert.Equal(["done", "done"], dialog.Given);
        dialog.Close();
    });

    [Theory, InlineData(true), InlineData(false)]
    public Task Closing_stops_work_that_only_reads(bool byKey) => Headless.Run(async () =>
    {
        using var gate = new ManualResetEventSlim();
        var stopped = false;
        var dialog = new Worker((_, stop, _) =>
        {
            stop.WaitHandle.WaitOne();
            stopped = true;
            gate.Wait(CancellationToken.None);
            throw new OperationCanceledException(stop);
        }, writes: false, canStop: false);
        dialog.Show(Owner());
        await Click(dialog, "Go");
        if (byKey)
            Press(dialog, Key.Escape);
        else
            dialog.Close();
        await Until(() => Volatile.Read(ref stopped), "the work to hear of it");
        Assert.True(dialog.IsVisible); // until nothing reads any more
        Assert.Contains("Closing…", Read(dialog));
        gate.Set();
        await Until(() => !dialog.IsVisible, "the end");
        Assert.Equal([null], dialog.Given);
        Assert.Null(dialog.Wrong);
    });

    [Fact]
    public Task Work_that_writes_can_be_stopped_until_it_says_so() => Headless.Run(async () =>
    {
        using var next = new SemaphoreSlim(0);
        bool keptOn = false;
        var dialog = new Worker((_, stop, keepOn) =>
        {
            next.Wait(CancellationToken.None);
            keepOn();
            Volatile.Write(ref keptOn, true);
            next.Wait(CancellationToken.None);
            return stop.IsCancellationRequested ? "stopped" : "done";
        }, writes: true, canStop: true);
        dialog.Show(Owner());

        // before: the dialog stays, and nothing is said to be wrong
        await Click(dialog, "Go");
        await Until(() => Works(dialog, "Cancel"), "the button");
        Assert.False(dialog.Field);
        Headless.Shoot(dialog, "work-can-stop");
        Press(dialog, Key.Escape);
        Assert.False(Works(dialog, "Cancel"));
        Assert.Contains("Stopping…", Read(dialog));
        next.Release();
        await Until(() => dialog.Given.Count == 1, "the end");
        Assert.Equal((null, null, false), (dialog.Given[0], dialog.Wrong, keptOn));
        Assert.True(dialog.IsVisible && dialog.Field && Works(dialog, "Close") && Works(dialog, "Go"));

        // after: nothing stops it any more
        await Click(dialog, "Go");
        next.Release();
        await Until(() => Volatile.Read(ref keptOn) && !Works(dialog, "Cancel"), "the button to go grey");
        Press(dialog, Key.Escape);
        CloseByCross(dialog);
        Assert.True(dialog.IsVisible);
        Assert.DoesNotContain("Stopping…", Read(dialog));
        next.Release();
        await Until(() => dialog.Given.Count == 2, "the end");
        Assert.Equal("done", dialog.Given[1]);
        await Click(dialog, "Close");
        Assert.False(dialog.IsVisible);
    });

    [Fact]
    public Task Work_that_writes_and_cannot_be_stopped_keeps_the_button_grey() => Headless.Run(async () =>
    {
        using var gate = new ManualResetEventSlim();
        var dialog = new Worker((_, stop, _) =>
        {
            gate.Wait(CancellationToken.None);
            return stop.IsCancellationRequested ? "stopped" : "done";
        }, writes: true, canStop: false);
        dialog.Show(Owner());
        await Click(dialog, "Go");
        Assert.NotNull(Find(dialog, "Close"));
        Assert.False(Works(dialog, "Close"));
        Press(dialog, Key.Escape);
        gate.Set();
        await Until(() => dialog.Given.Count == 1, "the end");
        Assert.Equal("done", dialog.Given[0]);
        Assert.True(dialog.IsVisible);
        dialog.Close();
    });

    /// <summary>What goes wrong in it comes wrapped up, and must not leave the dialog that way.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public Task Work_on_several_threads_fails_and_stops_like_any_other(bool writes) => Headless.Run(async () =>
    {
        using var started = new ManualResetEventSlim();
        bool full = true;
        var dialog = new Worker((_, stop, _) =>
        {
            if (full)
                Parallel.For(0, 10, _ => throw new IOException("The disk is full."));
            Parallel.For(0, 1000, _ => // without the token, so that the stop comes wrapped up too
            {
                started.Set();
                stop.WaitHandle.WaitOne();
                stop.ThrowIfCancellationRequested();
            });
            return "done";
        }, writes, canStop: writes);
        dialog.Show(Owner());
        await Click(dialog, "Go");
        await Until(() => dialog.Given.Count == 1, "the end");
        Assert.Equal((null, "The disk is full."), (dialog.Given[0], dialog.Wrong));
        Assert.Contains("The disk is full.", Read(dialog));
        full = false;
        await Click(dialog, "Go");
        await Until(() => started.IsSet, "the work");
        Press(dialog, Key.Escape);
        await Until(() => dialog.Given.Count == 2, "the stop");
        Assert.Equal((null, null, writes), (dialog.Given[1], dialog.Wrong, dialog.IsVisible));
        dialog.Close();
    });

    /// <summary>A mistake in the program stays one, and the stop that followed a fault doesn't hide it.</summary>
    [Fact]
    public void The_cause_is_the_first_fault_that_is_no_stop()
    {
        var full = new IOException("full");
        var hidden = new AggregateException(new OperationCanceledException(), full);
        Assert.Same(full, new AggregateException(new OperationCanceledException(), hidden).FirstCause());
        Assert.IsType<OperationCanceledException>(new AggregateException(new OperationCanceledException()).FirstCause());
    }
}
