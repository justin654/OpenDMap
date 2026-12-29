using OpenDMap.Client;
using OpenDMap.Editing;

namespace OpenDMap.Tests;

/// <summary>The textures and grounds of a made-up client.</summary>
internal static class TextureHelpers
{
    public const string Folder = "data/map/puzzle/";

    public static readonly OwnThing Snow = new(OwnKind.Texture, "snow", [$"{Folder}odm/00000000000000aa.dds"]),
        Logo = new(OwnKind.Picture, "logo", [$"{Folder}odm/00000000000000bb.dds"]),
        Statue = new(OwnKind.Object, "statue", [$"{Folder}odm/00000000000000cc.dds"], "ani/odm-00000000000000dd.json");

    public static TextureLibrary Gather(GameClient client) => TextureLibrary.Gather(client, null, Stop);
    public static MapState State(GameClient client, string map) => MapState.From(client.ReadMap(TinyClient.FileOf(TinyKind.Json, map))!);
    public static PaintBase Base(GameClient client, string map, int pieceSize) => PaintBase.Of(State(client, map), client, pieceSize)!;
}
