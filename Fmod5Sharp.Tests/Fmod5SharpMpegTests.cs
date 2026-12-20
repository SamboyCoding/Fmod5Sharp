using System;
using System.Buffers.Binary;
using System.IO;
using Fmod5Sharp.CodecRebuilders;
using Fmod5Sharp.FmodTypes;
using Fmod5Sharp.Util;
using NAudio.Wave;
using Xunit;

namespace Fmod5Sharp.Tests;

public class Fmod5SharpMpegTests
{
    [Fact]
    public void MpegFsbFileCanBeLoaded()
    {
        var rawData = this.LoadResource("mpeg.fsb");

        var fsb = FsbLoader.LoadFsbFromByteArray(rawData);

        Assert.Equal(FmodAudioType.MPEG, fsb.Header.AudioType);
        Assert.True(fsb.Header.AudioType.IsSupported());
        Assert.Equal("mp3", fsb.Header.AudioType.FileExtension());
        Assert.Single(fsb.Samples);
        Assert.Equal(1u, fsb.Samples[0].Metadata.Channels);
        Assert.Equal(44100, fsb.Samples[0].Metadata.Frequency);
    }

    [Fact]
    public void MpegFilesCanBeRebuilt()
    {
        var rawData = this.LoadResource("mpeg.fsb");
        var fsb = FsbLoader.LoadFsbFromByteArray(rawData);
        var sample = fsb.Samples[0];

        var ok = sample.RebuildAsStandardFileFormat(out var mp3Bytes, out var extension);

        Assert.True(ok);
        Assert.Equal("mp3", extension);
        Assert.NotNull(mp3Bytes);
        Assert.True(mp3Bytes.Length < sample.SampleBytes.Length);

        using var ms = new MemoryStream(mp3Bytes);
        var totalSamples = 0u;
        var frameCount = 0;

        while (ms.Position < ms.Length)
        {
            var frame = Mp3Frame.LoadFromStream(ms);
            Assert.NotNull(frame);
            Assert.Equal(44100, frame.SampleRate);
            Assert.Equal(ChannelMode.Mono, frame.ChannelMode);
            totalSamples += (uint)frame.SampleCount;
            frameCount++;
        }

        Assert.Equal(ms.Length, ms.Position);
        Assert.Equal(sample.Metadata.SampleCount, totalSamples);
        Assert.True(frameCount > 0);
    }

    [Fact]
    public void MpegStereoWithGarbagePaddingCanBeRebuilt()
    {
        var frame1 = MakeFrame(0xFFFB9000, 417, 0x11);
        var frame2 = MakeFrame(0xFFFB9200, 418, 0x22);
        var frame3 = MakeFrame(0xFFFB9000, 417, 0x33);

        using var sampleData = new MemoryStream();
        sampleData.Write(frame1);
        sampleData.Write(new byte[] { 0xFF, 0xFB, 0x90 }); // false sync inside padding
        sampleData.Write(frame2);
        sampleData.Write(new byte[] { 0xDE, 0xAD });
        sampleData.Write(frame3);
        sampleData.Write(new byte[] { 0xFF, 0xE0, 0x00 });
        sampleData.Write(new byte[16]);

        var fsbBytes = BuildMpegFsb5(channels: 2, frequencyId: 8, sampleCount: 1152 * 3, sampleData.ToArray());
        var fsb = FsbLoader.LoadFsbFromByteArray(fsbBytes);
        var sample = fsb.Samples[0];

        Assert.Equal(2u, sample.Metadata.Channels);
        Assert.True(sample.Metadata.IsStereo);

        var ok = sample.RebuildAsStandardFileFormat(out var mp3Bytes, out var extension);

        Assert.True(ok);
        Assert.Equal("mp3", extension);
        Assert.NotNull(mp3Bytes);

        var expected = Concat(frame1, frame2, frame3);
        Assert.Equal(expected, mp3Bytes);

        using var ms = new MemoryStream(mp3Bytes);
        var frames = 0;
        while (ms.Position < ms.Length)
        {
            var frame = Mp3Frame.LoadFromStream(ms);
            Assert.NotNull(frame);
            Assert.Equal(ChannelMode.Stereo, frame.ChannelMode);
            frames++;
        }
        Assert.Equal(3, frames);
    }

    [Fact]
    public void Mpeg2Layer3AndMpeg1Layer2CanBeRebuilt()
    {
        var mp25Frame = MakeFrame(0xFFF382C0, 209, 0x44);
        using var mp25Data = new MemoryStream();
        mp25Data.Write(mp25Frame);
        mp25Data.Write(new byte[] { 0xAA, 0xBB, 0xCC });
        mp25Data.Write(mp25Frame);

        var fsbMpeg2 = FsbLoader.LoadFsbFromByteArray(BuildMpegFsb5(channels: 1, frequencyId: 5, sampleCount: 576 * 2, mp25Data.ToArray()));
        var rebuiltMpeg2 = FmodMpegRebuilder.Rebuild(fsbMpeg2.Samples[0]);
        Assert.Equal(Concat(mp25Frame, mp25Frame), rebuiltMpeg2);

        var layer2Frame = MakeFrame(0xFFFD8000, 417, 0x55);
        var layer2Raw = Concat(layer2Frame, layer2Frame);
        var fsbLayer2 = FsbLoader.LoadFsbFromByteArray(BuildMpegFsb5(channels: 2, frequencyId: 8, sampleCount: 1152 * 2, layer2Raw));
        var rebuiltLayer2 = FmodMpegRebuilder.Rebuild(fsbLayer2.Samples[0]);
        Assert.Equal(layer2Raw, rebuiltLayer2);
    }

    [Fact]
    public void MpegD0FramePaddingQuirkIsHandled()
    {
        var frameA = MakeFrame(0xFFFB50C0, 0xD0, 0x12);
        var frameB = MakeFrame(0xFFFB50C0, 0xD0, 0x34);

        var normalFsb = FsbLoader.LoadFsbFromByteArray(BuildMpegFsb5(1, 8, 1152 * 2, Concat(frameA, frameB)));
        Assert.Equal(Concat(frameA, frameB), FmodMpegRebuilder.Rebuild(normalFsb.Samples[0]));

        var quirkyFsb = FsbLoader.LoadFsbFromByteArray(BuildMpegFsb5(1, 8, 1152 * 2, Concat(frameA, new byte[4], frameB)));
        Assert.Equal(Concat(frameA, frameB), FmodMpegRebuilder.Rebuild(quirkyFsb.Samples[0]));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    public void MultichannelMpegIsRejectedCleanly(int channels)
    {
        var frame = MakeFrame(0xFFFB9000, 417, 0x11);
        var fsbBytes = BuildMpegFsb5(channels, frequencyId: 8, sampleCount: 1152, frame);
        var fsb = FsbLoader.LoadFsbFromByteArray(fsbBytes);
        var sample = fsb.Samples[0];

        Assert.Equal((uint)channels, sample.Metadata.Channels);
        Assert.False(sample.RebuildAsStandardFileFormat(out var data, out var extension));
        Assert.Null(data);
        Assert.Null(extension);
        Assert.Throws<NotSupportedException>(() => FmodMpegRebuilder.Rebuild(sample));
    }

    private static byte[] MakeFrame(uint header, int frameSize, byte fill)
    {
        var frame = new byte[frameSize];
        BinaryPrimitives.WriteUInt32BigEndian(frame, header);
        Array.Fill(frame, fill, 4, frameSize - 4);
        return frame;
    }

    private static byte[] Concat(params byte[][] arrays)
    {
        var total = 0;
        foreach (var arr in arrays)
            total += arr.Length;

        var result = new byte[total];
        var pos = 0;
        foreach (var arr in arrays)
        {
            Buffer.BlockCopy(arr, 0, result, pos, arr.Length);
            pos += arr.Length;
        }
        return result;
    }

    private static byte[] BuildMpegFsb5(int channels, uint frequencyId, uint sampleCount, byte[] sampleBytes)
    {
        var useChannelChunk = channels is not (1 or 2 or 6 or 8);
        var channelBits = channels switch
        {
            1 => 0UL,
            2 => 1UL,
            6 => 2UL,
            8 => 3UL,
            _ => 0UL,
        };

        var sampleHeaderSize = useChannelChunk ? 8u + 4u + 1u : 8u;
        var dataSize = (uint)sampleBytes.Length;

        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms);

        writer.Write("FSB5"u8);
        writer.Write(1u);
        writer.Write(1u);
        writer.Write(sampleHeaderSize);
        writer.Write(0u);
        writer.Write(dataSize);
        writer.Write((uint)FmodAudioType.MPEG);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(0UL);
        writer.Write(0UL);
        writer.Write(0UL);

        var sampleMode = (useChannelChunk ? 1UL : 0UL)
                         | ((ulong)(frequencyId & 0xF) << 1)
                         | (channelBits << 5)
                         | ((ulong)sampleCount << 34);
        writer.Write(sampleMode);

        if (useChannelChunk)
        {
            var chunkHeader = (1u << 1) | (1u << 25);
            writer.Write(chunkHeader);
            writer.Write((byte)channels);
        }

        writer.Write(sampleBytes);
        return ms.ToArray();
    }
}
