using System.Globalization;
using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.App;

/// <summary>
/// What all dialogs share: the page, a line that says what is going on or went wrong, the buttons, and slow work in the
/// background. When it has closed, none of its work is still running, so the client can be closed too.
/// </summary>
public abstract class Dialog : Window
{
    private readonly string? folder;
    private readonly Border page = new() { Padding = new(16, 14) };
    private readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new(0, 0, 0, 10) };
    private readonly ProgressBar progress = new() { Maximum = 1, IsIndeterminate = true, IsVisible = false, Height = 3, MinHeight = 3,
        Margin = new(0, 0, 0, 10) };
    private readonly StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly Button closer = new();
    private string? closerText;
    private bool clicked, closed;
    private volatile Job? job;
    private (bool Wanted, object? Result) closing;

    /// <summary>
    /// One piece of work in the background. With <paramref name="stops"/> it can be stopped, until it calls <see cref="KeepOn"/>.
    /// </summary>
    private sealed class Job : IProgress<double>
    {
        private readonly Dialog dialog;
        private readonly Lock gate = new();
        private readonly CancellationTokenSource stop = new();
        private readonly LatestProgress told;
        private bool stops;

        public Job(Dialog dialog, bool writes, bool stops)
        {
            this.dialog = dialog;
            Writes = writes;
            this.stops = stops;
            told = new(part =>
            {
                if (dialog.job == this)
                {
                    dialog.progress.IsIndeterminate = false;
                    dialog.progress.Value = part;
                }
            });
        }

        public bool Writes { get; }
        public CancellationToken Token => stop.Token;

        /// <summary>Whether it can still be stopped.</summary>
        public bool Stop()
        {
            lock (gate)
            {
                if (stops)
                    stop.Cancel();
                return stops;
            }
        }

        public void KeepOn()
        {
            lock (gate)
            {
                stop.Token.ThrowIfCancellationRequested();
                stops = false;
            }
            Dispatcher.UIThread.Post(() => dialog.closer.IsEnabled &= dialog.job != this || !Writes);
        }

        public void Report(double value) => told.Report(value);
    }

    /// <param name="close">The text of the button that closes it, or null for none.</param>
    /// <param name="folder">
    /// The client's folder, if the dialog works on it: every piece of work looks first whether it is still there.
    /// </param>
    private protected Dialog(string title, string? close = null, string? folder = null)
    {
        this.folder = folder;
        Title = title;
        Background = Colours.Panel;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        CanMinimize = false;
        closer.Content = close;
        closerText = close;
        closer.IsVisible = close is not null;
        closer.Click += (_, _) => Cancel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { actions, closer } };
        var bar = new Border { Background = Colours.Well, Padding = new(16, 12),
            Child = new StackPanel { Children = { progress, message, buttons } } };
        DockPanel.SetDock(bar, Dock.Bottom);
        Content = new DockPanel { Children = { bar, page } };
        AddHandler(KeyDownEvent, TakeEnter, RoutingStrategies.Tunnel);
    }

    /// <summary>What ShowDialog gives if the user closes the dialog without choosing.</summary>
    private protected virtual object? Unchosen => null;

    private protected bool Busy => job is not null;
    /// <summary>Why the last work failed. Null if it didn't, or if it was stopped.</summary>
    private protected string? Problem { get; private set; }
    /// <summary>The text of the button that closes the dialog.</summary>
    private protected string Closer { set => closer.Content = closerText = value; }
    private protected Control Page { set => page.Child = value; }

    /// <summary>As high as its content, for the small ones.</summary>
    private protected void Fit(double width)
    {
        Width = width;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
    }

    /// <summary>A button at the bottom. The one for Enter comes first.</summary>
    private protected Button Action(string text, Func<Task> click, bool enter = false)
    {
        var button = ButtonFor(text, click);
        button.IsDefault = enter;
        if (enter)
            button.Classes.Add("accent");
        actions.Children.Add(button);
        return button;
    }

    private protected Button Action(string text, Action click, bool enter = false) => Action(text, AsTask(click), enter);

    /// <summary>A button that does nothing while another one's work is still going on.</summary>
    private protected Button ButtonFor(string text, Func<Task> click)
    {
        var button = new Button { Content = text };
        button.Click += async (_, _) =>
        {
            if (clicked)
                return;
            clicked = true;
            try
            {
                await click();
            }
            catch (Exception e) when (Problems.ForUser(e))
            {
                if (e is not OperationCanceledException)
                    ShowMessage(e.GetBaseException().Message);
            }
            finally
            {
                clicked = false;
            }
        };
        return button;
    }

    private protected Button ButtonFor(string text, Action click) => ButtonFor(text, AsTask(click));

    private static Func<Task> AsTask(Action click) => () =>
    {
        click();
        return Task.CompletedTask;
    };

    private protected void ShowMessage(string? text, bool wrong = true)
    {
        message.Text = text;
        message.IsVisible = text is not null;
        message.Classes.Set("problem", wrong);
    }

    /// <summary>
    /// Does something slow in the background. Gives null if it was stopped, or if it failed and the reason is shown. Work that
    /// only reads is stopped by closing the dialog. While it writes, the dialog stays open; with <paramref name="canStop"/> its
    /// closing button then reads Cancel and stops the work, until that calls <see cref="KeepOn"/>.
    private protected async Task<T?> Run<T>(string text, Func<IProgress<double>, CancellationToken, T> work, bool writes = false,
        bool canStop = false) where T : class
    {
        if (Busy || closed)
            return null;
        var mine = job = new(this, writes, !writes || canStop);
        // just after opening, the focus can still be in the window below
        var focused = FocusManager?.GetFocusedElement() is Control at && this.IsLogicalAncestorOf(at) ? at : null;
        ShowMessage(text, wrong: false);
        progress.IsIndeterminate = true;
        progress.IsVisible = true;
        actions.IsEnabled = false;
        page.IsEnabled = !writes;
        closer.IsEnabled = !writes || canStop;
        if (writes && canStop)
            closer.Content = "Cancel";
        Problem = null;
        try
        {
            return await Task.Run(() =>
            {
                if (folder is not null && !Directory.Exists(folder))
                    throw new GameFileException(Gone);
                try
                {
                    return work(mine, mine.Token);
                }
                catch (AggregateException many)
                {
                    ExceptionDispatchInfo.Throw(many.FirstCause());
                    throw;
                }
            });
        }
        catch (OperationCanceledException) when (mine.Token.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception e) when (FileProblems.Is(e) || e is ObjectDisposedException)
        {
            Problem = folder is not null && !Directory.Exists(folder) ? Gone : e.Message;
            return null;
        }
        finally
        {
            job = null;
            progress.IsVisible = false;
            closer.Content = closerText;
            actions.IsEnabled = closer.IsEnabled = page.IsEnabled = true;
            ShowMessage(Problem);
            if (closing.Wanted)
                Finish(closing.Result);
            else
                Dispatcher.UIThread.Post(() =>
                {
                    // the control was disabled meanwhile and has lost the focus
                    if (FocusManager?.GetFocusedElement() is null && focused?.Focus() != true)
                        FocusAButton();
                });
        }
    }

    /// <summary>
    /// Called by the work itself: from here on it can't be stopped. Throws an <see cref="OperationCanceledException"/> if it was
    /// stopped before.
    /// </summary>
    private protected void KeepOn() => job?.KeepOn();

    private string Gone => $"The client's folder is no longer there: {folder}";

    private protected void FocusAButton() =>
        (actions.Children.FirstOrDefault(b => b.IsVisible && b.IsEffectivelyEnabled) ?? closer).Focus();

    /// <summary>Closes the dialog with a result, as soon as nothing runs any more. What can be stopped is stopped.</summary>
    private protected void Finish(object? result)
    {
        closing = (true, result);
        if (job is { } running)
        {
            running.Stop();
            ShowMessage("Closing…", wrong: false);
            return;
        }
        closed = true;
        Close(result);
    }

    private void Cancel()
    {
        if (closed)
            return;
        if (job is not { Writes: true } running)
            Finish(Unchosen);
        else if (running.Stop())
        {
            closer.IsEnabled = false;
            ShowMessage("Stopping…", wrong: false);
        }
    }

    /// <summary>Lists, ticks and choices would keep Enter to themselves; in a dialog it presses the default button.</summary>
    private void TakeEnter(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || (e.Source as Visual)?.GetSelfAndVisualAncestors()
            .FirstOrDefault(v => v is ToggleButton or ListBox) is null
            || ((Visual)e.Source).FindAncestorOfType<FindingsView>() is not null)
            return;
        e.Handled = true;
        actions.Children.OfType<Button>()
            .FirstOrDefault(b => b.IsDefault && b.IsEffectivelyEnabled)?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e is { Handled: false, Key: Key.Escape })
        {
            e.Handled = true;
            Cancel();
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (closed || e.Cancel || e.CloseReason == WindowCloseReason.OSShutdown && job is not { Writes: true })
            return;
        if (Busy || Unchosen is not null && e.CloseReason is WindowCloseReason.WindowClosing or WindowCloseReason.Undefined)
        {
            e.Cancel = true;
            Dispatcher.UIThread.Post(Cancel);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true; // not in OnClosing: the owner may still keep it open
        base.OnClosed(e);
    }

    private protected static TextBlock Heading(string text, bool first = false)
    {
        var head = new TextBlock { Text = text, Classes = { "head" } };
        if (first)
            head.Margin = new(0, 0, 0, 4);
        return head;
    }

    internal static TextBlock Text(string text, bool dim = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        if (dim)
            block.Classes.Add("dim");
        return block;
    }

    /// <summary>A name in front of what belongs to it.</summary>
    private protected static Grid Row(string name, Control control)
    {
        var label = new TextBlock { Text = name, Margin = new(0, 5, 0, 0) };
        Grid.SetColumn(control, 1);
        AutomationProperties.SetName(control, name);
        return new() { ColumnDefinitions = new("90,*"), Margin = new(0, 0, 0, 10), Children = { label, control } };
    }

    /// <summary>A path or the like, with something about it below.</summary>
    internal static StackPanel TwoLines(string text, string about) =>
        new() { Margin = new(0, 2), Children = { Text(text), Text(about, dim: true) } };

    private protected static TextBlock Note(string text)
    {
        var note = Text(text);
        note.Margin = new(0, 2, 0, 4);
        return note;
    }

    /// <summary>A tick with a text that can take several lines.</summary>
    private protected static CheckBox Tick(string text) =>
        new() { Content = Text(text), VerticalContentAlignment = VerticalAlignment.Center };

    /// <summary>Turns a field red with the reason below it, or makes it plain again for null.</summary>
    internal static void Mark(TextBox box, string? problem)
    {
        if (problem is null)
            DataValidationErrors.ClearErrors(box);
        else
            DataValidationErrors.SetErrors(box, [problem]);
    }

    private protected static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} bytes",
        < 1 << 20 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.#} KB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1048576.0:0.#} MB"),
    };

    /// <summary>"14:32" for today, otherwise with the day.</summary>
    private protected static string When(DateTime local) =>
        local.ToString(local.Date == DateTime.Today ? "HH:mm"
            : local.Year == DateTime.Today.Year ? "d MMMM, HH:mm" : "d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture);
}
