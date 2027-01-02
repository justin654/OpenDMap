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
    private static readonly (string Name, LookColor Look)[] AmbientPresets =
    [
        ("Daylight", new(0xFFFFFFFFu)), ("Moonlight Night", new(0xFF5872A8u)), ("Sunset / Dusk", new(0xFFFFA870u)),
        ("Dungeon Crimson", new(0xFFB85858u)), ("Jade Mist", new(0xFF78C8B0u)), ("Abyssal Twilight", new(0xFF6C5CA8u)),
    ];
    internal static readonly (string Name, LookColor Look)[] SpriteLookPresets =
    [
        ("Normal (1.0×)", LookColor.Neutral), ("Overbright (1.5×)", new(0xFFFFFFFFu, 192)),
        ("Max Glow (2.0×)", new(0xFFFFFFFFu, 255)), ("Translucent (70%)", new(0xB4FFFFFFu, 128)),
        ("Warm Torchlight", new(0xFFFFCFA0u, 150)), ("Moonlit Cool", new(0xFF98B4E8u, 115)), ("Shadowed", new(0xFF888888u, 96)),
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
    internal event Action? RegionsWanted;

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
        && a.Layers == b.Layers && (a.Paint is null) == (b.Paint is null) && a.AmbientLight == b.AmbientLight
        && ReferenceEquals(a.Regions, b.Regions) && ReferenceEquals(a.Looks, b.Looks);

    private void Fill(Placed[] chosen)
    {
        (shown, resetTint) = ([], null);
        lines.Clear();
        rows.Children.Clear();
        (rows.Spacing, rows.Margin) = (Gap, new(12, 11));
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
        (rows.Spacing, rows.Margin) = (3, new(12, 6));
        AddHead(new Icon { Data = Icons.Program }, open.Project.Info.Name, null, rowHeight: 22);
        About("Size", $"{state.Cells.Width} × {state.Cells.Height} cells");
        About("Number", MapNumberText(open));
        About("Ground", GroundKindText(scene, state));
        About("File format", $"{state.Version}");
        AddMapLookRows(open);
        void About(string name, string text) => rows.Children.Add(RowOf(name, [new SelectableTextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }], rowHeight: 17, labelMax: 74));
    }

    private static string MapNumberText(OpenMap open) =>
        open.Item is { Numbers.Length: > 0 } item ? item.NumberText
        : open.Project.Info.Number is { } number ? $"{number}" : "not in the client's list";

    private static string GroundKindText(MapScene scene, MapState state) =>
        scene.Ground is null ? "none" : state.Paint is not null || scene.Ground is PaintedGround ? "painted" : $"{scene.PieceSize}-pixel pieces";

    private void AddMapLookRows(OpenMap open)
    {
        var (groundBtn, refreshGround) = MakeLookButton("Ground tint", "Ground terrain .OtherData Puzzle* tint & light", "Ground Terrain Tint & Light (.OtherData)",
            allowAlpha: true, allowLight: true, SpriteLookPresets, () => open.State.Looks?.GroundLook ?? LookColor.Neutral,
            picked => ApplyToMap(open, "Ground tint", s => PictureLooks.SetGroundLook(s, picked)), height: 22, compact: true, neutralLabel: "Ground");
        var (layerBtn, refreshLayer) = MakeLookButton("Sprite layer tint", "Standing layer .OtherData header tint & light", "Standing Layer Tint & Light (.OtherData)",
            allowAlpha: true, allowLight: true, SpriteLookPresets, () => open.State.Looks?.LayerSpritesLook(isLying: false) ?? LookColor.Neutral,
            picked => ApplyToMap(open, "Layer tint", s => PictureLooks.SetLayerSpritesLook(s, isLying: false, picked)), height: 22, compact: true, neutralLabel: "Sprites");
        rows.Children.Add(RowOf("Tints", [groundBtn, layerBtn], ".OtherData ground & standing sprite layer tints", rowHeight: 22, labelMax: 74));

        var (ambientBtn, refreshAmbient) = MakeLookButton("Ambient light", "Map ambient lighting tint (cq_map.color)", "Map Ambient Lighting (cq_map.color)",
            allowAlpha: false, allowLight: false, AmbientPresets, () => new(0xFF000000u | (open.State.AmbientLight & 0xFFFFFFu)),
            picked => ApplyToMap(open, "Ambient light", s => (s.AmbientLight & 0xFFFFFFu) == (picked.Argb & 0xFFFFFFu) ? s : s with { AmbientLight = 0xFF000000u | (picked.Argb & 0xFFFFFFu) }), height: 22, compact: true);
        bool hasId = open.PrimaryMapId is not null;
        int zoneCount = open.MapRegions.Length + open.MusicRegions.Length;
        var zonesBtn = new Button
        {
            Classes = { "tool" }, Height = 22, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new(5, 0), Focusable = false, IsEnabled = hasId, Content = zoneCount > 0 ? $"Zones ({zoneCount})…" : "Zones…",
            [ToolTip.TipProperty] = hasId ? "Edit client ini/region.ini & MusicRegion.ini zones  Ctrl+Shift+R" : "This map has no number in GameMap",
        };
        ToolTip.SetShowOnDisabled(zonesBtn, true);
        AutomationProperties.SetName(zonesBtn, "Map and music regions");
        zonesBtn.Click += (_, _) => RegionsWanted?.Invoke();
        rows.Children.Add(RowOf("World", [ambientBtn, zonesBtn], "Ambient lighting & client region.ini / MusicRegion.ini zones", rowHeight: 22, labelMax: 74));
        resetTint = () => { refreshGround(); refreshLayer(); refreshAmbient(); };
    }

    private void ApplyToMap(OpenMap open, string step, Func<MapState, MapState> edit)
    {
        if (map == open && !open.Editor.Busy)
            open.Editor.Apply(step, edit);
    }

    private void AddPictureTintRow(OpenMap open, Placed[] pictures)
    {
        var ids = pictures.Select(p => p.Id).ToHashSet();
        LookColor? CommonLook()
        {
            LookColor[] looks = [.. shown.Select(p => open.State.Looks?.OwnSpriteLookOf(p.Id, ((CoverObject)p.Thing).OnGround) ?? LookColor.Neutral)];
            return looks.Length > 0 && looks.Distinct().Count() == 1 ? looks[0] : null;
        }
        var (btn, refresh) = MakeLookButton("Tint and light", "Per-sprite .OtherData ARGB tint, opacity & overbright light", "Sprite Tint & Light (.OtherData)",
            allowAlpha: true, allowLight: true, SpriteLookPresets, CommonLook,
            picked => { if (map == open && !open.Editor.Busy) open.Editor.Apply("Tint picture", s => PictureLooks.SetPictureLook(s, ids, picked.Argb, picked.Light)); });
        rows.Children.Add(RowOf("Tint / light", [btn], "Per-sprite .OtherData ARGB tint, opacity & overbright light"));
        resetTint = refresh;
    }

    private static (Button Button, Action Refresh) MakeLookButton(string a11y, string tip, string title, bool allowAlpha, bool allowLight,
        (string Name, LookColor Look)[] presets, Func<LookColor?> read, Action<LookColor> onApply, double height = LineHeight,
        bool compact = false, string? neutralLabel = null)
    {
        string LabelText(LookColor? c) => FormatLook(c, presets, allowAlpha, allowLight, compact, neutralLabel);
        var (swatch, label) = (Chip((read() ?? LookColor.Neutral).Argb),
            new TextBlock { Text = LabelText(read()), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var btn = new Button
        {
            Classes = { "tool" }, Height = height, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new(compact ? 5 : 6, 0), Focusable = false, Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { swatch, label } },
        };
        AutomationProperties.SetName(btn, a11y);
        ToolTip.SetTip(btn, tip);
        btn.Click += (_, _) => ShowLookFlyout(btn, title, read() ?? LookColor.Neutral, allowAlpha, allowLight, presets, onApply);
        return (btn, () => { var c = read(); swatch.Background = ChipBrush((c ?? LookColor.Neutral).Argb); label.Text = LabelText(c); });
    }

    internal static string FormatLook(LookColor? look, (string Name, LookColor Look)[] presets, bool alpha, bool light,
        bool compact = false, string? neutralLabel = null)
    {
        if (look is not { } v) return "Mixed ▾";
        if (compact) return FormatCompactLook(v, presets, light, neutralLabel);
        if (presets.FirstOrDefault(p => p.Look == v).Name is { Length: > 0 } n)
            return alpha ? $"{n} ▾" : $"{n} (#{v.Argb & 0xFFFFFFu:X6}) ▾";
        int pct = (int)Math.Round(v.A * 100.0 / 255.0);
        string text = !alpha || pct == 100 ? $"#{v.Argb & 0xFFFFFFu:X6}" : $"#{v.Argb & 0xFFFFFFu:X6} · {pct}%";
        if (light && v.Light != 128)
            text += $" · {LightRatio(v.Light)}×";
        return $"{text} ▾";
    }

    private static string FormatCompactLook(LookColor v, (string Name, LookColor Look)[] presets, bool light, string? neutralLabel)
    {
        if (neutralLabel is not null)
            return v.IsNeutral ? $"{neutralLabel} ▾"
                : v.Argb == 0xFFFFFFFFu && light ? $"{LightRatio(v.Light)}× ▾" : $"#{v.Argb & 0xFFFFFFu:X6} ▾";
        return presets.FirstOrDefault(p => p.Look == v).Name is { Length: > 0 } n ? $"{n} ▾" : $"#{v.Argb & 0xFFFFFFu:X6} ▾";
    }

    private static string LightRatio(byte light) => (2.0 * light / 255.0).ToString("0.##", CultureInfo.InvariantCulture);

    internal static void ShowLookFlyout(Control anchor, string title, LookColor initial, bool allowAlpha, bool allowLight,
        (string Name, LookColor Look)[] presets, Action<LookColor> onApply)
    {
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        string Hex(uint c) => !allowAlpha || (c >> 24) == 0xFF ? $"#{c & 0xFFFFFFu:X6}" : $"#{c:X8}";
        var hexBox = new TextBox { Text = Hex(initial.Argb), PlaceholderText = allowAlpha ? "#AARRGGBB or #RRGGBB" : "#RRGGBB", Width = allowLight ? 112 : 148 };
        var lightBox = new TextBox { Text = initial.Light.ToString(CultureInfo.InvariantCulture), Width = 48, IsVisible = allowLight };
        ToolTip.SetTip(lightBox, "Light (0–255; 128 = 1.0× normal, 255 = 2.0× overbright)");
        var err = new TextBlock { Classes = { "problem" }, IsVisible = false, FontSize = 11 };
        var applyBtn = new Button { Classes = { "tool", "accent" }, Content = "Apply", Height = 26, Padding = new(10, 0) };
        void Commit()
        {
            if (!TryParseLook(hexBox.Text ?? "", lightBox.Text ?? "128", allowAlpha, allowLight, out var parsed, out string? problem))
            {
                (err.Text, err.IsVisible) = (problem, true);
                return;
            }
            flyout.Hide();
            onApply(parsed);
        }
        applyBtn.Click += (_, _) => Commit();
        hexBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Commit(); } };
        lightBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Commit(); } };
        var list = BuildPresetList(presets, Hex, picked => { flyout.Hide(); onApply(picked); });
        var inputs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { hexBox } };
        if (allowLight) inputs.Children.Add(lightBox);
        inputs.Children.Add(applyBtn);
        flyout.Content = new Border
        {
            Width = 260, Padding = new(10),
            Child = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 12 }, list, inputs, err } },
        };
        flyout.ShowAt(anchor);
    }

    private static StackPanel BuildPresetList((string Name, LookColor Look)[] presets, Func<uint, string> hex, Action<LookColor> pick)
    {
        var list = new StackPanel { Spacing = 3 };
        foreach (var (pName, pLook) in presets)
        {
            string suffix = pLook.Light == 128 ? hex(pLook.Argb) : $"{hex(pLook.Argb)}, L={pLook.Light}";
            var btn = new Button
            {
                Classes = { "tool" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Height = 25, Padding = new(6, 0),
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { Chip(pLook.Argb),
                    new TextBlock { Text = $"{pName}  ({suffix})", VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5 } } },
            };
            btn.Click += (_, _) => pick(pLook);
            list.Children.Add(btn);
        }
        return list;
    }

    private static bool TryParseLook(string hexText, string lightText, bool allowAlpha, bool allowLight, out LookColor look, out string? problem)
    {
        look = LookColor.Neutral;
        problem = null;
        if (!TryParseColorHex(hexText, allowAlpha, out uint argb))
        {
            problem = allowAlpha ? "Use #RRGGBB or #AARRGGBB" : "Use #RRGGBB (e.g. #5872A8)";
            return false;
        }
        int light = 128;
        if (allowLight && (!int.TryParse(lightText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out light) || light is < 0 or > 255))
        {
            problem = "Light must be 0–255 (128 = 1.0×)";
            return false;
        }
        look = new(argb, (byte)light);
        return true;
    }

    internal static Border Chip(uint argb) => new() { Width = 13, Height = 13, CornerRadius = new(3), BorderBrush = Colours.Track, BorderThickness = new(1), Background = ChipBrush(argb) };
    internal static SolidColorBrush ChipBrush(uint argb) => new(Color.FromArgb((byte)Math.Max(90u, (argb >> 24) & 0xFFu), (byte)((argb >> 16) & 0xFFu), (byte)((argb >> 8) & 0xFFu), (byte)(argb & 0xFFu)));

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

    private void AddHead(Control sign, string text, string? tip, Control? right = null, double rowHeight = LineHeight)
    {
        var name = new SelectableTextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(name, tip);
        DockPanel.SetDock(sign, Dock.Left);
        var dock = new DockPanel { Height = rowHeight, HorizontalSpacing = 8, Children = { sign } };
        if (right is not null) { DockPanel.SetDock(right, Dock.Right); dock.Children.Add(right); }
        dock.Children.Add(name);
        rows.Children.Add(dock);
    }

    private static Grid RowOf(string name, Control[] parts, string? tip = null, double rowHeight = LineHeight, double labelMax = 94)
    {
        var label = new TextBlock { Classes = { "dim" }, Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(label, tip);
        var row = new Grid { ColumnDefinitions = [new(GridLength.Star) { MaxWidth = labelMax }], ColumnSpacing = Gap, RowDefinitions = [new(rowHeight, GridUnitType.Pixel), new(GridLength.Auto)], Children = { label } };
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
