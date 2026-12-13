using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace BCCL;

// Timestamps travel with each frame so FFmpeg can repeat frames when capture falls behind.
internal sealed class MatroskaFrames(Stream stream, int width, int height, int fps, bool microphone)
{
    private bool initialized;

    public void Write(ReadOnlySpan<byte> pixels, long milliseconds) => WriteBlock(pixels, milliseconds, 1);

    public void WriteAudio(ReadOnlySpan<byte> pcm, long milliseconds) => WriteBlock(pcm, milliseconds, 2);

    private void WriteBlock(ReadOnlySpan<byte> data, long milliseconds, byte track)
    {
        if (!initialized)
        {
            Initialize();
            initialized = true;
        }

        Span<byte> header = stackalloc byte[23];
        BinaryPrimitives.WriteUInt32BigEndian(header, 0x1F43B675); // Cluster
        BinaryPrimitives.WriteUInt64BigEndian(header[4..], 0x0100000000000000UL | (ulong)(data.Length + 23));
        header[12] = 0xE7; // Timestamp, in milliseconds
        header[13] = 0x88;
        BinaryPrimitives.WriteInt64BigEndian(header[14..], milliseconds);
        header[22] = 0xA3; // SimpleBlock
        stream.Write(header);
        WriteSize(stream, data.Length + 4);
        stream.Write([(byte)(0x80 | track), 0, 0, 0x80]); // Relative timestamp zero, keyframe.
        stream.Write(data);
    }

    private void Initialize()
    {
        Element(stream, 0x1A45DFA3, header =>
        {
            Number(header, 0x4286, 1);
            Number(header, 0x42F7, 1);
            Text(header, 0x4282, "matroska");
            Number(header, 0x4287, 4);
            Number(header, 0x4285, 2);
        });
        stream.Write([0x18, 0x53, 0x80, 0x67, 0xFF]); // Segment of unknown length.
        Element(stream, 0x1549A966, info =>
        {
            Number(info, 0x2AD7B1, 1_000_000);
            Text(info, 0x4D80, "BCCL");
            Text(info, 0x5741, "BCCL");
        });
        Element(stream, 0x1654AE6B, tracks =>
        {
            Element(tracks, 0xAE, WriteVideoTrack);
            if (microphone) Element(tracks, 0xAE, WriteAudioTrack);
        });

        void WriteVideoTrack(Stream track)
        {
            Number(track, 0xD7, 1);
            Number(track, 0x73C5, 1);
            Number(track, 0x83, 1);
            Number(track, 0x23E383, 1_000_000_000 / fps);
            Text(track, 0x86, "V_MS/VFW/FOURCC");
            Element(track, 0x63A2, data =>
            {
                using var writer = new BinaryWriter(data, Encoding.UTF8, leaveOpen: true);
                writer.Write(40); // BITMAPINFOHEADER with top-down BI_RGB frames.
                writer.Write(width);
                writer.Write(-height);
                writer.Write((short)1);
                writer.Write((short)32);
                writer.Write(0);
                writer.Write(checked(width * height * 4));
                writer.Write(new byte[16]);
            });
            Element(track, 0xE0, video =>
            {
                Number(video, 0xB0, width);
                Number(video, 0xBA, height);
            });
        }
    }

    private static void WriteAudioTrack(Stream track)
    {
        Number(track, 0xD7, 2);
        Number(track, 0x73C5, 2);
        Number(track, 0x83, 2);
        Text(track, 0x86, "A_PCM/INT/LIT");
        Element(track, 0xE1, audio =>
        {
            Element(audio, 0xB5, rate =>
            {
                Span<byte> value = stackalloc byte[8];
                BinaryPrimitives.WriteDoubleBigEndian(value, RecordingMicrophone.SampleRate);
                rate.Write(value);
            });
            Number(audio, 0x9F, 1);
            Number(audio, 0x6264, RecordingMicrophone.BytesPerSample * 8);
        });
    }

    private static void Number(Stream destination, uint id, int number) => Element(destination, id, data =>
    {
        Span<byte> value = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(value, number);
        data.Write(value);
    });

    private static void Text(Stream destination, uint id, string text) => Element(destination, id,
        data => data.Write(Encoding.UTF8.GetBytes(text)));

    private static void Element(Stream destination, uint id, Action<Stream> payload)
    {
        using var data = new MemoryStream();
        payload(data);
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, id);
        var start = 0;
        while (bytes[start] == 0) start++;
        destination.Write(bytes[start..]);
        WriteSize(destination, (int)data.Length);
        data.WriteTo(destination);
    }

    private static void WriteSize(Stream destination, int size)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, 0x0100000000000000UL | (uint)size);
        destination.Write(bytes);
    }
}
