using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace OpenDMap.App;

/// <summary>
/// Zero-dependency in-memory MP3 decoder using Windows' built-in Audio Compression Manager (<c>msacm32.dll</c> MPEG Layer-3 codec),
/// producing 44.1 kHz stereo 16-bit PCM <see cref="WavSample"/> clips for Conquer <c>MusicRegion.ini</c> and <c>sound/*.mp3</c> files.
/// </summary>
internal static class Mp3Decoder
{
    private const int MaxSeconds = 300;
    private const uint ConvertBlockAlign = 4;

    private static readonly int[,] BitratesKbps =
    {
        { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0 },
        { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 0 },
    };

    private static readonly int[,] SampleRates =
    {
        { 11025, 12000, 8000, 0 },
        { 0, 0, 0, 0 },
        { 22050, 24000, 16000, 0 },
        { 44100, 48000, 32000, 0 },
    };

    private readonly record struct FrameInfo(int Channels, int SampleRate, int AvgBytesPerSec, int FrameBytes);

    public static WavSample? TryDecode(ReadOnlySpan<byte> data)
    {
        if (!OperatingSystem.IsWindows() || data.Length < 32)
            return null;
        int start = SkipId3v2(data);
        if (!FindFirstFrame(data, ref start, out var frame))
            return null;
        return DecodeWithAcm(data[start..], frame);
    }

    private static WavSample? DecodeWithAcm(ReadOnlySpan<byte> mp3Data, FrameInfo frame)
    {
        var srcFmt = BuildSourceFormat(frame);
        var dstFmt = BuildPcmFormat(frame.Channels, frame.SampleRate);
        if (Acm.acmStreamOpen(out nint stream, 0, ref srcFmt, ref dstFmt, 0, 0, 0, 0) != 0 || stream == 0)
            return null;
        try
        {
            int maxInput = Math.Min(mp3Data.Length, Math.Max(65536, frame.AvgBytesPerSec * MaxSeconds));
            byte[] srcBytes = mp3Data[..maxInput].ToArray();
            if (Acm.acmStreamSize(stream, (uint)maxInput, out uint outCap, 0) != 0 || outCap == 0)
                outCap = (uint)Math.Min(120_000_000L, (long)frame.SampleRate * frame.Channels * 2 * MaxSeconds);
            byte[] dstBytes = new byte[outCap];
            int decodedBytes = ConvertPinned(stream, srcBytes, dstBytes);
            return decodedBytes >= 4 ? ToStereoSample(dstBytes.AsSpan(0, decodedBytes), frame.Channels, frame.SampleRate) : null;
        }
        finally
        {
            _ = Acm.acmStreamClose(stream, 0);
        }
    }

    private static int ConvertPinned(nint stream, byte[] srcBytes, byte[] dstBytes)
    {
        var srcPin = GCHandle.Alloc(srcBytes, GCHandleType.Pinned);
        var dstPin = GCHandle.Alloc(dstBytes, GCHandleType.Pinned);
        try
        {
            var hdr = new AcmStreamHeader
            {
                StructBytes = (uint)Marshal.SizeOf<AcmStreamHeader>(),
                Source = srcPin.AddrOfPinnedObject(),
                SourceLength = (uint)srcBytes.Length,
                Dest = dstPin.AddrOfPinnedObject(),
                DestLength = (uint)dstBytes.Length,
            };
            if (Acm.acmStreamPrepareHeader(stream, ref hdr, 0) != 0)
                return 0;
            int rc = Acm.acmStreamConvert(stream, ref hdr, ConvertBlockAlign);
            int used = (int)hdr.DestLengthUsed;
            _ = Acm.acmStreamUnprepareHeader(stream, ref hdr, 0);
            return rc == 0 ? used : 0;
        }
        finally
        {
            if (dstPin.IsAllocated) dstPin.Free();
            if (srcPin.IsAllocated) srcPin.Free();
        }
    }

    private static WavSample? ToStereoSample(ReadOnlySpan<byte> pcm, int channels, int sampleRate)
    {
        int blockAlign = channels * 2;
        int srcFrames = pcm.Length / blockAlign;
        if (srcFrames <= 0)
            return null;
        int dstFrames = sampleRate == WavSample.OutputRate
            ? srcFrames
            : Math.Max(1, (int)Math.Round((double)srcFrames * WavSample.OutputRate / sampleRate));
        short[] output = new short[dstFrames * 2];
        if (sampleRate == WavSample.OutputRate)
        {
            CopyNativeRate(pcm, channels, srcFrames, output);
            return new(output);
        }
        ResampleToOutputRate(pcm, channels, srcFrames, dstFrames, output);
        return new(output);
    }

    private static void CopyNativeRate(ReadOnlySpan<byte> pcm, int channels, int frames, short[] output)
    {
        int stride = channels * 2;
        for (int f = 0; f < frames; f++)
        {
            short l = BinaryPrimitives.ReadInt16LittleEndian(pcm.Slice(f * stride, 2));
            short r = channels >= 2 ? BinaryPrimitives.ReadInt16LittleEndian(pcm.Slice(f * stride + 2, 2)) : l;
            output[f * 2] = l;
            output[f * 2 + 1] = r;
        }
    }

    private static void ResampleToOutputRate(ReadOnlySpan<byte> pcm, int channels, int srcFrames, int dstFrames, short[] output)
    {
        int stride = channels * 2;
        double ratio = (double)(srcFrames - 1) / Math.Max(1, dstFrames - 1);
        for (int f = 0; f < dstFrames; f++)
        {
            double pos = f * ratio;
            int i0 = Math.Clamp((int)pos, 0, srcFrames - 1);
            int i1 = Math.Min(i0 + 1, srcFrames - 1);
            float frac = (float)(pos - i0);
            short l0 = BinaryPrimitives.ReadInt16LittleEndian(pcm.Slice(i0 * stride, 2));
            short l1 = BinaryPrimitives.ReadInt16LittleEndian(pcm.Slice(i1 * stride, 2));
            short r0 = channels >= 2 ? BinaryPrimitives.ReadInt16LittleEndian(pcm.Slice(i0 * stride + 2, 2)) : l0;
            short r1 = channels >= 2 ? BinaryPrimitives.ReadInt16LittleEndian(pcm.Slice(i1 * stride + 2, 2)) : l1;
            output[f * 2] = (short)Math.Clamp((int)MathF.Round(l0 + (l1 - l0) * frac), short.MinValue, short.MaxValue);
            output[f * 2 + 1] = (short)Math.Clamp((int)MathF.Round(r0 + (r1 - r0) * frac), short.MinValue, short.MaxValue);
        }
    }

    private static int SkipId3v2(ReadOnlySpan<byte> d)
    {
        if (d.Length < 10 || d[0] != 'I' || d[1] != 'D' || d[2] != '3')
            return 0;
        int size = ((d[6] & 0x7F) << 21) | ((d[7] & 0x7F) << 14) | ((d[8] & 0x7F) << 7) | (d[9] & 0x7F);
        return Math.Min(d.Length, 10 + size);
    }

    private static bool FindFirstFrame(ReadOnlySpan<byte> d, ref int pos, out FrameInfo info)
    {
        info = default;
        int limit = Math.Min(d.Length - 4, pos + 65536);
        for (int i = pos; i <= limit; i++)
        {
            if (!TryParseHeader(d.Slice(i, 4), out var candidate))
                continue;
            if (i + candidate.FrameBytes + 4 <= d.Length
                && (!TryParseHeader(d.Slice(i + candidate.FrameBytes, 4), out var next) || next.SampleRate != candidate.SampleRate))
                continue;
            pos = i;
            info = candidate;
            return true;
        }
        return false;
    }

    private static bool TryParseHeader(ReadOnlySpan<byte> h, out FrameInfo info)
    {
        info = default;
        if (h[0] != 0xFF || (h[1] & 0xE0) != 0xE0)
            return false;
        int ver = (h[1] >> 3) & 3, layer = (h[1] >> 1) & 3;
        if (ver == 1 || layer != 1)
            return false;
        int kbps = BitratesKbps[ver == 3 ? 0 : 1, (h[2] >> 4) & 0xF];
        int rate = SampleRates[ver, (h[2] >> 2) & 3];
        if (kbps == 0 || rate == 0)
            return false;
        int channels = ((h[3] >> 6) & 3) == 3 ? 1 : 2;
        int frameBytes = (ver == 3 ? 144000 : 72000) * kbps / rate + ((h[2] >> 1) & 1);
        if (frameBytes < 24)
            return false;
        info = new(channels, rate, kbps * 125, frameBytes);
        return true;
    }

    private static MpegLayer3WaveFormat BuildSourceFormat(FrameInfo f) => new()
    {
        FormatTag = 0x0055, Channels = (ushort)f.Channels, SamplesPerSec = (uint)f.SampleRate,
        AvgBytesPerSec = (uint)f.AvgBytesPerSec, BlockAlign = 1, BitsPerSample = 0, Size = 12,
        Id = 1, Flags = 2, BlockSize = (ushort)f.FrameBytes, FramesPerBlock = 1, CodecDelay = 1393,
    };

    private static PcmWaveFormat BuildPcmFormat(int channels, int sampleRate) => new()
    {
        FormatTag = 1, Channels = (ushort)channels, SamplesPerSec = (uint)sampleRate,
        BitsPerSample = 16, BlockAlign = (ushort)(channels * 2), AvgBytesPerSec = (uint)(sampleRate * channels * 2),
    };

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct PcmWaveFormat
    {
        public ushort FormatTag, Channels;
        public uint SamplesPerSec, AvgBytesPerSec;
        public ushort BlockAlign, BitsPerSample, Size;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct MpegLayer3WaveFormat
    {
        public ushort FormatTag, Channels;
        public uint SamplesPerSec, AvgBytesPerSec;
        public ushort BlockAlign, BitsPerSample, Size, Id;
        public uint Flags;
        public ushort BlockSize, FramesPerBlock, CodecDelay;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AcmStreamHeader
    {
        public uint StructBytes, Status;
        public nint User, Source;
        public uint SourceLength, SourceLengthUsed;
        public nint SourceUser, Dest;
        public uint DestLength, DestLengthUsed;
        public nint DestUser;
        public nint R0, R1, R2, R3, R4, R5, R6, R7, R8, R9, R10, R11, R12, R13, R14;
    }

    private static class Acm
    {
        [DllImport("msacm32.dll")]
        public static extern int acmStreamOpen(out nint phad, nint had, ref MpegLayer3WaveFormat pwfxSrc, ref PcmWaveFormat pwfxDst,
            nint pwfltr, nint dwCallback, nint dwInstance, uint fdwOpen);
        [DllImport("msacm32.dll")]
        public static extern int acmStreamSize(nint has, uint cbInput, out uint pdwOutputBytes, uint fdwSize);
        [DllImport("msacm32.dll")]
        public static extern int acmStreamPrepareHeader(nint has, ref AcmStreamHeader pash, uint fdwPrepare);
        [DllImport("msacm32.dll")]
        public static extern int acmStreamConvert(nint has, ref AcmStreamHeader pash, uint fdwConvert);
        [DllImport("msacm32.dll")]
        public static extern int acmStreamUnprepareHeader(nint has, ref AcmStreamHeader pash, uint fdwUnprepare);
        [DllImport("msacm32.dll")]
        public static extern int acmStreamClose(nint has, uint fdwClose);
    }
}
