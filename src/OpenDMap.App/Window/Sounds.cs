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
            if (playing && window.Open?.State.Objects.Any(p => p.Thing is SoundObject) == true)
                window.Layers.Show(MapLayers.Sounds);
            Sync();
            window.UpdateActs();
        }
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
            .Where(p => p.Thing is SoundObject)
            .Select(p => (p.Id, (SoundObject)p.Thing));
        var ghostSounds = map.Tools.Preview.Ghosts
            .OfType<SoundObject>()
            .Select((s, i) => (-1000 - i, s));
        player.SetMapSounds(map.Files, mapSounds.Concat(ghostSounds), midX, midY);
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

    public void StopAll() => player.StopAll();

    public void Dispose() => player.Dispose();
}
