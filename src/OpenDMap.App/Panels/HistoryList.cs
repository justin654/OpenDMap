using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenDMap.Editing;

namespace OpenDMap.App;

/// <summary>The undo list, the newest step at the bottom. The one that is lit was done last; choosing another one goes there.</summary>
public sealed class HistoryList : UserControl
{
    private sealed record Step(string Name, bool Undone);

    private readonly ListBox list = new() { Name = "Steps", Classes = { "steps" } };
    private string[] names = [];
    private int done;
    private bool filling, asked;

    public HistoryList()
    {
        list.ItemTemplate = new FuncDataTemplate<Step>((step, _) => step is null ? null : RowOf(step));
        list.SelectionChanged += (_, _) =>
        {
            if (filling || list.SelectedIndex < 0)
                return;
            StepWanted?.Invoke(list.SelectedIndex);
            FillSoon(); // also if it was refused
        };
        list.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => list.ScrollIntoView(list.SelectedIndex));
        Content = list;
    }

    /// <summary>So many steps shall be done.</summary>
    public event Action<int>? StepWanted;

    public MapEditor? Editor
    {
        get;
        set
        {
            field?.Changed -= FillSoon;
            field = value;
            field?.Changed += FillSoon;
            FillSoon();
        }
    }

    public void TakeKeys()
    {
        Fill();
        FocusPresent();
    }

    /// <summary>Not now: the list may still be handling the click.</summary>
    private void FillSoon()
    {
        if (asked)
            return;
        asked = true;
        Dispatcher.UIThread.Post(Fill);
    }

    private void Fill()
    {
        asked = false;
        if (Editor?.Busy == true)
            return;
        string[] now = Editor is null ? [] : ["Start", .. Editor.StepNames];
        int present = Editor?.Done ?? -1;
        bool same = present == done && now.SequenceEqual(names);
        if (same && list.SelectedIndex == present)
            return;
        bool hasKeys = list.IsKeyboardFocusWithin;
        filling = true;
        if (!same)
            list.ItemsSource = now.Select((name, i) => new Step(name, i > present)).ToList();
        list.SelectedIndex = present;
        filling = false;
        (names, done) = (now, present);
        list.ScrollIntoView(present);
        if (hasKeys)
            FocusPresent();
    }

    /// <summary>Only a row can take the keys, not the list itself.</summary>
    private void FocusPresent()
    {
        list.UpdateLayout();
        list.ContainerFromIndex(list.SelectedIndex)?.Focus();
    }

    private static Grid RowOf(Step step)
    {
        var name = new TextBlock { Text = step.Name, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(name, 1);
        return new()
        {
            ColumnDefinitions = new("16,*"), ColumnSpacing = 10, Opacity = step.Undone ? 0.5 : 1,
            Children = { new Icon { Data = IconOf(step.Name) }, name },
        };
    }

    private static Geometry? IconOf(string step) => step.Split(' ')[0] switch
    {
        "Start" => Icons.Program,
        "Brush" or "Paint" or "Original" or "Empty" => Icons.Paint,
        "Area" => Icons.Area,
        "Fill" => Icons.Fill,
        "Stamp" => Icons.Stamp,
        "Place" => Icons.Place,
        "Move" => Icons.Move,
        "Copy" => Icons.Copy,
        "Paste" => Icons.Paste,
        "Duplicate" => Icons.Duplicate,
        "Delete" => Icons.Delete,
        "Add" => Icons.Plus,
        _ => null,
    };
}
