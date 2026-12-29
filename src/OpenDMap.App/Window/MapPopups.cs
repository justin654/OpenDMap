using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using OpenDMap.Editing;

namespace OpenDMap.App;

/// <summary>The menu of the right button and the undo list. Neither may outlive its map.</summary>
internal sealed class MapPopups
{
    private readonly MainWindow window;
    private readonly WindowActs acts;
    private FlyoutBase? shown;

    public MapPopups(MainWindow window, WindowActs acts)
    {
        this.window = window;
        this.acts = acts;
        window.View.MenuWanted += ShowMenu;
        foreach (var button in (Button[])[window.UndoButton, window.RedoButton])
            button.ContextRequested += (_, e) =>
            {
                ShowHistory();
                e.Handled = true;
            };
    }

    public void Hide()
    {
        shown?.Hide();
        shown = null;
    }

    public void ShowHistory()
    {
        if (window.Open is not { } map)
            return;
        window.Finish();
        shown = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight, Content = new HistoryList(map.Editor, done =>
        {
            if (window.Open == map && !window.Slow.Runs)
                window.Edits.GoTo(map, done);
        }) };
        shown.ShowAt(window.UndoButton);
    }

    private void ShowMenu((double X, double Y) at)
    {
        if (window.Open is not { } map)
            return;
        if (window.Slow.Runs)
        {
            window.Hint(ActList.StillBusy);
            return;
        }
        var menu = new MenuFlyout();
        shown = menu;
        if (IsOnThing(map, at))
        {
            foreach (var act in acts.ForThings)
                Add(act.Name, act.Do, act.Keys[0]);
            if (map.Tools.Selected().Take(2).ToArray() is [var one] && LibraryItem.Of(one.Thing) is { } item)
                Add("More of this", () =>
                {
                    window.ToolChoice.Place(one.Thing);
                    window.Workspaces.Reveal(PanelKind.Library, open: true);
                    window.Things.Show(item);
                });
        }
        else
        {
            Add("Paste here", () => window.Edits.Paste(at)).IsEnabled = window.Edits.HasClip;
            Add("Paint with this", () => window.Painting.PaintWith(at)).IsEnabled = map.Ground is not null;
            Add("Place an exit here", () => window.Edits.PlaceExit(at));
            Add(acts.SelectAll.Name, acts.SelectAll.Do, acts.SelectAll.Keys[0]);
        }
        menu.ShowAt(window.View, true);

        MenuItem Add(string text, Action action, KeyGesture? key = null)
        {
            var entry = new MenuItem { Header = text, InputGesture = key };
            entry.Click += (_, _) =>
            {
                if (window.Open == map) // it may be another one by now
                    action();
            };
            menu.Items.Add(entry);
            return entry;
        }
    }

    /// <summary>With Move view a click selects nothing, so the menu does for what is under the mouse.</summary>
    private static bool IsOnThing(OpenMap map, (double X, double Y) at)
    {
        if (map.Tools.Kind != ToolKind.View)
            return !map.Editor.Selection.IsEmpty;
        var under = map.Hits.At(at.X, at.Y);
        if (under.Count > 0 && !map.Editor.Selection.Contains(under[0]))
            map.Editor.Selection = [under[0]];
        return under.Count > 0;
    }
}
