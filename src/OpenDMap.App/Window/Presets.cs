using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>Loads, saves, creates, edits, imports and exports user presets (prefabs and autotile kits).</summary>
internal sealed class Presets
{
    private readonly MainWindow window;
    private readonly string file;
    private readonly List<Preset> all;

    public Presets(MainWindow window, string file)
    {
        this.window = window;
        this.file = file;
        all = PresetStore.LoadOrEmpty(file);
        window.Things.Presets = [.. all];
        window.Things.PresetEditWanted += p => window.Commands.Run(() => Edit(p));
        window.Things.PresetDuplicateWanted += Duplicate;
        window.Things.PresetExportWanted += p => window.Commands.Run(() => Export(p));
        window.Things.PresetDeleteWanted += Delete;
        window.Things.AutoFindWanted += () => window.Commands.Run(AutoFind);
        window.Things.MakePresetWanted += () => window.Commands.Run(Make);
        window.Things.ImportPresetsWanted += () => window.Commands.Run(Import);
        window.Things.ExportPresetsWanted += () => window.Commands.Run(() => Export());
        window.Things.ClearPresetsWanted += () => window.Commands.Run(ClearAll);
        window.Things.AutoMakeWanted += item => window.Commands.Run(() => AutoMakeFromItem(item));
        window.PlaceOptions.EditWanted += () =>
        {
            if (window.Open?.Tools.Place.Preset is { } inHand)
                window.Commands.Run(() => Edit(inHand));
        };
    }

    public IReadOnlyList<Preset> All => all;

    public async Task Make()
    {
        var known = await TryLibrary();
        var map = window.Open;
        var selected = map?.Tools.Selected() ?? [];
        var pictures = map?.Thumbnails ?? window.Client?.Pictures;
        GameFiles? files = (GameFiles?)map?.Files ?? window.Client?.Files;
        if (await window.Dialogs.EditPreset(window,
            new(null, map?.State, selected, known, pictures, AutoMatcher(known), files: files)) is not { } created)
            return;
        Upsert(created);
        if (map is not null)
            window.ToolChoice.PlacePreset(created);
        window.Workspaces.Reveal(PanelKind.Library, open: true);
        window.Things.ShowPreset(created);
    }

    public async Task AutoMakeFromItem(LibraryItem seed)
    {
        if (window.Client is not { } openClient)
            return;
        var known = await TryLibrary();
        var map = window.Open;
        GameFiles files = (GameFiles?)map?.Files ?? openClient.Files;
        var pictures = map?.Thumbnails ?? openClient.Pictures;
        var draft = await Task.Run(() => AutoKitFinder.BuildForItem(seed, openClient.Files, files, known, map?.State));
        if (await window.Dialogs.EditPreset(window,
            new(draft, map?.State, [], known, pictures, AutoMatcher(known), isNew: true, files: files)) is not { } created)
            return;
        Upsert(created);
        if (map is not null)
            window.ToolChoice.PlacePreset(created);
        window.Workspaces.Reveal(PanelKind.Library, open: true);
        window.Things.ShowPreset(created);
    }

    public async Task AutoFind()
    {
        if (window.Client is not { } openClient)
            return;
        var known = await TryLibrary();
        var map = window.Open;
        GameFiles files = (GameFiles?)map?.Files ?? openClient.Files;
        var pictures = map?.Thumbnails ?? openClient.Pictures;
        var result = await window.Dialogs.AutoFindKits(window, new(openClient.Files, files, known, map?.State, pictures));
        if (result is null || result.Added.Count == 0)
            return;

        int addedCount = 0;
        Preset? lastAdded = null;
        foreach (var kit in result.Added)
        {
            string sig = KitSignature(kit);
            int existingIdx = all.FindIndex(p => p.Id == kit.Id || KitSignature(p) == sig);
            if (existingIdx >= 0)
            {
                lastAdded = all[existingIdx];
                continue;
            }
            all.Insert(addedCount, kit);
            addedCount++;
            lastAdded = kit;
        }
        Save();

        var toHold = result.TakeNow is { } wanted
            ? all.FirstOrDefault(p => p.Id == wanted.Id || KitSignature(p) == KitSignature(wanted)) ?? wanted
            : lastAdded;
        if (map is not null && toHold is not null)
            window.ToolChoice.PlacePreset(toHold);
        window.Workspaces.Reveal(PanelKind.Library, open: true);
        if (toHold is not null)
            window.Things.ShowPreset(toHold);
        window.Hint(addedCount == 0 ? "Those kits are already in Presets"
            : addedCount == 1 ? $"Added {toHold?.Name}" : $"Added {addedCount} autotile kits");
    }

    public async Task Edit(Preset existing)
    {
        var known = await TryLibrary();
        var map = window.Open;
        var selected = map?.Tools.Selected() ?? [];
        var pictures = map?.Thumbnails ?? window.Client?.Pictures;
        GameFiles? files = (GameFiles?)map?.Files ?? window.Client?.Files;
        if (files is not null)
            existing = AutoKitFinder.EnrichPreset(existing, files);
        if (await window.Dialogs.EditPreset(window,
            new(existing, map?.State, selected, known, pictures, AutoMatcher(known), files: files)) is not { } updated)
            return;
        Upsert(updated);
        if (map is not null)
            window.ToolChoice.PlacePreset(updated);
    }

    private async Task<Library?> TryLibrary()
    {
        if (window.Client is { } client)
            try
            {
                return await client.Library;
            }
            catch (Exception e) when (Problems.ForUser(e))
            {
            }
        return null;
    }

    private Func<LibraryItem, Preset>? AutoMatcher(Library? known)
    {
        if (window.Client is not { } openClient)
            return null;
        var mapState = window.Open?.State;
        GameFiles files = (GameFiles?)window.Open?.Files ?? openClient.Files;
        return seed => AutoKitFinder.BuildForItem(seed, openClient.Files, files, known, mapState);
    }

    private static string KitSignature(Preset p)
    {
        static string U(PresetUnit? u) => u is null || u.IsEmpty ? "-"
            : string.Join("+", u.Pieces.Select(x => x.Thing is CoverObject c
                ? $"{GameText.PathKey(c.Ani.Value)}:{GameText.PathKey(c.Key.Value)}" : x.Thing.ToString()));
        return $"{p.Kind}|{U(p.AlongY)}|{p.StepY}|{U(p.AlongX)}|{p.StepX}|{U(p.CornerTop)}|{U(p.CornerBottom)}|{U(p.Prefab)}";
    }

    public void Duplicate(Preset preset)
    {
        var copy = preset with { Id = Guid.NewGuid(), Name = $"{preset.Name} copy" };
        int idx = all.FindIndex(p => p.Id == preset.Id);
        if (idx >= 0)
            all.Insert(idx + 1, copy);
        else
            all.Insert(0, copy);
        Save();
        if (window.Open is not null)
            window.ToolChoice.PlacePreset(copy);
        window.Workspaces.Reveal(PanelKind.Library, open: true);
        window.Things.ShowPreset(copy);
        window.Hint($"Duplicated {copy.Name}");
    }

    public void Delete(Preset preset)
    {
        all.RemoveAll(p => p.Id == preset.Id);
        Save();
        if (window.Open?.Tools.Place.Preset?.Id == preset.Id)
            window.ToolChoice.Choose(ToolKind.Select);
        window.Hint($"Deleted {preset.Name}");
    }

    public async Task ClearAll()
    {
        if (all.Count == 0)
            return;
        int choice = await window.Dialogs.Choose(window, $"Delete all {all.Count} saved presets?", "Delete all", "Cancel");
        if (choice != 0)
            return;
        bool heldPreset = window.Open?.Tools.Place.Preset is not null;
        all.Clear();
        Save();
        if (heldPreset)
            window.ToolChoice.Choose(ToolKind.Select);
        window.Hint("Cleared all presets");
    }

    public async Task Import()
    {
        if (await window.Dialogs.PickImportPresets(window) is not { } path)
            return;
        var imported = await Task.Run(() => PresetStore.ImportFile(path));
        if (imported.Count == 0)
        {
            window.Hint("No presets in file");
            return;
        }
        foreach (var one in imported)
        {
            int idx = all.FindIndex(p => p.Id == one.Id);
            if (idx >= 0)
                all[idx] = one;
            else
                all.Add(one);
        }
        Save();
        window.Workspaces.Reveal(PanelKind.Library, open: true);
        window.Things.ShowPreset(imported[0]);
        window.Hint(imported.Count == 1 ? $"Imported {imported[0].Name}" : $"Imported {imported.Count} presets");
    }

    public async Task Export(Preset? single = null)
    {
        Preset[] list = single is not null ? [single] : [.. all];
        if (list.Length == 0)
        {
            window.Hint("No presets to export");
            return;
        }
        string suggested = single is not null ? single.Name : "OpenDMap-presets";
        if (await window.Dialogs.PickExportPresets(window, suggested) is not { } path)
            return;
        await Task.Run(() => PresetStore.ExportFile(path, list));
        window.Hint($"Exported to {Path.GetFileName(path)}");
    }

    internal void Upsert(Preset preset)
    {
        GameFiles? files = (GameFiles?)window.Open?.Files ?? window.Client?.Files;
        if (files is not null)
            preset = AutoKitFinder.EnrichPreset(preset, files);
        int idx = all.FindIndex(p => p.Id == preset.Id);
        if (idx >= 0)
            all[idx] = preset;
        else
            all.Insert(0, preset);
        Save();
    }

    private void Save()
    {
        PresetStore.Save(file, all);
        window.Things.Presets = [.. all];
    }
}
