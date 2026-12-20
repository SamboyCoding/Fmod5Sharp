using System;
using System.Buffers.Binary;
using Fmod5Sharp.FmodTypes;

namespace Fmod5Sharp.CodecRebuilders;

public static class FmodMpegRebuilder
{
    private const int FsbPadding = 4;

    private static readonly int[] Versions = { 3, -1, 2, 1 };
    private static readonly int[] Layers = { -1, 3, 2, 1 };

    private static readonly int[][] BitRates =
    {
        new[] { 0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448, -1 },
        new[] { 0, 32, 48, 56,  64,  80,  96, 112, 128, 160, 192, 224, 256, 320, 384, -1 },
        new[] { 0, 32, 40, 48,  56,  64,  80,  96, 112, 128, 160, 192, 224, 256, 320, -1 },
        new[] { 0, 32, 48, 56,  64,  80,  96, 112, 128, 144, 160, 176, 192, 224, 256, -1 },
        new[] { 0,  8, 16, 24,  32,  40,  48,  56,  64,  80,  96, 112, 128, 144, 160, -1 },
    };

    private static readonly int[][] SampleRates =
    {
        new[] { 44100, 48000, 32000, -1 },
        new[] { 22050, 24000, 16000, -1 },
        new[] { 11025, 12000,  8000, -1 },
    };

    private static readonly int[][] FrameSamples =
    {
        new[] { 384, 1152, 1152 },
        new[] { 384, 1152,  576 },
        new[] { 384, 1152,  576 },
    };

    public static byte[] Rebuild(FmodSample sample)
    {
        if (sample.Metadata.Channels > 2)
            throw new NotSupportedException($"Multichannel MPEG ({sample.Metadata.Channels} channels) is not supported");

        var sampleBytes = sample.SampleBytes.AsSpan();
        var output = new byte[sampleBytes.Length];
        var outputPos = 0;
        var offset = 0;

        while (offset + 4 <= sampleBytes.Length)
        {
            var header = BinaryPrimitives.ReadUInt32BigEndian(sampleBytes.Slice(offset, 4));
            if (!TryParseFrameHeader(header, out var layer, out var frameSize))
                break;

            if (offset + frameSize > sampleBytes.Length)
                break;

            sampleBytes.Slice(offset, frameSize).CopyTo(output.AsSpan(outputPos, frameSize));
            outputPos += frameSize;

            var padding = 0;
            if (layer == 3)
            {
                var remainder = frameSize % FsbPadding;
                if (remainder != 0)
                    padding = FsbPadding - remainder;

                if (frameSize == 0xD0 && offset + frameSize + padding + 4 <= sampleBytes.Length)
                {
                    var nextHeader = BinaryPrimitives.ReadUInt32BigEndian(sampleBytes.Slice(offset + frameSize + padding, 4));
                    if ((nextHeader & 0xFFE00000) != 0xFFE00000)
                        padding = FsbPadding;
                }
            }

            offset += frameSize + padding;
        }

        if (outputPos == 0)
            return Array.Empty<byte>();

        if (outputPos == output.Length)
            return output;

        var trimmed = new byte[outputPos];
        Buffer.BlockCopy(output, 0, trimmed, 0, outputPos);
        return trimmed;
    }

    internal static bool TryParseFrameHeader(uint header, out int layer, out int frameSize)
    {
        layer = 0;
        frameSize = 0;

        if ((header >> 21) != 0x7FF)
            return false;

        var version = Versions[(header >> 19) & 0x3];
        if (version <= 0)
            return false;

        layer = Layers[(header >> 17) & 0x3];
        if (layer <= 0 || layer > 3)
            return false;

        var bitRateTableIndex = version == 1 ? layer - 1 : 3 + (layer == 1 ? 0 : 1);
        var bitRate = BitRates[bitRateTableIndex][(header >> 12) & 0xF];
        if (bitRate <= 0)
            return false;

        var sampleRate = SampleRates[version - 1][(header >> 10) & 0x3];
        if (sampleRate <= 0)
            return false;

        var paddingBit = (int)((header >> 9) & 0x1);
        var samplesPerFrame = FrameSamples[version - 1][layer - 1];

        frameSize = samplesPerFrame switch
        {
            384 => (12 * bitRate * 1000 / sampleRate + paddingBit) * 4,
            576 => 72 * bitRate * 1000 / sampleRate + paddingBit,
            1152 => 144 * bitRate * 1000 / sampleRate + paddingBit,
            _ => 0,
        };

        return frameSize >= 4;
    }
}
