using System.Collections.Immutable;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// Puts files into a client and takes them out again; nothing else writes there. A finished new file is moved over the old one, so a game
/// file is always whole. Slow, for a background thread. Throws <see cref="GameFileException"/>.
/// </summary>
public sealed class Installer
{
    internal const string Folder = "OpenDMap";
    internal const string AccessDenied = "Windows doesn't let OpenDMap change this folder. "
        + "Start OpenDMap as administrator, or copy the game to another folder and open that copy.";
    internal const string OtherOpen = "Another OpenDMap is changing this client right now. Wait until it is done.";
    internal const string NotFinished = "The last install did not finish. Settle that first, under Installs.";
    internal const string Changed = "The client has changed. Look at the preview again.";

    private readonly GameClient client;
    private readonly InstallFolder folder;
    private readonly Reverter reverter;
    private InstallStore Store => folder.Store;

    /// <summary>For the tests: called after every step with its name, by several threads. What it throws ends the work there.</summary>
    internal Action<string> AfterStep { init => folder.AfterStep = value; }
    internal Func<long?> FreeSpace { init => folder.FreeSpace = value; }
    internal int AtOnce { init => folder.AtOnce = value; }

    /// <param name="open">
    /// The project open in this client: before files are taken out it takes what it needs of them. Then make the installer on the thread
    /// that edits.
    /// </param>
    public Installer(GameClient client, MapProject? open = null)
    {
        this.client = client;
        folder = new(client);
        reverter = new(client, folder, open);
    }

    /// <summary>Null if the folder can be written to.</summary>
    public string? NoAccess() => folder.NoAccess();

    public IReadOnlyList<string> Blockers(FilePlan plan)
    {
        if (NoAccess() is { } reason)
            return [reason];
        if (!Store.IsThere)
            return FindBlockers(plan); // a preview leaves nothing behind, so it doesn't make the folder for the lock
        using var held = Store.TakeLock();
        return held is null ? [OtherOpen] : FindBlockers(plan);
    }

    private List<string> FindBlockers(FilePlan plan)
    {
        var found = new List<string>();
        if (Store.Records().Any(InstallStore.IsUnfinished))
            found.Add(NotFinished);
        var written = plan.Files.Where(f => !f.There).ToList();
        found.AddRange(folder.InTheWay(written.Select(f => f.Path), written.Sum(f => (long)f.New.Length + (f.Old?.Length ?? 0))));
        if (found.Count == 0
            && ParallelWork.Map(plan.Files, folder.AtOnce, f => Planner.Same(folder.Present(f.Path), f.Old)).Contains(false))
            found.Add(Changed);
        return found;
    }

    /// <summary>If it fails, it puts the old files back at once and throws the reason. The caller has asked for the plan's Ticks.</summary>
    /// <param name="stop">Works until the first game file is touched; then nothing is left of the install.</param>
    /// <param name="keepOn">Called just before that; it may still throw an <see cref="OperationCanceledException"/>.</param>
    public InstallRecord Install(FilePlan plan, IProgress<double>? progress, CancellationToken stop, Action? keepOn)
    {
        if (plan.Blockers.Length > 0 || plan.Files.All(f => f.There))
            throw new GameFileException(plan.Blockers is [var blocker, ..] ? blocker : Planner.AlreadyThere);
        if (NoAccess() is { } noAccess)
            throw new GameFileException(noAccess);
        using var held = Store.TakeLock() ?? throw new GameFileException(OtherOpen);
        Store.CleanUp();
        if (FindBlockers(plan) is [var reason, ..])
            throw new GameFileException(reason);
        var record = NewRecord(plan);
        try
        {
            Write(plan, ref record, new(plan.Files.Length, progress), stop, keepOn);
            return record;
        }
        catch (OperationCanceledException) when (record.State == InstallState.Preparing)
        {
            UndoneAtOnce(record);
            throw;
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            throw new GameFileException(UndoneAtOnce(record) ? $"The install failed and the client is as it was before. {e.Message}"
                : $"The install failed, and the old files could not be put back yet. Try that under Installs. {e.Message}");
        }
    }

    private InstallRecord NewRecord(FilePlan plan)
    {
        var inUse = Store.InUse();
        InstalledFile File(PlannedFile file)
        {
            string hash = SafeFiles.Hash(file.New);
            // if we brought it, it counts as new: the last install that needs it takes it away
            string? old = !file.There ? file.Old is null ? null : SafeFiles.Hash(file.Old)
                : inUse.Contains(GameText.PathKey(file.Path)) ? null : hash;
            return new(file.Path, file.Role, old, hash);
        }
        DateTime now = DateTime.UtcNow, last = Store.Records().Select(r => r.When).DefaultIfEmpty().Max();
        now = now > last ? now : last.AddTicks(1); // the clock may have been put back
        return new(Store.NewId(plan.MapName), plan.ProjectId, plan.MapName, now, InstallState.Preparing,
            [.. ParallelWork.Map([.. plan.Files.OrderBy(f => f.Role)], folder.AtOnce, File)], plan.NewRow);
    }

    private void Write(FilePlan plan, ref InstallRecord record, InstallProgress bar, CancellationToken stop, Action? keepOn)
    {
        var current = record = Store.Save(record);
        // the list comes last: a crash leaves at worst a map that nobody lists
        PlannedFile[] all = [.. plan.Files.OrderBy(f => f.Role)], files = [.. all.Where(f => !f.There)];
        folder.Each(files.Where(f => f.Old is not null), f => f.Role, f =>
        {
            SafeFiles.Write(Store.Backup(current, f.Path), f.Old!);
            folder.AfterStep($"keep {f.Path}");
        }, stop);
        folder.Each(files, f => f.Role, f =>
        {
            SafeFiles.Write(Store.Target(f.Path) + InstallFolder.Half, f.New);
            folder.AfterStep($"write {f.Path}");
            bar.Add(InstallProgress.Written);
        }, stop);
        stop.ThrowIfCancellationRequested();
        keepOn?.Invoke();
        record = Store.Save(record with { State = InstallState.Started });
        folder.Each(files, f => f.Role, f =>
        {
            SafeFiles.Move(Store.Target(f.Path) + InstallFolder.Half, Store.Target(f.Path));
            folder.AfterStep($"move {f.Path}");
            bar.Add(InstallProgress.Moved);
        });
        SafeFiles.Retry(client.Refresh);
        folder.Each(all, f => f.Role, f =>
        {
            if (!Planner.Same(client.Read(f.Path), f.New))
                throw new GameFileException($"{f.Path} is not there as it was written.");
            bar.Add(f.There ? InstallProgress.WholeFile : InstallProgress.Checked);
        });
        if (plan.NewRow is { } row && !client.Maps.Contains(row))
            throw new GameFileException("The new number is not in the list of maps.");
        folder.AfterStep("look");
        record = Store.Save(record with { State = InstallState.Done });
    }

    private bool UndoneAtOnce(InstallRecord record)
    {
        try
        {
            if (record.State == InstallState.Preparing)
                Store.Discard(record);
            else if (reverter.CasesOf(record) is var files && files.All(f => f.Case != RevertCase.ChangedSince))
                reverter.PutBack(record, files);
            else
                return false; // someone else changed the same files; the user has to decide
            return true;
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            return false;
        }
        finally
        {
            folder.LookAgain();
        }
    }

    public RevertPlan PlanRevert(InstallRecord record) => reverter.Plan(record);

    /// <summary>If it fails halfway, it can be called again with a new plan.</summary>
    /// <param name="alsoChanged">The files changed since that go too.</param>
    public void Revert(RevertPlan plan, IReadOnlySet<string> alsoChanged, IProgress<double>? progress = null) =>
        reverter.Revert(plan, alsoChanged, progress);

    public IReadOnlyList<InstallRecord> History() => [.. Store.Records().Where(r => r.State != InstallState.Preparing)];

    /// <summary>An install that a crash cut off. Null too while another OpenDMap holds the lock.</summary>
    public InstallRecord? Unfinished()
    {
        try
        {
            if (!Store.IsThere)
                return null;
            using var held = Store.TakeLock();
            if (held is null)
                return null;
            Store.CleanUp();
            return Store.Records().FirstOrDefault(InstallStore.IsUnfinished);
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            return null;
        }
    }

    /// <summary>Closes it and leaves the client's files as they are. It can still be put back later.</summary>
    public void KeepAsIs(InstallRecord unfinished)
    {
        using var held = Store.TakeLock() ?? throw new GameFileException(OtherOpen);
        var record = Store.Current(unfinished);
        if (!InstallStore.IsUnfinished(record))
            return;
        Store.RemoveHalves(record);
        Store.Save(record with { State = InstallState.Done });
    }

    /// <summary>No other client has it, so a map that stands on it has to bring it along.</summary>
    internal static bool Brought(GameClient client, string ground)
    {
        try
        {
            return new Installer(client).History().Any(r => r.State != InstallState.Reverted
                && r.Files.Any(f => f.Role == FileRole.Ground && Planner.SamePath(f.Path, ground)));
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            return false;
        }
    }
}
