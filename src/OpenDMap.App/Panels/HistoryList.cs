using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Threading;
using OpenDMap.Editing;

namespace OpenDMap.App;

/// <summary>The undo list, the newest step on top. The selected step is the last one done; selecting another one goes there.</summary>
public sealed class HistoryList : UserControl
{
    /// <param name="Done">So many steps are done when this one is the last.</param>
    private sealed record Step(string Name, int Done, bool Undone);

    private readonly MapEditor editor;
    private readonly ListBox list = new() { Name = "Steps", Width = 240, MaxHeight = 360 };
    private bool filling;

    /// <param name="goTo">Undoes or redoes until so many steps are done.</param>
    public HistoryList(MapEditor editor, Action<int> goTo)
    {
        this.editor = editor;
        list.ItemTemplate = new FuncDataTemplate<Step>((step, _) =>
            new TextBlock { Text = step?.Name, Opacity = step?.Undone == true ? 0.5 : 1 });
        list.SelectionChanged += (_, _) =>
        {
            if (filling || list.SelectedItem is not Step step)
                return;
            goTo(step.Done);
            Dispatcher.UIThread.Post(Fill); // not now: the list is still handling the click
        };
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(Fill);
        Content = list;
        Fill();
    }

    private void Fill()
    {
        int done = editor.Done;
        filling = true;
        list.ItemsSource = editor.StepNames.Prepend("Start").Select((name, i) => new Step(name, i, i > done)).Reverse().ToList();
        list.SelectedIndex = list.ItemCount - 1 - done;
        filling = false;
        if (list.SelectedItem is not { } step || !IsLoaded)
            return;
        list.ScrollIntoView(step);
        list.UpdateLayout();
        list.ContainerFromItem(step)?.Focus(); // the arrow keys go on from here
    }
}
