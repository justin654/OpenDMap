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
    private readonly Func<byte[]>? makeMinimap;
    /// <summary>The map as it was when the dialog opened, so that what is shown is what is written.</summary>
    private readonly MapState state;
    private readonly Button zip, folder, server, again;
    private readonly CheckBox minimapBox;
    private readonly StackPanel shown = new();
    private FilePlan? plan;
    private byte[]? cachedMinimap;

    /// <summary>Asks for the place of a ZIP file (true) or for a folder. Tests answer here.</summary>
    internal Func<bool, Task<string?>> Pick { get; set; }
    /// <summary>Asks where to write the server's .DMap file.</summary>
    internal Func<Task<string?>> PickServer { get; set; }

    public ExportDialog(MapProject project, GameClient client, Task<IReadOnlyList<Finding>> findings, Action<Finding>? goTo = null,
        Func<byte[]>? makeMinimap = null)
        : base($"Export {project.Info.Name}", "Close", client.Root)
    {
        this.project = project;
        this.client = client;
        this.makeMinimap = makeMinimap;
        state = project.Editor.State;
        Pick = PickPlace;
        PickServer = PickServerPlace;
        Width = 620;
        Height = 560;
        MinWidth = 480;
        MinHeight = 320;
        uint[] mapIds = MinimapPlan.MapIdsFor(project, client);
        minimapBox = new CheckBox
        {
            Name = "MinimapCheck",
            Content = $"Include in-game minimap radar (ani/MiniMap + {mapIds.FirstOrDefault()}.dds)",
            IsVisible = makeMinimap is not null && mapIds.Length > 0,
            IsChecked = makeMinimap is not null && mapIds.Length > 0 && project.Info.Kind != ProjectKind.Change,
            Margin = new(0, 0, 0, 10),
        };
        minimapBox.IsCheckedChanged += async (_, _) => await MakePlan();
        var check = new FindingsView(findings);
        if (goTo is not null)
            check.Picked += goTo;
        var content = new StackPanel();
        if (minimapBox.IsVisible)
            content.Children.Add(minimapBox);
        content.Children.Add(shown);
        content.Children.Add(Heading("Check"));
        content.Children.Add(check);
        Page = new ScrollViewer { Content = content };
        zip = Action("As a ZIP file…", () => Export(true), enter: true);
        folder = Action("Into an empty folder…", () => Export(false));
        server = Action("Server .DMap…", ExportServer);
        again = Action("Look again", MakePlan);
        zip.IsEnabled = folder.IsEnabled = server.IsEnabled = again.IsVisible = false;
        Opened += async (_, _) => await MakePlan();
    }

    private async Task MakePlan()
    {
        bool withMinimap = minimapBox.IsVisible && minimapBox.IsChecked == true;
        plan = await Run(state.Paint is null ? "Looking…" : "Making the pictures…", (part, stop) =>
        {
            var found = Planner.ForExport(project, state, client, part, stop);
            if (withMinimap && makeMinimap is not null)
            {
                try
                {
                    cachedMinimap ??= makeMinimap();
                }
                catch (Exception e) when (OpenDMap.Formats.FileProblems.Is(e))
                {
                    cachedMinimap = [];
                }
                found = MinimapPlan.AddToPlan(found, project, client, cachedMinimap, intoClient: false);
            }
            return found;
        });
        shown.Children.Clear();
        bool ready = plan is { Blockers.IsEmpty: true };
        zip.IsEnabled = folder.IsEnabled = ready;
        server.IsEnabled = plan is not null;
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

    private async Task ExportServer()
    {
        ShowMessage(null);
        if (await PickServer() is not { } place)
            return;
        string? done = await Run("Writing…", (_, _) =>
        {
            Exporter.ToServer(project, state, place);
            return place;
        }, writes: true);
        if (done is not null)
            ShowMessage($"Exported to {done}", wrong: false);
    }

    private async Task<string?> PickServerPlace()
    {
        var picked = await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "Export for a server", SuggestedFileName = project.Info.Name + ".DMap", DefaultExtension = "DMap",
            FileTypeChoices = [new("Map") { Patterns = ["*.DMap"] }], ShowOverwritePrompt = true,
        });
        if (picked is not null && picked.TryGetLocalPath() is null)
            ShowMessage("OpenDMap can't write there. Choose a folder on this computer.");
        return picked?.TryGetLocalPath();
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
