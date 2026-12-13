using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using NAudio.MediaFoundation;

namespace BCCL;

internal sealed class ScreenRecording
{
    private readonly object gate = new();
    private readonly Stopwatch clock = new();
    private readonly ManualResetEventSlim stopped = new();
    private readonly TaskCompletionSource<bool> firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool paused, ready;
    private int pauseRevision;

    public ScreenRecording(CaptureTarget target, int width, int height, int? frameRate, string path,
        bool includePointer = false, bool includeMicrophone = false)
    {
        Completion = Task.Factory.StartNew(() => Record(target, width, height, frameRate, path, includePointer, includeMicrophone),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public Task<bool> Completion { get; }
    public Task<bool> Started => firstFrame.Task;
    public Exception? MicrophoneFailure { get; private set; }

    public void Pause(bool value)
    {
        lock (gate)
        {
            if (paused == value) return;
            pauseRevision++;
            paused = value;
            if (paused) clock.Stop();
            else if (ready && !stopped.IsSet) clock.Start();
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            if (Completion.IsCompleted) return;
            clock.Stop();
            stopped.Set();
        }
    }

    private bool Record(CaptureTarget target, int width, int height, int? frameRate, string path,
        bool includePointer, bool includeMicrophone)
    {
        var timerChanged = false;
        try
        {
            var fps = frameRate ?? DesktopCapture.RefreshRate(target.Bounds);
            using var capture = new DesktopCapture(target, width, height, includePointer);
            using var encoder = OpenEncoder(path, width, height, fps, frameRate is null, includeMicrophone);
            using var microphone = includeMicrophone ? new RecordingMicrophone() : null;
            var interval = TimeSpan.TicksPerSecond / fps;
            timerChanged = TimeBeginPeriod(1) == 0;
            long? origin = null;
            long nextFrame = 0;
            var microphoneRevision = 0;
            lock (gate)
            {
                ready = true;
                if (!paused && !stopped.IsSet) clock.Start();
            }

            while (!stopped.IsSet)
            {
                long now;
                int revision;
                bool isPaused;
                lock (gate)
                {
                    now = clock.Elapsed.Ticks;
                    isPaused = paused;
                    revision = pauseRevision;
                }
                if (microphone is not null && origin is { } start)
                {
                    try
                    {
                        if (microphoneRevision != revision)
                        {
                            microphone.Pause();
                            if (!isPaused) microphone.Start(now - start);
                            microphoneRevision = revision;
                        }
                        if (!isPaused) microphone.Read(encoder, now - start);
                    }
                    catch (Exception error) when (error is COMException or InvalidOperationException or UnauthorizedAccessException)
                    {
                        MicrophoneFailure = new CaptureMicrophoneUnavailableException(error);
                        break;
                    }
                }
                if (isPaused || now < nextFrame)
                {
                    stopped.Wait(isPaused ? 15 : 1);
                    continue;
                }
                var pixels = capture.Grab();
                if (pixels == 0 && (origin is null || !DesktopCapture.TryGetWindowBounds(target.Window, out _)))
                {
                    if (origin is null) throw new CaptureUnavailableException();
                    break;
                }
                lock (gate)
                {
                    if (paused || stopped.IsSet) continue;
                    now = clock.Elapsed.Ticks;
                    revision = pauseRevision;
                }
                if (pixels != 0)
                {
                    if (origin is null)
                    {
                        origin = now;
                        if (microphone is not null)
                        {
                            try { microphone.Start(0); }
                            catch (COMException error) { throw new CaptureMicrophoneUnavailableException(error); }
                            microphoneRevision = revision;
                        }
                    }
                    encoder.Write(pixels, capture.ByteCount, now - origin.Value, interval);
                    firstFrame.TrySetResult(true);
                }
                nextFrame = now + (frameRate is null ? interval : Math.Max(1, interval - now % interval));
            }
            if (origin is null) return false;
            if (microphone is not null)
            {
                try { microphone.Pause(); }
                catch (COMException error) { MicrophoneFailure ??= new CaptureMicrophoneUnavailableException(error); }
                lock (gate) clock.Stop();
                microphone.Complete(encoder, Math.Max(interval, clock.Elapsed.Ticks - origin.Value));
            }
            encoder.Finish();
            return true;
        }
        finally
        {
            if (timerChanged) TimeEndPeriod(1);
            firstFrame.TrySetResult(false);
            lock (gate)
            {
                clock.Stop();
                stopped.Set();
            }
        }
    }

    private static IVideoEncoder OpenEncoder(string path, int width, int height, int fps, bool adaptive, bool microphone)
    {
        Exception? nativeError = null;
        if (width <= 4096 && height <= 2304 && width % 2 == 0 && height % 2 == 0 && fps <= 120)
        {
            try { return new WindowsVideoEncoder(path, width, height, fps, microphone); }
            catch (Exception error) when (error is COMException or DllNotFoundException or InvalidOperationException)
            {
                nativeError = error;
                File.Delete(path);
            }
        }

        try { return new FfmpegVideoEncoder(path, width, height, fps, adaptive, microphone); }
        catch (Exception error) when (error is Win32Exception or FileNotFoundException)
        {
            throw new CaptureEncoderUnavailableException(nativeError ?? error);
        }
    }

    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")] private static extern uint TimeBeginPeriod(uint period);
    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")] private static extern uint TimeEndPeriod(uint period);
}

internal sealed class CaptureEncoderUnavailableException(Exception inner) : IOException(null, inner);

internal interface IVideoEncoder : IDisposable
{
    void Write(nint pixels, int bytes, long timestamp, long duration);
    void WriteAudio(byte[] pcm, int bytes, long timestamp, long duration);
    void Finish();
}

internal sealed class WindowsVideoEncoder : IVideoEncoder
{
    private static readonly Guid FrameSize = new("1652C33D-D6B2-4012-B834-72030849A37D");
    private static readonly Guid FrameRate = new("C459A2E8-3D2C-4E44-B132-FEE5156C7BB0");
    private static readonly Guid InterlaceMode = new("E2724BB8-E676-4806-B4B2-A8D6EFB44CCD");
    private static readonly Guid AspectRatio = new("C6376A1E-8D0A-4027-BE45-6D9A0AD39BB6");
    private static readonly Guid DefaultStride = new("644B4E48-1E02-4516-B0EB-C01CA9D49AC6");
    private static readonly Guid EnableHardware = new("A634A91C-822B-41B9-A494-4DE4643612B0");
    private static readonly Guid H264 = new("34363248-0000-0010-8000-00AA00389B71");
    private static readonly Guid Rgb32 = new("00000016-0000-0010-8000-00AA00389B71");
    private readonly IMFSinkWriter? writer;
    private readonly int stream;
    private readonly int audioStream;

    public WindowsVideoEncoder(string path, int width, int height, int fps, bool microphone = false)
    {
        MediaFoundationInterop.MFStartup(0x00020070, 0);
        IMFAttributes? settings = null;
        IMFMediaType? input = null, output = null, audioInput = null, audioOutput = null;
        try
        {
            settings = MediaFoundationApi.CreateAttributes(1);
            settings.SetUINT32(EnableHardware, 1);
            MediaFoundationInterop.MFCreateSinkWriterFromURL(path, null, settings, out writer);
            output = CreateType(H264);
            output.SetUINT32(MediaFoundationAttributes.MF_MT_AVG_BITRATE,
                (int)Math.Clamp((long)width * height * fps / 8, 600_000, 90_000_000));
            writer.AddStream(output, out stream);
            input = CreateType(Rgb32);
            input.SetUINT32(DefaultStride, width * 4);
            writer.SetInputMediaType(stream, input, null);
            if (microphone)
            {
                audioOutput = CreateAudioType(AudioSubtypes.MFAudioFormat_AAC, 12_000);
                writer.AddStream(audioOutput, out audioStream);
                audioInput = CreateAudioType(AudioSubtypes.MFAudioFormat_PCM,
                    RecordingMicrophone.SampleRate * RecordingMicrophone.BytesPerSample);
                audioInput.SetUINT32(MediaFoundationAttributes.MF_MT_AUDIO_BLOCK_ALIGNMENT, RecordingMicrophone.BytesPerSample);
                writer.SetInputMediaType(audioStream, audioInput, null);
            }
            writer.BeginWriting();
        }
        catch { Dispose(); throw; }
        finally
        {
            Release(input);
            Release(output);
            Release(audioInput);
            Release(audioOutput);
            Release(settings);
        }

        IMFMediaType CreateType(Guid subtype)
        {
            var type = MediaFoundationApi.CreateMediaType();
            try
            {
                type.SetGUID(MediaFoundationAttributes.MF_MT_MAJOR_TYPE, MediaTypes.MFMediaType_Video);
                type.SetGUID(MediaFoundationAttributes.MF_MT_SUBTYPE, subtype);
                type.SetUINT64(FrameSize, ((long)width << 32) | (uint)height);
                type.SetUINT64(FrameRate, ((long)fps << 32) | 1);
                type.SetUINT64(AspectRatio, (1L << 32) | 1);
                type.SetUINT32(InterlaceMode, 2);
                return type;
            }
            catch { Release(type); throw; }
        }
    }

    private static IMFMediaType CreateAudioType(Guid subtype, int bytesPerSecond)
    {
        var type = MediaFoundationApi.CreateMediaType();
        try
        {
            type.SetGUID(MediaFoundationAttributes.MF_MT_MAJOR_TYPE, MediaTypes.MFMediaType_Audio);
            type.SetGUID(MediaFoundationAttributes.MF_MT_SUBTYPE, subtype);
            type.SetUINT32(MediaFoundationAttributes.MF_MT_AUDIO_NUM_CHANNELS, 1);
            type.SetUINT32(MediaFoundationAttributes.MF_MT_AUDIO_SAMPLES_PER_SECOND, RecordingMicrophone.SampleRate);
            type.SetUINT32(MediaFoundationAttributes.MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
            type.SetUINT32(MediaFoundationAttributes.MF_MT_AUDIO_AVG_BYTES_PER_SECOND, bytesPerSecond);
            return type;
        }
        catch { Release(type); throw; }
    }

    public void Write(nint pixels, int bytes, long timestamp, long duration)
        => WriteSample(stream, pixels, bytes, timestamp, duration);

    public void WriteAudio(byte[] pcm, int bytes, long timestamp, long duration)
    {
        var handle = GCHandle.Alloc(pcm, GCHandleType.Pinned);
        try { WriteSample(audioStream, handle.AddrOfPinnedObject(), bytes, timestamp, duration); }
        finally { handle.Free(); }
    }

    private void WriteSample(int streamIndex, nint data, int bytes, long timestamp, long duration)
    {
        var buffer = MediaFoundationApi.CreateMemoryBuffer(bytes);
        IMFSample? sample = null;
        try
        {
            buffer.Lock(out var destination, out _, out _);
            try { CopyMemory(destination, data, (nuint)bytes); }
            finally { buffer.Unlock(); }
            buffer.SetCurrentLength(bytes);
            sample = MediaFoundationApi.CreateSample();
            sample.AddBuffer(buffer);
            sample.SetSampleTime(timestamp);
            sample.SetSampleDuration(duration);
            writer!.WriteSample(streamIndex, sample);
        }
        finally { Release(sample); Release(buffer); }
    }

    public void Finish() => writer!.DoFinalize();

    public void Dispose()
    {
        Release(writer);
        MediaFoundationInterop.MFShutdown();
    }

    private static void Release(object? value) { if (value is not null) Marshal.ReleaseComObject(value); }
    [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")] private static extern void CopyMemory(nint destination, nint source, nuint size);
}

internal sealed class FfmpegVideoEncoder : IVideoEncoder
{
    private readonly Process process;
    private readonly Task<string> diagnostics;
    private readonly byte[] frame;
    private readonly MatroskaFrames input;

    public FfmpegVideoEncoder(string path, int width, int height, int fps, bool adaptive, bool microphone = false)
    {
        // Start from a trusted working directory so a user's output directory does not participate in executable lookup.
        var executable = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(directory => directory.Trim().Trim('"'))
            .Where(Path.IsPathFullyQualified)
            .Select(directory => Path.Combine(directory, "ffmpeg.exe")).FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("ffmpeg.exe");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true,
            WorkingDirectory = Environment.SystemDirectory
        };
        var pixelFormat = width % 2 == 0 && height % 2 == 0 ? "yuv420p" : "yuv444p";
        string[] args = ["-hide_banner", "-loglevel", "error", "-n", "-f", "matroska", "-i", "pipe:0",
            "-c:v", "libx264", "-preset", "ultrafast", "-crf", "22", "-pix_fmt", pixelFormat,
            "-threads", "4", "-filter_threads", "2", "-fps_mode", adaptive ? "vfr" : "cfr"];
        foreach (var arg in args) start.ArgumentList.Add(arg);
        foreach (var arg in microphone ? new[] { "-c:a", "aac", "-b:a", "96k" } : ["-an"])
            start.ArgumentList.Add(arg);
        if (!adaptive)
        {
            start.ArgumentList.Add("-r");
            start.ArgumentList.Add(fps.ToString(CultureInfo.InvariantCulture));
        }
        start.ArgumentList.Add(path);
        frame = new byte[checked(width * height * 4)];
        process = Process.Start(start) ?? throw new FileNotFoundException("ffmpeg.exe");
        diagnostics = process.StandardError.ReadToEndAsync();
        try { input = new MatroskaFrames(process.StandardInput.BaseStream, width, height, fps, microphone); }
        catch { Dispose(); throw; }
    }

    public void WriteAudio(byte[] pcm, int bytes, long timestamp, long duration)
        => input.WriteAudio(pcm.AsSpan(0, bytes), timestamp / TimeSpan.TicksPerMillisecond);

    public void Write(nint pixels, int bytes, long timestamp, long duration)
    {
        Marshal.Copy(pixels, frame, 0, bytes);
        input.Write(frame, timestamp / TimeSpan.TicksPerMillisecond);
    }

    public void Finish()
    {
        process.StandardInput.Close();
        if (!process.WaitForExit(30_000)) throw new IOException("FFmpeg did not finish writing the recording.");
        if (process.ExitCode != 0) throw new IOException(diagnostics.GetAwaiter().GetResult());
    }

    public void Dispose()
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit();
            }
        }
        catch (InvalidOperationException) { }
        finally { process.Dispose(); }
    }
}
