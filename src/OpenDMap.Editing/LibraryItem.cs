using OpenDMap.Formats;

namespace OpenDMap.Editing;

public enum LibraryKind { Picture, Scene, Effect, Sound, Npc, Monster, Exit, Preset }

/// <summary>Something that can be placed. <paramref name="Example"/> is the most common way the client's maps place it.</summary>
public sealed record LibraryItem(LibraryKind Kind, string Table, string Name, int Uses, MapThing Example)
{
    public Preset? Preset { get; init; }

    /// <summary>The name without the folder and the ending of its file.</summary>
    public string Title => Kind switch
    {
        LibraryKind.Preset => Preset?.Name ?? Name,
        LibraryKind.Scene or LibraryKind.Sound => GameText.NameOf(Name),
        LibraryKind.Picture when Path.GetExtension(Name).ToLowerInvariant() is ".tga" or ".dds" or ".bmp" => GameText.NameOf(Name),
        _ => Name,
    };

    public static LibraryItem OfPreset(Preset preset) =>
        new(LibraryKind.Preset, "", preset.Id.ToString(), 0, new CoverObject()) { Preset = preset };

    /// <summary>Null for a background. Only pictures have a table.</summary>
    public static LibraryItem? Of(MapThing thing) => thing switch
    {
        CoverObject picture => new(LibraryKind.Picture, picture.Ani.Value, picture.Key.Value, 0, thing),
        SceneObject scene => new(LibraryKind.Scene, "", scene.File.Value, 0, thing),
        EffectObject effect => new(LibraryKind.Effect, "", effect.Name.Value, 0, thing),
        SoundObject sound => new(LibraryKind.Sound, "", sound.File.Value, 0, thing),
        ServerSpawn { Kind: ServerSpawnKind.Generator } mon =>
            new(LibraryKind.Monster, $"Monster #{mon.TypeOrLook}", mon.Name, 0, mon),
        ServerSpawn { Kind: ServerSpawnKind.Npc } npc =>
            new(LibraryKind.Npc, npc.TypeOrLook < 0 ? $"TerrainNpc #{-npc.TypeOrLook}" : $"NPC #{npc.TypeOrLook}", npc.Name, 0, npc),
        ServerSpawn sp =>
            new(LibraryKind.Npc, sp.Kind.ToString(), sp.Name, 0, sp),
        Exit => new(LibraryKind.Exit, "", "Exit", 0, thing),
        _ => null,
    };
}

/// <param name="SortsLying">The client sorts lying pictures itself.</param>
public sealed record ClientFacts(int NewestVersion, bool SortsLying)
{
    /// <summary>1006 if the client has such maps, else 1004, which every client can read.</summary>
    public int NewMapVersion => NewestVersion >= 1006 ? 1006 : 1004;
}
