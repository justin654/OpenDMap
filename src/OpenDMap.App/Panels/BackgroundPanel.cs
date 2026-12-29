using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>The map's backgrounds. It changes nothing itself; layers and items are meant as in <see cref="LayerEdits"/>.</summary>
public sealed class BackgroundPanel : UserControl
{
    /// <summary>
    /// A line of the list: a background, or, with <paramref name="Item"/> 0, a line that is always there, such as the ground. A layer
    /// with several backgrounds has a frame around their lines, from <paramref name="First"/> to <paramref name="Last"/>.
    /// </summary>
    private sealed record Line(string Name, int Layer = -1, int Item = 0, string File = "", bool First = true, bool Last = true);

    private readonly Button add = Button("AddBackground", "Add…"), change = Button("ChangeBackground", "Change…"),
        up = Button("BackgroundUp", "Up"), down = Button("BackgroundDown", "Down"),
        delete = Button("DeleteBackground", "Delete");
    private readonly ListBox list = new() { Name = "BackgroundList", Background = Brushes.Transparent, Margin = new(0, 6) };
    private readonly NumberBox speedAcross = new("SpeedAcross"), speedDown = new("SpeedDown"), movesAcross = new("MovesAcross"),
        movesDown = new("MovesDown");
    private readonly ObservableCollection<Line> lines = [];
    /// <summary>The .pul files read so far.</summary>
    private readonly Dictionary<string, PieceGround> grounds = [];
    /// <summary>The Id of the background that is chosen, or 0.</summary>
    private int chosen;
    private bool filling;
    /// <summary>
    /// A change typed into the number boxes that isn't made yet. They wait for a pause: an arrow key that is held down gives ten numbers
    /// a second, and each would be a step in the undo list, for Moves even a file.
    /// </summary>
    private (NumberBox[] Boxes, Action Tell)? waiting;
    private readonly DispatcherTimer pause = new() { Interval = TimeSpan.FromMilliseconds(400) };

    public BackgroundPanel()
    {
        list.ItemTemplate = new FuncDataTemplate<Line>((_, _) => new Row(this), true);
        list.ItemsSource = lines;
        // the lines of one layer touch each other, so that the frame around them has no gaps
        list.Styles.Add(new Style(x => x.OfType<ListBoxItem>()) { Setters = { new Setter(PaddingProperty, new Thickness(0)),
            new Setter(MinHeightProperty, 0.0) } });
        list.ContainerPrepared += (_, e) => e.Container.IsEnabled = lines[e.Index].Item != 0;
        list.SelectionChanged += (_, _) =>
        {
            if (filling)
                return;
            int wanted = Chosen?.Item ?? 0;
            Finish();
            Choose(wanted);
        };
        list.AddHandler(KeyDownEvent, OnListKey, RoutingStrategies.Tunnel);
        Click(add, () => AddWanted?.Invoke());
        Click(change, () => ChangeWanted?.Invoke(chosen));
        Click(delete, () => DeleteWanted?.Invoke(chosen));
        Click(up, () => MoveWanted?.Invoke(Chosen!.Layer, 1));
        Click(down, () => MoveWanted?.Invoke(Chosen!.Layer, -1));
        Numbers(speedAcross, speedDown, (across, down) => SpeedChanged?.Invoke(Chosen!.Layer, across, down));
        Numbers(movesAcross, movesDown, (across, down) => RollChanged?.Invoke(chosen, across, down));
        pause.Tick += (_, _) => Finish();
        Content = Layout();
        Fill();
    }

    private ScrollViewer Layout()
    {
        var parts = new Grid
        {
            RowDefinitions = new("Auto,Auto,*,Auto"), Margin = new(0, 0, 8, 2), Children =
            {
                new UniformGrid { Rows = 1, ColumnSpacing = 4, Children = { add, change } },
                new UniformGrid { Rows = 1, ColumnSpacing = 4, Margin = new(0, 4, 0, 0), Children = { up, down, delete } },
                list,
                new StackPanel { Children = { Number("Speed across", speedAcross), Number("Speed down", speedDown),
                    Number("Moves across", movesAcross), Number("Moves down", movesDown) } },
            },
        };
        for (int i = 0; i < parts.Children.Count; i++)
            Grid.SetRow(parts.Children[i], i);
        // in a low window it scrolls as a whole, before the list has no room left
        var all = new ScrollViewer { Content = parts };
        all.SizeChanged += (_, e) => parts.Height = Math.Max(e.NewSize.Height, 330) - 2;
        return all;
    }

    private void OnListKey(object? sender, KeyEventArgs e)
    {
        var button = (e.Key, e.KeyModifiers) switch
        {
            (Key.Delete, KeyModifiers.None) => delete,
            (Key.Up, KeyModifiers.Alt) => up,
            (Key.Down, KeyModifiers.Alt) => down,
            _ => null,
        };
        if (button is null)
            return;
        e.Handled = true; // also when nothing can be done: outside the list these keys mean something else
        if (button.IsEnabled)
            Press(button);
    }

    private static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

    /// <summary>What its buttons do, for the menu Map.</summary>
    internal Act[] Acts()
    {
        return [For(change, "Change background"), For(up, "Move background up", Key.Up), For(down, "Move background down", Key.Down),
            For(delete, "Delete background")];

        static Act For(Button button, string name, Key? key = null) => new("Map", name,
            () => button.IsEnabled ? null : ToolTip.GetTip(button) as string, () => Press(button),
            key is { } arrow ? [new KeyGesture(arrow, KeyModifiers.Alt)] : []);
    }

    public MapState? Map
    {
        get;
        set
        {
            var before = field;
            field = value;
            if ((before is null) == (value is null) && before?.Layers == value?.Layers && before?.Own == value?.Own
                && before?.Version == value?.Version)
                return;
            waiting = null; // the background it was for is gone, by Undo or with the map
            Fill(other: before is null || value is null || !ReferenceEquals(before.Head, value.Head));
        }
    }

    /// <summary>Where the .pul files are, for how they move.</summary>
    public GameFiles? Files
    {
        get;
        set
        {
            field = value;
            grounds.Clear();
            Fill();
        }
    }

    /// <summary>Of the client. A background whose movement was changed gets its name from here.</summary>
    public Library? Library
    {
        get;
        set
        {
            field = value;
            Fill();
        }
    }

    public Thumbnails? Pictures
    {
        get;
        set
        {
            field = value;
            Fill(again: true);
        }
    }

    /// <summary>Of the open map, for the small pictures.</summary>
    public int PieceSize
    {
        get;
        set
        {
            field = value;
            Fill(again: true);
        }
    } = 256;

    public event Action? AddWanted;
    /// <summary>Another picture for this item.</summary>
    public event Action<int>? ChangeWanted;
    public event Action<int>? DeleteWanted;
    /// <summary>The layer, and by how many places.</summary>
    public event Action<int, int>? MoveWanted;
    /// <summary>The layer, across and down. A moment after the last number.</summary>
    public event Action<int, int, int>? SpeedChanged;
    /// <summary>The item, across and down. A moment after the last number.</summary>
    public event Action<int, int, int>? RollChanged;
    /// <summary>Enter finished a number: the keys are for the map again.</summary>
    public event Action? Entered;

    private Line? Chosen => list.SelectedItem is Line { Item: not 0 } line ? line : null;

    /// <summary>Another tab was opened: a waiting change must not get lost.</summary>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Finish();
    }

    /// <param name="other">Another map than before.</param>
    /// <param name="again">Also lines that stayed the same, since they have other pictures now.</param>
    private void Fill(bool other = false, bool again = false)
    {
        int[] before = Items();
        Line[] now = Map is { } map ? [.. LayerEdits.Rows(map).Reverse().SelectMany(row => LinesOf(map, row))] : [];
        bool focused = list.IsKeyboardFocusWithin;
        filling = true;
        if (!again && now.Select(l => l.Item).SequenceEqual(lines.Select(l => l.Item)))
        {
            // only the lines that changed, or the one being clicked would be replaced under the mouse
            for (int i = 0; i < now.Length; i++)
                if (lines[i] != now[i])
                    lines[i] = now[i];
        }
        else
        {
            lines.Clear();
            foreach (var line in now)
                lines.Add(line);
        }
        filling = false;

        int[] items = Items();
        if (!other && items.Except(before).ToArray() is [var added])
            Choose(added);
        else if (items.Contains(chosen))
            Choose(chosen);
        else // the chosen one is gone: take the one in its place
            Choose(items.Length == 0 ? 0 : items[Math.Clamp(other ? 0 : Array.IndexOf(before, chosen), 0, items.Length - 1)]);
        if (focused && list.SelectedIndex >= 0)
        {
            list.UpdateLayout();
            list.ContainerFromIndex(list.SelectedIndex)?.Focus();
        }

        int[] Items() => [.. lines.Where(l => l.Item != 0).Select(l => l.Item)];
    }

    private IEnumerable<Line> LinesOf(MapState map, int row)
    {
        if (row < 0)
            return [new(row switch { LayerOrder.Ground => "Ground", LayerOrder.Lying => "Lying objects", _ => "Objects and players" })];
        // within a layer the last one lies on top
        (int Id, string File)[] backs = [.. map.Layers[row].Items.Reverse().Where(i => i.Thing is BackgroundObject)
            .Select(i => (i.Id, ((BackgroundObject)i.Thing).File.Value))];
        return backs.Select((b, i) => new Line(NameOf(map, b.File), row, b.Id, b.File, i == 0, i == backs.Length - 1));
    }

    private void Choose(int item)
    {
        filling = true;
        chosen = item;
        list.SelectedItem = item == 0 ? null : lines.FirstOrDefault(l => l.Item == item);
        if (list.SelectedItem is { } line)
            list.ScrollIntoView(line);

        var (map, at) = (Map, Chosen);
        string? why = at is null ? "No background chosen" : null;
        Set(add, "Add background  Ctrl+B", map is null ? ActList.NoMap : null);
        Set(change, "Change background", why);
        Set(delete, "Delete  Delete", why);
        Set(up, "Move up  Alt+Up", why ?? (LayerEdits.Move(map!, at!.Layer, 1) == map ? "In front of all" : null));
        Set(down, "Move down  Alt+Down", why ?? (LayerEdits.Move(map!, at!.Layer, -1) == map ? "Behind all" : null));
        var (speed, ground) = at is null ? default : (map!.Layers[at.Layer].Info, GroundOf(at.File));
        Show(speedAcross, speed?.MoveRateX, 0, 200, why);
        Show(speedDown, speed?.MoveRateY, 0, 200, why);
        // the speed multiplies its own movement
        Show(movesAcross, ground?.RollX, -500, 500, why ?? (ground is null ? "Missing" : speed!.MoveRateX == 0 ? "Speed is 0" : null));
        Show(movesDown, ground?.RollY, -500, 500, why ?? (ground is null ? "Missing" : speed!.MoveRateY == 0 ? "Speed is 0" : null));
        filling = false;
    }

    private static void Set(Control control, string? tip, string? why)
    {
        control.IsEnabled = why is null;
        ToolTip.SetTip(control, why ?? tip);
    }

    /// <summary>The client's own numbers may lie outside the limits. They are shown all the same.</summary>
    private static void Show(NumberBox box, int? value, int least, int most, string? why)
    {
        box.Minimum = Math.Min(least, value ?? 0);
        box.Maximum = Math.Max(most, value ?? 0);
        box.Value = value;
        Set(box, null, why);
    }

    /// <summary>Null if it isn't there, can't be read, or is no .pul, which alone can move.</summary>
    private PieceGround? GroundOf(string file)
    {
        string key = GameText.PathKey(file);
        if (grounds.TryGetValue(key, out var known))
            return known;
        try
        {
            return Files?.ReadGround(file) is PieceGround ground ? grounds[key] = ground : null;
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            return null;
        }
    }

    private string NameOf(MapState map, string file) => LayerEdits.NameOf(map, file, GroundOf, Library) ?? GameText.NameOf(file);

    private static Button Button(string name, string text) =>
        new() { Name = name, Content = text, Focusable = false, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center };

    private void Click(Button button, Action action) => button.Click += (_, _) =>
    {
        Finish(); // a waiting change is for what is chosen now
        if (button.IsEnabled)
            action();
    };

    private static Grid Number(string name, NumberBox box)
    {
        AutomationProperties.SetName(box, name);
        Grid.SetColumn(box, 1);
        return new() { ColumnDefinitions = new("*,Auto"), Margin = new(0, 4, 0, 0),
            Children = { new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center }, box } };
    }

    private void Numbers(NumberBox across, NumberBox down, Action<int, int> changed)
    {
        NumberBox[] both = [across, down];
        foreach (var box in both)
        {
            box.ValueChanged += (_, _) =>
            {
                if (filling || across.Value is not { } x || down.Value is not { } y)
                    return;
                if (waiting?.Boxes != both)
                    Finish();
                waiting = (both, () => changed((int)x, (int)y));
                pause.Stop();
                pause.Start();
            };
            box.LostFocus += (_, _) =>
            {
                Finish();
                Choose(chosen); // if it was left empty, this shows the number again
            };
            box.Entered += () =>
            {
                Finish();
                Entered?.Invoke();
            };
        }
    }

    /// <summary>Makes a waiting change of the number boxes at once, such as before the map is saved.</summary>
    public void Finish()
    {
        pause.Stop();
        var now = waiting;
        waiting = null;
        now?.Tell();
    }

    private sealed class Row : Border
    {
        private readonly BackgroundPanel panel;
        private readonly ThumbnailBox picture = new(44) { Margin = new(0, 0, 8, 0) };
        private readonly TextBlock name = new() { TextTrimming = TextTrimming.PrefixCharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center };

        public Row(BackgroundPanel panel)
        {
            this.panel = panel;
            Grid.SetColumn(name, 1);
            Child = new Grid { ColumnDefinitions = new("Auto,*"), Children = { picture, name } };
            Background = Brushes.Transparent; // so that a click beside the name counts too
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            var line = DataContext as Line;
            bool isBack = line is { Item: not 0 };
            picture.IsVisible = isBack;
            picture.Show(isBack && panel.Pictures is { } pictures ? stop => pictures.GetGround(line!.File, panel.PieceSize, stop) : null);
            if (line is null)
                return;
            name.Text = line.Name;
            name.Classes.Set("dim", !isBack);
            ToolTip.SetTip(this, isBack ? line.File : null);
            bool several = !line.First || !line.Last;
            BorderBrush = several ? Colours.Edge : null;
            BorderThickness = new(1, line.First ? 1 : 0, 1, line.Last ? 1 : 0);
            Padding = isBack ? new(8, 3) : new(8, 4);
            Margin = new(0, line.First && several ? 2 : 0, 0, line.Last && several ? 2 : 0);
        }
    }
}
