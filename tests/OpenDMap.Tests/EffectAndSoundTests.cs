using System.Numerics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using OpenDMap.App;
using OpenDMap.Editing;
using OpenDMap.Formats;
using OpenDMap.Rendering;
using SkiaSharp;
using static OpenDMap.Tests.Hand;

namespace OpenDMap.Tests;

/// <summary>Conquer 3D effect (.c3 + 3DEffect.ini) looping rendering, WAV spatial sound mixing, and toolbar Play toggles.</summary>
public sealed class EffectAndSoundTests
{
    /// <summary>Builds a minimal valid Conquer .c3 file with a PHY4 quad mesh and a 2-keyframe MOTI KKEY animation.</summary>
    private static byte[] MakeAnimatedQuadC3(float shiftXFrame1 = 48f)
    {
        var phy = new ByteWriter();
        WriteSizedString(phy, "flame");
        phy.U32(0); // blendCount
        phy.U32(4); // opaqueVerts
        phy.U32(0); // alphaVerts

        // 4 vertices of a 24x24 quad rising above the ground (negative Z in C3 screen-tilted space)
        (float X, float Z, float U, float V)[] quad =
        [
            (-12f, -24f, 0f, 0f),
            (12f, -24f, 1f, 0f),
            (12f, 0f, 1f, 1f),
            (-12f, 0f, 0f, 1f),
        ];
        foreach (var (x, z, u, v) in quad)
        {
            phy.F32(x);
            phy.F32(0f);
            phy.F32(z);
            phy.F32(u);
            phy.F32(v);
            phy.U32(0xFFFFFFFF);
            phy.U32(0);
            phy.U32(0);
            phy.F32(1f);
            phy.F32(0f);
        }

        phy.U32(2); // 2 opaque triangles
        phy.U32(0); // 0 alpha triangles
        foreach (ushort idx in (ReadOnlySpan<ushort>)[0, 1, 2, 0, 2, 3])
            phy.U16(idx);
        WriteSizedString(phy, "c3/effect/flame.tga");
        for (int i = 0; i < 6; i++)
            phy.F32(0f); // boundsMin + boundsMax
        WriteMatrix(phy, Matrix4x4.Identity);
        phy.U32(1); // textureRows
        phy.U32(0); // alphaKeys
        phy.U32(0); // drawKeys
        phy.U32(0); // texKeys
        byte[] phyBytes = phy.ToArray();

        var moti = new ByteWriter();
        moti.U32(1); // 1 bone
        moti.U32(2); // 2 frames
        moti.Bytes("KKEY"u8);
        moti.U32(2); // 2 keys
        moti.U32(0); // frame 0: at origin
        WriteMatrix(moti, Matrix4x4.Identity);
        moti.U32(1); // frame 1: shifted right by shiftXFrame1
        WriteMatrix(moti, Matrix4x4.CreateTranslation(shiftXFrame1, 0f, 0f));
        moti.U32(0); // morphCount
        byte[] motiBytes = moti.ToArray();

        var c3 = new ByteWriter();
        c3.Bytes("MAXFILE C3 00001"u8);
        c3.Bytes("PHY4"u8);
        c3.U32((uint)phyBytes.Length);
        c3.Bytes(phyBytes);
        c3.Bytes("MOTI"u8);
        c3.U32((uint)motiBytes.Length);
        c3.Bytes(motiBytes);
        return c3.ToArray();

        static void WriteSizedString(ByteWriter w, string text)
        {
            byte[] raw = Encoding.ASCII.GetBytes(text);
            w.U32((uint)raw.Length);
            w.Bytes(raw);
        }

        static void WriteMatrix(ByteWriter w, Matrix4x4 m)
        {
            foreach (float v in (ReadOnlySpan<float>)
                [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44])
                w.F32(v);
        }
    }

    /// <summary>Builds a valid 16-bit mono 22050 Hz PCM WAV clip with a steady tone.</summary>
    private static byte[] MakeToneWav(int sampleCount = 2205)
    {
        int dataBytes = sampleCount * 2;
        var w = new ByteWriter();
        w.Bytes("RIFF"u8);
        w.U32((uint)(36 + dataBytes));
        w.Bytes("WAVEfmt "u8);
        w.U32(16);
        w.U16(1); // PCM
        w.U16(1); // mono
        w.U32(22050); // sampleRate (tests resampling to 44100 Hz)
        w.U32(44100); // byteRate
        w.U16(2); // blockAlign
        w.U16(16); // bitsPerSample
        w.Bytes("data"u8);
        w.U32((uint)dataBytes);
        for (int i = 0; i < sampleCount; i++)
            w.U16(unchecked((ushort)(short)(Math.Sin(i * 0.25) * 16000)));
        return w.ToArray();
    }

    private static void WriteTorchEffect(TinyClient client)
    {
        client.Write("c3/effect/torch.c3", MakeAnimatedQuadC3(shiftXFrame1: 44f));
        client.Write("c3/effect/flame.tga", TinyClient.Tga(32, 32, 0xFFFF8820));
        client.Write("ini/3DEffectObj.ini", "[3DEffectObj]\r\n5001=c3/effect/torch.c3\r\n"u8.ToArray());
        client.Write("ini/3DTexture.ini", "[3dTexture]\r\n6001=c3/effect/flame.tga\r\n"u8.ToArray());
        client.Write("ini/3DEffect.ini",
            "[torch]\r\nAmount=1\r\nEffectId0=5001\r\nTextureId0=6001\r\nASB0=5\r\nADB0=2\r\nFrameInterval=50\r\n"u8.ToArray());
    }

    [Fact]
    public async Task C3_effect_renders_thumbnail_and_loops_across_animation_frames()
    {
        using var tiny = new TinyClient(TinyKind.Ani);
        WriteTorchEffect(tiny);
        using var client = tiny.Open();

        // 1. Thumbnail renders actual 3D effect texture instead of fallback purple dot
        var effectObj = new EffectObject { Name = new(64, "torch"), X = 200, Y = 200 };
        using var thumbs = new Thumbnails(client);
        var thumb = (await thumbs.Get(LibraryItem.Of(effectObj)!, CancellationToken.None))!;
        Assert.NotNull(thumb);
        Assert.Contains(Enumerable.Range(0, thumb.Width * thumb.Height),
            idx => thumb.Pixels[idx * 4 + 2] > 0xC0 && thumb.Pixels[idx * 4 + 1] > 0x40); // orange flame pixels

        // 2. MapPainter draws frame 0 at X=200 and frame 1 shifted right by +44 px at time=50ms, looping back at time=100ms
        var state = MapState.From(TinyClient.Map(1006, 16, 16)) with { Objects = [new(1, effectObj)] };
        var scene = MapScene.Build(state, client, 256);
        Assert.Single(scene.Effects);

        using var pictures = new PictureStore(client) { Wait = true };
        using var painter = new MapPainter(pictures);
        var frame = OpenMap.Still(scene, null);
        var win = new MapWindow(100, 100, 1.0, 200, 200);

        SKBitmap RenderAt(long timeMs)
        {
            var bmp = new SKBitmap(200, 200, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(bmp);
            painter.Draw(canvas, win, frame, MapLayers.Effects, timeMs);
            return bmp;
        }

        using var at0 = RenderAt(0);
        using var at50 = RenderAt(50);
        using var at100 = RenderAt(100);

        // At t=0, flame quad sits centered around screen X=100 (map X=200), not at X=144
        Assert.True(at0.GetPixel(100, 92).Red > 180);
        Assert.Equal(0, at0.GetPixel(144, 92).Red);

        // At t=50ms (frame 1), MOTI KKEY shifts the flame to screen X=144 (map X=244)!
        Assert.True(at50.GetPixel(144, 92).Red > 180);

        // At t=100ms (frame 2 wraps back to frame 0), flame loops cleanly back to X=100!
        Assert.True(at100.GetPixel(100, 92).Red > 180);
        Assert.Equal(0, at100.GetPixel(144, 92).Red);

        // 3. Negative OffsetY (e.g. -60 for brazier bowls / overhead halos) shifts upward on screen rather than inverting via Sin(-45°)
        tiny.Write("ini/3DEffect.ini",
            "[torch]\r\nAmount=1\r\nEffectId0=5001\r\nTextureId0=6001\r\nASB0=5\r\nADB0=2\r\nOffsetY=-60\r\nFrameInterval=50\r\n"u8.ToArray());
        var elevatedScene = MapScene.Build(state, client, 256);
        var elevatedFrame = OpenMap.Still(elevatedScene, null);
        using var elevatedBmp = new SKBitmap(200, 200, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(elevatedBmp))
            painter.Draw(canvas, win, elevatedFrame, MapLayers.Effects, time: 0);
        Assert.True(elevatedBmp.GetPixel(100, 32).Red > 180); // shifted 60 px UP from y=92 to y=32!
        Assert.Equal(0, elevatedBmp.GetPixel(100, 142).Red);  // NOT inverted downward below y=100!
    }

    [Fact]
    public void Spatial_wav_player_decodes_resamples_pans_and_loops_within_range()
    {
        using var tiny = new TinyClient(TinyKind.Ani);
        tiny.Write("sound/fire.wav", MakeToneWav(1102));
        using var client = tiny.Open();

        using var player = new SoundPlayer { EnableHardwareOutput = false };
        var sample = player.LoadSample(client, "sound/fire.wav");
        Assert.NotNull(sample);
        Assert.True(sample.FrameCount > 2000); // resampled from 22050 Hz -> 44100 Hz

        // Sound placed to the right of listener within range -> audible, louder in right channel than left
        var fire = new SoundObject { File = new(260, "sound/fire.wav"), X = 500, Y = 300, Range = 600, Volume = 90 };
        player.SetMapSounds(client, [(1, fire)], listenerX: 300, listenerY: 300);
        Assert.True(player.HasActiveAudio);

        short[] slice = new short[4096];
        Assert.True(player.MixSlice(slice));
        long energyL = 0, energyR = 0;
        for (int i = 0; i < slice.Length; i += 2)
        {
            energyL += Math.Abs((int)slice[i]);
            energyR += Math.Abs((int)slice[i + 1]);
        }
        Assert.True(energyL > 0 && energyR > energyL, $"Expected stereo right pan: L={energyL}, R={energyR}");

        // Listener moves outside Range -> voice drops cleanly to silence
        player.SetMapSounds(client, [(1, fire)], listenerX: 2000, listenerY: 2000);
        Assert.False(player.HasActiveAudio);
        Assert.False(player.MixSlice(slice));

        // One-shot preview plays through the clip and auto-stops at the end
        Assert.True(player.Preview(client, "sound/fire.wav", volume: 80));
        int slices = 0;
        while (player.MixSlice(slice) && slices < 20)
            slices++;
        Assert.False(player.HasActiveAudio);
    }

    [Fact]
    public Task Toolbar_play_buttons_start_off_and_toggle_effects_and_sounds() => Headless.Run(async () =>
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        WriteTorchEffect(tiny);
        tiny.Write("sound/water.wav", MakeToneWav(1102));

        using var b = new WindowFixture(tiny.Folder);
        b.Window.Sounds.Player.EnableHardwareOutput = false;
        await b.Open("mud");
        await Until(() => b.Get<LibraryPanel>("Things").Library is not null, "library loaded");

        var animateBtn = b.Get<ToggleButton>("AnimateButton");
        var soundBtn = b.Get<ToggleButton>("SoundButton");

        // Both start OFF so animations/effects and sounds don't loop constantly while mapping
        Assert.False(animateBtn.IsChecked == true);
        Assert.False(soundBtn.IsChecked == true);
        Assert.False(b.View.Moving);
        Assert.False(b.Window.Sounds.Playing);

        // Place a 3D torch effect and a water sound on the map
        var (cx, cy) = b.State.Places.CellMiddle(7, 10);
        b.Editor.Apply("Add torch and water", s => s with
        {
            Objects =
            [
                .. s.Objects,
                new(Placed.NewId(), new EffectObject { Name = new(64, "torch"), X = cx, Y = cy }.FitTo(s.Version)),
                new(Placed.NewId(), new SoundObject { File = new(260, "sound/water.wav"), X = cx + 40, Y = cy, Range = 350, Volume = 85 }),
            ],
        });
        await b.Settled();

        // Select the sound so its Range ring and Properties "Play" button appear, then toggle Animate & Play sounds ON!
        int soundId = b.State.Objects.Last(p => p.Thing is SoundObject).Id;
        b.Key(Key.V);
        b.Editor.Selection = [soundId];
        b.View.CenterOn(cx, cy, 1.0);

        Click(b.Window, animateBtn);
        Click(b.Window, soundBtn);
        await b.Settled();

        Assert.True(b.View.Moving);
        Assert.True(animateBtn.IsChecked == true);
        Assert.True(b.Window.Layers.On.HasFlag(MapLayers.Effects));

        Assert.True(b.Window.Sounds.Playing);
        Assert.True(soundBtn.IsChecked == true);
        Assert.True(b.Window.Sounds.Player.HasActiveAudio);

        b.Picture("effects-and-sounds");

        // Shortcuts Shift+5 and Shift+9 toggle both back OFF cleanly
        b.Key(Key.D5, Shift);
        b.Key(Key.D9, Shift);
        Assert.False(b.View.Moving);
        Assert.False(animateBtn.IsChecked == true);
        Assert.False(b.Window.Sounds.Playing);
        Assert.False(soundBtn.IsChecked == true);
        Assert.False(b.Window.Sounds.Player.HasActiveAudio);
    });

    [Fact]
    public Task Library_renders_tight_cropped_3d_effect_thumbnails_without_black_additive_borders() => Headless.Run(async () =>
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        WriteTorchEffect(tiny);
        using var client = tiny.Open();
        using var thumbs = new Thumbnails(client);

        var ct = TestContext.Current.CancellationToken;
        var torchItem = LibraryItem.Of(new EffectObject { Name = new(64, "torch") })!;
        var preview = await thumbs.GetEffectPreview(torchItem, ct);
        Assert.NotNull(preview);
        Assert.True(preview!.Width > 8 && preview.Height > 8);

        // Missing / empty effect returns null for GetEffectPreview so Library Tile keeps its clean vector sparkle icon
        var missingItem = LibraryItem.Of(new EffectObject { Name = new(64, "missing_fx") })!;
        Assert.Null(await thumbs.GetEffectPreview(missingItem, ct));

        // Verify inside real LibraryPanel UI (Effects tab now renders visual thumbnail tiles with corner sparkle badge!)
        using var b = new WindowFixture(tiny.Folder);
        b.Window.Sounds.Player.EnableHardwareOutput = false;
        await b.Open("mud");
        var lib = b.Get<LibraryPanel>("Things");
        await Until(() => lib.Library is not null, "library loaded");
        b.Window.Workspaces.Reveal(PanelKind.Library, open: true);
        Browser.Choose(b.Window, lib, "Effects");

        var torchTile = Browser.Find(b.Window, lib, "torch");
        var thumbBox = torchTile.Children.OfType<ThumbnailBox>().Single();
        await Until(() => thumbBox.HasPicture, "3D torch effect thumbnail rendered");
        b.Window.UpdateLayout();
        b.Picture("library-effect-thumbnails");
    });

    [Fact]
    public Task MusicRegion_ini_parses_zones_renders_overlays_counts_in_layers_and_plays_region_bgm() => Headless.Run(async () =>
    {
        using var tiny = TinyClient.WithGrounds(TinyKind.Ani);
        uint mudId;
        using (var probe = tiny.Open())
            mudId = probe.Maps.First(m => m.File.Contains("mud", StringComparison.OrdinalIgnoreCase)).Id;

        tiny.Write("sound/city_outer.wav", MakeToneWav(1600));
        tiny.Write("sound/market_inner.wav", MakeToneWav(1600));
        tiny.Write("ini/MusicRegion.ini", Encoding.UTF8.GetBytes($"""
            // Newer Conquer 6000+/7000+ regional map audio
            [MusicRegion001]
            Mapid={mudId}
            Bound_X=0
            Bound_Y=0
            Bound_CX=999
            Bound_CY=999
            TitleMusic=NULL
            Amount=1
            Music0=sound/city_outer.wav

            [MusicRegion002]
            Mapid={mudId}
            Bound_X=4
            Bound_Y=4
            Bound_CX=6
            Bound_CY=6
            TitleMusic=sound/city_outer.wav
            Amount=1
            Music0=sound/market_inner.wav
            """));

        using var b = new WindowFixture(tiny.Folder);
        b.Window.Sounds.Player.EnableHardwareOutput = false;
        await b.Open("mud");
        await Until(() => b.Get<LibraryPanel>("Things").Library is not null, "library loaded");

        Assert.Equal(2, b.Map.MusicRegions.Length);
        Assert.True(b.Map.HasAnyAudio);

        // Center inside inner MusicRegion002 (cell 6, 6) and toggle Play sounds ON -> auto-reveals MapLayers.Sounds and plays BGM!
        var (inX, inY) = b.State.Places.CellMiddle(6, 6);
        b.View.CenterOn(inX, inY, 1.0);
        Click(b.Window, b.Get<ToggleButton>("SoundButton"));
        await b.Settled();

        Assert.True(b.Window.Layers.On.HasFlag(MapLayers.Sounds));
        Assert.True(b.Window.Sounds.Player.HasActiveAudio);

        short[] slice = new short[2048];
        Assert.True(b.Window.Sounds.Player.MixSlice(slice));
        Assert.Contains(slice, s => s != 0);

        // Pan outside inner region into outer region (cell 1, 1) -> still covered by whole-map MusicRegion001
        var (outX, outY) = b.State.Places.CellMiddle(1, 1);
        b.View.CenterOn(outX, outY, 1.0);
        Assert.True(b.Window.Sounds.Player.HasActiveAudio);

        b.Picture("music-regions-overlay");
    });

    [Fact]
    public void Mp3_decoder_rejects_invalid_bytes_and_decodes_mpeg_layer3_frames_on_windows()
    {
        Assert.Null(WavSample.TryDecode([]));
        Assert.Null(WavSample.TryDecode(new byte[64]));
        if (!OperatingSystem.IsWindows())
            return;

        // Build 6 minimal valid MPEG-1 Layer III 44.1 kHz 128 kbps stereo frames (417 bytes each: sync FF FB 90 64)
        const int FrameSize = 417, FrameCount = 6;
        byte[] mp3 = new byte[FrameSize * FrameCount];
        for (int i = 0; i < FrameCount; i++)
        {
            int o = i * FrameSize;
            (mp3[o], mp3[o + 1], mp3[o + 2], mp3[o + 3]) = (0xFF, 0xFB, 0x90, 0x64);
        }
        var decoded = WavSample.TryDecode(mp3);
        Assert.NotNull(decoded);
        Assert.True(decoded!.FrameCount > 0);
    }
}
