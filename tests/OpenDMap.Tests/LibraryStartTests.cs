using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

public class LibraryStartTests
{
    [Theory, InlineData(TinyKind.Json, 1006), InlineData(TinyKind.Twins, 1004), InlineData(TinyKind.Packed, 1006),
        InlineData(TinyKind.NoList, 1004)]
    public void A_new_map_has_a_version_the_client_knows(TinyKind kind, int version)
    {
        using var tiny = new TinyClient(kind);
        var facts = Library.Gather(tiny.Open(), null, Stop).Facts;
        Assert.Equal(TinyClient.NewestVersion(kind), facts.NewestVersion);
        Assert.Equal(version, facts.NewMapVersion);
        Assert.Equal(version, DMapFile.NewHead(facts.NewMapVersion).Version);
    }

    /// <summary>Every map of version 1006 waits for the library, so one bad file must not stop it.</summary>
    [Fact]
    public void A_damaged_archive_is_skipped()
    {
        using var tiny = new TinyClient(TinyKind.Packed);
        tiny.Write("map/map/plain.7z", tiny.Read("map/map/plain.7z")[..100]);
        var client = tiny.Open();
        Assert.Throws<GameFileException>(() => client.ReadMap("map/map/plain.7z"));
        Assert.Equal(1006, Library.Gather(client, null, Stop).Facts.NewestVersion);
    }

    [Fact]
    public void A_thing_on_the_map_has_its_library_item()
    {
        foreach (var (thing, kind, table, name) in ((MapThing, LibraryKind, string, string)[])
        [
            (TinyClient.Picture("Tree", 1, 2), LibraryKind.Picture, "ani/test.ani", "Tree"),
            (new SceneObject { File = new(260, "map/scene/a.scene") }, LibraryKind.Scene, "", "map/scene/a.scene"),
            (new EffectObject { Name = new(64, "fire") }, LibraryKind.Effect, "", "fire"),
            (new SoundObject { File = new(260, "sound/a.wav") }, LibraryKind.Sound, "", "sound/a.wav"),
            (new Exit(1, 2, 3), LibraryKind.Exit, "", "Exit"),
        ])
            Assert.Equal(new(kind, table, name, 0, thing), LibraryItem.Of(thing));
        Assert.Null(LibraryItem.Of(new BackgroundObject()));
    }
}
