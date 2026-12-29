using System.Text.Json;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>What crashed editors left behind.</summary>
public sealed partial class Autosave
{
    /// <summary>Autosaves of a crash and their locks, held so that a second editor can't offer or delete them too.</summary>
    private readonly Dictionary<string, FileStream> lost = [];

    /// <summary>The newest first. No other editor is offered them until this one closes.</summary>
    public IReadOnlyList<LostProject> Lost()
    {
        var found = new List<LostProject>();
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            foreach (string place in Places())
            {
                if (watched.Any(w => w.Older.Contains(place)) || !lost.ContainsKey(place) && !Take(place))
                    continue;
                if (!File.Exists(place + ".odmap"))
                {
                    if (Delete(place, lost[place])) // stopped before the first copy, or while deleting it
                        lost.Remove(place);
                    continue;
                }
                found.Add(Describe(place));
            }
        }
        return [.. found.OrderByDescending(l => l.When)];
    }

    private string[] Places()
    {
        try
        {
            return Directory.Exists(folder) ? [.. Directory.EnumerateFiles(folder).Where(IsOurs).Select(PlaceOf).Distinct()] : [];
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            return [];
        }

        static bool IsOurs(string file) => Path.GetFileName(file) is { Length: > 33 } name && name[32] == '-'
            && Guid.TryParseExact(name[..32], "N", out _);
    }

    /// <summary>False if its editor still runs.</summary>
    private bool Take(string place)
    {
        try
        {
            // to read only, which works on a full disk too
            lost[place] = new(place + ".lock", FileMode.OpenOrCreate, FileAccess.Read, FileShare.None);
            return true;
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            return false;
        }
    }

    private static LostProject Describe(string place)
    {
        string file = place + ".odmap";
        try
        {
            if (JsonSerializer.Deserialize<Note>(File.ReadAllBytes(place + ".json")) is { Name: not null } note)
                return new(file, note.Name, note.Time.ToLocalTime(), note.RealPath, note.RealHash);
        }
        catch (Exception e) when (FileProblems.OnDisk(e) || e is JsonException)
        {
            // the copy itself still knows its name
        }
        string name = "a map";
        try
        {
            name = ProjectFile.Unpack(ProjectFile.Load(file), name).Info.Name;
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            // it can still be thrown away
        }
        return new(file, name, File.GetLastWriteTime(file), null, null);
    }

    public void Discard(LostProject lost)
    {
        string place = PlaceOf(lost.File);
        lock (gate)
            if ((this.lost.ContainsKey(place) || Take(place)) && Delete(place, this.lost[place]))
                this.lost.Remove(place);
    }
}
