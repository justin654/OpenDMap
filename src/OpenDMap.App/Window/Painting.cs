using System.Collections.Immutable;
using OpenDMap.Editing;

namespace OpenDMap.App;

/// <summary>
/// Joins the paint tool of the open map with its strip and the list of textures. The texture and the stamp stay when another map
/// is opened.
/// </summary>
internal sealed class Painting
{
    private readonly PaintStrip strip;
    private readonly TexturePanel panel;
    private readonly SlowWork slow;
    private OpenMap? map;
    private PaintSource? source;
    /// <summary>Empty until something is chosen.</summary>
    private string name = "";
    private OwnThing? own;
    /// <summary>The imported files that <see cref="source"/> needs. Another map gets them too.</summary>
    private ImmutableDictionary<string, byte[]> files = ImmutableDictionary<string, byte[]>.Empty;
    private PaintSource? edgeSource;
    private string edgeName = "";
    private OwnThing? edgeOwn;
    private ImmutableDictionary<string, byte[]> edgeFiles = ImmutableDictionary<string, byte[]>.Empty;
    /// <summary>The source was chosen before the client's textures were known, and may be only one picture of a family.</summary>
    private bool alone;
    /// <summary>The water that was chosen on this map. There may be none like it yet.</summary>
    private (PaintSource Look, OwnThing? Own)? wet;
    /// <summary>The water that was given another look on this map. Undo can't tell it from others where two became alike.</summary>
    private readonly List<(GroundPaint? Before, PaintSource From, GroundPaint? After, PaintSource To)> looks = [];
    private GroundPick? pick;
    /// <summary>The map as it was after the last edit.</summary>
    private MapState? last;

    public Painting(PaintStrip strip, TexturePanel panel, SlowWork slow)
    {
        this.strip = strip;
        this.panel = panel;
        this.slow = slow;
        panel.Chosen += Choose;
        panel.EdgeChosen += ChooseEdge;
        panel.MapStochasticToggled += ConvertTextureOnMap;
        panel.PictureChosen += Stamp;
        strip.Changed += OnStripChanged;
        strip.EdgeChosen += ChooseEdge;
        strip.EdgeCandidates = filter => panel.EdgeCandidates(filter);
        strip.ConvertOnMap = CurrentMapConversion;
    }

    /// <summary>The user chose something to paint with, so Paint should be the tool now.</summary>
    public event Action? Wanted;
    /// <summary>The tool paints with something else now.</summary>
    public event Action? Changed;
    /// <summary>In words for the user.</summary>
    public event Action<string>? Refused;

    /// <summary>The water is in the hand and not a texture, which waits until <see cref="Hold"/>.</summary>
    public bool IsWater { get; private set; }
    /// <summary>The tool paints water: a stamp has its own.</summary>
    public bool PaintsWater => IsWater && strip.Settings.PaintShape != PaintShape.Stamp;
    /// <summary>What new water looks like.</summary>
    public PaintSource Water => wet?.Look ?? WaterEdits.LooksOn(map?.State.Paint).FirstOrDefault() ?? map?.Pixels?.Water?.Look
        ?? map?.WaterBehind?.Look ?? NewWater();

    /// <summary>Paint was the tool when the last map was closed.</summary>
    public bool InHand { get; private set; }

    public OpenMap? Map
    {
        set
        {
            if (map is { } old)
            {
                InHand = old.Tools.Kind == ToolKind.Paint;
                old.SceneChanged -= ShowGround;
                old.Edited -= AfterEdit;
            }
            map = value;
            wet = null;
            looks.Clear();
            panel.Map = value?.State;
            if (value is not null)
                Connect(value);
            else
            {
                panel.Ground = null;
                strip.Tool = null;
            }
        }
    }

    private PaintSource NewWater()
    {
        var look = panel.Textures?.Waters is [var first, ..] ? new(PaintKind.Water, [first]) : WaterEdits.Flat;
        return map is { HasScenery: true, Pixels: { } pixels } ? look with { Tint = 0xFF000000 | pixels.ColourOf(look) } : look;
    }

    private void Connect(OpenMap to)
    {
        var tool = to.Tools.Paint;
        to.Files.Add(files);
        to.Files.Add(edgeFiles);
        if (source is { Kind: PaintKind.Ground } || source?.Paths.All(p => to.Files.FindPicture(p) is not null) == false)
        {
            source = null;
            name = "";
            own = null;
        }
        if (edgeSource is { Kind: PaintKind.Ground } || edgeSource?.Paths.All(p => to.Files.FindPicture(p) is not null) == false)
        {
            edgeSource = null;
            edgeName = "";
            edgeOwn = null;
        }
        last = to.State;
        GiveSource(to.Tools);
        if (pick is not null)
        {
            to.Files.Add(pick.Files);
            tool.Pick = pick;
        }
        tool.Picked += UseSource;
        tool.EdgePicked += SampleEdgeFromMap;
        tool.PickedUp += picked =>
        {
            pick = picked;
            Mark();
            strip.Refresh();
            Changed?.Invoke();
        };
        tool.Work += (step, work) => _ = slow.Change(to, step, (s, _, stop) => work(s, stop));
        to.SceneChanged += ShowGround;
        to.Edited += AfterEdit;
        strip.Tool = tool;
        ShowGround();
    }

    private void GiveSource(MapTools tools)
    {
        var tool = tools.Paint;
        (tool.Source, tool.SourceName, tool.Own) = IsWater ? (Water, TextureEntry.Water.Name, wet?.Own) : (source, name, own);
        (tool.EdgeSource, tool.EdgeName, tool.EdgeOwn) = (edgeSource, edgeName, edgeOwn);
        panel.Water = Water;
        panel.Edge = edgeSource;
        WarmStochasticTextures();
        if (IsWater && map!.Ground is not null && !WaterSky.HasBackground(map.State))
            _ = map.Colours(); // the first water asks for them, and then nobody should have to wait
        tools.NoTexture = panel.Textures is null && panel.Problem is null ? "Still reading the textures" : "Choose a texture";
        if (tool.HasSplineInProgress)
            tool.RefreshPreview();
    }

    /// <summary>The ground comes later if another program has its file open.</summary>
    private void ShowGround()
    {
        var (opened, tool) = (map!, map!.Tools.Paint);
        if (ReferenceEquals(tool.Pixels, opened.Pixels) && panel.Ground == opened.Ground)
            return;
        (tool.Pixels, tool.Behind) = (opened.Pixels, opened.WaterBehind);
        panel.Ground = opened.Ground;
        tool.Colours = opened.Ground is null ? null : stop => opened.Colours().WaitAsync(stop).GetAwaiter().GetResult();
        GiveSource(opened.Tools);
        strip.Refresh();
        Changed?.Invoke();
    }

    private void AfterEdit()
    {
        var editor = map!.Editor;
        if (editor.Busy)
            return; // a stroke is still going on
        panel.Map = map.State;
        map.Tools.Paint.Behind = map.WaterBehind;
        var before = last!;
        last = map.State;
        if (last.Sky is { } added && added != before.Sky)
            Refused?.Invoke("Background added");
        if (ReferenceEquals(before.Paint, last.Paint))
            return;
        if (IsWater && wet is null && WaterEdits.LooksOn(before.Paint) is [var first, ..])
            wet = Chosen(first); // it may have been erased just now
        var passed = PaintsBetween(before, last);
        foreach (var (old, now) in passed.Zip(passed.Skip(1)))
            FollowWater(old, now);
        if (IsWater)
        {
            GiveSource(map.Tools);
            strip.Refresh();
        }
        else if (name.Length > 0 && editor.RedoName is null && editor.UndoName?.EndsWith(" " + name, StringComparison.Ordinal) == true)
            panel.Used(source);
    }

    /// <summary>The water in the hand looks different now, perhaps by Undo, and stays in the hand.</summary>
    private void FollowWater(GroundPaint? before, GroundPaint? now)
    {
        if (wet is not { } hand)
            return;
        foreach (var (old, from, changed, to) in looks)
        {
            if (hand.Look == to && ReferenceEquals(before, changed) && ReferenceEquals(now, old))
                wet = Chosen(from);
            else if (hand.Look == from && ReferenceEquals(before, old) && ReferenceEquals(now, changed))
                wet = Chosen(to);
        }
        if (wet?.Look == hand.Look && (before?.Water, now?.Water) is ({ } last, { } water)
            && last.Sources.IndexOf(hand.Look) is >= 0 and var number && number < water.Sources.Length
            && !water.Sources.Contains(hand.Look))
            wet = Chosen(water.Sources[number]);
    }

    /// <summary>With both ends. A jump in the history passes many.</summary>
    private GroundPaint?[] PaintsBetween(MapState from, MapState to)
    {
        MapState[] states = [.. map!.Editor.States];
        int start = Array.FindIndex(states, s => ReferenceEquals(s, from)), end = Array.FindIndex(states, s => ReferenceEquals(s, to));
        if (start < 0)
            return [from.Paint, to.Paint];
        var passed = states[Math.Min(start, end)..(Math.Max(start, end) + 1)].Select(s => s.Paint);
        return [.. start <= end ? passed : passed.Reverse()];
    }

    private (PaintSource, OwnThing?) Chosen(PaintSource look) =>
        (look, map?.State.Own.FirstOrDefault(t => t.Kind == OwnKind.Texture && t.Files.SequenceEqual(look.Paths)));

    /// <summary>Those of the client. Null as long as they aren't known.</summary>
    public TextureLibrary? Textures
    {
        set
        {
            panel.Textures = value;
            bool water = IsWater;
            if (alone && value?.Of(source!.Paths[0]) is { } family)
            {
                UseSource(new(PaintKind.Texture, family.Paths));
                Hold(water);
            }
            else if (map is not null)
                GiveSource(map.Tools);
            Taken();
        }
    }

    /// <summary>Another client is opened, and its maps can't use textures of this one.</summary>
    public void Forget()
    {
        source = null;
        name = "";
        own = null;
        edgeSource = null;
        edgeName = "";
        edgeOwn = null;
        pick = null;
        files = files.Clear();
        edgeFiles = edgeFiles.Clear();
        panel.Edge = null;
        alone = false;
        InHand = false;
        IsWater = false;
    }

    /// <summary>Paint is the tool now. If nothing was chosen yet, it takes the texture this map uses most.</summary>
    public void Taken()
    {
        if (map is not { Tools.Kind: ToolKind.Paint } || IsWater || name.Length > 0)
            return;
        if (panel.Textures is not { } textures)
        {
            if (map.Ground is not { } ground || TextureLibrary.MostUsed(ground, map.Files) is not { } most)
                return;
            UseSource(most);
            alone = true;
        }
        else if ((textures.On(map.State, map.Ground).FirstOrDefault() ?? textures.Items.FirstOrDefault()) is { } first)
            UseSource(new(PaintKind.Texture, first.Paths));
    }

    /// <summary>Null is the original.</summary>
    public void Choose(PaintSource? wanted)
    {
        UseSource(wanted);
        TakeBrush();
    }

    public void ChooseEdge(PaintSource? wanted)
    {
        if (wanted is not { Kind: PaintKind.Texture })
        {
            edgeSource = null;
            edgeName = "";
            edgeOwn = null;
            edgeFiles = edgeFiles.Clear();
        }
        else
        {
            edgeSource = wanted;
            edgeName = panel.NameOf(wanted);
            edgeOwn = map?.State.Own.FirstOrDefault(t => t.Kind == OwnKind.Texture && t.Files.SequenceEqual(wanted.Paths));
            edgeFiles = wanted.Paths.Where(OwnFiles.IsOurs).Select(p => (Path: p, Data: map?.Files.Read(p)))
                .Where(f => f.Data is not null).ToImmutableDictionary(f => f.Path, f => f.Data!);
            if (map is not null)
                map.Files.Add(edgeFiles);
        }
        panel.Edge = edgeSource;
        Refresh();
    }

    private void SampleEdgeFromMap(PaintSource? sampled)
    {
        if (sampled is { Kind: PaintKind.Texture, Paths: [var first, ..] } && panel.Textures?.Of(first) is { } family)
            sampled = new(PaintKind.Texture, family.Paths);
        ChooseEdge(sampled);
        Refused?.Invoke(edgeName.Length > 0 ? $"Sampled edge: {edgeName}" : "Edge cleared");
    }

    /// <summary>Takes the water into the hand, or the texture that was there before it.</summary>
    public void Hold(bool water)
    {
        if (water && strip.Settings.PaintShape == PaintShape.Stamp)
            strip.Choose(PaintShape.Brush);
        if (IsWater == water)
            return;
        IsWater = water;
        Refresh();
    }

    /// <summary>New water looks like this. What is painted already stays.</summary>
    public void LikeWater(PaintSource look)
    {
        wet = Chosen(look);
        if (look.CanStochastic && strip.Settings.PaintStochastic != look.Stochastic)
            strip.Settings.PaintStochastic = look.Stochastic;
        Refresh();
    }

    /// <summary>All the water with one look got another one.</summary>
    public void LookChanged(GroundPaint? before, PaintSource from, PaintSource to)
    {
        looks.Add((before, from, map!.State.Paint, to));
        LikeWater(to);
    }

    private void TakeBrush()
    {
        if (strip.Settings.PaintShape == PaintShape.Stamp)
            strip.Choose(PaintShape.Brush);
        Wanted?.Invoke();
    }

    private void UseSource(PaintSource? wanted)
    {
        strip.ClearErase();
        IsWater = wanted is { Kind: PaintKind.Water };
        if (IsWater)
        {
            if (!wanted!.Equals(TextureEntry.Water.Source))
                wet = Chosen(wanted);
            Refresh();
            return;
        }
        source = wanted;
        name = panel.NameOf(wanted);
        alone = false;
        own = wanted?.Kind == PaintKind.Texture
            ? map?.State.Own.FirstOrDefault(t => t.Kind == OwnKind.Texture && t.Files.SequenceEqual(wanted.Paths)) : null;
        files = (wanted?.Paths ?? []).Where(OwnFiles.IsOurs).Select(p => (Path: p, Data: map?.Files.Read(p))).Where(f => f.Data is not null)
            .ToImmutableDictionary(f => f.Path, f => f.Data!);
        Refresh();
    }

    private void Refresh()
    {
        if (map is not null)
            GiveSource(map.Tools);
        Mark();
        strip.Refresh();
        Changed?.Invoke();
    }

    /// <summary>Marks what the tool has in the hand among the textures.</summary>
    private void Mark()
    {
        if (strip.Settings.PaintShape != PaintShape.Stamp)
            panel.Show(IsWater ? TextureEntry.Water.Source : source);
        else if (pick is { FromMap: false, Own: [var picture, ..] })
            panel.Show(new(PaintKind.Picture, picture.Files));
        else
            panel.ShowNone();
    }

    /// <summary>Takes the texture that shows at this place of the map.</summary>
    public void PaintWith((double X, double Y) at)
    {
        if (map?.Tools.Paint.TakeAt(new(at.X, at.Y, false, false, false, true)) == true)
            TakeBrush();
    }

    /// <summary>Stamps with one of the user's own pictures.</summary>
    public void Stamp(OwnThing picture)
    {
        if (map is null)
            return;
        string path = picture.Files[0];
        if (map.Files.SizeOf(path) is not var (width, height))
        {
            Refused?.Invoke($"The picture {picture.Name} can't be read");
            return;
        }
        pick = map.Tools.Paint.Pick = GroundPick.OfPicture(path, width, height, map.Files) with { Own = [picture] };
        strip.Choose(PaintShape.Stamp);
        Wanted?.Invoke();
    }

    private void OnStripChanged()
    {
        Mark();
        SyncWaterStochastic();
        WarmStochasticTextures();
        Changed?.Invoke();
    }

    private void SyncWaterStochastic()
    {
        if (!IsWater || map is null || Water is not { CanStochastic: true } cur || cur.Stochastic == strip.Settings.PaintStochastic)
            return;
        var updated = cur.WithStochastic(strip.Settings.PaintStochastic);
        if (map.State.Paint is { } paint && WaterEdits.LooksOn(paint).Contains(cur))
        {
            var before = paint;
            map.Editor.Apply("Water stochastic", s => s with { Paint = WaterEdits.WithLook(s.Paint!, cur, updated) });
            LookChanged(before, cur, updated);
        }
        else
        {
            LikeWater(updated);
        }
    }

    private void WarmStochasticTextures()
    {
        if (!strip.Settings.PaintStochastic || map?.Pixels is not { } pixels)
            return;
        var primary = IsWater ? Water : source;
        var edge = edgeSource;
        _ = Task.Run(() =>
        {
            pixels.WarmStochastic(primary);
            pixels.WarmStochastic(edge);
        });
    }

    private (string Label, Action Apply)? CurrentMapConversion()
    {
        if (IsWater || source is not { CanStochastic: true } tex || PaintEdits.StochasticOnMap(map?.State.Paint, tex) is not { } onMap)
            return null;
        string label = onMap
            ? $"Revert '{name}' on map to 256px grid"
            : $"Convert existing '{name}' on map to stochastic";
        return (label, () => ConvertTextureOnMap(tex, !onMap));
    }

    private void ConvertTextureOnMap(PaintSource tex, bool stochastic)
    {
        if (map?.State.Paint is not { } paint)
            return;
        if (stochastic && map.Pixels is { } pixels)
            pixels.WarmStochastic(tex);
        string texName = panel.NameOf(tex);
        strip.Settings.PaintStochastic = stochastic;
        map.Editor.Apply($"{(stochastic ? "Stochastic" : "Standard")} {texName}",
            s => s.Paint is null ? s : PaintEdits.SetPaint(s, PaintEdits.WithStochastic(s.Paint, tex, stochastic)));
        strip.Refresh();
    }
}
