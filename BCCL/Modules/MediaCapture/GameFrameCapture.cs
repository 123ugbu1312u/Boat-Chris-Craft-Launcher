using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace BCCL;

internal sealed class GameFrameCapture : IDisposable
{
    private static readonly ConcurrentDictionary<int, string> Games = new();
    private readonly MemoryMappedViewAccessor control;
    private readonly MemoryMappedViewAccessor ring;
    private readonly FileStream data;
    private readonly int pid, slots, stride, session;
    private int consumed;
    public bool Closed => !Games.ContainsKey(pid);

    public static void StartGame(Process game)
    {
        var file = Path.Combine(ModBase.pathPure, "game-frames-" + Guid.NewGuid().ToString("N"));
        var original = game.StartInfo.Arguments;
        try
        {
            using var resource = ModBase.GetResourceStream("BCCL;component/Resources/game-frames.jar");
            var jar = file + ".jar";
            using (var stream = new FileStream(jar, FileMode.CreateNew, FileAccess.Write)) resource.CopyTo(stream);
            Prepare(game, file, jar);
        }
        catch (Exception error)
        {
            game.StartInfo.Arguments = original;
            Cleanup(file);
            ModBase.Log(error, "[Capture] Game frame capture is unavailable", ModBase.LogLevel.Debug);
        }
        try { game.Start(); }
        catch { Cleanup(file); throw; }
        if (game.StartInfo.Arguments != original) Register(game, file);
    }

    private static void Cleanup(string file)
    {
        try { File.Delete(file); File.Delete(file + ".jar"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static void Prepare(Process game, string file, string jar)
    {
        using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
        stream.SetLength(64);
        game.StartInfo.Arguments = $"\"-javaagent:{jar}={file}\" " + game.StartInfo.Arguments;
    }

    private static void Register(Process game, string file)
    {
        var pid = game.Id;
        Games[pid] = file;
        game.Exited += (_, _) =>
        {
            Games.TryRemove(pid, out _);
            Cleanup(file);
        };
        game.EnableRaisingEvents = true;
    }

    public static GameFrameCapture? Open(nint window, int width, int height)
    {
        if (window == 0 || width % 4 != 0 || height % 2 != 0) return null;
        GetWindowThreadProcessId(window, out var pid);
        return Games.TryGetValue(pid, out var file) ? new GameFrameCapture(pid, file, window, width, height) : null;
    }

    private GameFrameCapture(int pid, string file, nint window, int width, int height)
    {
        this.pid = pid;
        using var channel = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        using var map = MemoryMappedFile.CreateFromFile(channel, null, 64, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, false);
        control = map.CreateViewAccessor();
        stride = checked(width * height * 3 / 2 + 8);
        slots = Math.Clamp(96 * 1024 * 1024 / stride, 2, 32);
        session = Random.Shared.Next(1, int.MaxValue);
        try
        {
            data = new FileStream(file + "." + session, FileMode.CreateNew, FileAccess.ReadWrite,
                FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.DeleteOnClose);
            File.SetAttributes(data.Name, FileAttributes.Temporary);
            using var storage = MemoryMappedFile.CreateFromFile(data, null, (long)slots * stride,
                MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, true);
            ring = storage.CreateViewAccessor();
            control.Write(4, width);
            control.Write(8, height);
            control.Write(12, slots);
            control.Write(16, window.ToInt64());
            control.Write(32, 0);
            control.Write(36, 0);
            control.Write(40, 0);
            control.Write(44, 0);
        }
        catch { data?.Dispose(); control.Dispose(); throw; }
    }

    public void Start(ManualResetEventSlim stopped, byte[] pixels)
    {
        control.Write(0, session);
        // Let shader compilation and the driver's switch out of VSync finish before starting the clock.
        var warmup = Stopwatch.StartNew();
        long start = 0;
        int samples = 0;
        while (!stopped.IsSet && !Closed && warmup.ElapsedMilliseconds < 3000)
        {
            var timestamp = Read(pixels, false);
            if (timestamp == 0) continue;
            if (start == 0) start = timestamp;
            samples++;
            if (timestamp - start < 250 * TimeSpan.TicksPerMillisecond) continue;
            if (samples >= 150) return;
            start = timestamp;
            samples = 0;
        }
    }

    public long Read(byte[] pixels, bool paused)
    {
        control.Write(24, Environment.TickCount64);
        control.Write(36, paused ? 1 : 0);
        if (control.ReadInt32(32) == -2) throw new CaptureQualityUnavailableException(control.ReadInt32(4), control.ReadInt32(8));
        if (control.ReadInt32(32) == -1) throw new CaptureGpuUnavailableException();
        var ready = control.ReadInt32(40);
        if (ready == consumed)
        {
            Thread.Sleep(1);
            return 0;
        }
        if (paused)
        {
            consumed = ready;
            control.Write(44, consumed);
            return 0;
        }
        Thread.MemoryBarrier();
        var start = consumed % slots * stride;
        var timestamp = ring.ReadInt64(start) / 100;
        // The capture worker owns the zero-offset view until it joins. ReadArray copies one byte at a time.
        Marshal.Copy(ring.SafeMemoryMappedViewHandle.DangerousGetHandle() + start + 8, pixels, 0, stride - 8);
        GC.KeepAlive(ring);
        Thread.MemoryBarrier();
        control.Write(44, ++consumed);
        return timestamp;
    }

    public void Stop() => control.Write(0, 0);

    public void Dispose()
    {
        Stop();
        ring.Dispose();
        data.Dispose();
        control.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out int processId);
}
