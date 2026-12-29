using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using OpenDMap.Client;
using OpenDMap.Editing;

namespace OpenDMap.App;

/// <summary>Asks for the name, number, size and ground of a new map: ShowDialog&lt;NewMap?&gt;.</summary>
public sealed class NewMapDialog : Dialog
{
    private readonly ClientFacts facts;
    private readonly NameAndNumber fields;
    private readonly TextBox width = new() { Name = "WidthBox", Text = "200", MaxLength = 10 },
        height = new() { Name = "HeightBox", Text = "200", MaxLength = 10 };
    private readonly RadioButton small = new() { Name = "SmallPieces", Content = "128 pixels" },
        large = new() { Name = "LargePieces", Content = "256 pixels" };
    private readonly RadioButton empty = new() { Name = "EmptyGround", Content = "Empty", IsChecked = true },
        other = new() { Name = "OtherGround", Content = "Ground and size of another map" };
    private readonly TextBox search = new() { Name = "SearchBox", PlaceholderText = "Find a map by name or number" };
    private readonly ListBox list = new() { Name = "GroundList", Height = 170, Margin = new(0, 6, 0, 0) };

    public NewMapDialog(GameClient client, ClientFacts facts) : base("New map", "Cancel", client.Root)
    {
        this.facts = facts;
        Fit(480);
        fields = new(client, "");
        (client.Maps.Count(m => m.PieceSize == 128) > client.Maps.Count(m => m.PieceSize == 256) ? small : large).IsChecked = true;
        width.TextChanged += (_, _) => Mark(width, SideProblem(width));
        height.TextChanged += (_, _) => Mark(height, SideProblem(height));

        var sides = new Grid { ColumnDefinitions = new("*,Auto,*"),
            Children = { width, height, new TextBlock { Text = "×", Margin = new(8, 5, 8, 0), [Grid.ColumnProperty] = 1 } } };
        Grid.SetColumn(height, 2);
        var pieces = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20, Children = { large, small } };
        var ownGround = new StackPanel { Children = { Row("Cells", sides), Row("Piece size", pieces) } };
        var maps = MapItem.All(client);
        list.ItemTemplate = new FuncDataTemplate<MapItem>((map, _) => map is null ? null : TwoLines(map.Name, map.NumberText));
        list.ItemsSource = maps;
        search.TextChanged += (_, _) =>
        {
            var chosen = list.SelectedItem;
            list.ItemsSource = maps.Where(m => m.Matches(NameAndNumber.Typed(search))).ToList();
            list.SelectedItem = chosen;
            Mark(search, null);
        };
        search.KeyDown += OnSearchKey;
        list.SelectionChanged += (_, _) => Mark(search, null);
        var otherGround = new StackPanel { IsVisible = false, Children = { search, list } };
        empty.IsCheckedChanged += (_, _) =>
        {
            ownGround.IsVisible = empty.IsChecked == true;
            otherGround.IsVisible = empty.IsChecked != true;
        };

        Page = new StackPanel
        {
            Children =
            {
                Row("Name", fields.Name), Row("Number", fields.Number), Row("Ground", new StackPanel { Children = { empty, other } }),
                new Border { Padding = new(90, 0, 0, 0), Child = otherGround }, ownGround,
            },
        };
        Action("Make the map", async () =>
        {
            if (await Run("Looking at the client…", (_, _) => "") is not null && ReadFields() is { } wanted)
                Finish(wanted);
        }, enter: true);
        Opened += (_, _) => fields.Name.Focus();
    }

    private void OnSearchKey(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Down) || list.ItemCount == 0)
            return;
        e.Handled = true;
        if (list.SelectedIndex < 0)
            list.SelectedIndex = 0;
        list.ScrollIntoView(list.SelectedIndex);
        (list.ContainerFromIndex(list.SelectedIndex) ?? list).Focus();
    }

    private static string? SideProblem(TextBox side) => int.TryParse(NameAndNumber.Typed(side), out int cells)
        && cells is >= MapProject.MinSize and <= MapProject.MaxSize ? null
        : $"Type {MapProject.MinSize} to {MapProject.MaxSize}.";

    private NewMap? ReadFields()
    {
        if (fields.Get() is not var (name, number))
            return null;
        int pieces = small.IsChecked == true ? 128 : 256;
        if (other.IsChecked == true)
        {
            if (list.SelectedItem is MapItem map)
                return new(name, number, 0, 0, pieces, map.File, facts.NewMapVersion);
            Mark(search, "Choose the map whose ground it should stand on.");
            search.Focus();
            return null;
        }
        foreach (var side in (TextBox[])[width, height])
        {
            Mark(side, SideProblem(side));
            if (SideProblem(side) is null)
                continue;
            side.Focus();
            return null;
        }
        return new(name, number, int.Parse(NameAndNumber.Typed(width)), int.Parse(NameAndNumber.Typed(height)), pieces, null,
            facts.NewMapVersion);
    }
}
