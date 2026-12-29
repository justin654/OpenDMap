using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OpenDMap.Editing;

namespace OpenDMap.App;

/// <summary>A list of what the client and the map have to offer, searched by name.</summary>
public abstract class SearchPanel : UserControl
{
    private protected const string OwnGroup = "Own";

    private protected readonly TextBox Search = new() { PlaceholderText = "Find by name", Width = 130 };
    private protected readonly ComboBox Groups = new() { Width = 190 };
    private protected readonly CheckBox OnMap = new() { Content = "On this map" };
    private readonly TextBlock note = new() { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 0) };
    private readonly ImportButton import = new();

    private protected SearchPanel(string[] groups)
    {
        Groups.ItemsSource = groups;
        Groups.SelectedIndex = 0;
        Search.TextChanged += (_, _) => Fill();
        Groups.SelectionChanged += (_, _) => Fill();
        OnMap.IsCheckedChanged += (_, _) => Fill();
        import.Click += (_, _) => ImportWanted?.Invoke();
    }

    public event Action? ImportWanted;
    /// <summary>Delete was chosen for one of the user's own things.</summary>
    public event Action<OwnThing>? DeleteWanted;

    /// <summary>Why there is nothing to search in.</summary>
    public string? Problem
    {
        get;
        set
        {
            field = value;
            Fill();
        }
    }

    /// <summary>What was used last, newest first. The panel changes this list.</summary>
    public List<string> Recent
    {
        get;
        set
        {
            field = value;
            Fill();
        }
    } = [];

    /// <summary>The cursor goes to the search box.</summary>
    public void Find()
    {
        Search.Focus();
        Search.SelectAll();
    }

    /// <summary>Something was imported: nothing that was looked for before may hide it.</summary>
    public void ShowNew()
    {
        Search.Text = "";
        Groups.SelectedIndex = 0;
        OnMap.IsChecked = false;
        ScrollToTop();
    }

    private protected abstract void ScrollToTop();

    /// <param name="again">Also if the list has the same things, since they look different now.</param>
    private protected abstract void Fill(bool again);

    private protected void Fill() => Fill(false);

    private protected void LayOut(Control list)
    {
        var filters = new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { Search, Groups, OnMap, import } };
        var parts = new Grid { RowDefinitions = new("Auto,Auto,*"), Children = { filters, note, list } };
        for (int i = 0; i < parts.Children.Count; i++)
            Grid.SetRow(parts.Children[i], i);
        Content = parts;
    }

    private protected void ShowNote(string? text)
    {
        note.Text = text;
        note.IsVisible = text is not null;
    }

    private protected void AllowImport(bool allowed) => import.Allow(allowed);

    private protected bool IsSearching => !string.IsNullOrWhiteSpace(Search.Text);

    /// <summary>Those whose names have all the words that are searched for.</summary>
    private protected IEnumerable<T> Matching<T>(IEnumerable<T> items, Func<T, string> name)
    {
        string[] words = Library.Words(Search.Text ?? "");
        return items.Where(i => words.All(w => name(i).Contains(w, StringComparison.OrdinalIgnoreCase)));
    }

    private protected void ShowMenu(Control at, MapState map, OwnThing thing) =>
        ImportButton.ShowMenu(at, OwnPictures.WhyNotDelete(map, thing), () => DeleteWanted?.Invoke(thing));
}
