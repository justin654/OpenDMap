using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>The ground and every thing on the map: whether its files are there, and whether it is on the map.</summary>
internal sealed class ThingChecks
{
    private readonly MapState state;
    private readonly SceneGrid scenes;
    private readonly CheckedFiles looked;
    private readonly Library? library;
    private readonly List<Finding> found = [];

    private ThingChecks(MapState state, SceneGrid scenes, CheckedFiles looked, Library? library)
    {
        this.state = state;
        this.scenes = scenes;
        this.looked = looked;
        this.library = library;
    }

    public static List<Finding> Of(MapState state, SceneGrid scenes, CheckedFiles looked, Library? library, CancellationToken stop)
    {
        var checks = new ThingChecks(state, scenes, looked, library);
        if (looked.GroundProblem("ground", state.Ground.Value) is { } problem)
            checks.found.Add(new(Severity.Problem, state.Paint is not null && !looked.Files.Has(state.Ground.Value)
                ? "This map's ground is missing." : problem, null, null, false));
        foreach (var item in state.All)
        {
            stop.ThrowIfCancellationRequested();
            checks.Check(item);
        }
        return checks.found;
    }

    private void Check(Placed item)
    {
        switch (item.Thing)
        {
            case Exit exit:
                Check(item, exit);
                break;
            case ServerSpawn { Kind: ServerSpawnKind.Npc } npc:
                if (!state.Places.Contains(npc.X, npc.Y))
                    Add(item, Severity.Problem, $"The NPC {npc.Name} is outside the map.", (npc.X, npc.Y));
                else if (SceneGrid.Seen(state.Cells, scenes, npc.X, npc.Y) is ({ IsBlocked: true }, var npcFromScene))
                    Add(item, Severity.Hint, npcFromScene
                        ? $"A building or bridge blocks the cell of NPC {npc.Name}."
                        : $"The NPC {npc.Name} stands on a blocked cell.", (npc.X, npc.Y));
                break;
            case CoverObject picture:
                Check(item, picture);
                break;
            case SceneObject scene:
                Check(item, scene);
                break;
            case EffectObject effect:
                if (library?.KnowsEffect(effect.Name.Value) == false)
                    AddFile(item, Severity.Hint, $"No list and no map of this client has the effect {effect.Name}.",
                        state.Places.CellAt(effect.X, effect.Y));
                CheckPoint(item, $"The effect {effect.Name}", effect.X, effect.Y);
                break;
            case SoundObject sound:
                if (!looked.Files.Has(sound.File.Value))
                    AddFile(item, Severity.Hint, $"The sound {sound.File} is missing.", state.Places.CellAt(sound.X, sound.Y));
                CheckPoint(item, $"The sound {sound.File}", sound.X, sound.Y);
                break;
            case BackgroundObject back:
                if (looked.GroundProblem("background", back.File.Value) is { } problem)
                    AddFile(item, Severity.Problem, problem, null);
                break;
        }
    }

    private void Check(Placed item, Exit exit)
    {
        if (!state.Places.Contains(exit.X, exit.Y))
            Add(item, Severity.Problem, "This exit is outside the map.", (exit.X, exit.Y));
        else if (SceneGrid.Seen(state.Cells, scenes, exit.X, exit.Y) is ({ IsBlocked: true }, var fromScene))
            Add(item, Severity.Problem, fromScene ? "A building or bridge blocks the cell of this exit."
                : "This exit is on a blocked cell.", (exit.X, exit.Y));
    }

    private void Check(Placed item, CoverObject picture)
    {
        if (looked.PictureProblem(picture.Ani.Value, picture.Key.Value) is { } problem)
            AddFile(item, Severity.Problem, problem, (picture.X, picture.Y));
        if (!IsOnMap(MapGeometry.Feet(picture)))
            Add(item, Severity.Hint, $"The picture {picture.Key} is outside the map.", (picture.X, picture.Y));
    }

    private void Check(Placed item, SceneObject scene)
    {
        var (file, noScene) = looked.Scene(scene.File.Value);
        if (noScene is not null)
            AddFile(item, Severity.Problem, noScene, (scene.X, scene.Y));
        var parts = file?.Parts ?? [];
        foreach (string problem in parts.Select(p => looked.PictureProblem(p.Ani.Value, p.Key.Value)).OfType<string>().Distinct())
            AddFile(item, Severity.Problem, $"In the scene {scene.File}: {problem}", (scene.X, scene.Y));
        bool isOnMap = parts.Count > 0 ? parts.Any(p => IsOnMap(MapGeometry.Feet(scene, p)))
            : IsOnMap(new(scene.X, scene.Y, scene.X, scene.Y));
        if (!isOnMap)
            Add(item, Severity.Hint, $"The scene {scene.File} is outside the map.", (scene.X, scene.Y));
    }

    private void CheckPoint(Placed item, string name, int x, int y)
    {
        if (x < 0 || y < 0 || x >= state.Places.PixelWidth || y >= state.Places.PixelHeight)
            Add(item, Severity.Hint, $"{name} is outside the map.", state.Places.CellAt(x, y));
    }

    private bool IsOnMap(Footprint feet) =>
        feet.Right >= 0 && feet.Bottom >= 0 && feet.Left < state.Places.Width && feet.Top < state.Places.Height;

    private void AddFile(Placed item, Severity severity, string text, (int, int)? cell)
    {
        looked.AboutFiles.Add(text);
        Add(item, severity, text, cell);
    }

    private void Add(Placed item, Severity severity, string text, (int, int)? cell) =>
        found.Add(new(severity, text, cell, item.Id, false));
}
