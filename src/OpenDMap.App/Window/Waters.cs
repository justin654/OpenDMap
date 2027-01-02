using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Media;
using OpenDMap.Editing;
using OpenDMap.Rendering;

namespace OpenDMap.App;

/// <summary>Does what the foot of the layer Water asks for.</summary>
internal sealed class Waters
{
    private readonly MainWindow window;
    private readonly LayerPanel panel;
    /// <summary>
    /// A look that is still being chosen. If the map has water like the one <paramref name="From"/> which it began, it shows it already.
    /// </summary>
    private sealed record Trying(string Step, PaintSource From, GroundPaint? Before, EditGroup? Edit)
    {
        public PaintSource? To { get; init; }
        public bool IsOpen => Edit?.IsOpen != false;
    }

    private Trying? trying;

    public Waters(LayerPanel panel, MainWindow window)
    {
        (this.panel, this.window) = (panel, window);
        panel.Water.LookChanged += Try;
        panel.Water.Done += Keep;
        panel.Water.StochasticChanged += ToggleStochastic;
        panel.Water.Picture.Click += (_, _) => ShowPictures();
        panel.Water.Chosen += look => window.Painting.LikeWater(look);
        panel.Water.NewWanted += AddLook;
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
        var all = LooksIn(map, look);
        panel.Water.Show(new(look, UsualOf(map, look), NameOf(look), layer, behind?.Ground, still, all,
            all.IndexOf(all.First(one => one.Look == look))), map.Thumbnails);
    }

    private ImmutableArray<WaterLook> LooksIn(OpenMap map, PaintSource inHand)
    {
        var looks = WaterEdits.LooksOn(map.State.Paint);
        return [.. (looks.Contains(inHand) ? looks : looks.Add(inHand)).Select(l => new WaterLook(l, NameOf(l),
            l.Tint != 0 ? l.Tint : UsualOf(map, l)))];
    }

    /// <summary>Like the one in the hand, but in a colour that no other has.</summary>
    private void AddLook()
    {
        if (window.Open is not { } map)
            return;
        var look = window.Painting.Water;
        var others = LooksIn(map, look);
        uint colour = others.First(o => o.Look == look).Colour;
        uint next = Enumerable.Range(1, 35).Select(i => Turned(colour, 50 * i)).FirstOrDefault(c => others.All(o => o.Colour != c), colour);
        window.Painting.LikeWater(look with { Tint = next });
        panel.Water.OpenColours();
    }

    private static uint Turned(uint colour, int degrees)
    {
        var parts = Color.FromUInt32(0xFF000000 | colour).ToHsl();
        double saturation = Math.Max(parts.S, 0.4), lightness = Math.Clamp(parts.L, 0.2, 0.8); // grey, black and white have no hue
        return colour & 0xFF000000 | HslColor.ToRgb((parts.H + degrees) % 360, saturation, lightness).ToUInt32() & 0xFFFFFF;
    }

    private static uint UsualOf(OpenMap map, PaintSource look) => map.Pixels?.ColourOf(look with { Tint = 0 }) ?? WaterEdits.Flat.Tint;

    private string NameOf(PaintSource look)
    {
        string baseName = look.Paths is not [var path, ..] ? "No picture"
            : OwnFiles.IsOurs(path) ? window.Textures.NameOf(new(PaintKind.Texture, look.Paths)) : TextureLibrary.FamilyName(path);
        return look.Stochastic ? $"{baseName} (stochastic)" : baseName;
    }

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
        if (trying is not { IsOpen: true } now || now.Step != step)
        {
            var from = window.Painting.Water;
            var paint = map.State.Paint;
            now = new(step, from, paint, WaterEdits.LooksOn(paint).Contains(from) ? map.Editor.Begin(step, yields: true) : null);
        }
        trying = now with { To = look };
        if (now.Edit is { } edit)
            edit.Apply(s => s with { Paint = WaterEdits.WithLook(now.Before!, now.From, look) });
        else
            window.Painting.LikeWater(look);
    }

    private void Keep()
    {
        var ended = trying;
        trying = null;
        if (ended?.Edit is not { IsOpen: true } edit)
            return;
        edit.Commit();
        window.Painting.LookChanged(ended.Before, ended.From, ended.To!);
    }

    private void ToggleStochastic(bool stochastic)
    {
        if (window.Open is null || window.Painting.Water is not { CanStochastic: true } cur || cur.Stochastic == stochastic)
            return;
        window.PaintOptions.Settings.PaintStochastic = stochastic;
        Try("Water stochastic", cur.WithStochastic(stochastic));
        Keep();
        window.PaintOptions.Refresh();
    }

    private void ShowPictures()
    {
        if (window.Open is not { } map)
            return;
        var baseNow = (window.Painting.Water with { Tint = 0 }).WithStochastic(false);
        var waters = window.Textures.Textures?.Waters.Select(path => new PaintSource(PaintKind.Water, [path])) ?? [];
        var own = map.State.Own.Where(t => t.Kind == OwnKind.Texture).Select(t => new PaintSource(PaintKind.Water, t.Files));
        PaintSource[] all = [.. waters, .. own];
        if (!baseNow.Paths.IsEmpty && !all.Contains(baseNow))
            all = [baseNow, .. all];
        var menu = new MenuFlyout();
        foreach (var source in all)
        {
            var picture = new ThumbnailBox(28, full: true) { Height = 18 };
            picture.Show(stop => map.Thumbnails.GetPicture(source.Paths[0], stop));
            var entry = new MenuItem { Header = new TextBlock { Text = NameOf(source) }, Icon = picture,
                ToggleType = MenuItemToggleType.Radio, IsChecked = source.Equals(baseNow) };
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
        picture = picture.WithStochastic(window.Painting.Water.Stochastic);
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
