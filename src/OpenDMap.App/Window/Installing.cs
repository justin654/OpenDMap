using Avalonia.Controls;
using OpenDMap.Editing;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>Checks the open map, exports it, brings it into the client and takes it out again.</summary>
internal sealed class Installing(MainWindow window, MessageBar bar)
{
    private CancellationTokenSource stopChecks = new();
    private Window? checkWindow;

    /// <summary>Stops the check of the map and closes what is still shown about it.</summary>
    public void LetGoOfMap()
    {
        checkWindow?.Close();
        checkWindow = null;
        stopChecks.Cancel();
        stopChecks = new();
        bar.Hide();
    }

    /// <summary>Runs on the map as it is now.</summary>
    private Task<IReadOnlyList<Finding>> Findings(OpenMap map)
    {
        var (state, from, gathering, stop) = (map.State, window.Client!.Files, window.Client.Library, stopChecks.Token);
        var checking = Task.Run(async () =>
        {
            Library? known = null;
            try
            {
                known = await gathering.WaitAsync(stop);
            }
            catch (Exception e) when (Problems.ForUser(e) && !stop.IsCancellationRequested)
            {
                // then the one rule that needs the library is left out
            }
            // where this client has another map, nothing was there before
            var original = Planner.FromElsewhere(map.Project, from) ? null : map.Project.Original;
            return MapChecks.Run(state, original, map.Files, known, stop, map.Project.Info);
        });
        window.Projects.RunInBackground(() => Task.WaitAny(checking)); // before anything it reads from is closed
        return checking;
    }

    public Task Check()
    {
        if (window.Open is not { } map)
            return Task.CompletedTask;
        checkWindow?.Close();
        checkWindow = window.Dialogs.Check(window, Findings(map), finding =>
        {
            if (window.Open == map)
                GoTo(map, finding);
        });
        return Task.CompletedTask;
    }

    /// <summary>The thing may be gone by now; then it goes only to its place, which can lie far outside the map.</summary>
    private void GoTo(OpenMap map, Finding finding)
    {
        window.Finish();
        if (finding.Id is { } id && map.State.Find(id) is { } placed)
        {
            window.Layers.Show(placed.Thing);
            window.ToolChoice.Choose(ToolKind.Select);
            map.Editor.Selection = [id];
        }
        window.View.Focus();
        var places = map.State.Places;
        if (finding.Cell is var (x, y))
            window.View.LookAtCell(Math.Clamp(x, 0, places.Width - 1), Math.Clamp(y, 0, places.Height - 1));
    }

    public async Task Export()
    {
        if (window.Open is { } map)
        {
            var (scene, paint, files) = (map.Scene, map.State.Paint, map.Files);
            await window.Dialogs.Export(window, map.Project, window.Client!.Files, Findings(map), finding =>
            {
                if (window.Open == map)
                    GoTo(map, finding);
            }, () => MinimapMaker.MakeDds(scene, paint, files));
        }
    }

    public Task ExportForServer() => ExportForServerFrom(window);

    public async Task<string?> ExportForServerFrom(Window owner)
    {
        if (window.Open is not { } map || await window.Dialogs.PickServerMap(owner, map.Project.Info.Name) is not { } file)
            return null;
        if (owner == window)
            window.Hint("Exporting…", stay: true);
        var state = map.State;
        await Task.Run(() => Exporter.ToServer(map.Project, state, file));
        if (owner == window)
            window.Hint($"Exported as {Path.GetFileName(file)}");
        return file;
    }

    public async Task ExportPicture()
    {
        if (window.Open is { } map)
            await window.Dialogs.ExportPicture(window, map, window.View.Window, window.Layers.On);
    }

    public async Task Install()
    {
        if (window.Open is not { } map)
            return;
        var client = window.Client!;
        var (scene, paint, files) = (map.Scene, map.State.Paint, map.Files);
        switch (await window.Dialogs.Install(window, map.Project, client.Files, await window.Clients.Facts(), Findings(map), finding =>
        {
            if (window.Open == map)
                GoTo(map, finding);
        }, () => MinimapMaker.MakeDds(scene, paint, files)))
        {
            case InstallResult.WantsCopy: await window.Projects.Copy(); break;
            case InstallResult.WantsExport: await Export(); break;
            case InstallResult.Installed:
                await window.Clients.ReadMapsAgain();
                map.Item ??= client.Maps.FirstOrDefault(m => m.IsFile(map.Project.Info.File));
                map.ReloadRegions();
                window.Maps.Open = map.Item;
                window.Properties.Refresh();
                bar.Show($"{map.Project.Info.Name} is in the client. Restart the game to see it.", "Put back", () => PutBack(map.Project));
                break;
        }
    }

    public async Task ShowInstalls()
    {
        if (!await window.Dialogs.Installs(window, window.Client!.Files, window.Open?.Project))
            return;
        bar.Hide(); // it may speak of what was just put back
        await window.Clients.ReadMapsAgain();
    }

    /// <summary>The last install of this project, at once if nothing was changed since; otherwise the list of installs asks.</summary>
    private async Task PutBack(MapProject project)
    {
        var installer = new Installer(window.Client!.Files, window.Open?.Project);
        bar.Hide();
        window.Hint("Putting the old files back…", stay: true);
        bool done = await Task.Run(() =>
        {
            if (installer.History().FirstOrDefault(r => r.ProjectId == project.Info.Id && r.State == InstallState.Done) is not { } last)
                return false;
            var plan = installer.PlanRevert(last);
            if (plan.Blocker is not null || plan.Files.Any(f => f.Case == RevertCase.ChangedSince))
                return false;
            installer.Revert(plan, new HashSet<string>());
            return true;
        });
        window.Hint(null);
        if (!done)
        {
            await ShowInstalls();
            return;
        }
        await window.Clients.ReadMapsAgain();
        window.Open?.ReloadRegions();
        window.Properties.Refresh();
        bar.Show($"{project.Info.Name} is put back in the client.");
    }
}
