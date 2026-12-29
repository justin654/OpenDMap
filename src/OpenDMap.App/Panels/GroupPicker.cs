using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;

namespace OpenDMap.App;

/// <param name="Count">How many things are in it, or null if that isn't known.</param>
internal sealed record TileGroup(string Name, int? Count);

/// <summary>The groups of a panel with pictures: as a list beside them, and for a narrow panel as one that opens.</summary>
internal sealed class GroupPicker
{
    private readonly AvaloniaList<TileGroup> groups = [];
    private bool showing;

    public GroupPicker()
    {
        var look = new FuncDataTemplate<TileGroup>((group, _) => group is null ? null : RowFor(group));
        List.ItemTemplate = Choice.ItemTemplate = look;
        List.ItemsSource = Choice.ItemsSource = groups;
        List.SelectionChanged += (_, _) => Choose(List.SelectedItem);
        Choice.SelectionChanged += (_, _) => Choose(Choice.SelectedItem);
    }

    public ListBox List { get; } = new() { Classes = { "groups" } };
    public ComboBox Choice { get; } = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new(12, 8, 12, 0) };

    /// <summary>The name of the group that is chosen.</summary>
    public string Chosen
    {
        get;
        set
        {
            field = value;
            Mark();
        }
    } = "";

    /// <summary>The user chose another one.</summary>
    public event Action? Changed;

    /// <summary>These are the groups now. If the chosen one is gone it is the first.</summary>
    public void Show(IReadOnlyList<TileGroup> now)
    {
        showing = true;
        if (now.Select(g => g.Name).SequenceEqual(groups.Select(g => g.Name)))
        {
            // one by one, so that the list stays where it is
            for (int i = 0; i < now.Count; i++)
                if (groups[i] != now[i])
                    groups[i] = now[i];
        }
        else
        {
            groups.Clear();
            groups.AddRange(now);
        }
        if (now.All(g => g.Name != Chosen))
            Chosen = now[0].Name;
        Mark();
    }

    private void Mark()
    {
        showing = true;
        List.SelectedItem = Choice.SelectedItem = groups.FirstOrDefault(g => g.Name == Chosen);
        showing = false;
    }

    private void Choose(object? group)
    {
        if (showing || group is not TileGroup { Name: var name } || name == Chosen)
            return;
        Chosen = name;
        Changed?.Invoke();
    }

    private static DockPanel RowFor(TileGroup group)
    {
        var count = new TextBlock { Text = group.Count?.ToString("N0"), Classes = { "dim", "figures" }, FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = group.Name, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(count, Dock.Right);
        return new() { HorizontalSpacing = 8, Children = { count, name } };
    }
}
