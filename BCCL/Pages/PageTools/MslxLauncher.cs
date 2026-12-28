using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Principal;
using BCCL.Core.App;

namespace BCCL;

internal static class MslxLauncher
{
    private static readonly string PipeName = "BCCL.MSLX." + WindowsIdentity.GetCurrent().User;

    // Keep MSLX runtime, extraction cache, and data out of the portable BCCL folder.
    private static string LocalRoot => Path.Combine(Paths.RestrictedLocalData ?? Paths.SharedLocalData, "MSLX");
    private static string DataDirectory => Path.Combine(LocalRoot, "DaemonData");
    private static string LegacyDataDirectory => Path.Combine(Paths.Data, "MSLX", "DaemonData");

    /// <summary>Starts the daemon with the launcher only when it has unattended work to do.</summary>
    internal static void StartIfResident()
    {
        try
        {
            if (NeedsResident()) EnsureStarted();
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[MSLX] 后台启动失败", ModBase.LogLevel.Debug);
        }
    }

    // Keep in step with IdleShutdown.IsResident in MSLX.Daemon.
    private static bool NeedsResident()
    {
        var data = Directory.Exists(DataDirectory) ? DataDirectory : LegacyDataDirectory;
        if (!Directory.Exists(data)) return false;
        var configs = Path.Combine(data, "Configs");
        var plugins = Path.Combine(data, "Plugins");
        return AnyItem("ServerList.json", item => IsTrue(item, "RunOnStartup"))
            || AnyItem("TaskList.json", item => IsTrue(item, "Enable"))
            || AnyItem("Nodes.json", _ => true)
            || AnyItem("Masters.json", _ => true)
            || (Directory.Exists(plugins) && Directory.EnumerateFiles(plugins, "*.dll", SearchOption.AllDirectories).Any());

        bool AnyItem(string file, Func<JsonElement, bool> match)
        {
            var path = Path.Combine(configs, file);
            if (!File.Exists(path)) return false;
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(path));
                return json.RootElement.ValueKind == JsonValueKind.Array && json.RootElement.EnumerateArray().Any(match);
            }
            catch (JsonException) { return true; } // Let the daemon handle and report a damaged file.
        }

        static bool IsTrue(JsonElement item, string name) => item.ValueKind == JsonValueKind.Object &&
            item.EnumerateObject().Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                                            p.Value.ValueKind == JsonValueKind.True);
    }

    private static void MigrateLegacyDataIfNeeded()
    {
        if (Directory.Exists(DataDirectory) || !Directory.Exists(LegacyDataDirectory)) return;
        try
        {
            Directory.CreateDirectory(LocalRoot);
            ModBase.CopyDirectory(LegacyDataDirectory, DataDirectory);
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[MSLX] 迁移旧版数据目录失败", ModBase.LogLevel.Debug);
        }
    }

    private static void PruneStaleRuntimeCache(string runtimeRoot, string current)
    {
        var appDir = Path.Combine(runtimeRoot, "MSLX-Daemon");
        if (!Directory.Exists(appDir)) return;
        try
        {
            foreach (var dir in Directory.GetDirectories(appDir))
            {
                if (dir.Equals(current, StringComparison.OrdinalIgnoreCase)) continue;
                try { Directory.Delete(dir, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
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

            MigrateLegacyDataIfNeeded();
            Directory.CreateDirectory(DataDirectory);
            var runtimeRoot = Path.Combine(LocalRoot, "Runtime");
            var bundle = Path.GetDirectoryName(typeof(MslxLauncher).Assembly.Location)!;
            using var archive = File.OpenRead(Path.Combine(bundle, "MSLX-Daemon.zip"));
            var version = Convert.ToHexString(SHA256.HashData(archive));
            var directory = Path.Combine(runtimeRoot, "MSLX-Daemon", version);
            var exe = Path.Combine(directory, "MSLX-Daemon.exe");
            if (!File.Exists(exe))
            {
                var staging = directory + ".partial";
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
                archive.Position = 0;
                ZipFile.ExtractToDirectory(archive, staging);
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
                Directory.Move(staging, directory);
            }
            PruneStaleRuntimeCache(runtimeRoot, directory);

            var info = new ProcessStartInfo(exe)
            {
                WorkingDirectory = DataDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            info.Environment["MSLX_EMBEDDED_DAEMON"] = "true";
            info.Environment["MSLX_DATA_DIR"] = DataDirectory;
            info.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = runtimeRoot;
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
        // An idle daemon may be exiting right now: its event still exists but its pipe is gone.
        var waiting = Stopwatch.StartNew();
        while (true)
        {
            await Task.Run(EnsureStarted);
            try { return await RequestPanelUriAsync(); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException &&
                                       waiting.Elapsed < TimeSpan.FromSeconds(30))
            {
                await Task.Delay(300);
            }
        }
    }

    private static async Task<Uri> RequestPanelUriAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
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
