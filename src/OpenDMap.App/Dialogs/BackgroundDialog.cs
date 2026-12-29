using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>Lets the user choose a background; the result is the path of its .pul, or null.</summary>
public sealed class BackgroundDialog : Dialog
{
    private sealed record Found(string File, string Name, bool Moves, OwnThing? Own);

    private readonly GameClient client;
    private readonly Thumbnails pictures;
    private readonly int pieceSize;
    private readonly TextBox search = new() { Name = "SearchBox", PlaceholderText = "Find by name" };
    private readonly CheckBox all = new() { Name = "ShowAll", Content = "Show all", Margin = new(12, 0, 0, 0) };
    private readonly ListBox list = new() { Name = "BackgroundList", Margin = new(0, 8, 0, 0) };
    private readonly TextBlock note = new() { Classes = { "dim" }, Margin = new(0, 14, 0, 0),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
    private readonly Button take;
    /// <summary>What was read about each file, by its key: null if it is no .pul or broken, else whether it moves.</summary>
    private readonly Dictionary<string, bool?> known = [];
    private bool importing;

    public BackgroundDialog(string title, MapState map, GameClient client, Library? library, Thumbnails pictures, int pieceSize)
        : base(title, "Cancel", client.Root)
    {
        this.client = client;
        this.pictures = pictures;
        this.pieceSize = pieceSize;
        Map = map;
        Library = library;
        Width = 656;
        Height = 580;
        MinWidth = 420;
        MinHeight = 360;
        list.Styles.Add(new Style(x => x.OfType<ListBoxItem>()) { Setters = { new Setter(PaddingProperty, new Thickness(7, 7, 7, 2)) } });
        list.ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel());
        list.ItemTemplate = new FuncDataTemplate<Found>((found, _) => found is null ? null : Tile(found));
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled); // so that it wraps
        list.SelectionChanged += (_, _) => take!.IsEnabled = list.SelectedItem is not null;
        list.DoubleTapped += (_, e) =>
        {
            if (FoundAt(e.Source) is { } found)
                Finish(found.File);
        };
        list.ContextRequested += (_, e) =>
        {
            if ((FoundAt(e.Source) ?? list.SelectedItem as Found) is not { Own: { } own } found
                || list.ContainerFromItem(found) is not { } at)
                return;
            e.Handled = true;
            ImportButton.ShowMenu(at, OwnPictures.WhyNotDelete(Map, own), () => DeleteWanted?.Invoke(own));
        };
        search.TextChanged += (_, _) => Fill();
        search.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Down || list.ItemCount == 0)
                return;
            e.Handled = true;
            list.SelectedIndex = Math.Max(0, list.SelectedIndex);
            list.ContainerFromIndex(list.SelectedIndex)?.Focus();
        };
        all.IsCheckedChanged += (_, _) => Fill();

        Grid.SetColumn(all, 1);
        var top = new Grid { ColumnDefinitions = new("*,Auto"), Children = { search, all } };
        DockPanel.SetDock(top, Dock.Top);
        Page = new DockPanel { Children = { top, new Panel { Children = { list, note } } } };
        take = Action(title, () => Finish((list.SelectedItem as Found)?.File), enter: true);
        take.IsEnabled = false;
        Action("Import…", () =>
        {
            importing = true;
            Finish(null);
        });
        Closed += (_, _) =>
        {
            if (importing)
                ImportWanted?.Invoke();
        };
        Opened += async (_, _) =>
        {
            search.Focus();
            await ReadBackgrounds();
        };
    }

    /// <summary>The state after an own one was deleted.</summary>
    public MapState Map
    {
        get;
        set
        {
            field = value;
            Fill();
        }
    }

    /// <summary>Null while the client's maps are looked through; it may come later.</summary>
    public Library? Library
    {
        get;
        set
        {
            field = value;
            if (IsVisible)
                _ = ReadBackgrounds();
        }
    }

    /// <summary>Where own ones lie, if not only in the client: the files of the open map.</summary>
    public GameFiles? Files { get; init; }

    /// <summary>Raised after the dialog has closed, without a result.</summary>
    public event Action? ImportWanted;
    public event Action<OwnThing>? DeleteWanted;

    private IEnumerable<OwnThing> Own => Map.Own.Where(t => t.Kind == OwnKind.Background);

    /// <summary>Those of the client for pieces of this size. Imported ones of other maps are left out: their names say nothing.</summary>
    private IEnumerable<(string File, bool Slow)> OfClient =>
        (Library?.Backgrounds ?? []).Where(b => b.PieceSize == pieceSize && !OwnFiles.IsOurs(b.File)).Select(b => (b.File, b.Slow));

    /// <summary>Reads all files, to leave out broken ones and to tell which ones move.</summary>
    private async Task ReadBackgrounds()
    {
        if (Busy)
            return; // the call that is reading looks again when it is done
        string[] New() =>
            [.. Own.Select(t => t.Files[0]).Concat(OfClient.Select(b => b.File)).Where(f => !known.ContainsKey(GameText.PathKey(f)))];
        for (var files = New(); files.Length > 0; files = New())
        {
            var read = await Run("Reading the backgrounds…", (_, stop) => files.Select(file =>
            {
                stop.ThrowIfCancellationRequested();
                return (File: file, Moves: Moves(file));
            }).ToArray());
            if (read is null)
                break;
            foreach (var (file, moves) in read)
                known[GameText.PathKey(file)] = moves;
        }
        Fill();
    }

    private bool? Moves(string file)
    {
        try
        {
            return (Files ?? client).ReadGround(file) is PieceGround ground ? ground.RollX != 0 || ground.RollY != 0 : null;
        }
        catch (GameFileException)
        {
            return null;
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            return false; // it is there, but another program has it open
        }
    }

    private void Fill()
    {
        if (take is null)
            return; // called by the constructor
        string[] words = Library.Words(search.Text ?? "");
        string? chosen = (list.SelectedItem as Found)?.File;
        var own = Own.Select(t => (File: t.Files[0], t.Name, Own: (OwnThing?)t, In: t.Name.ToLowerInvariant()));
        var others = OfClient.Where(b => b.Slow || all.IsChecked == true).OrderByDescending(b => b.Slow)
            .Select(b => (b.File, Name: GameText.NameOf(b.File), Own: (OwnThing?)null, In: GameText.PathKey(b.File)));
        // an own one is always there, or a broken one could never be deleted
        Found[] found = [.. own.Concat(others).Select(b => (Moves: known.GetValueOrDefault(GameText.PathKey(b.File)), Of: b))
            .Where(b => (b.Moves is not null || b.Of.Own is not null) && words.All(b.Of.In.Contains))
            .Select(b => new Found(b.Of.File, b.Of.Name, b.Moves == true, b.Of.Own))];
        note.Text = Library is null ? "Reading all maps…" : found.Length == 0 && !Busy ? "Nothing found" : null;
        if (list.ItemsSource is Found[] now && now.SequenceEqual(found))
            return;
        list.ItemsSource = found;
        // so that Enter takes what was found
        list.SelectedItem = found.FirstOrDefault(f => f.File == chosen) ?? (words.Length > 0 ? found.FirstOrDefault() : null);
    }

    private Control Tile(Found found)
    {
        var picture = new ThumbnailBox(104);
        picture.Show(stop => pictures.GetGround(found.File, pieceSize, stop));
        var tile = new StackPanel
        {
            Width = 104, Height = 148, Background = Brushes.Transparent,
            Children = { picture, new TextBlock { Text = found.Name, TextTrimming = TextTrimming.PrefixCharacterEllipsis,
                Margin = new(0, 3, 0, 0) }, new TextBlock { Text = found.Moves ? "drifts" : null, Classes = { "dim" } } },
        };
        ToolTip.SetTip(tile, found.Own is null ? found.File : found.Name);
        return tile;
    }

    private static Found? FoundAt(object? source) => (source as Visual)?.FindAncestorOfType<ListBoxItem>(true)?.DataContext as Found;
}
