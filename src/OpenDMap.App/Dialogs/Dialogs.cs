using Avalonia.Controls;
using Avalonia.Platform.Storage;
using OpenDMap.Client;
using OpenDMap.Editing;

namespace OpenDMap.App;

/// <summary>Everything the window asks the user. Tests answer in its place.</summary>
internal class Dialogs
{
    private static readonly FilePickerFileType Projects = new("OpenDMap project") { Patterns = ["*.odmap"] };
    private static readonly FilePickerFileType ServerMaps = new("Map") { Patterns = ["*.DMap"] };
    private static readonly FilePickerFileType Pictures = new("Pictures")
    {
        Patterns = ["*.png", "*.jpg", "*.jpeg", "*.gif", "*.bmp", "*.webp", "*.dds", "*.tga"],
    };

    /// <summary>The number of the button chosen, or -1.</summary>
    public virtual Task<int> Choose(Window owner, string text, params string[] buttons) => Ask.Choose(owner, text, buttons);
    public virtual Task<NewMap?> NewMap(Window owner, GameClient client, ClientFacts facts) =>
        new NewMapDialog(client, facts).ShowDialog<NewMap?>(owner);
    public virtual Task<(string Name, uint Number)?> CopyMap(Window owner, GameClient client, string from) =>
        new CopyMapDialog(client, from).ShowDialog<(string, uint)?>(owner);
    public virtual Task Export(Window owner, MapProject project, GameClient client, Task<IReadOnlyList<Finding>> findings) =>
        new ExportDialog(project, client, findings).ShowDialog(owner);
    public virtual Task<InstallResult> Install(Window owner, MapProject project, GameClient client, ClientFacts facts,
        Task<IReadOnlyList<Finding>> findings) =>
        new InstallDialog(project, client, facts, findings).ShowDialog<InstallResult>(owner);
    /// <summary>Gives true if something in the client changed. <paramref name="open"/> is the project that is open.</summary>
    public virtual Task<bool> Installs(Window owner, GameClient client, MapProject? open) =>
        new InstallsDialog(client, open).ShowDialog<bool>(owner);
    /// <summary>Which is null if the window was just closed.</summary>
    public virtual Task<(LostProject? Which, LostChoice Choice)> BringBack(Window owner, IReadOnlyList<LostProject> lost) =>
        new BringBackDialog(lost).ShowDialog<(LostProject?, LostChoice)>(owner);

    public virtual Task<ImportResult?> Import(Window owner, ImportDialog dialog) => dialog.ShowDialog<ImportResult?>(owner);
    /// <summary>The path of the .pul that was chosen.</summary>
    public virtual Task<string?> Background(Window owner, BackgroundDialog dialog) => dialog.ShowDialog<string?>(owner);

    /// <summary>Stays open beside the map, so that one can go through the list. Gives the window, to close it with the map.</summary>
    public virtual Window? Check(Window owner, Task<IReadOnlyList<Finding>> findings, Action<Finding> goTo)
    {
        var dialog = new CheckDialog(findings);
        dialog.GoTo += goTo;
        dialog.Show(owner);
        return dialog;
    }

    public virtual async Task<string?> PickClient(Window owner, string? start)
    {
        var picked = await owner.StorageProvider.OpenFolderPickerAsync(new()
        {
            Title = "Pick the folder of a Conquer client", SuggestedStartLocation = await Folder(owner, start),
        });
        return picked is [var folder, ..] ? folder.TryGetLocalPath() : null;
    }

    public virtual async Task<string?> PickProject(Window owner)
    {
        var picked = await owner.StorageProvider.OpenFilePickerAsync(new() { Title = "Open a project", FileTypeFilter = [Projects] });
        return picked is [var file, ..] ? file.TryGetLocalPath() : null;
    }

    public virtual async Task<string?> PickSave(Window owner, string name, string? folder)
    {
        var picked = await owner.StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "Save the project", SuggestedFileName = name + ".odmap", DefaultExtension = "odmap", FileTypeChoices = [Projects],
            ShowOverwritePrompt = true, SuggestedStartLocation = await Folder(owner, folder),
        });
        return picked?.TryGetLocalPath();
    }

    public virtual async Task<string?> PickServerMap(Window owner, string name)
    {
        var picked = await owner.StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "Export for a server", SuggestedFileName = name + ".DMap", DefaultExtension = "DMap", FileTypeChoices = [ServerMaps],
            ShowOverwritePrompt = true,
        });
        return picked?.TryGetLocalPath();
    }

    public virtual async Task<IReadOnlyList<string>> PickPictures(Window owner)
    {
        var picked = await owner.StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "Import pictures", FileTypeFilter = [Pictures], AllowMultiple = true,
        });
        return [.. picked.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    private static async Task<IStorageFolder?> Folder(Window owner, string? path) =>
        path is null ? null : await owner.StorageProvider.TryGetFolderFromPathAsync(path);
}
