using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.App;

internal sealed record RegionsResult(uint MapId, ImmutableArray<MapRegion> MapRegions, ImmutableArray<MusicRegion> MusicRegions);

/// <summary>Views and edits client-side <c>ini/region.ini</c> map zones and <c>ini/MusicRegion.ini</c> audio zones for the open map.</summary>
internal sealed class RegionsDialog : Dialog
{
    private static readonly (int Type, string Name)[] BaseRegionTypes =
    [
        (6, "6 — Safe / PK Zone"), (8, "8 — Booth Grid"), (4, "4 — City Title Banner"), (5, "5 — Map Banner (0×0 map-wide)"),
        (27, "27 — Area Callout (font-slc)"), (1, "1 — Local Weather"), (2, "2 — Global Weather"), (9, "9 — Dance Zone"),
        (24, "24 — CTF Arena"), (25, "25 — CTF Base"), (30, "30 — Trigger Zone"),
    ];

    private readonly uint mapId;
    private readonly (int X, int Y) defaultCell;
    private readonly CellRect? selection;
    private readonly Action<int, int> focusCell;
    private readonly string[] soundFiles;
    private readonly Action<string>? previewSound;
    private readonly (int Type, string Name)[] regionTypes;
    private readonly List<MapRegion> regions;
    private readonly List<MusicRegion> music;
    private readonly ToggleButton mapTab = new() { Classes = { "tool" }, Content = "Map zones (region.ini)", IsChecked = true };
    private readonly ToggleButton musicTab = new() { Classes = { "tool" }, Content = "Audio zones (MusicRegion.ini)" };
    private readonly ListBox list = new() { Height = 210 };
    private readonly ComboBox typeBox;
    private readonly NumberBox xBox = new("RegX", 68) { Minimum = 0, Maximum = 9999, Value = 0 };
    private readonly NumberBox yBox = new("RegY", 68) { Minimum = 0, Maximum = 9999, Value = 0 };
    private readonly NumberBox wBox = new("RegW", 68) { Minimum = 0, Maximum = 9999, Value = 30 };
    private readonly NumberBox hBox = new("RegH", 68) { Minimum = 0, Maximum = 9999, Value = 30 };
    private readonly TextBox primaryText = new() { Name = "PrimaryRegionText", Width = 236, PlaceholderText = "Title (e.g. TwinCity) or sound/bgm.mp3" };
    private readonly TextBox secondaryText = new() { Width = 236, PlaceholderText = "SubTitle or intro TitleMusic" };
    private readonly StackPanel primarySoundTools, secondarySoundTools;
    private readonly NumberBox dataBox = new("RegData0", 88) { Minimum = 0, Maximum = 999999, Value = 0 };
    private readonly Grid typeRow, dataRow;
    private readonly TextBlock primaryLabel = new() { Classes = { "dim" }, Text = "Title", VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock secondaryLabel = new() { Classes = { "dim" }, Text = "SubTitle", VerticalAlignment = VerticalAlignment.Center };
    private bool showingMusic, loading, dirty;
    private int activeIndex = -1;

    public RegionsDialog(uint mapId, string mapName, ImmutableArray<MapRegion> initialRegions, ImmutableArray<MusicRegion> initialMusic,
        (int X, int Y) defaultCell, CellRect? selection, Action<int, int> focusCell,
        IReadOnlyList<string>? clientSounds = null, Action<string>? previewSound = null, Action? stopPreview = null)
        : base($"Map & music regions — {mapName} (Map {mapId})", "Cancel")
    {
        this.mapId = mapId;
        this.defaultCell = defaultCell;
        this.selection = selection;
        this.focusCell = focusCell;
        soundFiles = clientSounds is { Count: > 0 } ? [.. clientSounds] : [];
        this.previewSound = previewSound;
        Closed += (_, _) => stopPreview?.Invoke();
        regions = [.. initialRegions];
        music = [.. initialMusic];
        regionTypes = BuildTypeList(initialRegions);
        typeBox = new() { Width = 236, ItemsSource = regionTypes.Select(t => t.Name).ToArray(), SelectedIndex = 0 };
        Fit(640);

        (primarySoundTools, secondarySoundTools) = (BuildSoundTools(primaryText), BuildSoundTools(secondaryText));
        WireDirtyTracking();
        mapTab.Click += (_, _) => SwitchTab(musicMode: false);
        musicTab.Click += (_, _) => SwitchTab(musicMode: true);
        list.SelectionChanged += (_, _) => OnSelectionChanged();

        typeRow = FormLine("Region type", typeBox);
        dataRow = FormLine("Data0 / Font ID", dataBox);
        var boundsRow = FormLine("X, Y, W, H", RowControls(xBox, yBox, wBox, hBox, UseSelectionButton()));
        var editor = new Border
        {
            Background = Colours.Well, BorderBrush = Colours.Edge, BorderThickness = new(1), CornerRadius = new(4),
            Padding = new(10), Margin = new(0, 4, 0, 0),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    typeRow, boundsRow,
                    CustomLine(primaryLabel, RowControls(primaryText, primarySoundTools)),
                    CustomLine(secondaryLabel, RowControls(secondaryText, secondarySoundTools)),
                    dataRow, BuildButtons(),
                },
            },
        };
        var tabs = new Border { Classes = { "segments" }, HorizontalAlignment = HorizontalAlignment.Left, Child = RowControls(mapTab, musicTab) };
        var note = new TextBlock
        {
            Classes = { "dim" }, FontSize = 11.5, TextWrapping = TextWrapping.Wrap,
            Text = "Saved in your project (.odmap) with Ctrl+Z undo. Nothing in the client's ini/region.ini or ini/MusicRegion.ini changes until you press Install.",
        };
        Page = new StackPanel { Spacing = 8, Children = { tabs, list, editor, note } };
        Action("Apply to project", SaveAndClose, enter: true);
        RefreshList(0);
    }

    private static (int Type, string Name)[] BuildTypeList(ImmutableArray<MapRegion> initial)
    {
        var known = BaseRegionTypes.Select(t => t.Type).ToHashSet();
        var extras = initial.Select(r => r.RegionType).Distinct().Where(t => !known.Contains(t)).Order()
            .Select(t => (t, $"{t} — Custom Region {t}"));
        return [.. BaseRegionTypes, .. extras];
    }

    private void WireDirtyTracking()
    {
        void MarkDirty() { if (!loading) dirty = true; }
        typeBox.SelectionChanged += (_, _) => MarkDirty();
        primaryText.TextChanged += (_, _) => MarkDirty();
        secondaryText.TextChanged += (_, _) => MarkDirty();
        foreach (var box in (NumberBox[])[xBox, yBox, wBox, hBox, dataBox])
            box.ValueChanged += (_, _) => MarkDirty();
    }

    private StackPanel BuildSoundTools(TextBox target)
    {
        var pickBtn = new Button
        {
            Classes = { "tool" }, Content = "Pick ▾", Height = 25, Padding = new(8, 0),
            IsEnabled = soundFiles.Length > 0, [ToolTip.TipProperty] = "Pick an audio track from this client",
        };
        pickBtn.Click += (_, _) => ShowSoundPicker(pickBtn, target);
        var playBtn = new Button
        {
            Classes = { "tool" }, Content = "▶", Height = 25, Padding = new(8, 0),
            IsEnabled = previewSound is not null, [ToolTip.TipProperty] = "Preview audio track",
        };
        playBtn.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(target.Text)) previewSound?.Invoke(target.Text.Trim()); };
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, IsVisible = false, Children = { pickBtn, playBtn } };
    }

    private void ShowSoundPicker(Control anchor, TextBox target)
    {
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        var filter = new TextBox { PlaceholderText = "Filter client audio (.mp3 / .wav)…", Width = 260 };
        var box = new ListBox { Width = 260, Height = 200, ItemsSource = soundFiles };
        filter.TextChanged += (_, _) =>
        {
            string q = filter.Text?.Trim() ?? "";
            box.ItemsSource = q.Length == 0 ? soundFiles
                : soundFiles.Where(s => s.Contains(q, StringComparison.OrdinalIgnoreCase)).ToArray();
        };
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is not string chosen) return;
            target.Text = chosen;
            flyout.Hide();
        };
        flyout.Content = new Border
        {
            Padding = new(8),
            Child = new StackPanel { Spacing = 6, Children = { filter, box } },
        };
        flyout.Opened += (_, _) => filter.Focus();
        flyout.ShowAt(anchor);
    }

    private Control UseSelectionButton()
    {
        var btn = new Button { Classes = { "tool" }, Content = "From selection", IsEnabled = selection is not null, Height = 24, Padding = new(8, 0) };
        btn.Click += (_, _) =>
        {
            if (selection is { } r)
                (xBox.Value, yBox.Value, wBox.Value, hBox.Value) = (r.Left, r.Top, Math.Max(1, r.Right - r.Left + 1), Math.Max(1, r.Bottom - r.Top + 1));
        };
        return btn;
    }

    private StackPanel BuildButtons() => RowControls(
        MakeBtn("Add zone", AddEntry), MakeBtn("Update selected", () => CommitRow(list.SelectedIndex, refresh: true)),
        MakeBtn("Focus cell", FocusSelected), MakeBtn("Delete", DeleteSelected));

    private static Button MakeBtn(string text, Action onClick)
    {
        var b = new Button { Classes = { "tool" }, Content = text, Height = 25, Padding = new(9, 0) };
        b.Click += (_, _) => onClick();
        return b;
    }

    private void SaveAndClose()
    {
        CommitPending();
        Finish(new RegionsResult(mapId, [.. regions], [.. music]));
    }

    private void CommitPending()
    {
        if (dirty && activeIndex >= 0)
            CommitRow(activeIndex, refresh: false);
    }

    private void OnSelectionChanged()
    {
        if (loading) return;
        CommitPending();
        LoadSelected();
    }

    private void SwitchTab(bool musicMode)
    {
        if (showingMusic == musicMode) return;
        CommitPending();
        showingMusic = musicMode;
        (mapTab.IsChecked, musicTab.IsChecked) = (!musicMode, musicMode);
        typeRow.IsVisible = dataRow.IsVisible = !musicMode;
        primarySoundTools.IsVisible = secondarySoundTools.IsVisible = musicMode;
        primaryLabel.Text = musicMode ? "Music track" : "Title";
        secondaryLabel.Text = musicMode ? "Intro track" : "SubTitle";
        RefreshList(0);
    }

    private void RefreshList(int selectIdx)
    {
        loading = true;
        string[] rows = showingMusic
            ? [.. music.Select(m => $"[{m.Section}] ({m.X}, {m.Y}) {m.Width}×{m.Height}  →  {m.PrimaryTrack}")]
            : [.. regions.Select(r => $"[{r.KindName}] ({r.X}, {r.Y}) {r.Width}×{r.Height}  ·  {r.DisplayLabel}")];
        list.ItemsSource = rows;
        list.SelectedIndex = rows.Length == 0 ? -1 : Math.Clamp(selectIdx, 0, rows.Length - 1);
        loading = false;
        if (rows.Length == 0)
        {
            loading = true;
            activeIndex = -1;
            (xBox.Value, yBox.Value, wBox.Value, hBox.Value) = (defaultCell.X, defaultCell.Y, 30, 30);
            (primaryText.Text, secondaryText.Text) = ("", "");
            dirty = false;
            loading = false;
            return;
        }
        LoadSelected();
    }

    private void LoadSelected()
    {
        int idx = list.SelectedIndex;
        loading = true;
        activeIndex = idx;
        if (showingMusic && (uint)idx < (uint)music.Count)
        {
            var m = music[idx];
            (xBox.Value, yBox.Value, wBox.Value, hBox.Value) = (m.X, m.Y, m.Width, m.Height);
            (primaryText.Text, secondaryText.Text) = (m.Tracks.FirstOrDefault() ?? "", m.TitleMusic ?? "");
        }
        else if (!showingMusic && (uint)idx < (uint)regions.Count)
        {
            var r = regions[idx];
            int tIdx = Array.FindIndex(regionTypes, t => t.Type == r.RegionType);
            typeBox.SelectedIndex = tIdx >= 0 ? tIdx : 0;
            (xBox.Value, yBox.Value, wBox.Value, hBox.Value, dataBox.Value) = (r.X, r.Y, r.Width, r.Height, r.Data0);
            (primaryText.Text, secondaryText.Text) = (r.Title == "none" ? "" : r.Title, r.SubTitle == "none" ? "" : r.SubTitle);
        }
        dirty = false;
        loading = false;
    }

    private void AddEntry()
    {
        CommitPending();
        if (showingMusic)
        {
            music.Add(BuildMusic($"Region_{mapId}_{music.Count + 1}"));
            RefreshList(music.Count - 1);
        }
        else
        {
            regions.Add(BuildRegion());
            RefreshList(regions.Count - 1);
        }
    }

    private void CommitRow(int idx, bool refresh)
    {
        if (showingMusic && (uint)idx < (uint)music.Count)
        {
            music[idx] = BuildMusic(music[idx].Section, music[idx]);
            dirty = false;
            if (refresh) RefreshList(idx);
        }
        else if (!showingMusic && (uint)idx < (uint)regions.Count)
        {
            regions[idx] = BuildRegion(regions[idx]);
            dirty = false;
            if (refresh) RefreshList(idx);
        }
    }

    private void DeleteSelected()
    {
        int idx = list.SelectedIndex;
        dirty = false;
        if (showingMusic && (uint)idx < (uint)music.Count) { music.RemoveAt(idx); RefreshList(idx); }
        else if (!showingMusic && (uint)idx < (uint)regions.Count) { regions.RemoveAt(idx); RefreshList(idx); }
    }

    private void FocusSelected() => focusCell(Int(xBox, 0) + Int(wBox, 2) / 2, Int(yBox, 0) + Int(hBox, 2) / 2);

    private MapRegion BuildRegion(MapRegion? prev = null)
    {
        int rType = regionTypes[Math.Clamp(typeBox.SelectedIndex, 0, regionTypes.Length - 1)].Type;
        string t1 = string.IsNullOrWhiteSpace(primaryText.Text) ? "none" : primaryText.Text.Trim();
        string t2 = string.IsNullOrWhiteSpace(secondaryText.Text) ? "none" : secondaryText.Text.Trim();
        return new(mapId, rType, Int(xBox, 0), Int(yBox, 0), Math.Max(0, Int(wBox, 0)), Math.Max(0, Int(hBox, 0)),
            t1, t2, Int(dataBox, 0), prev?.Data1 ?? 0, prev?.Data2 ?? 0, prev?.Data3 ?? 0, prev?.Extra1 ?? "none", prev?.Extra2 ?? "none");
    }

    private MusicRegion BuildMusic(string section, MusicRegion? prev = null)
    {
        string track = string.IsNullOrWhiteSpace(primaryText.Text) ? "sound/bgm_city.mp3" : primaryText.Text.Trim();
        string? intro = string.IsNullOrWhiteSpace(secondaryText.Text) ? null : secondaryText.Text.Trim();
        ImmutableArray<string> tracks = prev is { Tracks.Length: > 1 } ? [track, .. prev.Tracks.Skip(1)] : [track];
        int titleTime = intro is null ? 0 : (prev is { TitleMusicTime: > 0 } ? prev.TitleMusicTime : 30);
        return new(section, mapId, Int(xBox, 0), Int(yBox, 0), Math.Max(1, Int(wBox, 30)), Math.Max(1, Int(hBox, 30)),
            intro, tracks, titleTime, prev?.TrackTimes ?? default, prev?.DelayTime ?? 5, prev?.ExtraLines ?? default);
    }

    private static int Int(NumberBox box, int def) => (int)Math.Clamp(box.Value ?? def, 0m, 999999m);

    private static StackPanel RowControls(params Control[] items)
    {
        var s = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        s.Children.AddRange(items);
        return s;
    }

    private static Grid FormLine(string label, Control field) =>
        CustomLine(new TextBlock { Classes = { "dim" }, Text = label, VerticalAlignment = VerticalAlignment.Center }, field);

    private static Grid CustomLine(Control label, Control field)
    {
        Grid.SetColumn(field, 1);
        return new Grid { ColumnDefinitions = new("104,*"), Children = { label, field } };
    }
}
