using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>
/// Shows what is selected and lets its values be changed, for several things all at once. Enter, or leaving a line, makes one undo
/// step. With nothing selected it says something about the map.
/// </summary>
public sealed class PropertyPanel : UserControl
{
    private const double LineHeight = 24, Gap = 6, Usual = 166;
    private static readonly (string Name, uint Argb)[] AmbientPresets =
    [
        ("Daylight", 0xFFFFFFFFu), ("Moonlight Night", 0xFF5872A8u), ("Sunset / Dusk", 0xFFFFA870u),
        ("Dungeon Crimson", 0xFFB85858u), ("Jade Mist", 0xFF78C8B0u), ("Abyssal Twilight", 0xFF6C5CA8u),
    ];
    private static readonly (string Name, uint Argb)[] SpriteTintPresets =
    [
        ("Normal (100%)", 0xFFFFFFFFu), ("Translucent (70%)", 0xB4FFFFFFu), ("Mist / Ghost (45%)", 0x73FFFFFFu),
        ("Warm Torchlight", 0xFFFFCFA0u), ("Moonlit Cool", 0xFF98B4E8u), ("Shadowed", 0xFF888888u),
    ];

    private sealed record Line(PropertyField Field, TextBox[] Boxes, TextBlock Problem);

    private readonly StackPanel rows = new() { Spacing = Gap, Margin = new(12, 11) };
    private readonly List<Line> lines = [];
    private OpenMap? map;
    private (ImmutableHashSet<int>? Selection, MapState? State) seen;
    private Placed[] shown = [];
    private Action? resetTint;

    public PropertyPanel() { Content = new ScrollViewer { Content = rows }; Fill([]); }

    public OpenMap? Map
    {
        set { map?.Edited -= Update; map?.SceneChanged -= Refresh; map = value; map?.Edited += Update; map?.SceneChanged += Refresh; Refresh(); }
    }

    public Thumbnails? Pictures { get; set; }
    public event Action? Entered;
    internal event Action<SoundObject>? SoundPreviewWanted;

    protected override Size MeasureOverride(Size available)
    {
        double height = Math.Min(Usual, available.Height);
        return base.MeasureOverride(available.WithHeight(height)).WithHeight(height);
    }

    public void Refresh() { seen = default; Update(); }

    private void Update()
    {
        if (map is null) { Fill([]); return; }
        var (selection, state) = (map.Editor.Selection, map.State);
        if (ReferenceEquals(seen.Selection, selection) && seen.State is { } old && SameForPanel(old, state)) return;
        seen = (selection, state);
        Placed[] chosen = [.. map.Tools.Selected()];
        if (chosen.Length > 0 && chosen.Select(p => p.Id).SequenceEqual(shown.Select(p => p.Id)))
        {
            shown = chosen;
            foreach (var line in lines) if (!line.Boxes.Any(b => b.IsFocused)) Reset(line);
            resetTint?.Invoke();
            return;
        }
        Fill(chosen);
    }

    private static bool SameForPanel(MapState a, MapState b) =>
        a.Exits == b.Exits && a.PlacedSpawns == b.PlacedSpawns && a.Lying == b.Lying && a.Objects == b.Objects
        && a.Layers == b.Layers && (a.Paint is null) == (b.Paint is null) && a.AmbientLight == b.AmbientLight && ReferenceEquals(a.Looks, b.Looks);

    private void Fill(Placed[] chosen)
    {
        (shown, resetTint) = ([], null);
        lines.Clear();
        rows.Children.Clear();
        if (map is null) { AddText("No map open").Classes.Add("dim"); return; }
        if (chosen.Length == 0) { AboutMap(map); return; }
        shown = chosen;
        if (chosen is [var one]) AddHead(one.Thing);
        else foreach (var kind in chosen.GroupBy(p => KindOf(p.Thing))) AddText($"{kind.Count():N0} {kind.Key}{(kind.Count() == 1 ? "" : "s")}");
        if (chosen.Select(p => (p.Thing.GetType(), (p.Thing as EffectObject)?.Turn is null, (p.Thing as ServerSpawn)?.Kind)).Distinct().Count() == 1)
            foreach (var field in PropertyFields.Of(chosen[0].Thing, map.State.Places).Where(f => chosen.Length == 1 || !f.IsPlace)) Add(field);
        if (chosen.All(p => p.Thing is CoverObject)) AddPictureTintRow(map, chosen);
    }

    private void AboutMap(OpenMap open)
    {
        var (scene, state) = (open.Scene, open.State);
        AddHead(new Icon { Data = Icons.Program }, open.Project.Info.Name, null);
        About("Size", $"{state.Cells.Width} × {state.Cells.Height} cells");
        About("Number", open.Item is { Numbers.Length: > 0 } item ? item.NumberText : open.Project.Info.Number is { } number ? $"{number}" : "not in the client's list");
        About("Ground", scene.Ground is null ? "none" : state.Paint is not null || scene.Ground is PaintedGround ? "painted" : $"{scene.PieceSize}-pixel pieces");
        About("File format", $"{state.Version}");
        AddColorRow("Ambient light", "Ambient light", "Map ambient lighting tint (cq_map.color)", "Map Ambient Lighting (cq_map.color)", false, AmbientPresets,
            () => 0xFF000000u | (open.State.AmbientLight & 0xFFFFFFu), c => FormatColor(c, AmbientPresets, false),
            picked => { if (map == open && !open.Editor.Busy && (open.State.AmbientLight & 0xFFFFFFu) != (picked & 0xFFFFFFu)) open.Editor.Apply("Ambient light", s => s with { AmbientLight = 0xFF000000u | (picked & 0xFFFFFFu) }); });
        void About(string name, string text) => rows.Children.Add(RowOf(name, [new SelectableTextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }]));
    }

    private void AddPictureTintRow(OpenMap open, Placed[] pictures)
    {
        var ids = pictures.Select(p => p.Id).ToHashSet();
        uint? CommonTint()
        {
            uint[] tints = [.. shown.Select(p => open.State.Looks?.TintOf(p.Id, ((CoverObject)p.Thing).OnGround) ?? 0xFFFFFFFFu)];
            return tints.Length > 0 && tints.Distinct().Count() == 1 ? tints[0] : null;
        }
        resetTint = AddColorRow("Tint / alpha", "Tint and alpha", "Per-sprite .OtherData ARGB tint & opacity", "Sprite Tint & Opacity (.OtherData)", true, SpriteTintPresets, CommonTint,
            c => c is { } v ? FormatColor(v, SpriteTintPresets, true) : "Mixed ▾",
            picked => { if (map == open && !open.Editor.Busy) open.Editor.Apply("Tint picture", s => PictureLooks.SetPictureTint(s, ids, picked)); });
    }

    private Action AddColorRow(string rowName, string a11y, string tip, string title, bool allowAlpha, (string Name, uint Argb)[] presets, Func<uint?> read, Func<uint?, string> format, Action<uint> onApply)
    {
        var (swatch, label) = (Chip(read() ?? 0xFFFFFFFFu), new TextBlock { Text = format(read()), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var btn = new Button
        {
            Classes = { "tool" }, Height = LineHeight, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new(6, 0), Focusable = false, Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { swatch, label } },
        };
        AutomationProperties.SetName(btn, a11y);
        ToolTip.SetTip(btn, tip);
        btn.Click += (_, _) => ShowColorFlyout(btn, title, read() ?? 0xFFFFFFFFu, allowAlpha, presets, onApply);
        rows.Children.Add(RowOf(rowName, [btn], tip));
        return () => { uint? c = read(); swatch.Background = ChipBrush(c ?? 0xFFFFFFFFu); label.Text = format(c); };
    }

    private static string FormatColor(uint? argb, (string Name, uint Argb)[] presets, bool alpha)
    {
        uint v = argb ?? 0xFFFFFFFFu;
        if (presets.FirstOrDefault(p => p.Argb == v).Name is { Length: > 0 } n) return alpha ? $"{n} ▾" : $"{n} (#{v & 0xFFFFFFu:X6}) ▾";
        int pct = (int)Math.Round(((v >> 24) & 0xFF) * 100.0 / 255.0);
        return !alpha || pct == 100 ? $"#{v & 0xFFFFFFu:X6} ▾" : $"#{v & 0xFFFFFFu:X6} · {pct}% ▾";
    }

    private static void ShowColorFlyout(Control anchor, string title, uint initialArgb, bool allowAlpha, (string Name, uint Argb)[] presets, Action<uint> onApply)
    {
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        string Hex(uint c) => !allowAlpha || (c >> 24) == 0xFF ? $"#{c & 0xFFFFFFu:X6}" : $"#{c:X8}";
        var hexBox = new TextBox { Text = Hex(initialArgb), PlaceholderText = allowAlpha ? "#AARRGGBB or #RRGGBB" : "#RRGGBB", Width = 148 };
        var err = new TextBlock { Classes = { "problem" }, IsVisible = false, FontSize = 11 };
        var applyBtn = new Button { Classes = { "tool", "accent" }, Content = "Apply", Height = 26, Padding = new(10, 0) };
        void Commit()
        {
            if (!TryParseColorHex(hexBox.Text ?? "", allowAlpha, out uint parsed)) { err.Text = allowAlpha ? "Use #RRGGBB or #AARRGGBB" : "Use #RRGGBB (e.g. #5872A8)"; err.IsVisible = true; return; }
            flyout.Hide();
            onApply(parsed);
        }
        applyBtn.Click += (_, _) => Commit();
        hexBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Commit(); } };
        var list = new StackPanel { Spacing = 3 };
        foreach (var (pName, pArgb) in presets)
        {
            var btn = new Button
            {
                Classes = { "tool" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Height = 25, Padding = new(6, 0),
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { Chip(pArgb), new TextBlock { Text = $"{pName}  ({Hex(pArgb)})", VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5 } } },
            };
            btn.Click += (_, _) => { flyout.Hide(); onApply(pArgb); };
            list.Children.Add(btn);
        }
        flyout.Content = new Border
        {
            Width = 248, Padding = new(10),
            Child = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 12 }, list,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { hexBox, applyBtn } }, err } },
        };
        flyout.ShowAt(anchor);
    }

    private static Border Chip(uint argb) => new() { Width = 13, Height = 13, CornerRadius = new(3), BorderBrush = Colours.Track, BorderThickness = new(1), Background = ChipBrush(argb) };
    private static SolidColorBrush ChipBrush(uint argb) => new(Color.FromArgb((byte)Math.Max(90u, (argb >> 24) & 0xFFu), (byte)((argb >> 16) & 0xFFu), (byte)((argb >> 8) & 0xFFu), (byte)(argb & 0xFFu)));

    internal static bool TryParseColorHex(string text, bool allowAlpha, out uint argb)
    {
        argb = 0xFFFFFFFFu;
        string clean = text.Trim().TrimStart('#');
        if (clean.Length != 6 && !(allowAlpha && clean.Length == 8)) return false;
        if (!uint.TryParse(clean, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value)) return false;
        argb = clean.Length == 6 ? 0xFF000000u | value : value;
        return true;
    }

    private static string KindOf(MapThing thing) => thing switch
    {
        CoverObject { OnGround: true } => "lying picture",
        CoverObject => "picture",
        SceneObject => "scene",
        EffectObject => "effect",
        SoundObject => "sound",
        ServerSpawn { Kind: ServerSpawnKind.Generator } => "monster spawn",
        ServerSpawn { Kind: ServerSpawnKind.Npc } => "NPC",
        ServerSpawn => "server spawn",
        Exit => "exit",
        _ => "background",
    };

    private TextBlock AddText(string text) { var b = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center }; rows.Children.Add(new Panel { Height = LineHeight, Children = { b } }); return b; }

    private void AddHead(MapThing thing)
    {
        if (LibraryItem.Of(thing) is not { } item) return;
        string? tip = item.Table.Length > 0 ? item.Table : item.Title != item.Name ? item.Name : null;
        if (thing is CoverObject or SceneObject or EffectObject or ServerSpawn)
        {
            ThumbnailBox picture = new(LineHeight), large = new(160);
            picture.Show(Pictures, item);
            large.Show(Pictures, item);
            ToolTip.SetTip(picture, new StackPanel { Spacing = 6, Children = { large, new TextBlock { Text = tip ?? item.Name } } });
            AddHead(picture, item.Title, tip);
        }
        else if (thing is SoundObject sound)
        {
            var play = new Button { Content = "Play", Classes = { "tool" }, Height = 22, Padding = new(8, 0), Focusable = false, VerticalAlignment = VerticalAlignment.Center, [ToolTip.TipProperty] = "Play sound once" };
            play.Click += (_, _) => SoundPreviewWanted?.Invoke(sound);
            AddHead(new Icon { Data = Icons.Sounds }, item.Title, tip, play);
        }
        else AddHead(new Icon { Data = thing is Exit ? Icons.Exit : Icons.Sounds }, item.Title, tip);
    }

    private void AddHead(Control sign, string text, string? tip, Control? right = null)
    {
        var name = new SelectableTextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(name, tip);
        DockPanel.SetDock(sign, Dock.Left);
        var dock = new DockPanel { Height = LineHeight, HorizontalSpacing = 8, Children = { sign } };
        if (right is not null) { DockPanel.SetDock(right, Dock.Right); dock.Children.Add(right); }
        dock.Children.Add(name);
        rows.Children.Add(dock);
    }

    private static Grid RowOf(string name, Control[] parts, string? tip = null)
    {
        var label = new TextBlock { Classes = { "dim" }, Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(label, tip);
        var row = new Grid { ColumnDefinitions = [new(GridLength.Star) { MaxWidth = 94 }], ColumnSpacing = Gap, RowDefinitions = [new(LineHeight, GridUnitType.Pixel), new(GridLength.Auto)], Children = { label } };
        foreach (var part in parts) { Grid.SetColumn(part, row.ColumnDefinitions.Count); row.ColumnDefinitions.Add(new(1d / parts.Length, GridUnitType.Star) { MinWidth = 36 }); row.Children.Add(part); }
        return row;
    }

    private void Add(PropertyField field)
    {
        TextBox[] boxes = [.. field.Parts.Select(part => NewBox($"{field.Name} {part}".TrimEnd()))];
        if (field.Unit is "px" or "ms") boxes[^1].InnerRightContent = new TextBlock { Classes = { "dim" }, Text = field.Unit, Margin = new(0, 0, 6, 2), VerticalAlignment = VerticalAlignment.Center };
        var line = new Line(field, boxes, new() { Classes = { "problem" }, TextWrapping = TextWrapping.Wrap, IsVisible = false });
        lines.Add(line);
        var row = RowOf(field.Name, boxes, field.Unit.Length > 0 ? $"{field.Name} ({field.Unit})" : null);
        Grid.SetRow(line.Problem, 1);
        Grid.SetColumn(line.Problem, 1);
        Grid.SetColumnSpan(line.Problem, boxes.Length);
        row.Children.Add(line.Problem);
        rows.Children.Add(row);
        Reset(line);
        foreach (var box in boxes) { box.LostFocus += (_, e) => { if (!boxes.Contains(e.NewFocusedElement)) Apply(line); }; box.KeyDown += (_, e) => OnKey(line, box, e); }
    }

    private static TextBox NewBox(string name) { var box = new TextBox { Classes = { "part" } }; AutomationProperties.SetName(box, name); return box; }
    private void OnKey(Line line, TextBox box, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Reset(line);
        else if (e.Key == Key.Enter) { e.Handled = true; if (Apply(line)) Entered?.Invoke(); else box.SelectAll(); }
    }

    private string?[] Common(PropertyField field)
    {
        string[][] all = [.. shown.Select(p => PropertyFields.Split(field.Show(p.Thing)))];
        return [.. all[0].Select((text, i) => all.All(t => t[i] == text) ? text : null)];
    }

    private void Reset(Line line)
    {
        if (shown.Length == 0) return;
        foreach (var (box, text) in line.Boxes.Zip(Common(line.Field))) { box.Text = text ?? ""; box.PlaceholderText = text is null ? "–" : null; }
        Mark(line, null);
    }

    private static void Mark(Line line, string? problem) { foreach (var box in line.Boxes) Dialog.Mark(box, problem); (line.Problem.Text, line.Problem.IsVisible) = (problem, problem is not null); }

    private static string[] Typed(Line line) =>
        line.Boxes.Select(b => PropertyFields.Split(b.Text ?? "")).FirstOrDefault(t => t.Length > 1 && t.Length == line.Boxes.Length) ?? [.. line.Boxes.Select(b => b.Text?.Trim() ?? "")];

    private bool Apply(Line line)
    {
        if (shown.Length == 0 || map is null || map.Editor.Busy || !lines.Contains(line)) return true;
        var (field, common, typed) = (line.Field, Common(line.Field), Typed(line));
        if (typed.SequenceEqual(common.Select(c => c ?? ""))) { Reset(line); return true; }
        MapThing With(MapThing thing) => field.With(thing, string.Join(", ", typed.Select((text, i) => text == "" && common[i] is null ? PropertyFields.Split(field.Show(thing))[i] : text)));
        try { foreach (var one in shown) With(one.Thing); }
        catch (FormatException e) { Mark(line, e.Message); return false; }
        map.Editor.Apply(StepName.Of(field.IsPlace ? "Move" : "Change", shown.Select(p => p.Thing)), s => ObjectEdits.Replace(s, shown.Select(p => p.Id).ToHashSet(), With));
        Reset(line);
        return true;
    }
}
