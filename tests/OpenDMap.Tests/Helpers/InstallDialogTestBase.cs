using Avalonia.Controls;
using OpenDMap.App;
using OpenDMap.Client;
using OpenDMap.Editing;

namespace OpenDMap.Tests;

/// <summary>What the export, install and installs windows are opened with.</summary>
public abstract class InstallDialogTestBase : IDisposable
{
    /// <summary>Exports go here.</summary>
    private readonly TestFolder folder = new();
    protected string In(string name) => folder.In(name);
    public void Dispose() => folder.Dispose();

    protected static MapProject Changed(GameClient client, TinyKind kind, string name = "cave", int blocked = 1)
    {
        string file = TinyClient.FileOf(kind, name);
        var project = MapProject.FromClient(client, file, client.Maps.FirstOrDefault(m => m.File == file)?.Id, 256, () => false);
        Block(project, blocked);
        return project;
    }

    protected static void Block(MapProject project, int value) =>
        project.Editor.Apply("Brush", s => CellEdits.Set(s, [(2, value)], new(CellField.Height, 7)));

    protected static MapProject New(GameClient client, TinyKind kind, string name = "meadow", uint number = 10000) =>
        MapProject.Create(client, new(name, number, 40, 30, 256, null, TinyClient.Facts(kind).NewMapVersion), () => false);

    protected static InstallRecord Installed(GameClient client, MapProject project, TinyKind kind, Installer? by = null)
    {
        by ??= new(client);
        return by.Install(Planner.ForInstall(project, project.Editor.State, client, TinyClient.Facts(kind), by.History()));
    }

    protected static MapProject Painted(TinyClient tiny, GameClient client)
    {
        var project = PaintedInstallHelpers.Paint(PaintedInstallHelpers.Open(tiny, client), client, PaintFixture.Road, 130, 130);
        return PaintedInstallHelpers.Paint(project, client, PaintFixture.Grass, 400, 390);
    }

    protected static (InstallDialog Dialog, Task<InstallResult> Result) Install(Window owner, MapProject project, GameClient client,
        TinyKind kind, Task<IReadOnlyList<Finding>>? findings = null, Installer? by = null)
    {
        var dialog = new InstallDialog(project, client, TinyClient.Facts(kind), findings ?? Findings.None);
        if (by is not null)
            dialog.Installer = by;
        return (dialog, dialog.ShowDialog<InstallResult>(owner));
    }
}
