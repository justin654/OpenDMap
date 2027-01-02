using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>
/// What lies over what on the map, and what can be done with its backgrounds. It changes nothing on the map itself; layers and items are
/// meant as in <see cref="LayerEdits"/>.
/// </summary>
internal sealed class LayerPanel : DockPanel
{
    private readonly LayerList rows = new();
    private readonly BackgroundNumbers foot = new() { IsVisible = false };
    private readonly Button add = IconButton("AddBackground", "Add background", Icons.Plus),
        delete = IconButton("DeleteBackground", "Delete background", Icons.Delete);
    private readonly ScrollViewer list;
    private readonly LayerDrag drag;
    private MenuFlyout? menu;
    /// <summary>The Id of the background that is chosen, or 0.</summary>
    private int chosen;

    public LayerPanel()
    {
        var line = new Border { Height = 2, Background = Colours.Accent, VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false };
        list = new() { Content = new Panel { Children = { rows, line } } };
        drag = new(list, rows, line);
        drag.Dropped += (layer, by) => MoveWanted?.Invoke(layer, by);
        foreach (var row in rows.Always.Where(r => ToolOf(r.Kind) is not null))
        {
            row.Classes.Add("takes");
            row.PointerPressed += OnToolPressed;
        }
        rows.Added += Join;
        Click(add, () => AddWanted?.Invoke());
        Click(delete, () => DeleteWanted?.Invoke(chosen));
        Click(foot.Change, () => ChangeWanted?.Invoke(chosen));
        Click(foot.Up, () => MoveWanted?.Invoke(LayerOfChosen, 1));
        Click(foot.Down, () => MoveWanted?.Invoke(LayerOfChosen, -1));
        foot.SpeedChanged += (across, down) => SpeedChanged?.Invoke(LayerOfChosen, across, down);
        foot.DriftChanged += (across, down) => RollChanged?.Invoke(chosen, across, down);
        foot.LookChanged += look => LookChanged?.Invoke(Map!.Layers[LayerOfChosen].Info.Index, look);
        foot.Entered += () => Entered?.Invoke();
        Water.Entered += () => Entered?.Invoke();
        HeadTools = new() { Orientation = Orientation.Horizontal, Margin = new(0, 0, 6, 0), Children = { add, delete } };
        SetDock(foot, Dock.Bottom);
        SetDock(Water, Dock.Bottom);
        Children.AddRange([foot, Water, list]);
        Choose(0);
    }

    /// <summary>Its foot while the water is in the hand and no background is chosen.</summary>
    public WaterNumbers Water { get; } = new() { Name = "WaterFoot", IsVisible = false };
    /// <summary>For the header of the panel.</summary>
    public StackPanel HeadTools { get; }
    public IEnumerable<(CheckBox Eye, MapLayers Layer)> Eyes => rows.Always.Select(r => (r.Eye, r.Kind));

    public ShownLayers Shown { set => rows.Shown = value; }

    /// <summary>The layer that the tool works on. It isn't lit while a background is chosen.</summary>
    public MapLayers InHand
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            ShowLit();
        }
    }

    /// <summary>Brings the layer of the tool into view.</summary>
    public void ShowInHand()
    {
        UpdateLayout(); // a foot takes some of the room
        if (chosen == 0 && rows.All.FirstOrDefault(r => r.IsLit) is { } row)
            ScrollTo(row);
    }

    public MapState? Map
    {
        get;
        set
        {
            var before = field;
            field = value;
            if (before is null && value is null || before is not null && value is not null && LooksLike(before, value))
                return;
            foot.Forget(); // the background it was for is gone, by Undo or with the map
            if (value is null)
                Water.Forget();
            menu?.Hide();
            Fill(other: before is null || value is null || !ReferenceEquals(before.Head, value.Head),
                painted: !ReferenceEquals(before?.Paint, value?.Paint));
        }
    }

    /// <summary>Where the .pul files are, for how they move.</summary>
    public GameFiles? Files
    {
        set
        {
            rows.Files = value;
            Fill();
        }
    }

    /// <summary>Of the client. A background whose movement was changed gets its name from here.</summary>
    public Library? Library
    {
        set
        {
            rows.Library = value;
            Fill();
        }
    }

    public Thumbnails? Pictures { set => rows.Pictures = value; }
    /// <summary>Of the open map, for the small pictures.</summary>
    public int PieceSize { set => rows.PieceSize = value; }
    /// <summary>Regional audio zones from <c>ini/MusicRegion.ini</c> on the open map.</summary>
    public int MusicRegions { set => rows.MusicRegions = value; }

    /// <summary>With true for the water, which has no tool of its own.</summary>
    public event Action<ToolKind, bool>? ToolWanted;
    public event Action? AddWanted;
    /// <summary>Another picture for this item.</summary>
    public event Action<int>? ChangeWanted;
    public event Action<int>? DeleteWanted;
    /// <summary>The layer, and by how many places up.</summary>
    public event Action<int, int>? MoveWanted;
    /// <summary>The layer, across and down. A moment after the last number.</summary>
    public event Action<int, int, int>? SpeedChanged;
    /// <summary>The item, across and down. A moment after the last number.</summary>
    public event Action<int, int, int>? RollChanged;
    /// <summary>The MapLayer.Index and its new .OtherData tint &amp; light.</summary>
    public event Action<int, LookColor>? LookChanged;
    /// <summary>A number is done: the keys are for the map again.</summary>
    public event Action? Entered;

    private int LayerOfChosen => rows.RowOf(chosen)!.Layer!.Value;

    /// <summary>Null for one that can't be read.</summary>
    public PieceGround? GroundOf(string file) => rows.GroundOf(file);

    public static Button IconButton(string name, string says, Geometry icon)
    {
        var button = new Button { Name = name, Content = new Icon { Data = icon }, Classes = { "tool", "icon", "small" } };
        AutomationProperties.SetName(button, says);
        return button;
    }

    /// <summary>What its buttons do, for the menu Map.</summary>
    public Act[] Acts()
    {
        return [For(foot.Change, "Change background"), For(foot.Up, "Move background up", Key.Up),
            For(foot.Down, "Move background down", Key.Down), For(delete, "Delete background")];

        static Act For(Button button, string name, Key? key = null) => new("Map", name,
            () => button.IsEnabled ? null : ToolTip.GetTip(button) as string, () => Press(button),
            key is { } arrow ? [new KeyGesture(arrow, KeyModifiers.Alt)] : []);
    }

    /// <summary>No background is chosen any more.</summary>
    /// <returns>False if none was.</returns>
    public bool LetGo()
    {
        if (chosen == 0)
            return false;
        Finish();
        Choose(0);
        return true;
    }

    /// <summary>Makes a waiting change of the numbers at once, such as before the map is saved.</summary>
    public void Finish()
    {
        foot.Finish();
        Water.Finish();
    }

    /// <summary>The panel was closed or another one is in front of it: a waiting change must not get lost.</summary>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        drag.End();
        Finish();
    }

    private static bool LooksLike(MapState a, MapState b) => a.Exits == b.Exits && a.Lying == b.Lying && a.Objects == b.Objects
        && a.Layers == b.Layers && a.Own == b.Own && a.Version == b.Version && ReferenceEquals(a.Looks, b.Looks);

    /// <param name="other">Another map than before.</param>
    /// <param name="painted">A new background came with the first water, which stays in the hand.</param>
    private void Fill(bool other = false, bool painted = false)
    {
        int[] before = Items();
        bool focused = rows.IsKeyboardFocusWithin;
        bool moved = rows.Show(Map);
        if (moved)
            drag.End();
        int[] now = Items();
        int next = other || now.Length == 0 ? 0
            : !painted && now.Except(before).ToArray() is [var added] ? added
            : chosen == 0 || now.Contains(chosen) ? chosen
            : now[Math.Clamp(Array.IndexOf(before, chosen), 0, now.Length - 1)]; // the one that came to its place
        Choose(next, moved);
        if (focused)
            rows.RowOf(chosen)?.Focus();

        int[] Items() => [.. rows.Backgrounds.Select(r => r.Item)];
    }

    private void ShowLit()
    {
        foreach (var row in rows.All)
            row.IsLit = chosen == 0 ? row.Item == 0 && row.Kind == InHand : row.Item == chosen;
        Water.IsVisible = chosen == 0 && InHand == MapLayers.Water;
    }

    private void Choose(int item, bool moved = false)
    {
        moved |= item != chosen;
        chosen = item;
        ShowLit();
        var row = rows.RowOf(item);
        string? why = row is null ? "No background chosen" : null;
        Set(add, "Add background  Ctrl+B", Map is null ? ActList.NoMap : null);
        Set(delete, "Delete background  Delete", why);
        Set(foot.Change, "Change background", why);
        Set(foot.Tint, "Background layer .OtherData tint & light", why);
        Set(foot.Up, "Move up  Alt+Up", why ?? (LayerEdits.Move(Map!, LayerOfChosen, 1) == Map ? "In front of all" : null));
        Set(foot.Down, "Move down  Alt+Down", why ?? (LayerEdits.Move(Map!, LayerOfChosen, -1) == Map ? "Behind all" : null));
        foot.IsVisible = row is not null;
        if (row is null)
            return;
        var layerInfo = Map!.Layers[LayerOfChosen].Info;
        foot.Show(layerInfo, rows.GroundOf(row.File), Map.Looks?.SceneLayerLook(layerInfo.Index) ?? LookColor.Neutral);
        if (!moved)
            return;
        UpdateLayout(); // the foot takes some of the room
        ScrollTo(row);
    }

    /// <summary>Only in the list. What is around it stays where it is.</summary>
    private void ScrollTo(LayerRow row)
    {
        double top = row.Bounds.Top, bottom = row.Bounds.Bottom;
        list.Offset = new(0, Math.Clamp(list.Offset.Y, Math.Min(top, bottom - list.Viewport.Height), top));
    }

    private static void Set(Button button, string tip, string? why)
    {
        button.IsEnabled = why is null;
        ToolTip.SetTip(button, why ?? tip);
    }

    private void Click(Button button, Action action) => button.Click += (_, _) =>
    {
        Finish(); // a waiting change is for what is chosen now
        if (button.IsEnabled)
            action();
    };

    private static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>Only a row that a click would light takes one.</summary>
    private static ToolKind? ToolOf(MapLayers layer) => layer == MapLayers.Water ? ToolKind.Paint
        : Enum.GetValues<ToolKind>().Cast<ToolKind?>().FirstOrDefault(tool => ShownLayers.LayerOf(tool!.Value) == layer);

    private void OnToolPressed(object? sender, PointerPressedEventArgs e)
    {
        var layer = ((LayerRow)sender!).Kind;
        if (e.Properties.IsLeftButtonPressed)
            ToolWanted?.Invoke(ToolOf(layer)!.Value, layer == MapLayers.Water);
    }

    private void Join(LayerRow row)
    {
        row.PointerPressed += OnPressed;
        row.KeyDown += OnKey;
        row.ContextRequested += OnMenu;
        drag.Watch(row);
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        Take((LayerRow)sender!);
        if (e.Properties.IsLeftButtonPressed)
            drag.Press((LayerRow)sender!, e);
    }

    private void Take(LayerRow row)
    {
        Finish(); // for the one that was chosen until now
        row.Focus();
        Choose(row.Item);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        var button = (e.Key, e.KeyModifiers) switch
        {
            (Key.Delete, KeyModifiers.None) => delete,
            (Key.Up, KeyModifiers.Alt) => foot.Up,
            (Key.Down, KeyModifiers.Alt) => foot.Down,
            _ => null,
        };
        if (button is { IsEnabled: true })
            Press(button);
        else if (e is { Key: Key.Up or Key.Down, KeyModifiers: KeyModifiers.None }
            && rows.Backgrounds.ToList() is var all && all.IndexOf((LayerRow)sender!) + (e.Key == Key.Up ? -1 : 1) is var next)
            Take(all[Math.Clamp(next, 0, all.Count - 1)]);
        else if (button is null)
            return;
        e.Handled = true; // also when nothing can be done: elsewhere these keys mean something else
    }

    private void OnMenu(object? sender, ContextRequestedEventArgs e)
    {
        var row = (LayerRow)sender!;
        Take(row);
        menu = new();
        foreach (var act in Acts())
        {
            var entry = new MenuItem { Header = Menus.TextOf(act), InputGesture = act.Keys.FirstOrDefault(),
                IsEnabled = act.WhyNot() is null };
            entry.Click += (_, _) => act.Do();
            menu.Items.Add(entry);
        }
        menu.ShowAt(row, true);
        e.Handled = true;
    }
}
