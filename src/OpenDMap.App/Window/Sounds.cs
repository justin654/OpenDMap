using OpenDMap.Formats;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>Coordinates ambient map sound playback and one-shot sound auditioning in the editor window.</summary>
internal sealed class Sounds : IDisposable
{
    private readonly MainWindow window;
    private readonly SoundPlayer player = new();
    private bool playing;

    public Sounds(MainWindow window)
    {
        this.window = window;
        window.View.ViewChanged += Sync;
        player.SampleLoaded += () => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (playing) Sync(); });
    }

    public SoundPlayer Player => player;

    public bool Playing
    {
        get => playing;
        set
        {
            if (playing == value)
                return;
            playing = value;
            if (playing && !OperatingSystem.IsWindows())
                window.Hint("Sound playback is only supported on Windows");
            if (playing && window.Open?.HasAnyAudio == true)
                window.Layers.Show(MapLayers.Sounds);
            if (!playing)
                player.StopAll();
            Sync();
            if (playing)
                WarnIfMissingAudio();
            window.UpdateActs();
        }
    }

    private void WarnIfMissingAudio()
    {
        if (window.Open is not { } map)
            return;
        string? candidate = ActiveRegionTrack(map)
            ?? map.State.Objects.Select(p => p.Thing).OfType<SoundObject>().FirstOrDefault()?.File.Value;
        if (!string.IsNullOrWhiteSpace(candidate) && !map.Files.Has(candidate))
            window.Hint($"Audio files aren't in this client folder ({candidate})");
    }

    private string? ActiveRegionTrack(OpenMap map)
    {
        var (midX, midY) = window.View.Middle;
        var (cellX, cellY) = map.State.Places.CellAt(midX, midY);
        return map.MusicRegions.Where(r => r.ContainsCell(cellX, cellY)).MinBy(r => r.Area)?.PrimaryTrack;
    }

    public void Toggle() => Playing = !Playing;

    /// <summary>Re-evaluates which SoundObjects on the open map lie within hearing range of the current viewport center.</summary>
    public void Sync()
    {
        if (!playing || window.Open is not { } map)
        {
            player.StopMapSounds();
            return;
        }
        var (midX, midY) = window.View.Middle;
        var mapSounds = map.State.Objects
            .Concat(map.State.Layers.SelectMany(l => l.Items))
            .Where(p => p.Thing is SoundObject)
            .Select(p => (p.Id, (SoundObject)p.Thing));
        var ghostSounds = map.Tools.Preview.Ghosts
            .OfType<SoundObject>()
            .Select((s, i) => (-1000 - i, s));
        player.SetMapAudio(map.Files, mapSounds.Concat(ghostSounds), ActiveRegionTrack(map), midX, midY);
    }

    /// <summary>Auditions a single SoundObject immediately (e.g. from the Properties panel or when picking in the Library).</summary>
    public void Preview(SoundObject sound, bool toggleIfSame = false)
    {
        if (!OperatingSystem.IsWindows())
        {
            window.Hint("Sound playback is only supported on Windows");
            return;
        }
        var files = (Client.GameFiles?)window.Open?.Files ?? window.Client?.Files;
        if (files is null || string.IsNullOrWhiteSpace(sound.File.Value))
            return;
        if (!player.Preview(files, sound.File.Value, sound.Volume, toggleIfSame))
            window.Hint($"Can't play {Path.GetFileName(sound.File.Value)}");
    }

    public void StopPreview() => player.StopPreview();
    public void StopAll() => player.StopAll();

    public void Dispose() => player.Dispose();
}
