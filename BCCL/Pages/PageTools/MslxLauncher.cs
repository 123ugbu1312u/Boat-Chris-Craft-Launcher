using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;

namespace BCCL;

internal static class MslxLauncher
{
    private static readonly string PipeName = "BCCL.MSLX." + WindowsIdentity.GetCurrent().User;

    internal static void Start()
    {
        try
        {
            EnsureStarted();
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[MSLX] 后台启动失败", ModBase.LogLevel.Debug);
        }
    }

    private static void EnsureStarted()
    {
        using var gate = new Mutex(false, @"Local\" + PipeName + ".start");
        try { gate.WaitOne(); }
        catch (AbandonedMutexException) { }
        try
        {
            if (EventWaitHandle.TryOpenExisting(@"Local\" + PipeName, out var running))
            {
                running.Dispose();
                return;
            }

            var folder = Path.Combine(BCCL.Core.App.Paths.Data, "MSLX");
            Directory.CreateDirectory(folder);
            var bundle = Path.GetDirectoryName(typeof(MslxLauncher).Assembly.Location)!;
            var exe = Path.Combine(folder, "MSLX-Daemon.exe");
            var source = new FileInfo(Path.Combine(bundle, "MSLX-Daemon.bin"));
            var target = new FileInfo(exe);
            if (!target.Exists || target.Length != source.Length || target.LastWriteTimeUtc != source.LastWriteTimeUtc)
            {
                source.CopyTo(exe + ".tmp", true);
                File.Move(exe + ".tmp", exe, true);
                File.Copy(Path.Combine(bundle, "MSLX-LICENSE.txt"), Path.Combine(folder, "LICENSE.txt"), true);
            }
            var info = new ProcessStartInfo(exe)
            {
                WorkingDirectory = folder,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            info.Environment["MSLX_EMBEDDED_DAEMON"] = "true";
            info.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Path.Combine(folder, "Runtime");
            using var process = Process.Start(info);
            if (process == null) throw new IOException("MSLX 启动失败");
            for (var i = 0; i < 100; i++)
            {
                if (process.WaitForExit(50)) throw new IOException($"MSLX 异常退出 ({process.ExitCode})");
                if (!EventWaitHandle.TryOpenExisting(@"Local\" + PipeName, out running)) continue;
                running.Dispose();
                return;
            }
        }
        finally { gate.ReleaseMutex(); }
    }

    internal static async Task<Uri> GetPanelUriAsync()
    {
        await Task.Run(EnsureStarted);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.In,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(timeout.Token);
        using var reader = new StreamReader(pipe);
        var url = await reader.ReadLineAsync(timeout.Token);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "http" ||
            uri.Host != "127.0.0.1" || uri.AbsolutePath != "/api/auth/browser-launch")
            throw new InvalidDataException("MSLX 返回了无效的控制台地址");
        return uri;
    }
}
