using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using NAudio.MediaFoundation;

namespace BCCL;

internal sealed class CaptureRateUnavailableException(int fps, int second) : IOException
{
    public int Fps => fps;
    public int Second => second;
}

internal static class RecordingFrameRate
{
    private const long Second = TimeSpan.TicksPerSecond;

    // Round absolute timestamps so fractional frame periods never accumulate drift.
    internal static long Timestamp(int index, int fps) => (index * Second + fps / 2) / fps;

    internal static int SelectIndex(long elapsed, int next, int fps, bool game)
    {
        // Keep short scheduling jitter inside its source second. Leave gaps for missing pictures.
        var first = (int)(elapsed / Second * fps);
        var slot = elapsed * fps;
        var lead = game ? 2 * Second : Second / 2;
        if (next >= first + fps || slot < next * Second - lead) return -1;
        var lag = game ? fps / 10 : 0;
        return Math.Max(Math.Max(first, next), (int)(slot / Second) - lag);
    }

    internal static void Verify(string path, int fps, int expected)
    {
        const int video = MediaFoundationInterop.MF_SOURCE_READER_FIRST_VIDEO_STREAM;
        MediaFoundationInterop.MFStartup(0x00020070, 0);
        IMFSourceReader? reader = null;
        IMFMediaType? type = null;
        try
        {
            MediaFoundationInterop.MFCreateSourceReaderFromURL(path, null, out reader);
            reader.SetStreamSelection(MediaFoundationInterop.MF_SOURCE_READER_ALL_STREAMS, false);
            reader.SetStreamSelection(video, true);
            type = MediaFoundationApi.CreateMediaType();
            type.SetGUID(MediaFoundationAttributes.MF_MT_MAJOR_TYPE, MediaTypes.MFMediaType_Video);
            type.SetGUID(MediaFoundationAttributes.MF_MT_SUBTYPE, new Guid("3231564E-0000-0010-8000-00AA00389B71"));
            reader.SetCurrentMediaType(video, IntPtr.Zero, type);
            var seen = new HashSet<Guid>(fps);
            Guid? previous = null;
            byte[] pixels = [];
            var index = 0;
            while (true)
            {
                reader.ReadSample(video, 0, out _, out var flags, out var timestamp, out var sample);
                try
                {
                    if (flags.HasFlag(MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_ERROR)) throw new IOException("Video decode failed.");
                    if (sample is not null)
                    {
                        if (index % fps == 0) seen.Clear();
                        var picture = PictureId(sample, ref pixels);
                        if (index >= expected || Math.Abs((long)timestamp - Timestamp(index, fps)) > 1 ||
                            picture == previous || !seen.Add(picture))
                            throw new CaptureRateUnavailableException(fps, index / fps + 1);
                        previous = picture;
                        index++;
                    }
                    if (flags.HasFlag(MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_ENDOFSTREAM)) break;
                }
                finally { if (sample is not null) Marshal.ReleaseComObject(sample); }
            }
            if (index != expected) throw new CaptureRateUnavailableException(fps, index / fps + 1);
        }
        finally
        {
            if (type is not null) Marshal.ReleaseComObject(type);
            if (reader is not null) Marshal.ReleaseComObject(reader);
            MediaFoundationInterop.MFShutdown();
        }
    }

    private static Guid PictureId(IMFSample sample, ref byte[] pixels)
    {
        sample.ConvertToContiguousBuffer(out var buffer);
        try
        {
            buffer.Lock(out var data, out _, out var length);
            try
            {
                if (pixels.Length != length) pixels = new byte[length];
                Marshal.Copy(data, pixels, 0, length);
            }
            finally { buffer.Unlock(); }
        }
        finally { Marshal.ReleaseComObject(buffer); }
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(pixels, digest);
        return new Guid(digest[..16]);
    }
}
