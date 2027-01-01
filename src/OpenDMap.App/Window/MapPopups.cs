using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using OpenDMap.Editing;

namespace OpenDMap.App;

/// <summary>The menu of the right button. It may not outlive its map.</summary>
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
    }

    public void Hide()
    {
        shown?.Hide();
        shown = null;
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
            if (map.Tools.Selected().Take(2).ToArray() is [var singlePortal]
                && singlePortal.Thing is Formats.Exit or ServerSpawn { Kind: ServerSpawnKind.Passway })
            {
                Add("Follow / link portal…", () => window.Commands.Run(() => window.Extras.ActivatePortalThing(singlePortal.Id)));
                menu.Items.Add(new Separator());
            }
            foreach (var act in acts.ForThings)
                Add(act.Name, act.Do, act.Keys[0]);
            menu.Items.Add(new Separator());
            Add(acts.FlipHorizontal.Name, acts.FlipHorizontal.Do, acts.FlipHorizontal.Keys[0]);
            Add(acts.Rotate90.Name, acts.Rotate90.Do, acts.Rotate90.Keys[0]);
            Add("Transform…", acts.Transform.Do, acts.Transform.Keys[0]);
            menu.Items.Add(new Separator());
            if (map.Tools.Selected().Take(2).ToArray() is [var one] && LibraryItem.Of(one.Thing) is { } item)
            {
                Add("More of this", () =>
                {
                    window.ToolChoice.Place(one.Thing);
                    window.Workspaces.Reveal(PanelKind.Library, open: true);
                    window.Things.Show(item);
                });
                menu.Items.Add(new Separator());
            }
            Add("Make preset…", acts.MakePreset.Do, acts.MakePreset.Keys[0]);
            Add("Make scene…", acts.MakeScene.Do, acts.MakeScene.Keys[0]).IsEnabled = acts.MakeScene.WhyNot() is null;
        }
        else
        {
            Add("Paste here", () => window.Edits.Paste(at)).IsEnabled = window.Edits.HasClip;
            menu.Items.Add(new Separator());
            Add("Paint with this", () => window.Painting.PaintWith(at)).IsEnabled = map.Ground is not null;
            Add("Place an exit here", () => window.Edits.PlaceExit(at));
            menu.Items.Add(new Separator());
            Add(acts.SelectAll.Name, acts.SelectAll.Do, acts.SelectAll.Keys[0]);
            var (cellX, cellY) = map.State.Places.CellAt(at.X, at.Y);
            bool inside = map.State.Places.Contains(cellX, cellY);
            Add($"Copy cell {cellX}, {cellY}", () => window.Edits.CopyCell(at), acts.CopyCell.Keys[0]).IsEnabled = inside;
            menu.Items.Add(new Separator());
            Add("Test jump reach here", () => window.Extras.ToggleJumpReach(at), acts.JumpReach.Keys[0]).IsEnabled = inside;
            Add("Add server spawn here…", () => window.Commands.Run(() => window.Extras.OpenServerPlanner(at, ServerSpawnKind.Npc)),
                acts.ServerSpawns.Keys[0]).IsEnabled = inside;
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
