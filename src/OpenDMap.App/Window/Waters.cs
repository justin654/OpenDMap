using Avalonia.Controls;
using OpenDMap.Editing;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>Does what the foot of the layer Water asks for.</summary>
internal sealed class Waters
{
    private readonly MainWindow window;
    private readonly LayerPanel panel;
    /// <summary>A look that is still being chosen. The map shows it already.</summary>
    private (string Step, EditGroup Edit, GroundPaint Before)? trying;

    public Waters(LayerPanel panel, MainWindow window)
    {
        (this.panel, this.window) = (panel, window);
        panel.Water.LookChanged += Try;
        panel.Water.Done += Keep;
        panel.Water.Picture.Click += (_, _) => ShowPictures();
        panel.Water.Take.Click += (_, _) => window.Commands.Run(Take);
        panel.Water.DriftChanged += (across, down) =>
        {
            if (window.Open is { } map && WaterSky.Of(map.State, panel.GroundOf) is var (item, _))
                window.Backgrounds.SetRoll(item, across, down);
        };
    }

    public void Show()
    {
        if (window.Open is not { } map || panel.InHand != MapLayers.Water)
            return;
        var look = window.Painting.Water;
        var behind = WaterSky.Of(map.State, panel.GroundOf);
        var layer = map.State.Layers.FirstOrDefault(l => l.Items.Any(i => i.Id == behind?.Item))?.Info;
        string? still = behind is not null ? null : WaterSky.HasBackground(map.State) ? "Stands still" : "No background";
        panel.Water.Take.IsVisible = WhyNotTake() is null;
        panel.Water.Show(new(look, UsualOf(map, look), NameOf(look), layer, behind?.Ground, still), map.Thumbnails);
    }

    private static uint UsualOf(OpenMap map, PaintSource look) => map.Pixels?.ColourOf(look with { Tint = 0 }) ?? WaterEdits.Flat.Tint;

    private string NameOf(PaintSource look) => look.Paths is not [var path, ..] ? "No picture"
        : OwnFiles.IsOurs(path) ? window.Textures.NameOf(new(PaintKind.Texture, look.Paths)) : TextureLibrary.FamilyName(path);

    private void Try(string step, PaintSource look)
    {
        if (window.Open is not { } map)
            return;
        if (window.Slow.Runs)
        {
            window.Hint(ActList.StillBusy);
            Show();
            return;
        }
        if (map.State.Paint is not { Water: not null } paint)
        {
            window.Painting.LikeWater(look);
            return;
        }
        if (trying is not { Edit.IsOpen: true } now || now.Step != step)
            trying = now = (step, map.Editor.Begin(step, yields: true), paint);
        now.Edit.Apply(s => s with { Paint = WaterEdits.WithLook(now.Before, look) });
    }

    private void Keep()
    {
        var ended = trying;
        trying = null;
        if (ended is { Edit.IsOpen: true })
            ended.Value.Edit.Commit();
    }

    private void ShowPictures()
    {
        if (window.Open is not { } map)
            return;
        var now = window.Painting.Water with { Tint = 0 };
        var waters = window.Textures.Textures?.Waters.Select(path => new PaintSource(PaintKind.Water, [path])) ?? [];
        var own = map.State.Own.Where(t => t.Kind == OwnKind.Texture).Select(t => new PaintSource(PaintKind.Water, t.Files));
        PaintSource[] all = [.. waters, .. own];
        if (!now.Paths.IsEmpty && !all.Contains(now))
            all = [now, .. all];
        var menu = new MenuFlyout();
        foreach (var source in all)
        {
            var picture = new ThumbnailBox(28, full: true) { Height = 18 };
            picture.Show(stop => map.Thumbnails.GetPicture(source.Paths[0], stop));
            var entry = new MenuItem { Header = new TextBlock { Text = NameOf(source) }, Icon = picture,
                ToggleType = MenuItemToggleType.Radio, IsChecked = source.Equals(now) };
            entry.Click += (_, _) => Choose(source);
            menu.Items.Add(entry);
        }
        menu.ShowAt(panel.Water.Picture);
    }

    /// <summary>An opaque picture becomes as clear as the water of the clients is.</summary>
    private void Choose(PaintSource picture)
    {
        if (window.Open is not { } map)
            return;
        uint colour = UsualOf(map, picture);
        Try("Water picture", colour >> 24 < 250 ? picture : picture with { Tint = WaterEdits.Flat.Tint & 0xFF000000 | colour & 0xFFFFFF });
        Keep();
    }

    public string? WhyNotTake() => window.Open?.Pixels?.Water is null ? "The map has no water of its own"
        : window.Open.State.Paint?.Under.Fits(window.Open.Ground!.Stamp) == false ? PaintTool.OtherSize : null;

    public async Task Take()
    {
        var (map, look) = (window.Open!, window.Painting.Water);
        var pixels = map.Pixels!;
        bool any = false;
        await window.Slow.Change(map, "Take Water", (s, progress, stop) =>
        {
            var before = s.Paint ?? GroundPaint.None(pixels.Base.Stamp);
            var after = WaterEdits.Take(before, pixels, look, stop, progress);
            any = !ReferenceEquals(before, after);
            return any ? PaintEdits.SetPaint(s, after) : s;
        });
        window.Hint(any ? null : "Nothing to take");
    }
}
