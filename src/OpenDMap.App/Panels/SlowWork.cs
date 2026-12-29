using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.App;

/// <summary>
/// Runs edits of the map that take a while in the background, one at a time, and shows how far they are. Nothing else may change
/// the map meanwhile.
/// </summary>
public sealed class SlowWork : Border
{
    private readonly TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressBar bar = new() { Maximum = 1, Width = 180, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button cancel = new() { Name = "CancelWork", Content = "Cancel", Classes = { "tool" } };
    private CancellationTokenSource? stop;

    public SlowWork()
    {
        Padding = new(14, 8);
        CornerRadius = new(6);
        BorderThickness = new(1);
        IsVisible = false;
        Background = Colours.Panel;
        BorderBrush = Colours.Accent;
        ToolTip.SetTip(cancel, "Cancel  Escape");
        cancel.Click += (_, _) => Stop();
        Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { name, bar, cancel } };
    }

    /// <summary>Work that is done sooner than this isn't shown.</summary>
    internal TimeSpan ShowAfter { get; set; } = TimeSpan.FromSeconds(1);
    public bool Runs => stop is not null;
    /// <summary>Wait for this before closing the files it reads.</summary>
    public Task Work { get; private set; } = Task.CompletedTask;

    /// <summary>Work has begun or ended.</summary>
    public event Action? Changed;
    /// <summary>In words for the user.</summary>
    public event Action<string>? Failed;

    public void Stop() => stop?.Cancel();

    /// <summary>
    /// Changes the map in one step, unless it was stopped or fails. <paramref name="edit"/> runs in the background; an
    /// <see cref="InvalidOperationException"/> of it has a text for the user. Gives true if the map was changed.
    /// </summary>
    public async Task<bool> Change(OpenMap map, string step, Func<MapState, IProgress<double>, CancellationToken, MapState> edit)
    {
        if (Runs)
            return false;
        var mine = stop = new();
        var before = map.State;
        Changed?.Invoke();
        name.Text = step;
        bar.Value = 0;
        bar.IsIndeterminate = true;
        var progress = new LatestProgress(part =>
        {
            bar.Value = part;
            bar.IsIndeterminate = false;
        });
        var work = Task.Run(() => edit(before, progress, mine.Token), mine.Token);
        Work = work;
        MapState? after = null;
        try
        {
            if (await Task.WhenAny(work, Task.Delay(ShowAfter)) != work)
                IsVisible = true;
            after = await work;
        }
        catch (OperationCanceledException)
        {
        }
        catch (AggregateException e)
        {
            Fail(e.FirstCause());
        }
        catch (Exception e) when (FileProblems.Is(e) || e is InvalidOperationException)
        {
            Fail(e);
        }
        finally
        {
            stop = null;
            IsVisible = false;
            Changed?.Invoke();
        }
        // it may have been stopped at the last moment, or the map changed or closed
        return after is not null && !mine.IsCancellationRequested && ReferenceEquals(map.State, before)
            && map.Editor.Apply(step, _ => after);
    }

    private void Fail(Exception e)
    {
        if (e is not OperationCanceledException)
            Failed?.Invoke(e.Message);
    }
}
