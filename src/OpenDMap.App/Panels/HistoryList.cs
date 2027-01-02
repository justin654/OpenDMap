using Avalonia;
using Avalonia.Collections;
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
    private readonly AvaloniaList<Step> steps = [];
    private bool filling, asked;

    public HistoryList()
    {
        list.ItemTemplate = new FuncDataTemplate<Step>((step, _) => step is null ? null : RowOf(step));
        list.ItemsSource = steps;
        list.SelectionChanged += (_, _) =>
        {
            if (filling || list.SelectedIndex < 0)
                return;
            StepWanted?.Invoke(list.SelectedIndex);
            FillSoon(); // also if it was refused
        };
        list.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(ShowPresent);
        list.SizeChanged += (_, _) => Dispatcher.UIThread.Post(ShowPresent);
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
        int present = Editor?.Done ?? -1;
        Step[] now = Editor is null ? [] : [.. Editor.StepNames.Prepend("Start").Select((name, i) => new Step(name, i > present))];
        if (list.SelectedIndex == present && now.SequenceEqual(steps))
            return;
        bool hasKeys = list.IsKeyboardFocusWithin;
        filling = true;
        // only the rows that differ are made anew
        if (steps.Count > now.Length)
            steps.RemoveRange(now.Length, steps.Count - now.Length);
        for (int i = 0; i < steps.Count; i++)
            if (steps[i] != now[i])
                steps[i] = now[i];
        steps.AddRange(now.Skip(steps.Count));
        list.SelectedIndex = present;
        filling = false;
        ShowPresent();
        if (hasKeys)
            FocusPresent();
    }

    /// <summary>With some of what can be done again below it.</summary>
    private void ShowPresent()
    {
        if (list.SelectedIndex < 0)
            return;
        list.ScrollIntoView(Math.Min(list.SelectedIndex + 2, steps.Count - 1));
        list.ScrollIntoView(list.SelectedIndex);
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

    private static readonly Dictionary<string, Geometry> StepIcons = new(StringComparer.Ordinal)
    {
        ["Start"] = Icons.Program,
        ["Paint"] = Icons.Paint, ["Original"] = Icons.Paint, ["Hole"] = Icons.Paint, ["Erase"] = Icons.Erase,
        ["Stochastic"] = Icons.Paint, ["Standard"] = Icons.Paint, ["Spline"] = Icons.Spline,
        ["Water"] = Icons.Water, ["Take"] = Icons.Water,
        ["Block"] = Icons.Blocked, ["Free"] = Icons.Blocked,
        ["Flag"] = Icons.CellFlags, ["Unflag"] = Icons.CellFlags,
        ["Height"] = Icons.Heights, ["Raise"] = Icons.Heights, ["Lower"] = Icons.Heights,
        ["Ground"] = Icons.GroundTypes,
        ["Area"] = Icons.Area, ["Fill"] = Icons.Fill, ["Stamp"] = Icons.Stamp,
        ["Place"] = Icons.Place, ["Build"] = Icons.Place, ["Scatter"] = Icons.Place, ["Make"] = Icons.Place,
        ["Move"] = Icons.Move, ["Nudge"] = Icons.Move,
        ["Flip"] = Icons.FlipHorizontal, ["Rotate"] = Icons.Rotate, ["Transform"] = Icons.Rotate,
        ["Copy"] = Icons.Copy, ["Paste"] = Icons.Paste, ["Duplicate"] = Icons.Duplicate, ["Delete"] = Icons.Delete,
        ["Add"] = Icons.Plus, ["Import"] = Icons.Plus,
        ["Change"] = Icons.Change, ["Background"] = Icons.Change,
        ["Tint"] = Icons.Effects, ["Layer"] = Icons.Effects, ["Ambient"] = Icons.Effects,
        ["Update"] = Icons.PortalGraph,
    };

    private static Geometry? IconOf(string step) =>
        step == "Ground tint" ? Icons.Effects : StepIcons.GetValueOrDefault(step.Split(' ')[0]);
}
