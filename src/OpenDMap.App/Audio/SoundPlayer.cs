using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.App;

/// <summary>Decoded 44.1 kHz stereo 16-bit PCM audio clip.</summary>
internal sealed class WavSample(short[] samples)
{
    public const int OutputRate = 44100;
    private readonly record struct WavInfo(ushort Format, ushort Channels, int Rate, int BytesPerSample);

    /// <summary>Interleaved stereo samples (L, R, L, R...).</summary>
    public short[] Samples { get; } = samples;
    public int FrameCount => Samples.Length / 2;

    public static WavSample? TryDecode(ReadOnlySpan<byte> data)
    {
        if (data.Length < 32) return null;
        if (data.Length < 44 || !data[..4].SequenceEqual("RIFF"u8) || !data.Slice(8, 4).SequenceEqual("WAVE"u8))
            return Mp3Decoder.TryDecode(data);
        if (!TryReadChunks(data[12..], out var info, out var pcm) || ValidFrameCount(info, pcm.Length) is not (> 0 and var srcFrames))
            return null;

        int blockAlign = info.Channels * info.BytesPerSample;
        int dstFrames = info.Rate == OutputRate ? srcFrames : Math.Max(1, (int)Math.Round((double)srcFrames * OutputRate / info.Rate));
        var output = new short[dstFrames * 2];
        double ratio = (double)(srcFrames - 1) / Math.Max(1, dstFrames - 1);
        for (int f = 0; f < dstFrames; f++)
        {
            double srcPos = info.Rate == OutputRate ? f : f * ratio;
            int i0 = Math.Clamp((int)srcPos, 0, srcFrames - 1);
            float frac = (float)(srcPos - i0);
            var (l, r) = ReadStereo(pcm, i0 * blockAlign, info);
            if (frac != 0f)
            {
                var (l1, r1) = ReadStereo(pcm, Math.Min(i0 + 1, srcFrames - 1) * blockAlign, info);
                (l, r) = (l + (l1 - l) * frac, r + (r1 - r) * frac);
            }
            (output[f * 2], output[f * 2 + 1]) = (ToInt16(l), ToInt16(r));
        }
        return new(output);
    }

    private static bool TryReadChunks(ReadOnlySpan<byte> body, out WavInfo info, out ReadOnlySpan<byte> pcm)
    {
        info = default;
        pcm = default;
        bool hasFmt = false, hasData = false;
        for (int pos = 0; pos + 8 <= body.Length;)
        {
            var id = body.Slice(pos, 4);
            int len = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(pos + 4, 4)), (uint)(body.Length - pos - 8));
            var chunk = body.Slice(pos + 8, len);
            pos += 8 + len + (len & 1);
            if (id.SequenceEqual("fmt "u8) && chunk.Length >= 16)
            {
                ushort fmt = BinaryPrimitives.ReadUInt16LittleEndian(chunk[..2]);
                if (fmt == 0xFFFE && chunk.Length >= 40) fmt = BinaryPrimitives.ReadUInt16LittleEndian(chunk.Slice(24, 2)); // EXTENSIBLE
                info = new(fmt, BinaryPrimitives.ReadUInt16LittleEndian(chunk.Slice(2, 2)),
                    BinaryPrimitives.ReadInt32LittleEndian(chunk.Slice(4, 4)), BinaryPrimitives.ReadUInt16LittleEndian(chunk.Slice(14, 2)) / 8);
                hasFmt = true;
            }
            else if (id.SequenceEqual("data"u8))
            {
                pcm = chunk;
                hasData = true;
                if (hasFmt) return true;
            }
        }
        return hasFmt && hasData;
    }

    private static int ValidFrameCount(WavInfo info, int pcmLen)
    {
        bool okFmt = info.Format is 1 or 3 && info.BytesPerSample is 1 or 2 or 3 or 4;
        if (!okFmt || pcmLen == 0 || info.Channels is 0 or > 8 || info.Rate is < 2000 or > 384000) return 0;
        int frames = pcmLen / (info.Channels * info.BytesPerSample);
        return frames <= OutputRate * 300 ? frames : 0; // cap at 5 minutes per clip
    }

    private static (float L, float R) ReadStereo(ReadOnlySpan<byte> pcm, int offset, WavInfo info)
    {
        float l = ReadChannel(pcm, offset, info.Format, info.BytesPerSample);
        return (l, info.Channels >= 2 ? ReadChannel(pcm, offset + info.BytesPerSample, info.Format, info.BytesPerSample) : l);
    }

    private static float ReadChannel(ReadOnlySpan<byte> pcm, int offset, ushort formatTag, int bytesPerSample)
    {
        if (formatTag == 3 && bytesPerSample == 4)
        {
            float v = BinaryPrimitives.ReadSingleLittleEndian(pcm.Slice(offset, 4));
            return float.IsFinite(v) ? Math.Clamp(v, -1f, 1f) : 0f;
        }
        return bytesPerSample switch
        {
            1 => (pcm[offset] - 128) / 128f,
            2 => BinaryPrimitives.ReadInt16LittleEndian(pcm.Slice(offset, 2)) / 32768f,
            3 => (pcm[offset] | (pcm[offset + 1] << 8) | ((sbyte)pcm[offset + 2] << 16)) / 8388608f,
            4 => BinaryPrimitives.ReadInt32LittleEndian(pcm.Slice(offset, 4)) / 2147483648f,
            _ => 0f,
        };
    }

    private static short ToInt16(float v) => (short)Math.Clamp((int)MathF.Round(v * 32767f), short.MinValue, short.MaxValue);
}

/// <summary>
/// Mixes looping spatial map SoundObjects and one-shot sound previews at 44.1 kHz stereo. Uses built-in winmm waveOut on Windows
/// and runs silently on headless or unsupported systems.
/// </summary>
internal sealed class SoundPlayer : IDisposable
{
    public readonly record struct AmbientSource(string Key, WavSample Sample, float GainL, float GainR);

    private sealed class Voice(string key, WavSample sample, float gainL, float gainR)
    {
        public string Key { get; } = key;
        public int Frame;
        public float GainL = gainL, GainR = gainR;

        public bool Mix(Span<int> accum, int frames, bool loop)
        {
            int total = sample.FrameCount;
            if (total <= 0) return !loop;
            var s = sample.Samples;
            int gL = (int)(GainL * 4096f), gR = (int)(GainR * 4096f);
            int pos = loop ? Frame % total : Frame, count = loop ? frames : Math.Min(frames, total - pos);
            for (int f = 0; f < count; f++)
            {
                accum[f * 2] += (s[pos * 2] * gL) >> 12;
                accum[f * 2 + 1] += (s[pos * 2 + 1] * gR) >> 12;
                if (++pos >= total && loop) pos = 0;
            }
            Frame = pos;
            return !loop && pos >= total;
        }
    }

    private struct WaveSlot(int shorts)
    {
        public readonly short[] Pcm = new short[shorts];
        public GCHandle PcmPin, HdrPin;
        public bool Prepared;
    }

    private readonly Lock mixLock = new();
    private readonly Dictionary<string, Voice> loops = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, WavSample?> cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> pendingLoads = new(StringComparer.OrdinalIgnoreCase);
    private GameFiles? cachedFiles;
    private Voice? oneShot;
    private Thread? audioThread;
    private volatile bool running, disposed;

    /// <summary>Raised on a background thread when an async MP3/WAV decode finishes so active map audio can attach it.</summary>
    public event Action? SampleLoaded;

    /// <summary>Set false in automated tests when only software mixing should be exercised without opening hardware audio.</summary>
    internal bool EnableHardwareOutput { get; set; } = OperatingSystem.IsWindows();

    public bool HasActiveAudio { get { lock (mixLock) return loops.Count > 0 || oneShot is not null; } }

    public WavSample? LoadSample(GameFiles files, string path)
    {
        ResetCacheIfChanged(files);
        if (string.IsNullOrWhiteSpace(path)) return null;
        return cache.GetOrAdd(GameText.PathKey(path), _ => DecodeFromFiles(files, path));
    }

    public WavSample? GetOrQueueSample(GameFiles files, string path)
    {
        ResetCacheIfChanged(files);
        if (string.IsNullOrWhiteSpace(path)) return null;
        string key = GameText.PathKey(path);
        if (cache.TryGetValue(key, out var ready))
            return ready;
        if (!EnableHardwareOutput)
            return LoadSample(files, path);
        if (pendingLoads.TryAdd(key, 0))
            _ = Task.Run(() =>
            {
                try { cache.TryAdd(key, DecodeFromFiles(files, path)); }
                finally { pendingLoads.TryRemove(key, out _); SampleLoaded?.Invoke(); }
            });
        return null;
    }

    private void ResetCacheIfChanged(GameFiles files)
    {
        if (ReferenceEquals(cachedFiles, files)) return;
        cache.Clear();
        pendingLoads.Clear();
        cachedFiles = files;
    }

    private static WavSample? DecodeFromFiles(GameFiles files, string path)
    {
        try { return files.Read(path) is { } bytes ? WavSample.TryDecode(bytes) : null; }
        catch (Exception e) when (FileProblems.Is(e)) { return null; }
    }

    /// <summary>Updates the looping spatial map voices heard from <paramref name="listenerX"/>, <paramref name="listenerY"/>.</summary>
    public void SetMapSounds(GameFiles? files, IEnumerable<(int Id, SoundObject Sound)> sounds, double listenerX, double listenerY) =>
        SetMapAudio(files, sounds, null, listenerX, listenerY);

    /// <summary>Updates spatial <see cref="SoundObject"/> voices plus an optional <c>MusicRegion.ini</c> BGM track.</summary>
    public void SetMapAudio(GameFiles? files, IEnumerable<(int Id, SoundObject Sound)> sounds, string? regionTrack,
        double listenerX, double listenerY)
    {
        var list = files is null ? new List<AmbientSource>() : sounds
            .Select(s => ToAmbient(files, s.Id, s.Sound, listenerX, listenerY)).OfType<AmbientSource>()
            .OrderByDescending(a => a.GainL + a.GainR).Take(7).ToList();
        if (files is not null && !string.IsNullOrWhiteSpace(regionTrack)
            && GetOrQueueSample(files, regionTrack) is { FrameCount: > 0 } bgm)
            list.Add(new($"bgm:{GameText.PathKey(regionTrack)}", bgm, 0.42f, 0.42f));
        lock (mixLock)
        {
            var keep = list.Select(t => t.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string old in loops.Keys.Where(k => !keep.Contains(k)).ToArray()) loops.Remove(old);
            foreach (var src in list)
            {
                if (loops.TryGetValue(src.Key, out var v)) (v.GainL, v.GainR) = (src.GainL, src.GainR);
                else loops[src.Key] = new(src.Key, src.Sample, src.GainL, src.GainR);
            }
        }
        EnsureOutputState();
    }

    private AmbientSource? ToAmbient(GameFiles files, int id, SoundObject sound, double listenerX, double listenerY)
    {
        int range = sound.Range > 0 ? sound.Range : 800;
        double dx = sound.X - listenerX, dy = sound.Y - listenerY, dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist >= range) return null;
        float gain = (float)(1.0 - dist / range) * Math.Clamp(sound.Volume / 100f, 0f, 1.25f) * 0.75f;
        if (gain <= 0.005f || GetOrQueueSample(files, sound.File.Value) is not { FrameCount: > 0 } sample) return null;
        float pan = Math.Clamp((float)(dx / Math.Max(250.0, range)), -0.8f, 0.8f);
        return new($"{id}:{GameText.PathKey(sound.File.Value)}", sample,
            gain * Math.Clamp(1f - pan * 0.5f, 0.2f, 1.2f), gain * Math.Clamp(1f + pan * 0.5f, 0.2f, 1.2f));
    }

    public void StopMapSounds() { lock (mixLock) loops.Clear(); EnsureOutputState(); }
    public void StopPreview() { lock (mixLock) oneShot = null; }

    /// <summary>Plays a single sound clip once (or stops it if the same clip is already previewing).</summary>
    public bool Preview(GameFiles files, string path, int volume = 80, bool toggleIfSame = false)
    {
        string key = GameText.PathKey(path);
        lock (mixLock)
            if (toggleIfSame && oneShot?.Key.Equals(key, StringComparison.OrdinalIgnoreCase) == true) { oneShot = null; return false; }
        if (LoadSample(files, path) is not { FrameCount: > 0 } sample) return false;
        float gain = Math.Clamp((volume > 0 ? volume : 80) / 100f, 0.15f, 1.1f) * 0.85f;
        lock (mixLock) oneShot = new(key, sample, gain, gain);
        EnsureOutputState();
        return true;
    }

    public void StopAll() { lock (mixLock) { loops.Clear(); oneShot = null; } }

    /// <summary>Mixes <c>stereoInterleaved.Length / 2</c> stereo frames into <paramref name="stereoInterleaved"/>.</summary>
    internal bool MixSlice(Span<short> stereoInterleaved)
    {
        stereoInterleaved.Clear();
        int frames = stereoInterleaved.Length / 2;
        if (frames <= 0) return false;
        lock (mixLock)
        {
            if (loops.Count == 0 && oneShot is null) return false;
            Span<int> accum = frames <= 4096 ? stackalloc int[frames * 2] : new int[frames * 2];
            accum.Clear();
            foreach (var voice in loops.Values) voice.Mix(accum, frames, loop: true);
            if (oneShot?.Mix(accum, frames, loop: false) == true) oneShot = null;
            for (int i = 0; i < stereoInterleaved.Length; i++)
                stereoInterleaved[i] = (short)Math.Clamp(accum[i], short.MinValue, short.MaxValue);
            return true;
        }
    }

    private void EnsureOutputState()
    {
        if (disposed || !EnableHardwareOutput || !OperatingSystem.IsWindows() || !HasActiveAudio) return;
        lock (mixLock)
        {
            if (running || disposed) return;
            running = true;
            audioThread = new Thread(AudioPump) { IsBackground = true, Name = "OpenDMap Audio" };
            audioThread.Start();
        }
    }

    private void AudioPump()
    {
        const int BufferShorts = 1764 * 2, BufferBytes = BufferShorts * sizeof(short);
        var format = new WaveFormatEx
        {
            FormatTag = 1, Channels = 2, SamplesPerSec = WavSample.OutputRate,
            BitsPerSample = 16, BlockAlign = 4, AvgBytesPerSec = WavSample.OutputRate * 4,
        };
        if (WinMm.waveOutOpen(out nint hWaveOut, -1, ref format, 0, 0, 0) != 0 || hWaveOut == 0)
        {
            lock (mixLock) running = false;
            return;
        }

        var slots = new WaveSlot[4];
        try
        {
            for (int i = 0; i < slots.Length; i++)
            {
                slots[i] = new(BufferShorts);
                slots[i].PcmPin = GCHandle.Alloc(slots[i].Pcm, GCHandleType.Pinned);
                var hdr = new WaveHdr { Data = slots[i].PcmPin.AddrOfPinnedObject(), BufferLength = BufferBytes, Flags = WinMm.WhdrDone };
                slots[i].HdrPin = GCHandle.Alloc(hdr, GCHandleType.Pinned);
            }
            int idleLoops = 0;
            while (!disposed)
            {
                if (PumpSlots(hWaveOut, slots, BufferBytes)) idleLoops = 0;
                else if (++idleLoops > 12) break; // ~180ms silent -> release device
                Thread.Sleep(15);
            }
        }
        finally
        {
            _ = WinMm.waveOutReset(hWaveOut);
            for (int i = 0; i < slots.Length; i++) ReleaseSlot(hWaveOut, ref slots[i]);
            _ = WinMm.waveOutClose(hWaveOut);
            lock (mixLock) running = false;
            if (!disposed && HasActiveAudio) EnsureOutputState();
        }
    }

    private bool PumpSlots(nint hWaveOut, WaveSlot[] slots, uint bufferBytes)
    {
        bool active = false;
        int hdrSize = Marshal.SizeOf<WaveHdr>();
        for (int i = 0; i < slots.Length; i++)
        {
            nint ptr = slots[i].HdrPin.AddrOfPinnedObject();
            var hdr = Marshal.PtrToStructure<WaveHdr>(ptr);
            if ((hdr.Flags & WinMm.WhdrDone) == 0) { active = true; continue; }
            if (slots[i].Prepared) { _ = WinMm.waveOutUnprepareHeader(hWaveOut, ptr, hdrSize); slots[i].Prepared = false; }
            if (!MixSlice(slots[i].Pcm)) continue;
            (hdr.Flags, hdr.BufferLength) = (0, bufferBytes);
            Marshal.StructureToPtr(hdr, ptr, false);
            if (WinMm.waveOutPrepareHeader(hWaveOut, ptr, hdrSize) == 0)
            {
                slots[i].Prepared = true;
                active |= WinMm.waveOutWrite(hWaveOut, ptr, hdrSize) == 0;
            }
        }
        return active;
    }

    private static void ReleaseSlot(nint hWaveOut, ref WaveSlot slot)
    {
        if (slot.Prepared) _ = WinMm.waveOutUnprepareHeader(hWaveOut, slot.HdrPin.AddrOfPinnedObject(), Marshal.SizeOf<WaveHdr>());
        if (slot.HdrPin.IsAllocated) slot.HdrPin.Free();
        if (slot.PcmPin.IsAllocated) slot.PcmPin.Free();
    }

    public void Dispose()
    {
        disposed = true;
        StopAll();
        if (audioThread is { IsAlive: true } thread) thread.Join(500);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveFormatEx { public ushort FormatTag, Channels; public uint SamplesPerSec, AvgBytesPerSec; public ushort BlockAlign, BitsPerSample, Size; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr { public nint Data; public uint BufferLength, BytesRecorded; public nint User; public uint Flags, Loops; public nint Next, Reserved; }

    private static class WinMm
    {
        public const uint WhdrDone = 1;
        [DllImport("winmm.dll")] public static extern int waveOutOpen(out nint hWaveOut, int uDeviceID, ref WaveFormatEx lpFormat, nint dwCallback, nint dwInstance, uint dwFlags);
        [DllImport("winmm.dll")] public static extern int waveOutPrepareHeader(nint hWaveOut, nint lpWaveOutHdr, int uSize);
        [DllImport("winmm.dll")] public static extern int waveOutUnprepareHeader(nint hWaveOut, nint lpWaveOutHdr, int uSize);
        [DllImport("winmm.dll")] public static extern int waveOutWrite(nint hWaveOut, nint lpWaveOutHdr, int uSize);
        [DllImport("winmm.dll")] public static extern int waveOutReset(nint hWaveOut);
        [DllImport("winmm.dll")] public static extern int waveOutClose(nint hWaveOut);
    }
}
