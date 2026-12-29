using System.Collections.Immutable;
using OpenDMap.Client;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.Tests;

/// <summary>Projects to install on made-up clients, and what must be true after it.</summary>
internal static class InstallHelpers
{
    public const int Number = 10000;

    public sealed record Work(ProjectInfo Info, MapState? Original, byte[]? OriginalMap, MapState State)
    {
        public Work Same(Guid? id = null) => this with { Info = Info with { Id = id ?? Info.Id } };
        public PlanSource Source(GameClient client)
        {
            client.Refresh();
            byte[] map = State.ToFile().Write();
            if (OriginalMap is not null && map.AsSpan().SequenceEqual(OriginalMap))
                map = OriginalMap;
            return new(Info, Original, OriginalMap, map, State, new LayeredFiles(client, State.Files));
        }
        public FilePlan Plan(GameClient client, int newest = 1006) =>
            Planner.ForInstall(Source(client), client, new(newest, true), new Installer(client).History());
        public FilePlan Export(GameClient client) => Planner.ForExport(Source(client), client);
    }

    public static Work Change(TinyClient tiny, GameClient client, string name = "plain", int blocked = 1) =>
        Change(client, tiny.FileOf(name), name, name switch { "plain" => 1002, "cave" => 1003, _ => null }, blocked);

    public static Work Change(GameClient client, string file, string name, uint? number, int blocked = 1)
    {
        byte[] data = client.Read(client.FindMap(file)!)!, map = PackedMap.IsPacked(data) ? PackedMap.Unpack(data) : data;
        var original = MapState.From(DMapFile.Read(map), client.Read($"map/map/{name}.OtherData"));
        return new(new(Guid.NewGuid(), ProjectKind.Change, name, file, number, 256), original, map, Block(original, blocked));
    }

    public static MapState Block(MapState state, int blocked)
    {
        var cells = state.Cells.Edit();
        cells[2, 2] = cells[2, 2] with { Blocked = (ushort)blocked };
        return state with { Cells = cells.Done() };
    }

    public static Work New(TinyKind kind, string name = "meadow", uint number = Number)
    {
        var map = TinyClient.Map(1004);
        string ground = $"map/puzzle/{name}.pul";
        var state = MapState.From(map) with
        {
            Ground = new(260, ground),
            Files = ImmutableDictionary<string, byte[]>.Empty.Add(ground, PieceGround.Create(5, 3, "ani/test.ani").Write()),
        };
        return new(new(Guid.NewGuid(), ProjectKind.New, name, $"map/map/{name}.dmap", number, 256), null, null, state);
    }

    public static Work Copy(TinyClient tiny, GameClient client, string name = "cave2", uint number = Number)
    {
        var cave = Change(tiny, client, "cave");
        return cave with { Info = new(Guid.NewGuid(), ProjectKind.Copy, name, tiny.FileOf(name), number, 256) };
    }

    public static MapState MapIn(GameClient client, string file) => MapState.From(client.ReadMap(file)!);
    public static int BlockedIn(TinyClient tiny, string file) =>
        DMapFile.Read(PackedMap.IsPacked(tiny.Read(file)) ? PackedMap.Unpack(tiny.Read(file)) : tiny.Read(file))[2, 2].Blocked;

    /// <summary>No row names a map that isn't there, and every map there is whole.</summary>
    public static void AssertListIsSound(TinyClient tiny)
    {
        string[] wrong = [];
        SafeFiles.Retry(() => // another file may be on its way just then
        {
            using var client = GameClient.Open(tiny.Folder);
            wrong = [.. client.Problems, .. client.Maps.Where(m => client.ReadMap(m.File) is null)
                .Select(m => $"{m.Id} names {m.File}, which is gone")];
        });
        Assert.Empty(wrong);
    }

    public static void Revert(Installer installer, InstallRecord record, params string[] also)
    {
        var plan = installer.PlanRevert(record);
        Assert.Null(plan.Blocker);
        installer.Revert(plan, also.ToHashSet());
    }

    public static string Refused(Action action) => Assert.Throws<GameFileException>(action).Message;

    public static InstallRecord Install(this Installer installer, FilePlan plan) => installer.Install(plan, null, default, null);
}
