using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenDMap.Editing;

namespace OpenDMap.App;

/// <summary>What the client and the map have to offer, as pictures to search in and to choose from.</summary>
internal abstract class BrowserPanel<T> : UserControl where T : class
{
    protected const string All = "All", InMap = "In this map", OwnGroup = "Own", PresetsGroup = "Presets", RecentGroup = "Recent";
    /// <summary>In a panel narrower than this there is no room for the groups beside the pictures.</summary>
    private const double Narrow = 420, GroupsWidth = 172;

    private readonly GroupPicker groups = new();
    private readonly ContentControl headerSlot = new() { IsVisible = false };
    private readonly TileGrid grid;
    private readonly TextBlock note = new() { Classes = { "dim" }, TextWrapping = TextWrapping.Wrap, Margin = new(12, 8, 12, 0) };
    private (T Thing, string Part)[] shown = [];
    /// <summary>What was used last is in another order now, but the pictures mustn't jump while one looks further down.</summary>
    private bool late;
    private bool counting;

    /// <param name="full">The pictures cover their whole place.</param>
    protected BrowserPanel(bool full)
    {
        grid = new(full, number => LookOf(shown[number].Thing), number => IsChosen(shown[number].Thing));
        grid.Chosen += number => Choose(shown[number].Thing);
        grid.ShiftChosen += number => ShiftChoose(shown[number].Thing);
        grid.Dragged += (number, e) => Dragged?.Invoke(shown[number].Thing, e);
        grid.MenuWanted += ShowMenu;
        grid.ScrollChanged += (_, e) =>
        {
            if (e.OffsetDelta.Y < 0)
                ShowUsed();
        };
        groups.Changed += () => Renew();
        Tools.Search.TextChanged += (_, _) => Renew();
        Tools.Search.KeyDown += OnSearchKey;
        Tools.Size.ValueChanged += (_, e) =>
        {
            grid.Side = e.NewValue;
            SizeChosen?.Invoke(e.NewValue);
        };
        Tools.Import.Click += (_, _) => ImportWanted?.Invoke();
        var line = new Border { Width = 1, Background = Colours.Line };
        LayOut(line);
        SizeChanged += (_, e) =>
        {
            Tools.Room = e.NewSize.Width;
            groups.Choice.IsVisible = e.NewSize.Width < Narrow;
            groups.List.IsVisible = line.IsVisible = !groups.Choice.IsVisible;
        };
    }

    /// <summary>For the header of the panel.</summary>
    public BrowserTools Tools { get; } = new();

    public event Action? ImportWanted;
    /// <summary>Delete was chosen for one of the user's own things.</summary>
    public event Action<OwnThing>? DeleteWanted;
    /// <summary>The mouse begins to drag it out of the panel.</summary>
    public event Action<T, PointerEventArgs>? Dragged;
    public event Action<double>? SizeChosen;

    /// <summary>About how wide a picture is.</summary>
    public double TileSize { get => Tools.Size.Value; set => Tools.Size.Value = value; }

    /// <summary>Why there is nothing to choose from.</summary>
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

    protected string Group => groups.Chosen;
    protected string SearchText => Tools.Search.Text ?? "";
    protected bool IsSearching => !string.IsNullOrWhiteSpace(SearchText);

    protected abstract IReadOnlyList<TileGroup> GroupsNow();
    /// <summary>What the chosen group has of what is searched for, in parts with their names. What comes twice is shown once.</summary>
    protected abstract IEnumerable<(string Part, IEnumerable<T> Things)> Found();
    protected virtual bool IsRows(string part) => false;
    /// <summary>Whether two are the same thing.</summary>
    protected abstract IEqualityComparer<T> Same { get; }
    /// <summary>What to say above the pictures, if anything.</summary>
    /// <param name="found">How many there are.</param>
    protected abstract string? NoteFor(int found);
    protected abstract TileLook LookOf(T thing);
    /// <summary>It is what the tool has in the hand.</summary>
    protected abstract bool IsChosen(T thing);
    protected abstract void Choose(T thing);
    protected abstract OwnThing? OwnOf(T thing);
    protected abstract string? WhyNotDelete(OwnThing thing);
    /// <summary>Optional toolbar shown above the items for specific groups (such as Presets).</summary>
    protected virtual Control? GroupHeader => null;
    /// <summary>The first that was found and isn't there always.</summary>
    protected virtual int FirstFound => 0;

    /// <summary>It has all the words that are searched for.</summary>
    protected bool HasWords(string name) => HasWords(name, SearchText);
    protected static bool HasWords(string name, string text) =>
        Library.Words(text).All(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>The cursor goes to the search box.</summary>
    public void Find()
    {
        Tools.Search.Focus();
        Tools.Search.SelectAll();
    }

    /// <summary>Something was imported: it comes into view, whatever was looked for before.</summary>
    public void ShowNew()
    {
        LookFor(All, "");
        ScrollToLast(t => OwnOf(t) is not null);
    }

    protected void LookFor(string group, string text)
    {
        groups.Chosen = group;
        Tools.Search.Text = text;
        Renew();
    }

    /// <param name="again">Also if they are the same as before, since they look different now.</param>
    /// <param name="keep">What is there stays in its place, and what is new comes after it.</param>
    protected void Fill(bool again = false, bool keep = false)
    {
        late &= keep;
        groups.Show(GroupsNow());
        var found = Found().SelectMany(p => p.Things.Select(t => (Thing: t, p.Part))).DistinctBy(f => f.Thing, Same).ToArray();
        if (keep)
        {
            var left = shown.IntersectBy(found.Select(f => f.Thing), s => s.Thing, Same).ToList();
            found = [.. left.Concat(found.ExceptBy(left.Select(l => l.Thing), f => f.Thing, Same)).GroupBy(f => f.Part).SelectMany(p => p)];
        }
        bool same = found.SequenceEqual(shown);
        shown = found;
        var customHead = GroupHeader;
        headerSlot.Content = customHead;
        headerSlot.IsVisible = customHead is not null;
        note.Text = NoteFor(found.Length);
        note.IsVisible = note.Text is not null;
        if (!same || again)
            grid.Show([.. found.GroupBy(f => f.Part).Select(p => new TilePart(p.Key, p.Count(), IsRows(p.Key)))]);
    }

    /// <summary>Renews the numbers of the groups, once for many changes and when there is time.</summary>
    protected void CountSoon()
    {
        if (counting || !this.IsAttachedToVisualTree())
            return;
        counting = true;
        Dispatcher.UIThread.Post(() =>
        {
            counting = false;
            groups.Show(GroupsNow());
        }, DispatcherPriority.Background);
    }

    protected void Mark() => grid.Mark();

    /// <summary>This was used last. <see cref="ShowUsed"/> brings it to the front.</summary>
    protected void Remember(string key)
    {
        late |= Recent.FirstOrDefault() != key;
        Settings.PutFirst(Recent, key, 12);
        if (Group == RecentGroup)
            Fill(keep: true);
    }

    /// <summary>Unless one looks further down.</summary>
    protected void ShowUsed()
    {
        if (late && grid.Offset.Y == 0)
            Fill();
    }

    protected void ScrollToLast(Predicate<T> which)
    {
        if (Array.FindLastIndex(shown, s => which(s.Thing)) is >= 0 and var number)
            grid.ScrollTo(number);
    }

    /// <summary>What is on the map may have changed while the panel could not be seen.</summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Fill();
    }

    /// <summary>The user looks for something else.</summary>
    protected virtual void Renew()
    {
        Fill();
        grid.Offset = default;
    }

    private void LayOut(Border line)
    {
        var parts = new Grid
        {
            ColumnDefinitions = new("Auto,Auto,*"), RowDefinitions = new("Auto,Auto,Auto,*"),
            Children = { groups.List, line, groups.Choice, headerSlot, note, grid },
        };
        groups.List.Width = GroupsWidth;
        Grid.SetRowSpan(groups.List, 4);
        Grid.SetRowSpan(line, 4);
        Grid.SetColumn(line, 1);
        foreach (var (row, part) in ((Control[])[groups.Choice, headerSlot, note, grid]).Index())
        {
            Grid.SetColumn(part, 2);
            Grid.SetRow(part, row);
        }
        Content = parts;
    }

    private void OnSearchKey(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Down))
            return;
        bool found = IsSearching && shown.Length > FirstFound;
        grid.Focus();
        grid.GoTo(found ? FirstFound : 0);
        if (found && e.Key == Key.Enter)
            grid.Choose();
        e.Handled = true;
    }

    private bool ShowMenu(Control at, int number)
    {
        if (ShowCustomMenu(at, shown[number].Thing))
            return true;
        if (OwnOf(shown[number].Thing) is not { } own)
            return false;
        ImportButton.ShowMenu(at, WhyNotDelete(own), () => DeleteWanted?.Invoke(own));
        return true;
    }

    protected virtual bool ShowCustomMenu(Control at, T thing) => false;
    protected virtual bool ShiftChoose(T thing) => false;
    protected void RequestDelete(OwnThing own) => DeleteWanted?.Invoke(own);
}
