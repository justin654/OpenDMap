using Avalonia.Controls;
using Avalonia.Platform.Storage;
using OpenDMap.Editing;
using OpenDMap.Formats;

namespace OpenDMap.App;

/// <param name="ReplaceSelection">When true, packages the .scene into the project and replaces the selected map objects with it.</param>
public sealed record SceneBuildResult(SceneFile Scene, (int X, int Y) Anchor, bool ReplaceSelection);

/// <summary>Builds a Conquer Online .scene file (walkable bridge, stairs, platform, or building) from selected map objects &amp; cells.</summary>
public sealed class SceneDialog : Dialog
{
    private readonly MapState state;
    private readonly IReadOnlyList<Placed> selected;
    private readonly Func<string, SceneFile?>? readScene;
    private readonly string suggestedName;
    private readonly CheckBox areaBox;

    public SceneDialog(MapState state, IReadOnlyList<Placed> selected, string suggestedName, Func<string, SceneFile?>? readScene = null)
        : base("Make .scene from selection", "Cancel")
    {
        this.state = state;
        this.selected = selected;
        this.suggestedName = string.IsNullOrWhiteSpace(suggestedName) ? "custom_scene" : suggestedName;
        this.readScene = readScene;

        Fit(480);

        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        foreach (var p in selected)
            if (p.Thing is CoverObject c)
            {
                var f = MapGeometry.Feet(c);
                minX = Math.Min(minX, f.Left);
                minY = Math.Min(minY, f.Top);
                maxX = Math.Max(maxX, f.Right);
                maxY = Math.Max(maxY, f.Bottom);
            }
            else if (p.Thing is SceneObject s)
            {
                minX = Math.Min(minX, s.X);
                minY = Math.Min(minY, s.Y);
                maxX = Math.Max(maxX, s.X);
                maxY = Math.Max(maxY, s.Y);
            }

        int spanW = minX <= maxX ? maxX - minX + 1 : 1;
        int spanH = minY <= maxY ? maxY - minY + 1 : 1;

        areaBox = new CheckBox
        {
            Name = "IncludeAreaCheck",
            Content = Text($"Include full {spanW} × {spanH} cell bounding deck (Blocked, Heights & Ground types — ideal for walkable bridges and raised platforms)"),
            IsChecked = true,
            Margin = new(0, 8, 0, 8),
        };

        Page = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                Heading($"{selected.Count} selected {(selected.Count == 1 ? "object" : "objects")} ({spanW} × {spanH} cells)", first: true),
                Text("Compiles the selected pictures and the map's underlying cell heights and collision into a real Conquer .scene object.",
                    dim: true),
                areaBox,
            },
        };

        Action("Replace selection with .scene", () => BuildAndFinish(replace: true), enter: true);
        Action("Export .scene file…", ExportStandaloneAsync);
    }

    private void BuildAndFinish(bool replace)
    {
        try
        {
            var (scene, anchor) = SceneBuilder.Build(state, selected, readScene, includeArea: areaBox.IsChecked == true);
            Finish(new SceneBuildResult(scene, anchor, replace));
        }
        catch (Exception e) when (e is InvalidOperationException or GameFileException)
        {
            ShowMessage(e.Message);
        }
    }

    private async Task ExportStandaloneAsync()
    {
        ShowMessage(null);
        SceneFile built;
        try
        {
            (built, _) = SceneBuilder.Build(state, selected, readScene, includeArea: areaBox.IsChecked == true);
        }
        catch (Exception e) when (e is InvalidOperationException or GameFileException)
        {
            ShowMessage(e.Message);
            return;
        }

        var picked = await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "Save Conquer .scene file",
            SuggestedFileName = suggestedName + ".scene",
            DefaultExtension = "scene",
            FileTypeChoices = [new("Conquer scene") { Patterns = ["*.scene"] }],
            ShowOverwritePrompt = true,
        });
        if (picked?.TryGetLocalPath() is not { } path)
            return;

        byte[] bytes = built.Write();
        await Task.Run(() => UserFiles.SaveAtomic(path, bytes));
        ShowMessage($"Saved {Path.GetFileName(path)}", wrong: false);
    }
}
