using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.App;

/// <summary>What the checks found. What the original map had already is at the end, folded.</summary>
internal sealed class FindingsView : DockPanel
{
    private sealed record Old(int Count);

    private readonly TextBlock summary = Dialog.Text("Checking the map…", dim: true);
    private readonly ListBox list = new() { Background = null, Margin = new(0, 6, 0, 0), IsVisible = false };
    private IReadOnlyList<Finding> findings = [];
    private bool open;

    /// <summary>A finding was clicked, or Enter pressed on it.</summary>
    public event Action<Finding>? Picked;

    public FindingsView(Task<IReadOnlyList<Finding>> task, double listHeight = double.PositiveInfinity)
    {
        SetDock(summary, Dock.Top);
        Children.Add(summary);
        Children.Add(list);
        list.MaxHeight = listHeight;
        list.ItemTemplate = new FuncDataTemplate<object>((item, _) => item switch { Finding f => Row(f), Old o => Heading(o), _ => null });
        list.Tapped += (_, e) =>
        {
            if ((e.Source as StyledElement)?.DataContext is Finding or Old)
                Pick(list.SelectedItem);
        };
        list.AddHandler(KeyDownEvent, (_, e) => // before the list keeps Enter for itself
        {
            if (e.Key == Key.Enter && list.SelectedItem is { } item)
            {
                e.Handled = true;
                Pick(item);
            }
        }, RoutingStrategies.Tunnel);
        Fill(task);
    }

    /// <summary>Also shows what the original map had already.</summary>
    public void Unfold()
    {
        open = true;
        Show();
    }

    private async void Fill(Task<IReadOnlyList<Finding>> task)
    {
        try
        {
            findings = await task;
        }
        catch (OperationCanceledException)
        {
            summary.Text = "The check was stopped.";
            return;
        }
        catch (Exception e) when (FileProblems.Is(e) || e is ObjectDisposedException)
        {
            summary.Text = $"The check did not work. {e.Message}";
            return;
        }
        var news = findings.Where(f => !f.WasThere).ToList();
        string[] counts = [Count(news, Severity.Problem, "problem"), Count(news, Severity.Hint, "hint")];
        summary.Text = findings.Count == 0 ? "No problems" : news.Count == 0 ? "No new problems"
            : string.Join(" and ", counts.Where(t => t.Length > 0));
        open |= news.Count == 0;
        Show();
    }

    private static string Count(List<Finding> all, Severity severity, string word) =>
        all.Count(f => f.Severity == severity) switch { 0 => "", 1 => $"1 {word}", var n => $"{n} {word}s" };

    private void Show()
    {
        var old = findings.Where(f => f.WasThere).ToList();
        list.ItemsSource = (object[])[.. findings.Where(f => !f.WasThere), .. old.Count > 0 ? [new Old(old.Count)] : (object[])[],
            .. open ? old : []];
        list.IsVisible = findings.Count > 0;
    }

    private void Pick(object? item)
    {
        if (item is Finding finding)
            Picked?.Invoke(finding);
        else if (item is Old)
        {
            open = !open;
            Show();
            list.SelectedIndex = findings.Count(f => !f.WasThere); // still on the same line
            list.UpdateLayout();
            list.ContainerFromIndex(list.SelectedIndex)?.Focus();
        }
    }

    private TextBlock Heading(Old old) => Dialog.Text($"{(open ? "▾" : "▸")}  Already in the original map ({old.Count})");

    private static Grid Row(Finding finding)
    {
        var kind = new TextBlock { Text = finding.Severity == Severity.Problem ? "Problem" : "Hint", FontSize = 12,
            Margin = new(0, 1, 0, 0), Classes = { finding.Severity == Severity.Problem ? "problem" : "dim" } };
        var text = new StackPanel { Children = { Dialog.Text(finding.Text) } };
        if (finding.Cell is var (x, y))
            text.Children.Add(Dialog.Text($"Cell {x}, {y}", dim: true));
        Grid.SetColumn(text, 1);
        return new() { ColumnDefinitions = new("64,*"), Children = { kind, text } };
    }
}
