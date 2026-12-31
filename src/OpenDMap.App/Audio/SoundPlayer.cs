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

    /// <summary>Interleaved stereo samples (L, R, L, R...).</summary>
    public short[] Samples { get; } = samples;
    public int FrameCount => Samples.Length / 2;

    public static WavSample? TryDecode(ReadOnlySpan<byte> data)
    {
        if (data.Length < 44 || !data[..4].SequenceEqual("RIFF"u8) || !data.Slice(8, 4).SequenceEqual("WAVE"u8))
            return null;

        int pos = 12;
        ushort formatTag = 0, channels = 0, bitsPerSample = 0;
        int sampleRate = 0;
        ReadOnlySpan<byte> pcm = default;
        bool hasFmt = false, hasData = false;

        while (pos + 8 <= data.Length)
        {
            var id = data.Slice(pos, 4);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos + 4, 4));
            pos += 8;
            int chunkLen = (int)Math.Min(size, (uint)(data.Length - pos));
            var chunk = data.Slice(pos, chunkLen);

            if (id.SequenceEqual("fmt "u8) && chunk.Length >= 16)
            {
                formatTag = BinaryPrimitives.ReadUInt16LittleEndian(chunk[..2]);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(chunk.Slice(2, 2));
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(chunk.Slice(4, 4));
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(chunk.Slice(14, 2));
                if (formatTag == 0xFFFE && chunk.Length >= 40) // WAVE_FORMAT_EXTENSIBLE
                    formatTag = BinaryPrimitives.ReadUInt16LittleEndian(chunk.Slice(24, 2));
                hasFmt = true;
            }
            else if (id.SequenceEqual("data"u8))
            {
                pcm = chunk;
                hasData = true;
                if (hasFmt)
                    break;
            }

            pos += chunkLen + (chunkLen & 1);
        }

        if (!hasFmt || !hasData || pcm.IsEmpty || channels is 0 or > 8 || sampleRate is < 2000 or > 384000)
            return null;
        if (formatTag is not (1 or 3)) // 1 = PCM, 3 = IEEE float
            return null;

        int bytesPerSample = bitsPerSample / 8;
        if (bytesPerSample is not (1 or 2 or 3 or 4))
            return null;
        int blockAlign = channels * bytesPerSample;
        int srcFrames = pcm.Length / blockAlign;
        if (srcFrames <= 0 || srcFrames > OutputRate * 300) // cap at 5 minutes per clip
            return null;

        // Decode source frames into float L/R [-1..1]
        var srcL = new float[srcFrames];
        var srcR = new float[srcFrames];
        for (int f = 0; f < srcFrames; f++)
        {
            int baseOff = f * blockAlign;
            float left = ReadChannel(pcm, baseOff, formatTag, bytesPerSample);
            float right = channels >= 2 ? ReadChannel(pcm, baseOff + bytesPerSample, formatTag, bytesPerSample) : left;
            srcL[f] = left;
            srcR[f] = right;
        }

        if (sampleRate == OutputRate)
        {
            var direct = new short[srcFrames * 2];
            for (int f = 0; f < srcFrames; f++)
            {
                direct[f * 2] = ToInt16(srcL[f]);
                direct[f * 2 + 1] = ToInt16(srcR[f]);
            }
            return new(direct);
        }

        int dstFrames = Math.Max(1, (int)Math.Round((double)srcFrames * OutputRate / sampleRate));
        var resampled = new short[dstFrames * 2];
        double ratio = (double)(srcFrames - 1) / Math.Max(1, dstFrames - 1);
        for (int f = 0; f < dstFrames; f++)
        {
            double srcPos = f * ratio;
            int i0 = Math.Clamp((int)srcPos, 0, srcFrames - 1);
            int i1 = Math.Min(i0 + 1, srcFrames - 1);
            float frac = (float)(srcPos - i0);
            resampled[f * 2] = ToInt16(srcL[i0] + (srcL[i1] - srcL[i0]) * frac);
            resampled[f * 2 + 1] = ToInt16(srcR[i0] + (srcR[i1] - srcR[i0]) * frac);
        }
        return new(resampled);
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
            3 => ((pcm[offset] | (pcm[offset + 1] << 8) | ((sbyte)pcm[offset + 2] << 16))) / 8388608f,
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

    private sealed class LoopVoice(WavSample sample)
    {
        public WavSample Sample { get; } = sample;
        public int Frame;
        public float GainL, GainR;
    }

    private sealed class OneShotVoice(string key, WavSample sample, float gain)
    {
        public string Key { get; } = key;
        public WavSample Sample { get; } = sample;
        public float Gain { get; } = gain;
        public int Frame;
    }

    private readonly Lock mixLock = new();
    private readonly Dictionary<string, LoopVoice> loops = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, WavSample?> cache = new(StringComparer.OrdinalIgnoreCase);
    private GameFiles? cachedFiles;
    private OneShotVoice? oneShot;
    private Thread? audioThread;
    private volatile bool running, disposed;

    /// <summary>Set false in automated tests when only software mixing should be exercised without opening hardware audio.</summary>
    internal bool EnableHardwareOutput { get; set; } = OperatingSystem.IsWindows();

    public bool HasActiveAudio
    {
        get
        {
            lock (mixLock)
                return loops.Count > 0 || oneShot is not null;
        }
    }

    public WavSample? LoadSample(GameFiles files, string path)
    {
        if (!ReferenceEquals(cachedFiles, files))
        {
            cache.Clear();
            cachedFiles = files;
        }
        if (string.IsNullOrWhiteSpace(path))
            return null;
        string key = GameText.PathKey(path);
        return cache.GetOrAdd(key, _ =>
        {
            try
            {
                return files.Read(path) is { } bytes ? WavSample.TryDecode(bytes) : null;
            }
            catch (Exception e) when (FileProblems.Is(e))
            {
                return null;
            }
        });
    }

    /// <summary>Updates the looping spatial map voices heard from <paramref name="listenerX"/>, <paramref name="listenerY"/>.</summary>
    public void SetMapSounds(GameFiles? files, IEnumerable<(int Id, SoundObject Sound)> sounds, double listenerX, double listenerY)
    {
        var active = new List<AmbientSource>();
        if (files is not null)
        {
            foreach (var (id, sound) in sounds)
            {
                int range = sound.Range > 0 ? sound.Range : 800;
                double dx = sound.X - listenerX, dy = sound.Y - listenerY;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist >= range)
                    continue;
                float falloff = (float)(1.0 - dist / range);
                float baseGain = falloff * Math.Clamp(sound.Volume / 100f, 0f, 1.25f) * 0.75f;
                if (baseGain <= 0.005f || LoadSample(files, sound.File.Value) is not { } sample || sample.FrameCount == 0)
                    continue;
                float pan = Math.Clamp((float)(dx / Math.Max(250.0, range)), -0.8f, 0.8f);
                float gainL = baseGain * Math.Clamp(1f - pan * 0.5f, 0.2f, 1.2f);
                float gainR = baseGain * Math.Clamp(1f + pan * 0.5f, 0.2f, 1.2f);
                active.Add(new($"{id}:{GameText.PathKey(sound.File.Value)}", sample, gainL, gainR));
            }
        }

        // Keep at most 8 loudest sources so dense maps stay clear and crisp
        var top = active.OrderByDescending(a => a.GainL + a.GainR).Take(8).ToArray();
        lock (mixLock)
        {
            var keep = top.Select(t => t.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string old in loops.Keys.Where(k => !keep.Contains(k)).ToArray())
                loops.Remove(old);
            foreach (var src in top)
            {
                if (!loops.TryGetValue(src.Key, out var voice))
                    loops[src.Key] = voice = new(src.Sample);
                voice.GainL = src.GainL;
                voice.GainR = src.GainR;
            }
        }
        EnsureOutputState();
    }

    public void StopMapSounds()
    {
        lock (mixLock)
            loops.Clear();
        EnsureOutputState();
    }

    /// <summary>Plays a single sound clip once (or stops it if the same clip is already previewing).</summary>
    public bool Preview(GameFiles files, string path, int volume = 80, bool toggleIfSame = false)
    {
        string key = GameText.PathKey(path);
        lock (mixLock)
        {
            if (toggleIfSame && oneShot is not null && oneShot.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                oneShot = null;
                return false;
            }
        }
        if (LoadSample(files, path) is not { FrameCount: > 0 } sample)
            return false;
        float gain = Math.Clamp((volume > 0 ? volume : 80) / 100f, 0.15f, 1.1f) * 0.85f;
        lock (mixLock)
            oneShot = new(key, sample, gain);
        EnsureOutputState();
        return true;
    }

    public void StopAll()
    {
        lock (mixLock)
        {
            loops.Clear();
            oneShot = null;
        }
    }

    /// <summary>Mixes <c>stereoInterleaved.Length / 2</c> stereo frames into <paramref name="stereoInterleaved"/>.</summary>
    internal bool MixSlice(Span<short> stereoInterleaved)
    {
        stereoInterleaved.Clear();
        int frames = stereoInterleaved.Length / 2;
        if (frames <= 0)
            return false;

        lock (mixLock)
        {
            if (loops.Count == 0 && oneShot is null)
                return false;

            Span<int> accum = frames <= 4096 ? stackalloc int[frames * 2] : new int[frames * 2];
            accum.Clear();

            foreach (var voice in loops.Values)
            {
                var samples = voice.Sample.Samples;
                int total = voice.Sample.FrameCount;
                if (total <= 0)
                    continue;
                int pos = voice.Frame % total;
                int gL = (int)(voice.GainL * 4096f), gR = (int)(voice.GainR * 4096f);
                for (int f = 0; f < frames; f++)
                {
                    accum[f * 2] += (samples[pos * 2] * gL) >> 12;
                    accum[f * 2 + 1] += (samples[pos * 2 + 1] * gR) >> 12;
                    if (++pos >= total)
                        pos = 0;
                }
                voice.Frame = pos;
            }

            if (oneShot is { } shot)
            {
                var samples = shot.Sample.Samples;
                int total = shot.Sample.FrameCount;
                int g = (int)(shot.Gain * 4096f);
                int pos = shot.Frame;
                int count = Math.Min(frames, total - pos);
                for (int f = 0; f < count; f++)
                {
                    accum[f * 2] += (samples[(pos + f) * 2] * g) >> 12;
                    accum[f * 2 + 1] += (samples[(pos + f) * 2 + 1] * g) >> 12;
                }
                pos += count;
                if (pos >= total)
                    oneShot = null;
                else
                    shot.Frame = pos;
            }

            for (int i = 0; i < stereoInterleaved.Length; i++)
                stereoInterleaved[i] = (short)Math.Clamp(accum[i], short.MinValue, short.MaxValue);
            return true;
        }
    }

    private void EnsureOutputState()
    {
        if (disposed || !EnableHardwareOutput || !OperatingSystem.IsWindows() || !HasActiveAudio)
            return;
        lock (mixLock)
        {
            if (running || disposed)
                return;
            running = true;
            audioThread = new Thread(AudioPump) { IsBackground = true, Name = "OpenDMap Audio" };
            audioThread.Start();
        }
    }

    private void AudioPump()
    {
        const int BufferFrames = 1764; // 40 ms @ 44.1 kHz
        const int BufferShorts = BufferFrames * 2;
        const int BufferBytes = BufferShorts * sizeof(short);
        const int BufferCount = 4;

        var format = new WaveFormatEx
        {
            FormatTag = 1,
            Channels = 2,
            SamplesPerSec = WavSample.OutputRate,
            BitsPerSample = 16,
            BlockAlign = 4,
            AvgBytesPerSec = WavSample.OutputRate * 4,
        };

        if (WinMm.waveOutOpen(out nint hWaveOut, -1, ref format, 0, 0, 0) != 0 || hWaveOut == 0)
        {
            lock (mixLock)
                running = false;
            return;
        }

        short[][] pcmBuffers = new short[BufferCount][];
        GCHandle[] pcmPins = new GCHandle[BufferCount];
        GCHandle[] hdrPins = new GCHandle[BufferCount];
        WaveHdr[] headers = new WaveHdr[BufferCount];
        bool[] prepared = new bool[BufferCount];

        try
        {
            for (int i = 0; i < BufferCount; i++)
            {
                pcmBuffers[i] = new short[BufferShorts];
                pcmPins[i] = GCHandle.Alloc(pcmBuffers[i], GCHandleType.Pinned);
                headers[i] = new WaveHdr
                {
                    Data = pcmPins[i].AddrOfPinnedObject(),
                    BufferLength = BufferBytes,
                    Flags = WinMm.WhdrDone,
                };
                hdrPins[i] = GCHandle.Alloc(headers[i], GCHandleType.Pinned);
            }

            int idleLoops = 0;
            while (!disposed)
            {
                bool fedOrPlaying = false;
                for (int i = 0; i < BufferCount; i++)
                {
                    var hdr = Marshal.PtrToStructure<WaveHdr>(hdrPins[i].AddrOfPinnedObject());
                    if ((hdr.Flags & WinMm.WhdrDone) == 0)
                    {
                        fedOrPlaying = true;
                        continue;
                    }
                    if (prepared[i])
                    {
                        WinMm.waveOutUnprepareHeader(hWaveOut, hdrPins[i].AddrOfPinnedObject(), Marshal.SizeOf<WaveHdr>());
                        prepared[i] = false;
                    }
                    if (!MixSlice(pcmBuffers[i]))
                        continue;

                    hdr.Flags = 0;
                    hdr.BufferLength = BufferBytes;
                    Marshal.StructureToPtr(hdr, hdrPins[i].AddrOfPinnedObject(), false);
                    if (WinMm.waveOutPrepareHeader(hWaveOut, hdrPins[i].AddrOfPinnedObject(), Marshal.SizeOf<WaveHdr>()) == 0)
                    {
                        prepared[i] = true;
                        if (WinMm.waveOutWrite(hWaveOut, hdrPins[i].AddrOfPinnedObject(), Marshal.SizeOf<WaveHdr>()) == 0)
                            fedOrPlaying = true;
                    }
                }

                if (fedOrPlaying)
                    idleLoops = 0;
                else if (++idleLoops > 12) // ~180ms with zero active voices -> release audio device cleanly
                    break;

                Thread.Sleep(15);
            }
        }
        finally
        {
            WinMm.waveOutReset(hWaveOut);
            for (int i = 0; i < BufferCount; i++)
            {
                if (prepared[i])
                    WinMm.waveOutUnprepareHeader(hWaveOut, hdrPins[i].AddrOfPinnedObject(), Marshal.SizeOf<WaveHdr>());
                if (hdrPins[i].IsAllocated)
                    hdrPins[i].Free();
                if (pcmPins[i].IsAllocated)
                    pcmPins[i].Free();
            }
            WinMm.waveOutClose(hWaveOut);
            lock (mixLock)
                running = false;
            if (!disposed && HasActiveAudio)
                EnsureOutputState();
        }
    }

    public void Dispose()
    {
        disposed = true;
        StopAll();
        var thread = audioThread;
        if (thread is { IsAlive: true })
            thread.Join(500);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveFormatEx
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr
    {
        public nint Data;
        public uint BufferLength;
        public uint BytesRecorded;
        public nint User;
        public uint Flags;
        public uint Loops;
        public nint Next;
        public nint Reserved;
    }

    private static class WinMm
    {
        public const uint WhdrDone = 0x00000001;

        [DllImport("winmm.dll")]
        public static extern int waveOutOpen(out nint hWaveOut, int uDeviceID, ref WaveFormatEx lpFormat, nint dwCallback,
            nint dwInstance, uint dwFlags);

        [DllImport("winmm.dll")]
        public static extern int waveOutPrepareHeader(nint hWaveOut, nint lpWaveOutHdr, int uSize);

        [DllImport("winmm.dll")]
        public static extern int waveOutUnprepareHeader(nint hWaveOut, nint lpWaveOutHdr, int uSize);

        [DllImport("winmm.dll")]
        public static extern int waveOutWrite(nint hWaveOut, nint lpWaveOutHdr, int uSize);

        [DllImport("winmm.dll")]
        public static extern int waveOutReset(nint hWaveOut);

        [DllImport("winmm.dll")]
        public static extern int waveOutClose(nint hWaveOut);
    }
}
