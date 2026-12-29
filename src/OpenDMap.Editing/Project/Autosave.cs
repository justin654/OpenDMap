using System.Globalization;
using System.Text.Json;

namespace OpenDMap.Editing;

/// <summary>A project left behind by a crash. <paramref name="RealPath"/> is where the user had saved it, if ever.</summary>
public sealed record LostProject(string File, string Name, DateTime When, string? RealPath, string? RealHash);

/// <summary>
/// Keeps a copy of unsaved projects in a folder of its own. A copy is three files: .odmap; .json with where it belongs; .lock, held open
/// while its editor runs, so one that isn't held was left by a crash. Any thread may call it.
/// </summary>
public sealed partial class Autosave(string folder) : IDisposable
{
    private sealed class Watched(MapProject project, string? broughtBack)
    {
        public MapProject Project { get; } = project;
        /// <summary>Older copies, from a crash or from before "Save as". They stay until there is a newer one.</summary>
        public readonly List<string> Older = broughtBack is null ? [] : [broughtBack];
        public string? Home = project.Path;
        /// <summary>Its copy's path without the ending.</summary>
        public string? Place;
        public FileStream? Lock;
        public MapState? Seen, Written;
        public MapProject.OnDisk? WrittenFor;
        public long? FirstChange;
        public long LastChange;
        public long NotBefore = long.MinValue;
        public string? Problem;
    }

    private sealed record Note(string Name, DateTime Time, string? RealPath, string? RealHash);

    private readonly Lock gate = new();
    private readonly List<Watched> watched = [];
    private Timer? timer;
    private bool closed;
    private volatile string? problem;

    // for tests, which call SaveDue with a time of their own
    internal TimeSpan Every { get; init; } = TimeSpan.FromSeconds(1);
    internal TimeSpan Quiet { get; init; } = TimeSpan.FromSeconds(5);
    internal TimeSpan Longest { get; init; } = TimeSpan.FromSeconds(30);
    internal Func<long> Clock { get; init; } = () => Environment.TickCount64;
    internal Action<string>? Step { get; init; }

    /// <summary>Why the last autosave failed, in words that fit behind "Autosave failed: ".</summary>
    public string? Problem => problem;
    /// <summary>Raised on any thread.</summary>
    public event Action? ProblemChanged;

    /// <summary><paramref name="broughtBack"/> is deleted once it isn't needed any more.</summary>
    public void Watch(MapProject project, LostProject? broughtBack = null)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            watched.Add(new(project, broughtBack is null ? null : PlaceOf(broughtBack.File)));
            timer ??= new(_ => SaveDue(Environment.TickCount64), null, Every, Every);
        }
    }

    /// <summary>After "Don't save", or when closed with nothing unsaved.</summary>
    public void Forget(MapProject project)
    {
        lock (gate)
            foreach (var work in watched.Where(w => w.Project == project).ToList())
            {
                Remove(work);
                work.Lock?.Dispose();
                watched.Remove(work);
            }
        ReportProblem();
    }

    internal void SaveDue(long now)
    {
        if (!gate.TryEnter())
            return; // still writing since the last time
        try
        {
            if (closed)
                return;
            foreach (var work in watched)
                SaveIfDue(work, now, atOnce: false);
        }
        finally
        {
            gate.Exit();
        }
        ReportProblem();
    }

    private void ReportProblem()
    {
        string? now;
        lock (gate)
            now = watched.Select(w => w.Problem).FirstOrDefault(p => p is not null);
        if (Interlocked.Exchange(ref problem, now) != now)
            ProblemChanged?.Invoke(); // without the lock: a listener may wait for the window, and that for us
    }

    private void SaveIfDue(Watched work, long now, bool atOnce)
    {
        var (state, disk) = (work.Project.Editor.State, work.Project.Disk);
        if (!work.Project.Editor.Unsaved)
        {
            Remove(work);
            return;
        }
        if (ReferenceEquals(state, work.Written) && ReferenceEquals(disk, work.WrittenFor))
        {
            work.FirstChange = null;
            return;
        }
        if (work.FirstChange is null || !ReferenceEquals(state, work.Seen))
        {
            work.Seen = state;
            work.LastChange = now;
            work.FirstChange ??= now;
        }
        // after "Save as" the old copy would bring this work back to the file that was to stay as it is
        atOnce |= work.Home != disk?.Path && (work.Place is not null || work.Older.Count > 0);
        bool stillEditing = now - work.LastChange < Quiet.TotalMilliseconds && now - work.FirstChange < Longest.TotalMilliseconds;
        if (!atOnce && (now < work.NotBefore || stillEditing))
            return;
        work.FirstChange = null; // after a failure it counts as a new change, so it is tried again
        long begun = Clock();
        try
        {
            Write(work, state, disk);
            work.Written = state;
            work.WrittenFor = disk;
            work.Problem = null;
            RemoveOlder(work);
        }
        catch (Exception e) // on a timer's thread it would end the program, and the work with it
        {
            work.Problem = UserFiles.Why(e);
        }
        long took = Clock() - begun;
        work.NotBefore = now + took + 20 * took; // so a large project isn't written all the time
    }

    private void Write(Watched work, MapState state, MapProject.OnDisk? disk)
    {
        if (work.Home != disk?.Path)
        {
            // a new place, so that a copy and its note are always about the same file
            if (work.Place is { } old)
            {
                lost[old] = work.Lock!;
                work.Older.Add(old);
                work.Place = null;
                work.Lock = null;
            }
            work.Home = disk?.Path;
        }
        if (work.Place is null)
        {
            Directory.CreateDirectory(folder);
            string place = FreePlace(work.Project.Info.Id);
            work.Lock = new(place + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None);
            work.Place = place;
            Step?.Invoke("locked");
        }
        byte[] note = JsonSerializer.SerializeToUtf8Bytes(new Note(work.Project.Info.Name, DateTime.UtcNow, disk?.Path, disk?.Hash));
        // Without a copy the note comes first, later after: an old copy with a note about a newer file would replace that one without a
        // question.
        bool first = !File.Exists(work.Place + ".odmap");
        if (first)
            UserFiles.Replace(work.Place + ".json", note, s => Step?.Invoke("note " + s));
        work.Project.Write(state, work.Place + ".odmap", s => Step?.Invoke("copy " + s));
        if (!first)
            UserFiles.Replace(work.Place + ".json", note, s => Step?.Invoke("note " + s));
    }

    private string FreePlace(Guid project)
    {
        for (var time = DateTime.UtcNow; ; time = time.AddMilliseconds(1))
        {
            string place = Path.Combine(folder, $"{project:N}-{time.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)}");
            if (!File.Exists(place + ".lock") && !File.Exists(place + ".odmap"))
                return place;
        }
    }

    /// <summary>What can't be deleted now is tried again the next time.</summary>
    private void Remove(Watched work)
    {
        work.Written = null;
        work.WrittenFor = null;
        work.FirstChange = null;
        work.Problem = null;
        if (work.Place is { } place && Delete(place, work.Lock))
        {
            work.Place = null;
            work.Lock = null;
        }
        RemoveOlder(work);
    }

    private void RemoveOlder(Watched work) =>
        work.Older.RemoveAll(place => Delete(place, lost.GetValueOrDefault(place)) && (lost.Remove(place) || true));

    /// <summary>The .odmap goes first, so that a crash after that leaves nothing to offer; the lock goes last.</summary>
    private bool Delete(string place, FileStream? held)
    {
        if (!UserFiles.TryDelete(place + ".odmap"))
            return false;
        Step?.Invoke("copy deleted");
        foreach (string ending in (ReadOnlySpan<string>)[".json", ".odmap.tmp", ".json.tmp"])
            UserFiles.TryDelete(place + ending);
        Step?.Invoke("note deleted");
        held?.Dispose();
        UserFiles.TryDelete(place + ".lock");
        return true;
    }

    private static string PlaceOf(string file) => Path.Combine(Path.GetDirectoryName(file)!, Path.GetFileName(file).Split('.')[0]);

    /// <summary>What is still unsaved is written once more and stays for the next start, as after a crash.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (closed)
                return;
            closed = true;
            timer?.Dispose();
            foreach (var work in watched)
            {
                SaveIfDue(work, Environment.TickCount64, atOnce: true);
                work.Lock?.Dispose();
            }
            foreach (var held in lost.Values)
                held.Dispose();
        }
    }
}
