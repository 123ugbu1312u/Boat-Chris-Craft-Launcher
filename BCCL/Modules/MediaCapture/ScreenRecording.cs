using System.Buffers;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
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
    private long resumedAt, clockOffset;

    public ScreenRecording(CaptureTarget target, int width, int height, int? frameRate, string path,
        bool includePointer = false, bool includeMicrophone = false)
    {
        Completion = Task.Factory.StartNew(() =>
        {
            try
            {
                var written = Record(target, width, height, frameRate, path, includePointer, includeMicrophone);
                if (written == 0) return false;
                if (frameRate is { } fps && MissedRate is null)
                {
                    try { RecordingFrameRate.Verify(path, fps, written); }
                    catch (CaptureRateUnavailableException error) { MissedRate = error; }
                }
                return true;
            }
            finally { firstFrame.TrySetResult(false); }
        },
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public Task<bool> Completion { get; }
    public Task<bool> Started => firstFrame.Task;
    public Exception? MicrophoneFailure { get; private set; }
    public CaptureRateUnavailableException? MissedRate { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public double ActualFrameRate { get; private set; }

    public void Pause(bool value)
    {
        lock (gate)
        {
            if (paused == value) return;
            pauseRevision++;
            paused = value;
            if (paused) clock.Stop();
            else if (ready && !stopped.IsSet) StartClock();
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

    private int Record(CaptureTarget target, int width, int height, int? frameRate, string path,
        bool includePointer, bool includeMicrophone)
    {
        using var game = frameRate == 500 && !includePointer ? GameFrameCapture.Open(target.Window, width, height) : null;
        using var source = game is null ? OpenSource(target, width, height, includePointer, frameRate == 500) : null;
        Width = source?.Width ?? width;
        Height = source?.Height ?? height;
        var fps = frameRate ?? 120;
        var interval = TimeSpan.TicksPerSecond / fps;
        var bytes = checked(Width * Height * 3 / 2);
        using var encoder = OpenEncoder(path, Width, Height, frameRate, includeMicrophone);
        using var microphone = includeMicrophone ? new RecordingMicrophone() : null;
        // A busy encoder may drop incoming frames, but must not create an unbounded raw-frame queue.
        var capacity = game is null ? Math.Clamp(64 * 1024 * 1024 / bytes, 1, 8)
            : Math.Clamp(384 * 1024 * 1024 / (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)bytes), 2, 250);
        using var frames = new BlockingCollection<Frame>(capacity);
        Task? capture = null;
        Frame? last = null;
        long origin = 0;
        int written = 0, microphoneRevision = 0;
        try
        {
            capture = Task.Factory.StartNew(() => CaptureFrames(source, game, frameRate, bytes, frames),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            while (!frames.IsCompleted)
            {
                if (frames.TryTake(out var frame, microphone is null ? 20 : 5))
                {
                    var previous = last;
                    last = frame;
                    if (previous is not null) ArrayPool<byte>.Shared.Return(previous.Pixels);
                    if (written == 0)
                    {
                        origin = frame.Timestamp;
                        try
                        {
                            microphoneRevision = frame.Revision;
                            microphone?.Start(Math.Max(0, GetState().Time - origin));
                        }
                        catch (COMException error) { throw new CaptureMicrophoneUnavailableException(error); }
                    }
                    var timestamp = frame.Timestamp - origin;
                    var sampleDuration = interval;
                    if (frameRate.HasValue)
                    {
                        timestamp = RecordingFrameRate.Timestamp(frame.Index, fps);
                        sampleDuration = RecordingFrameRate.Timestamp(frame.Index + 1, fps) - timestamp;
                        if (frame.Index != written) MissedRate ??= new CaptureRateUnavailableException(fps, written / fps + 1);
                    }
                    encoder.Write(frame.Pixels, bytes, timestamp, sampleDuration);
                    written++;
                    firstFrame.TrySetResult(true);
                }
                if (microphone is null || written == 0 || stopped.IsSet) continue;
                var (now, isPaused, revision, _, _) = GetState();
                try
                {
                    if (microphoneRevision != revision)
                    {
                        microphone.Pause();
                        if (!isPaused) microphone.Start(now - origin);
                        microphoneRevision = revision;
                    }
                    if (!isPaused) microphone.Read(encoder, now - origin);
                }
                catch (Exception error) when (error is COMException or InvalidOperationException or UnauthorizedAccessException)
                {
                    MicrophoneFailure = new CaptureMicrophoneUnavailableException(error);
                    StopCapture();
                    break;
                }
            }
            capture.GetAwaiter().GetResult();
            if (last is null) return 0;
            var elapsed = GetState().Time - origin;
            if (frameRate.HasValue && written < elapsed * fps / TimeSpan.TicksPerSecond)
                MissedRate ??= new CaptureRateUnavailableException(fps, written / fps + 1);
            var duration = frameRate.HasValue && MissedRate is null ? RecordingFrameRate.Timestamp(written, fps)
                : Math.Max(elapsed, last.Timestamp - origin + interval);
            // One terminal sample preserves the full duration of a still image without a run of duplicates.
            if (!frameRate.HasValue && duration - (last.Timestamp - origin) > 2 * interval)
                encoder.Write(last.Pixels, bytes, duration - interval, interval);
            if (microphone is not null)
            {
                try { microphone.Pause(); }
                catch (COMException error) { MicrophoneFailure ??= new CaptureMicrophoneUnavailableException(error); }
                microphone.Complete(encoder, duration);
            }
            encoder.Finish();
            ActualFrameRate = MeasuredRate(written, duration);
            return written;
        }
        finally
        {
            StopCapture();
            try { capture?.Wait(); }
            catch (AggregateException) { /* Any capture error is reported by GetResult above. */ }
            if (last is not null) ArrayPool<byte>.Shared.Return(last.Pixels);
            while (frames.TryTake(out var frame)) ArrayPool<byte>.Shared.Return(frame.Pixels);
        }
    }

    private void CaptureFrames(GpuRecordingCapture? source, GameFrameCapture? game, int? requested, int bytes, BlockingCollection<Frame> frames)
    {
        byte[]? buffer = null;
        try
        {
            var previous = new byte[bytes];
            game?.Start(stopped, previous);
            long origin = 0;
            int nextIndex = 0;
            lock (gate)
            {
                ready = true;
                if (!paused && !stopped.IsSet) StartClock();
            }
            if (stopped.IsSet) return;
            source?.Start();
            long drainStarted = 0;
            while (!stopped.IsSet || game is not null)
            {
                buffer ??= ArrayPool<byte>.Shared.Rent(bytes);
                using var frame = source?.Read(5);
                var captureTime = game is null ? frame?.SystemRelativeTime.Ticks ?? 0 : game.Read(buffer, GetState().Paused);
                var (now, isPaused, revision, resumed, offset) = GetState();
                if (source?.Closed == true || game?.Closed == true)
                {
                    if (nextIndex == 0) throw new CaptureUnavailableException();
                    break;
                }
                if (stopped.IsSet)
                {
                    if (game is null || isPaused || captureTime - offset > now) break;
                    // The last pre-stop GPU dispatch becomes readable on the next swap.
                    if (drainStarted == 0) drainStarted = Stopwatch.GetTimestamp();
                    if (Stopwatch.GetElapsedTime(drainStarted).TotalMilliseconds >= 50) break;
                    if (captureTime == 0) continue;
                }
                if (isPaused) continue;
                if (captureTime < resumed)
                {
                    if (nextIndex == 0 && now > 4 * TimeSpan.TicksPerSecond) throw new CaptureUnavailableException();
                    continue;
                }
                var elapsed = captureTime - offset;
                var index = nextIndex;
                if (nextIndex > 0 && requested is { } fps)
                {
                    index = RecordingFrameRate.SelectIndex(elapsed - origin, nextIndex, fps, game is not null);
                    if (index < 0) continue;
                }
                if (frames.Count == frames.BoundedCapacity) continue;
                source?.Copy(frame!, buffer, requested == 500);
                if (nextIndex > 0 && buffer.AsSpan(0, bytes).SequenceEqual(previous)) continue;
                var state = GetState();
                if (state.Paused || state.Revision != revision || (stopped.IsSet && game is null)) continue;
                buffer.AsSpan(0, bytes).CopyTo(previous);
                if (nextIndex == 0) origin = elapsed;
                nextIndex = index + 1;
                frames.Add(new Frame(buffer, elapsed, revision, index));
                buffer = null;
            }
        }
        catch (Exception error) when (error is COMException or InvalidCastException or SharpGen.Runtime.SharpGenException)
        { throw new CaptureGpuUnavailableException(error); }
        finally
        {
            game?.Stop();
            if (buffer is not null) ArrayPool<byte>.Shared.Return(buffer);
            StopCapture();
            frames.CompleteAdding();
        }
    }

    private void StartClock()
    {
        resumedAt = Stopwatch.GetElapsedTime(0).Ticks;
        // Map WGC presentation times to the recording clock once per unpaused segment.
        clockOffset = resumedAt - clock.Elapsed.Ticks;
        clock.Start();
    }

    private (long Time, bool Paused, int Revision, long ResumedAt, long Offset) GetState()
    {
        lock (gate) return (clock.Elapsed.Ticks, paused, pauseRevision, resumedAt, clockOffset);
    }

    private void StopCapture()
    {
        lock (gate)
        {
            clock.Stop();
            stopped.Set();
        }
    }

    private sealed record Frame(byte[] Pixels, long Timestamp, int Revision, int Index);

    private static double MeasuredRate(int frames, long duration) => frames * (double)TimeSpan.TicksPerSecond / Math.Max(1, duration);

    private static GpuRecordingCapture OpenSource(CaptureTarget target, int width, int height, bool pointer, bool exact)
    {
        try { return new GpuRecordingCapture(target, width, height, pointer, exact); }
        catch (Exception error) when (error is COMException or InvalidCastException or SharpGen.Runtime.SharpGenException)
        { throw new CaptureGpuUnavailableException(error); }
    }
    private static IVideoEncoder OpenEncoder(string path, int width, int height, int? requested, bool microphone)
    {
        var fps = requested ?? 120;
        Exception? hardwareError = null;
        if (fps == 500)
        {
            // Vendor constant-quality modes avoid the large CBR padding some Media Foundation encoders emit at 500 FPS.
            try { return new FfmpegVideoEncoder(path, width, height, fps, microphone); }
            catch (Exception error) when (error is Win32Exception or FileNotFoundException or InvalidOperationException)
            { hardwareError = error; }
        }

        Exception nativeError;
        try { return new WindowsVideoEncoder(path, width, height, fps, microphone); }
        catch (Exception error) when (error is COMException or DllNotFoundException or InvalidOperationException)
        {
            nativeError = error;
            File.Delete(path);
        }
        if (hardwareError is not null) throw new CaptureEncoderUnavailableException(new AggregateException(hardwareError, nativeError));

        try { return new FfmpegVideoEncoder(path, width, height, fps, microphone, requested.HasValue); }
        catch (Exception error) when (error is Win32Exception or FileNotFoundException or InvalidOperationException)
        {
            throw new CaptureEncoderUnavailableException(new AggregateException(nativeError, error));
        }
    }

}

internal sealed class CaptureEncoderUnavailableException(Exception inner) : IOException(null, inner);
internal sealed class CaptureGpuUnavailableException(Exception? inner = null) : IOException(null, inner);
internal sealed class CaptureQualityUnavailableException(int width, int height) : IOException
{
    public int Width => width;
    public int Height => height;
}

internal interface IVideoEncoder : IDisposable
{
    void Write(byte[] pixels, int bytes, long timestamp, long duration);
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
    private static readonly Guid VideoProcessor = new("302EA3FC-AA5F-47F9-9F7A-C2188BB16302");
    private static readonly Guid VideoEncoder = new("F79EAC7D-E545-4387-BDEE-D647D7BDE42A");
    private static readonly Guid DisableFrameRateConversion = new("2C0AFA19-7A97-4D5A-9EE8-16D4FC518D8C");
    private static readonly Guid H264 = new("34363248-0000-0010-8000-00AA00389B71");
    private static readonly Guid Nv12 = new("3231564E-0000-0010-8000-00AA00389B71");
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
                (int)Math.Clamp((long)width * height * fps / 5, 1_000_000, 120_000_000));
            writer.AddStream(output, out stream);
            input = CreateType(Nv12);
            input.SetUINT32(DefaultStride, width);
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
            ConfigureVideoTransforms(writer, stream);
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

    private static void ConfigureVideoTransforms(IMFSinkWriter writer, int stream)
    {
        var hardware = false;
        if (writer is not IMFSinkWriterEx transforms) throw new InvalidOperationException("Cannot verify the hardware video encoder.");
        for (var index = 0; transforms.GetTransformForStream(stream, index, out var category, out var transform) >= 0; index++)
        {
            try
            {
                if (category != VideoProcessor && category != VideoEncoder) continue;
                transform.GetAttributes(out var attributes);
                try
                {
                    if (category == VideoProcessor) attributes.SetUINT32(DisableFrameRateConversion, 1);
                    else
                    {
                        attributes.GetStringLength(MediaFoundationAttributes.MFT_ENUM_HARDWARE_URL_Attribute, out var length);
                        hardware = length > 0;
                    }
                }
                finally { Release(attributes); }
            }
            finally { Release(transform); }
        }
        if (!hardware) throw new InvalidOperationException("Media Foundation did not select a verified hardware video encoder.");
    }

    [ComImport, Guid("588D72AB-5BC1-496A-8714-B70617141B25"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSinkWriterEx : IMFSinkWriter
    {
        new void AddStream(IMFMediaType type, out int stream);
        new void SetInputMediaType(int stream, IMFMediaType type, IMFAttributes? attributes);
        new void BeginWriting();
        new void WriteSample(int stream, IMFSample sample);
        new void SendStreamTick(int stream, long timestamp);
        new void PlaceMarker(int stream, nint context);
        new void NotifyEndOfSegment(int stream);
        new void Flush(int stream);
        new void DoFinalize();
        new void GetServiceForStream(int stream, ref Guid service, ref Guid iid, out nint result);
        new void GetStatistics(int stream, MF_SINK_WRITER_STATISTICS statistics);
        [PreserveSig] int GetTransformForStream(int stream, int index, out Guid category, out IMFTransform transform);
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

    public void Write(byte[] pixels, int bytes, long timestamp, long duration)
        => WriteSample(stream, pixels, bytes, timestamp, duration);

    public void WriteAudio(byte[] pcm, int bytes, long timestamp, long duration)
        => WriteSample(audioStream, pcm, bytes, timestamp, duration);

    private void WriteSample(int streamIndex, byte[] data, int bytes, long timestamp, long duration)
    {
        var buffer = MediaFoundationApi.CreateMemoryBuffer(bytes);
        IMFSample? sample = null;
        try
        {
            buffer.Lock(out var destination, out _, out _);
            try { Marshal.Copy(data, 0, destination, bytes); }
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
}

internal sealed class FfmpegVideoEncoder : IVideoEncoder
{
    private readonly Process process;
    private readonly Task<string> diagnostics;
    private readonly MatroskaFrames input;

    public FfmpegVideoEncoder(string path, int width, int height, int fps, bool microphone = false, bool fixedRate = true)
    {
        // Start from a trusted working directory so a user's output directory does not participate in executable lookup.
        var executable = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(directory => directory.Trim().Trim('"'))
            .Where(Path.IsPathFullyQualified)
            .Select(directory => Path.Combine(directory, "ffmpeg.exe")).FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("ffmpeg.exe");
        var start = CreateProcess(executable);
        var options = SelectHardwareEncoder(executable, width, height, fps);
        var timeBase = (fixedRate ? fps : 10000).ToString(System.Globalization.CultureInfo.InvariantCulture);
        Add(start, ["-n", "-probesize", "32", "-f", "matroska", "-i", "pipe:0", "-filter_threads", "2",
            "-fps_mode:v", "passthrough", "-enc_time_base:v", "1:" + timeBase, "-video_track_timescale", timeBase]);
        Add(start, options);
        Add(start, ["-color_primaries:v", "bt709", "-color_trc:v", "bt709", "-colorspace:v", "bt709", "-color_range:v", "tv"]);
        foreach (var arg in microphone ? new[] { "-c:a", "aac", "-b:a", "96k" } : ["-an"])
            start.ArgumentList.Add(arg);
        start.ArgumentList.Add(path);
        process = Process.Start(start) ?? throw new FileNotFoundException("ffmpeg.exe");
        diagnostics = process.StandardError.ReadToEndAsync();
        try { input = new MatroskaFrames(process.StandardInput.BaseStream, width, height, fps, microphone); }
        catch { Dispose(); throw; }
    }

    private static string[] SelectHardwareEncoder(string executable, int width, int height, int fps)
    {
        var rate = Math.Clamp((long)width * height * fps / 4, 2_000_000, 160_000_000).ToString(System.Globalization.CultureInfo.InvariantCulture);
        List<string> failures = [];
        foreach (var codec in new[] { "h264", "hevc" })
        {
            foreach (var options in new string[][] {
                ["-c:v", codec + "_amf", "-quality", "speed", "-rc", "cqp", "-qp_i", "16", "-qp_p", "18", "-frame_skipping", "0"],
                ["-c:v", codec + "_nvenc", "-preset", "p2", "-rc", "constqp", "-qp", "18"],
                ["-c:v", codec + "_qsv", "-preset", "veryfast", "-global_quality", "18"],
                ["-c:v", codec + "_mf", "-hw_encoding", "1", "-b:v", rate] })
            {
                var start = CreateProcess(executable);
                Add(start, ["-f", "lavfi", "-i", FormattableString.Invariant($"color=size={width}x{height}:rate={fps},format=nv12"), "-frames:v", "3"]);
                Add(start, options);
                Add(start, ["-pix_fmt", "nv12", "-bf", "0", "-f", "null", "-"]);
                using var trial = Process.Start(start) ?? throw new FileNotFoundException("ffmpeg.exe");
                var errors = trial.StandardError.ReadToEndAsync();
                if (!trial.WaitForExit(4000))
                {
                    try { trial.Kill(); }
                    catch (InvalidOperationException) { }
                    trial.WaitForExit();
                }
                if (trial.ExitCode == 0) return [..options, "-pix_fmt", "nv12", "-bf", "0"];
                failures.Add($"{options[1]}: {errors.GetAwaiter().GetResult().Trim()}");
            }
        }
        throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
    }

    private static ProcessStartInfo CreateProcess(string executable)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true,
            WorkingDirectory = Environment.SystemDirectory
        };
        Add(start, ["-hide_banner", "-loglevel", "error", "-nostdin"]);
        return start;
    }

    private static void Add(ProcessStartInfo start, IEnumerable<string> args)
    {
        foreach (var arg in args) start.ArgumentList.Add(arg);
    }

    public void WriteAudio(byte[] pcm, int bytes, long timestamp, long duration)
        => input.WriteAudio(pcm.AsSpan(0, bytes), timestamp);

    public void Write(byte[] pixels, int bytes, long timestamp, long duration)
        => input.Write(pixels.AsSpan(0, bytes), timestamp);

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
