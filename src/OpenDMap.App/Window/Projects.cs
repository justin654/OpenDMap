using Avalonia.Controls;
using Avalonia.Threading;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>Opens, saves and closes projects, and sees to it that no unsaved work is lost.</summary>
internal sealed class Projects
{
    private readonly MainWindow window;
    private readonly Settings settings;
    private readonly Autosave autosave;
    private readonly MessageBar bar;
    /// <summary>Counts the maps asked for, so that a slow one doesn't replace a later one.</summary>
    private int asked;
    private CancellationTokenSource stopReading = new();
    private Task saving = Task.CompletedTask, behind = Task.CompletedTask;
    private bool offered;

    public Projects(MainWindow window, Settings settings, Autosave autosave, MessageBar bar)
    {
        this.window = window;
        this.settings = settings;
        this.autosave = autosave;
        this.bar = bar;
        autosave.ProblemChanged += () => Dispatcher.UIThread.Post(() =>
        {
            ToolTip.SetTip(window.ProblemText, autosave.Problem); // too long for the line
            window.ProblemText.IsVisible = autosave.Problem is not null;
        });
    }

    /// <summary>An .odmap passed on the command line before any client folder was open.</summary>
    public string? Pending { get; set; }
    /// <summary>The .odmap files opened or saved before, newest first.</summary>
    public IEnumerable<string> Before =>
        settings.Projects.Where(file => !file.Equals(window.Open?.Project.Path, StringComparison.OrdinalIgnoreCase));
    /// <summary>A map is being read; another one may still be picked instead.</summary>
    public bool Loading { get; private set; }
    /// <summary>All maps on their way, also those that aren't wanted any more: they still read from the client.</summary>
    public Task Reading { get; private set; } = Task.CompletedTask;
    /// <summary>A crash left something that wasn't brought back or thrown away.</summary>
    public bool AnyLost { get; private set; }

    /// <summary>Does this in the background, after everything given here before.</summary>
    public void RunInBackground(Action action) =>
        behind = behind.ContinueWith(_ => action(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

    public async Task Pick(MapItem item)
    {
        if (item == window.Open?.Item)
        {
            if (Loading && !window.Commands.AtWork)
                StopLoading();
            return;
        }
        if (window.Client is not { } from || window.Commands.Busy || !saving.IsCompleted)
        {
            window.Maps.Mark();
            if (window.Client is not null)
                window.Hint(ActList.StillBusy);
            return;
        }
        uint? number = window.Maps.NumberOf(item);
        if (!await Replace(item.Name, _ => MapProject.FromClient(from.Files, item.File, number, item.PieceSize, SortsLying()), item))
            return;
        string[] known = [.. settings.Projects];
        if (known.Length == 0)
            return;
        string? saved = await Task.Run(() => known.FirstOrDefault(p => File.Exists(p)
            && MapProject.TryInfo(p) is { Kind: ProjectKind.Change } info
            && GameText.PathKey(info.File) == GameText.PathKey(item.File)));
        if (saved is not null && window.Open is { Editor.Unsaved: false } open && open.Item == item)
            bar.Show($"Saved project: {Path.GetFileName(saved)}", "Open project", () => OpenPath(saved));
    }

    public async Task New()
    {
        var from = window.Client!.Files;
        if (await window.Dialogs.NewMap(window, from, await window.Clients.Facts()) is not { } wanted
            || !await Replace(wanted.Name, _ => MapProject.Create(from, wanted, SortsLying())))
            return;
        if (wanted.GroundOf is null)
            window.Layers.TurnOn(MapLayers.Grid); // there is nothing else to see yet
    }

    public async Task Copy()
    {
        var from = window.Client!.Files;
        if (window.Open?.Project is { } project && await window.Dialogs.CopyMap(window, from, project.Info.Name) is var (name, number))
            await Replace(name, _ => MapProject.CopyOf(from, project, name, number), holdsWork: true);
    }

    public async Task OpenFile()
    {
        if (await window.Dialogs.PickProject(window) is { } path)
            await OpenPath(path);
    }

    public async Task OpenPath(string path)
    {
        if (await Replace(Path.GetFileNameWithoutExtension(path), stop => MapProject.Open(path, SortsLying(), stop)))
            settings.OpenedProject(Path.GetFullPath(path));
    }

    internal Task<bool> OpenCreated(NewMap wanted, bool holdsWork = false) =>
        Replace(wanted.Name, _ => MapProject.Create(window.Client!.Files, wanted, SortsLying()), holdsWork: holdsWork);

    internal Task<bool> OpenClientMap(MapItem item, bool holdsWork = false)
    {
        uint? number = window.Maps.NumberOf(item);
        return Replace(item.Name, _ => MapProject.FromClient(window.Client!.Files, item.File, number, item.PieceSize, SortsLying()),
            item, holdsWork: holdsWork);
    }

    /// <summary>
    /// Offers what a crash left, one after another until one is taken or the user has seen enough. Only at the first client, or
    /// when asked for.
    /// </summary>
    public async Task OfferLost(bool again)
    {
        if (offered && !again)
            return;
        offered = true;
        IReadOnlyList<LostProject> lost;
        while ((lost = await Task.Run(autosave.Lost)).Count > 0)
        {
            var (which, choice) = await window.Dialogs.BringBack(window, lost);
            if (which is null || choice == LostChoice.Later)
                break;
            if (choice == LostChoice.ThrowAway)
                await Task.Run(() => autosave.Discard(which));
            else
            {
                await Replace(which.Name, stop => MapProject.BringBack(which, SortsLying(), stop), broughtBack: which);
                await behind; // from here on it is watched, so it isn't offered any more
                lost = await Task.Run(autosave.Lost);
                break;
            }
        }
        AnyLost = lost.Count > 0;
    }

    /// <summary>Waits for the client's maps if it is asked; for a background thread.</summary>
    private Func<bool> SortsLying()
    {
        var gathering = window.Client!.Library;
        return () => gathering.GetAwaiter().GetResult().Facts.SortsLying;
    }

    /// <summary>
    /// Opens a project in place of the present one, after asking for its unsaved changes. If that fails, the present one stays.
    /// <paramref name="make"/> runs in the background. With <paramref name="holdsWork"/> the new one has all unsaved changes of the
    /// present one, so nothing is lost and nothing is asked. Gives true if it is open.
    /// </summary>
    private async Task<bool> Replace(string name, Func<CancellationToken, MapProject> make, MapItem? item = null,
        LostProject? broughtBack = null, bool holdsWork = false)
    {
        int mine = ++asked;
        var stop = StopReading();
        Loading = true;
        if (window.FocusManager?.GetFocusedElement() is TextBox)
            window.View.Focus(); // now and not when the map is there: the user may be typing something else by then
        window.UpdateState();
        try
        {
            if (!holdsWork && !await MayLeave() || mine != asked || window.Client is not { Files: var from })
                return false;
            var left = window.Open?.State;
            window.ShowMessage($"Opening {name}…", "");
            OpenMap next;
            try
            {
                var opening = Task.Run(() => new OpenMap(from, make(stop), item));
                Reading = Task.WhenAll(Reading, opening);
                next = await opening;
            }
            catch (Exception e) when (Problems.ForUser(e))
            {
                if (mine == asked)
                    await window.SayWhy($"{name} can't be opened", e.GetBaseException().Message);
                return false;
            }
            if (!await IsStillWanted(mine, left))
            {
                RunInBackground(next.Dispose);
                return false;
            }
            Close();
            window.Hint(null);
            window.Show(next);
            RunInBackground(() => autosave.Watch(next.Project, broughtBack));
            return true;
        }
        finally
        {
            if (mine == asked)
                EndLoading();
        }
    }

    /// <summary>The present map could be changed after <paramref name="left"/>, while the next one was read. Then it asks again.</summary>
    private async Task<bool> IsStillWanted(int mine, MapState? left)
    {
        window.Finish(); // a field being typed in counts too
        while (mine == asked && window.Open is { } still && still.State != left)
        {
            left = still.State;
            if (await MayLeave())
                continue;
            window.Hint(null);
            return false;
        }
        return mine == asked;
    }

    /// <summary>The map on its way isn't wanted any more.</summary>
    public void StopLoading()
    {
        asked++;
        StopReading();
        if (!Loading)
            return;
        EndLoading();
        window.Hint(null);
        if (window.Open is null)
            window.Clients.ShowMapCount();
    }

    /// <summary>Stops reading the last map; the result is for the next one.</summary>
    private CancellationToken StopReading()
    {
        stopReading.Cancel();
        return (stopReading = new()).Token;
    }

    private void EndLoading()
    {
        Loading = false;
        window.Maps.Mark();
        window.UpdateState();
    }

    /// <summary>False if it wasn't saved. With <paramref name="elsewhere"/> it asks for a place even if there is one.</summary>
    public async Task<bool> Save(bool elsewhere)
    {
        if (window.Open is not { Project: var project })
            return false;
        window.Finish();
        if (await PlaceFor(project, elsewhere) is not { } path)
            return false;
        await Task.WhenAny(saving); // one after the other
        window.Hint("Saving…", stay: true);
        var writing = Task.Run(() => project.Save(path));
        saving = writing;
        int missing;
        try
        {
            missing = await writing;
        }
        catch (Exception e) when (Problems.ForUser(e))
        {
            window.Hint(null);
            await window.ShowInfo(e.Message);
            return false;
        }
        window.UpdateState();
        settings.OpenedProject(Path.GetFullPath(path));
        string lacks = missing == 0 ? "" : $", but {missing} of its files {(missing == 1 ? "is" : "are")} missing";
        window.Hint($"Saved as {Path.GetFileName(path)}{lacks}");
        return true;
    }

    /// <summary>Null if the user doesn't want to save it after all.</summary>
    private async Task<string?> PlaceFor(MapProject project, bool elsewhere)
    {
        if (!elsewhere && project.Path is { } same)
        {
            if (!await Task.Run(project.ChangedOnDisk))
                return same;
            switch (await window.Dialogs.Choose(window, "This project was changed by another program. Replace it?",
                "Replace it", "Save as…", "Cancel"))
            {
                case 0: return same;
                case 1: break;
                default: return null;
            }
        }
        string? path = await window.Dialogs.PickSave(window, project.Info.Name, Path.GetDirectoryName(project.Path));
        if (path is null || path.EndsWith(".odmap", StringComparison.OrdinalIgnoreCase))
            return path;
        path += ".odmap"; // the system's dialog didn't ask about this name
        return !File.Exists(path) || await window.Dialogs.Choose(window, $"{Path.GetFileName(path)} is already there. Replace it?",
            "Replace it", "Cancel") == 0 ? path : null;
    }

    /// <summary>Asks about unsaved changes. Gives false if the user wants to stay here.</summary>
    public async Task<bool> MayLeave()
    {
        window.Finish();
        if (window.Open is not { Editor.Unsaved: true } map)
            return true;
        return await window.Dialogs.Choose(window, $"Save the changes to {map.Project.Info.Name}?", "Save", "Don't save", "Cancel") switch
        {
            0 => await Save(elsewhere: false) && await MayLeave(), // it could be changed while it was written
            1 => true,
            _ => false,
        };
    }

    /// <summary>Unsaved work was asked about before. With <paramref name="forget"/> what the autosave has of it goes too.</summary>
    public void Close(bool forget = true)
    {
        if (window.Open is not { } old)
            return;
        window.LetGoOfMap();
        var work = window.Slow.Work;
        RunInBackground(() =>
        {
            Task.WaitAny(work);
            if (forget)
                autosave.Forget(old.Project);
            old.Dispose();
        });
    }

    /// <summary>The window has closed: closes the map and the client, and waits until all is written.</summary>
    public void End()
    {
        asked++;
        stopReading.Cancel();
        Task.WaitAny(saving);
        Close(forget: window.Commands.MayClose || window.Open?.Editor.Unsaved != true);
        window.Clients.Close();
        Task.WaitAny(behind);
        autosave.Dispose();
    }
}
