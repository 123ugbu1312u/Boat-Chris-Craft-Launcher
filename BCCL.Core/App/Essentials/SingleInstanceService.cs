using System;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using BCCL.Core.App.IoC;
using BCCL.Core.IO;
using BCCL.Core.Utils;

namespace BCCL.Core.App.Essentials;

[LifecycleService(LifecycleState.BeforeLoading, Priority = -2134567890)]
[LifecycleScope("single-instance", "单例", false)]
public sealed partial class SingleInstanceService
{
    private static FileStream? _lockStream;
    private static Mutex? _instance;
    public static bool IsAdditionalWindow { get; private set; }
    private static readonly string[] _LockPaths =
    [
        Path.Combine(Paths.SharedLocalData, "instance.lock"),
        Path.Combine(Paths.SharedData, "instance.lock"),
        Path.Combine(Paths.Data, "instance.lock")
    ];

    private static void _TryRpc(string processId, string content)
    {
        var pipeName = $"{RpcService.PipePrefix}@{processId}";
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
        pipe.Connect(1000);
        using var sw = new StreamWriter(pipe, PipeComm.PipeEncoding);
        sw.WriteLine(content);
        sw.Write(PipeComm.PipeEndingChar);
        sw.Flush();
    }

    [LifecycleStart]
    private static void _Start()
    {
        // Keep one command-line destination per user. An ordinary launch can open another window.
        var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_LockPaths[0].ToUpperInvariant())));
        var mutexName = $@"Global\BCCL.Instance.{identity}";
        try
        {
            var instance = new Mutex(false, mutexName, out var first);
            if (!first)
            {
                instance.Dispose();
                if (Basics.CommandLineArguments.Length == 0)
                {
                    IsAdditionalWindow = true;
                    Lifecycle.PendingLogFileName = $"LastPending_{Basics.CurrentProcessId}.log";
                    Context.Info("已有 BCCL 窗口，继续打开新窗口");
                }
                else
                    _ForwardAndExit();
                return;
            }
            _instance = instance;
        }
        catch (UnauthorizedAccessException error)
        {
            Context.Warn("无法访问单例互斥对象", error);
            _ForwardAndExit();
            return;
        }

        foreach (var path in _LockPaths)
        {
            FileStream? stream = null;
            try
            {
                stream = File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
                stream.SetLength(0);
                stream.Write(Encoding.ASCII.GetBytes(Basics.CurrentProcessId.ToString(CultureInfo.InvariantCulture)));
                stream.Flush();
                _lockStream = stream;
                Context.Debug($"已写入单例锁：{path}");
                return;
            }
            catch (IOException error) when (_IsInUse(error))
            {
                stream?.Dispose();
                _ForwardAndExit();
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                stream?.Dispose();
                Context.Warn($"无法写入单例锁：{path}", error);
            }
        }
        Context.Warn("无法写入实例进程号，继续使用系统单例锁");
    }

    private static bool _IsInUse(IOException error) => (error.HResult & 0xFFFF) is 32 or 33;

    private static void _ForwardAndExit()
    {
        try
        {
            for (var attempt = 0; attempt < 6; attempt++)
            {
                foreach (var path in _LockPaths)
                {
                    var pid = _ReadActivePid(path);
                    if (pid is null) continue;
                    Context.Info($"发现重复实例 {pid}，尝试传递参数并拉起主窗口");
                    _ActivateExisting(pid);
                    return;
                }
                if (attempt < 5) Thread.Sleep(50);
            }
            Context.Warn("无法读取正在运行的单例进程号");
            _ShowExistingInstanceHint();
        }
        catch (Exception error) { Context.Warn("RPC 通信失败", error); }
        finally { Context.RequestExit(1); }
    }

    private static void _ActivateExisting(string pid)
    {
        try
        {
            _TryRpc(pid, "REQ cli\n" + JsonSerializer.Serialize(StartupService.UnhandledCommands, JsonCompat.SerializerOptions));
            _TryRpc(pid, "REQ activate");
            return;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or TimeoutException)
        {
            Context.Debug($"常规窗口唤起不可用 (0x{error.HResult:X8})，尝试只读通道");
        }

        try
        {
            using var pipe = new NamedPipeClientStream(".", $"{RpcService.ActivationPipePrefix}@{pid}",
                PipeDirection.In, PipeOptions.Asynchronous);
            pipe.Connect(1000);
            using var timeout = new CancellationTokenSource(1000);
            // Keep the reader connected until the server queues activation and disconnects.
            pipe.ReadAsync(new byte[1].AsMemory(), timeout.Token).AsTask().GetAwaiter().GetResult();
            return;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or TimeoutException or OperationCanceledException)
        {
            Context.Warn("无法唤起已运行的 BCCL", error);
        }

        _ShowExistingInstanceHint();
    }

    private static void _ShowExistingInstanceHint()
    {
        const string fallback = "BCCL is already running. Switch to it from the taskbar. To start with standard permissions, close BCCL and then reopen it.";
        System.Windows.MessageBox.Show(Localization.LocalizationService.StartupText("Main.Startup.InstanceAlreadyRunning", fallback),
            "BCCL", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
    }

    private static string? _ReadActivePid(string path)
    {
        try
        {
            // A stale PID file is readable without sharing writes. A live owner holds it open for writing.
            using var probe = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return null;
        }
        catch (IOException error) when (_IsInUse(error)) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }

        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Encoding.ASCII);
            var pid = reader.ReadLine();
            return int.TryParse(pid, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? pid : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    [LifecycleStop]
    private static void _Stop()
    {
        _lockStream?.Dispose();
        _instance?.Dispose();
    }
}
