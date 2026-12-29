using System.Collections.Immutable;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>StillUsed: a file of ours that another install needs.</summary>
public enum RevertCase { PutBack, AlreadyBack, ChangedSince, StillUsed }
public sealed record RevertPlan(InstallRecord Record, ImmutableArray<(InstalledFile File, RevertCase Case)> Files, string? Blocker);

/// <summary>Takes an install out again.</summary>
/// <param name="open">As for <see cref="Installer"/>.</param>
internal sealed class Reverter(GameClient client, InstallFolder folder, MapProject? open)
{
    internal const string NewerFirst = "Put back the newer install first.";
    internal const string BackAlready = "This install is put back, and the older one too.";
    internal const string OwnMapStays = "The map was changed since and still needs these files. Tick it to put the old one back.";

    private readonly ImmutableArray<MapState> openStates = [.. open?.Editor.States ?? []];
    private InstallStore Store => folder.Store;

    /// <param name="ticked">The files changed since that go too. Null if nobody was asked yet.</param>
    public RevertPlan Plan(InstallRecord record, IReadOnlySet<string>? ticked = null)
    {
        record = Store.Current(record);
        // files of ours never change, so those that two maps share don't have to go in order
        var own = record.Files.Where(f => f.Role != FileRole.List && !OwnFiles.IsOurs(f.Path))
            .Select(f => GameText.PathKey(f.Path)).ToHashSet();
        var others = Store.Records().Where(r => r.Files.Any(f => own.Contains(GameText.PathKey(f.Path)))).ToList();
        string? order = others.Any(r => r.When > record.When && InstallStore.Counts(r)) ? NewerFirst
            : record.State == InstallState.Reverted && others.Any(r => r.When < record.When && !InstallStore.Counts(r))
            ? BackAlready : null;
        var cases = CasesOf(record);
        return new(record, cases, order ?? AlsoListed(record) ?? StoodOn(cases, ticked));
    }

    private string? AlsoListed(InstallRecord record)
    {
        if (record.NewRow is not { } row || record.Files.FirstOrDefault(f => f.Role == FileRole.List) is not { } list)
            return null;
        try
        {
            var before = MapList.Read(SafeFiles.Read(Store.Backup(record, list.Path)), IsJson(list.Path));
            var now = folder.Present(list.Path) is { } present ? MapList.Read(present, IsJson(list.Path)) : [];
            var added = now.Except(before).FirstOrDefault(r => r != row && Planner.SameMap(r.File, row.File));
            return added is null ? null : $"The list of maps also names this map under the number {added.Id}. Take out that row first.";
        }
        catch (Exception e) when (e is GameFileException or IOException)
        {
            return null; // a list that can't be read is shown as changed since
        }
    }

    /// <summary>What would be deleted can't go while a map that stays needs it. Reads all maps then.</summary>
    private string? StoodOn(ImmutableArray<(InstalledFile File, RevertCase Case)> cases, IReadOnlySet<string>? ticked)
    {
        bool Goes(InstalledFile file, RevertCase kind) =>
            kind == RevertCase.PutBack || kind == RevertCase.ChangedSince && ticked?.Contains(file.Path) == true;
        var going = cases.Where(f => f.File.Role < FileRole.Map && f.File.OldHash is null && Goes(f.File, f.Case))
            .Select(f => GameText.PathKey(f.File.Path)).ToHashSet();
        if (going.Count == 0)
            return null;
        folder.LookAgain();
        var own = cases.Where(f => f.File.Role == FileRole.Map).ToList();
        if (ticked is not null && own.Any(f => f.Case == RevertCase.ChangedSince && !ticked.Contains(f.File.Path)
            && folder.Present(f.File.Path) is { } present && Planner.Unpacked(present) is { } map
            && Needs(() => DMapFile.Read(map), going) is not null))
            return OwnMapStays;
        var (stays, why) = client.MapFiles.Where(m => !own.Any(o => o.Case != RevertCase.AlreadyBack && Planner.SameMap(o.File.Path, m)))
            .AsParallel().AsOrdered().WithDegreeOfParallelism(2).Select(m => (Map: m, Why: Needs(() => client.ReadMap(m), going)))
            .FirstOrDefault(m => m.Why is not null);
        return why is null ? null : $"The map {Path.GetFileNameWithoutExtension(stays)} {why}";
    }

    private string? Needs(Func<DMapFile?> read, HashSet<string> going)
    {
        try
        {
            if (read() is not { } map)
                return null;
            var state = MapState.From(map);
            var grounds = state.Layers.SelectMany(l => l.Items).Select(i => i.Thing).OfType<BackgroundObject>().Select(b => b.File.Value);
            if (grounds.Prepend(map.Ground.Value).Any(p => going.Contains(GameText.PathKey(p))))
                return "stands on this map's ground. Take that map out first.";
            var files = new StrictFiles(new WithoutPictures(client));
            var (needed, missing) = OwnFiles.Needed(state, files);
            files.ThrowIfOneWasInUse();
            // in a client a table can be an .ani
            return needed.Keys.Concat(missing).Any(p => going.Contains(p) || going.Contains(Path.ChangeExtension(p, ".ani")))
                ? "uses this map's pictures. Take that map out first." : null;
        }
        catch (GameFileException)
        {
            return null; // a broken map needs nothing
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            return $"can't be read now, and it may stand on this map's ground. {e.Message}";
        }
    }

    /// <summary>Which files belong to a map can be told without reading thousands of pictures.</summary>
    private sealed class WithoutPictures(GameFiles files) : GameFiles
    {
        public override bool Has(string path) => files.Has(path);
        public override byte[]? Read(string path) =>
            !path.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) ? files.Read(path) : files.Has(path) ? [] : null;
        public override byte[]? ReadStart(string path, int length) => files.ReadStart(path, length);
        public override string[]? Frames(string table, string key) => files.Frames(table, key);
    }

    public void Revert(RevertPlan plan, IReadOnlySet<string> alsoChanged, IProgress<double>? progress)
    {
        if (folder.NoAccess() is { } noAccess)
            throw new GameFileException(noAccess);
        using var held = Store.TakeLock() ?? throw new GameFileException(Installer.OtherOpen);
        var now = Plan(plan.Record, alsoChanged);
        if (now.Blocker is not null)
            throw new GameFileException(now.Blocker);
        if (!now.Files.SequenceEqual(plan.Files))
            throw new GameFileException(Installer.Changed);
        var files = now.Files.Where(f => f.Case == RevertCase.PutBack
            || f.Case == RevertCase.ChangedSince && alsoChanged.Contains(f.File.Path)).ToImmutableArray();
        long bytes = files.Where(f => f.File.OldHash is not null || f.Case == RevertCase.ChangedSince)
            .Sum(f => (long)(folder.Present(f.File.Path)?.Length ?? 0));
        if (folder.InTheWay(files.Select(f => f.File.Path), 2 * bytes).FirstOrDefault() is { } reason)
            throw new GameFileException(reason);
        foreach (var state in openStates)
            open!.BringFiles(state);
        try
        {
            PutBack(now.Record, files, progress);
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            throw new GameFileException($"Not everything could be put back. Try again under Installs. {e.Message}");
        }
        finally
        {
            folder.LookAgain();
        }
    }

    /// <summary>The list comes first, so that no list ever names a map that is gone.</summary>
    public ImmutableArray<(InstalledFile File, RevertCase Case)> CasesOf(InstallRecord record)
    {
        var inUse = Store.InUse(but: record);
        return [.. ParallelWork.Map([.. record.Files.OrderByDescending(f => f.Role)], folder.AtOnce, f => (f, CaseOf(record, f, inUse)))];
    }

    private RevertCase CaseOf(InstallRecord record, InstalledFile file, HashSet<string> inUse)
    {
        if (file.OldHash == file.NewHash)
            return RevertCase.AlreadyBack; // it was there before the install
        byte[]? present = folder.Present(file.Path);
        if (present is not null && inUse.Contains(GameText.PathKey(file.Path)))
            return RevertCase.StillUsed;
        string? hash = present is null ? null : SafeFiles.Hash(present);
        if (hash == file.NewHash)
            return RevertCase.PutBack;
        if (hash == file.OldHash)
            return RevertCase.AlreadyBack;
        if (file.Role == FileRole.List && present is not null && record.NewRow is { } row)
            try
            {
                return MapList.Remove(present, IsJson(file.Path), row) is null ? RevertCase.AlreadyBack : RevertCase.PutBack;
            }
            catch (GameFileException)
            {
                // not a list any more
            }
        return RevertCase.ChangedSince;
    }

    public void PutBack(InstallRecord record, ImmutableArray<(InstalledFile File, RevertCase Case)> files,
        IProgress<double>? progress = null)
    {
        files = [.. files.Where(f => f.Case is RevertCase.PutBack or RevertCase.ChangedSince)];
        // the backups are checked before the first change
        var old = files.Where(f => f.File.OldHash is not null)
            .ToDictionary(f => f.File.Path, f => SafeFiles.Read(Store.Backup(record, f.File.Path)));
        foreach (var (file, _) in files)
            if (old.TryGetValue(file.Path, out byte[]? kept) && SafeFiles.Hash(kept) != file.OldHash)
                throw new GameFileException($"The old {file.Path} that OpenDMap kept is damaged. Nothing was put back.");
        record = Store.Save(record with { State = InstallState.Reverting });
        var bar = new InstallProgress(files.Length, progress);
        folder.Each(files, f => f.File.Role, f =>
        {
            PutBack(record, f.File, f.Case, old.GetValueOrDefault(f.File.Path));
            bar.Add(InstallProgress.WholeFile);
        });
        Store.RemoveHalves(record);
        Store.Save(record with { State = InstallState.Reverted });
    }

    private void PutBack(InstallRecord record, InstalledFile file, RevertCase kind, byte[]? wanted)
    {
        byte[]? present = folder.Present(file.Path);
        if (kind == RevertCase.ChangedSince && present is not null)
        {
            string aside = SafeFiles.Inside(Path.Combine(Store.FolderOf(record), "after"), file.Path);
            while (File.Exists(aside))
                aside += "~";
            SafeFiles.Write(aside, present);
            folder.AfterStep($"put aside {file.Path}");
        }
        else if (file.Role == FileRole.List && record.NewRow is { } row && present is not null && SafeFiles.Hash(present) != file.NewHash)
            wanted = MapList.Remove(present, IsJson(file.Path), row) ?? present; // changed since, so only our row goes
        if (wanted is null)
            SafeFiles.Delete(Store.Target(file.Path));
        else
        {
            SafeFiles.Write(Store.Target(file.Path) + InstallFolder.Half, wanted);
            folder.AfterStep($"write old {file.Path}");
            SafeFiles.Move(Store.Target(file.Path) + InstallFolder.Half, Store.Target(file.Path));
        }
        folder.AfterStep($"put back {file.Path}");
    }

    private static bool IsJson(string list) => list.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
}
