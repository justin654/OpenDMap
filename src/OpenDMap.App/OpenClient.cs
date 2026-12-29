using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>The client that is open, and what is gathered from it in the background from the first moment on.</summary>
internal sealed class OpenClient : IDisposable
{
    private readonly CancellationTokenSource stop = new();

    /// <summary>Slow; for a background thread.</summary>
    public OpenClient(string folder)
    {
        Files = GameClient.Open(folder);
        Maps = MapItem.All(Files);
        Pictures = new(Files);
        Library = Task.Run(() => Editing.Library.Gather(Files, null, stop.Token));
        Textures = Task.Run(GatherTextures);
    }

    public GameClient Files { get; }
    /// <summary>The name of its folder.</summary>
    public string Name => Path.GetFileName(Path.TrimEndingDirectorySeparator(Files.Root)) is { Length: > 0 } name ? name : Files.Root;
    public List<MapItem> Maps { get; set; }
    /// <summary>Maps with lying pictures wait for it.</summary>
    public Task<Library> Library { get; }
    public Task<TextureLibrary> Textures { get; }
    /// <summary>For the lists, as long as no map is open.</summary>
    public Thumbnails Pictures { get; }

    private async Task<TextureLibrary> GatherTextures()
    {
        Library? maps = null;
        try
        {
            maps = await Library;
        }
        catch (Exception e) when (Problems.ForUser(e))
        {
            // then the maps are looked through once more
        }
        return TextureLibrary.Gather(Files, null, stop.Token, maps);
    }

    public void Stop() => stop.Cancel();

    /// <summary>Waits until nothing reads from the client any more; for a background thread.</summary>
    public void Dispose()
    {
        Stop();
        Pictures.Dispose();
        Task.WaitAny(Library);
        Task.WaitAny(Textures);
        Files.Dispose();
    }
}
