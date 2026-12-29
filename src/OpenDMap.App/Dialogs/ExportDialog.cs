using Avalonia.Controls;
using Avalonia.Platform.Storage;
using OpenDMap.Client;
using OpenDMap.Editing;

namespace OpenDMap.App;

/// <summary>Shows what an export writes, and does it.</summary>
public sealed class ExportDialog : Dialog
{
    private readonly MapProject project;
    private readonly GameClient client;
    /// <summary>The map as it was when the dialog opened, so that what is shown is what is written.</summary>
    private readonly MapState state;
    private readonly Button zip, folder, again;
    private readonly StackPanel shown = new();
    private FilePlan? plan;

    /// <summary>Asks for the place of a ZIP file (true) or for a folder. Tests answer here.</summary>
    internal Func<bool, Task<string?>> Pick { get; set; }

    public ExportDialog(MapProject project, GameClient client, Task<IReadOnlyList<Finding>> findings)
        : base($"Export {project.Info.Name}", "Close", client.Root)
    {
        this.project = project;
        this.client = client;
        state = project.Editor.State;
        Pick = PickPlace;
        Width = 600;
        Height = 560;
        MinWidth = 480;
        MinHeight = 320;
        Page = new ScrollViewer { Content = new StackPanel { Children = { shown, Heading("Check"), new FindingsView(findings, 170) } } };
        zip = Action("As a ZIP file…", () => Export(true), enter: true);
        folder = Action("Into an empty folder…", () => Export(false));
        again = Action("Look again", MakePlan);
        zip.IsEnabled = folder.IsEnabled = again.IsVisible = false;
        Opened += async (_, _) => await MakePlan();
    }

    private async Task MakePlan()
    {
        plan = await Run(state.Paint is null ? "Looking…" : "Making the pictures…", (part, stop) =>
            Planner.ForExport(project, state, client, part, stop));
        shown.Children.Clear();
        bool ready = plan is { Blockers.IsEmpty: true };
        zip.IsEnabled = folder.IsEnabled = ready;
        again.IsVisible = !ready;
        if (plan is null)
            return;
        shown.Children.Add(Heading(ready ? "These files are written" : "This map can't be exported", first: true));
        foreach (string reason in plan.Blockers)
            shown.Children.Add(Text(reason));
        foreach (var files in plan.Files.GroupBy(f => f.Role))
            shown.Children.Add(FileRows.Of([.. files], files.Key, f => f.Path,
                f => $"{f.Why}, {Size(f.New.Length)}", Size(files.Sum(f => (long)f.New.Length))));
        if (!ready)
            return;
        shown.Children.Add(Heading("Notes"));
        foreach (string note in plan.Notes)
            shown.Children.Add(Note(note));
        if (plan.Files.Any(f => f.Role == FileRole.List))
            shown.Children.Add(Note("The list of maps belongs to this client. Don't put it into another one."));
        FocusAButton();
    }

    private async Task Export(bool asZip)
    {
        ShowMessage(null);
        if (plan is not { } files || await Pick(asZip) is not { } place)
            return;
        string? done = await Run("Writing…", (part, stop) =>
        {
            if (asZip)
                Exporter.ToZip(files, place, part, stop);
            else
                Exporter.ToFolder(files, place, part, stop);
            return place;
        }, writes: true, canStop: true);
        if (done is not null)
            ShowMessage($"Exported to {done}", wrong: false);
    }

    private async Task<string?> PickPlace(bool asZip)
    {
        IStorageItem? picked = asZip
            ? await StorageProvider.SaveFilePickerAsync(new()
            {
                Title = "Export as a ZIP file", SuggestedFileName = project.Info.Name + ".zip", DefaultExtension = "zip",
                FileTypeChoices = [new("ZIP file") { Patterns = ["*.zip"] }], ShowOverwritePrompt = true,
            })
            : (await StorageProvider.OpenFolderPickerAsync(new() { Title = "Pick an empty folder" })).FirstOrDefault();
        if (picked is not null && picked.TryGetLocalPath() is null)
            ShowMessage("OpenDMap can't write there. Choose a folder on this computer.");
        return picked?.TryGetLocalPath();
    }
}
