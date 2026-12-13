using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace BCCL;

internal sealed class RecordingMicrophone : IDisposable
{
    internal const int SampleRate = 48_000;
    internal const int BytesPerSample = 2;
    private readonly AudioClient client;
    private readonly AudioCaptureClient capture;
    private readonly byte[] silence = new byte[SampleRate / 10 * BytesPerSample];
    private byte[] packet = [];
    private long written, segmentStart, clockOffset;
    private bool active;

    public RecordingMicrophone()
    {
        try
        {
            using var devices = new MMDeviceEnumerator();
            using var device = devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
            client = device.AudioClient;
            try
            {
                client.Initialize(AudioClientShareMode.Shared,
                    AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality,
                    TimeSpan.TicksPerMillisecond * 250, 0, new WaveFormat(SampleRate, 16, 1), Guid.Empty);
                capture = client.AudioCaptureClient;
            }
            catch { client.Dispose(); throw; }
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            throw new CaptureMicrophoneUnavailableException(error);
        }
    }

    public void Start(long timestamp)
    {
        segmentStart = ToSamples(timestamp);
        // WASAPI reports capture positions against the system performance counter, in 100 ns units.
        clockOffset = Stopwatch.GetElapsedTime(0).Ticks - timestamp;
        client.Start();
        active = true;
    }

    public void Pause()
    {
        if (!active) return;
        active = false;
        client.Stop();
        client.Reset();
    }

    public void Read(IVideoEncoder encoder, long timestamp)
    {
        var limit = ToSamples(timestamp);
        while (capture.GetNextPacketSize() != 0)
        {
            var source = capture.GetBuffer(out var frames, out var flags, out _, out var position);
            try
            {
                var start = (flags & AudioClientBufferFlags.TimestampError) != 0
                    ? Math.Max(written, segmentStart) : Math.Max(segmentStart, ToSamples(position - clockOffset));
                var first = Math.Max(start, written);
                var length = (int)Math.Max(0, Math.Min(start + frames, limit) - first);
                if (length == 0) continue;
                FillSilence(encoder, first);
                var bytes = length * BytesPerSample;
                if ((flags & AudioClientBufferFlags.Silent) != 0)
                {
                    FillSilence(encoder, first + length);
                    continue;
                }
                if (packet.Length < bytes) packet = new byte[bytes];
                Marshal.Copy(source + (int)(first - start) * BytesPerSample, packet, 0, bytes);
                Write(encoder, packet, bytes);
            }
            finally { capture.ReleaseBuffer(frames); }
        }
    }

    public void Complete(IVideoEncoder encoder, long timestamp) => FillSilence(encoder, ToSamples(timestamp));

    private void FillSilence(IVideoEncoder encoder, long end)
    {
        while (written < end)
            Write(encoder, silence, (int)Math.Min(silence.Length, (end - written) * BytesPerSample));
    }

    private void Write(IVideoEncoder encoder, byte[] data, int bytes)
    {
        var next = written + bytes / BytesPerSample;
        var timestamp = written * TimeSpan.TicksPerSecond / SampleRate;
        encoder.WriteAudio(data, bytes, timestamp, next * TimeSpan.TicksPerSecond / SampleRate - timestamp);
        written = next;
    }

    private static long ToSamples(long timestamp) => Math.Max(0, timestamp) * SampleRate / TimeSpan.TicksPerSecond;

    public void Dispose() => client.Dispose();
}

internal sealed class CaptureMicrophoneUnavailableException(Exception inner) : IOException(null, inner);
