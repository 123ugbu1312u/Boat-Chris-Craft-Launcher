using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using BCCL.Core.App.IoC;
using BCCL.Core.App;
using BCCL.Core.App.Localization;

namespace BCCL.Multiplayer.Original;

/// <summary>Owns only the bundled original MCTier process. Page navigation never stops a room.</summary>
internal sealed class MCTierEmbeddedSession
{
    public static MCTierEmbeddedSession Current { get; } = new();
    private Process? process;
    public nint Window { get; private set; }
    public bool Running => process is { HasExited: false };
    private readonly SemaphoreSlim preparationGate = new(1, 1);
    private string? executablePath;
    private Task? startupTask;
    private Task<string?>? cacheCheck;
    private long cacheCheckStarted;
    private bool closing;
    private readonly CancellationTokenSource shutdown = new();
    private static string? RestrictedRoot => Paths.RestrictedLocalData is { } restricted
        ? Path.Combine(restricted, "Multiplayer")
        : null;
    private static string? RestrictedProfile => RestrictedRoot is { } root ? Path.Combine(root, "Profile") : null;
    internal static string ProfilePath => RestrictedProfile ?? Paths.GetSpecialPath(Environment.SpecialFolder.LocalApplicationData, "com.bccl.mctier.embedded");
    internal static string CachePath => Path.Combine(RestrictedRoot ?? Path.Combine(Paths.SharedLocalData, "Multiplayer"), "Runtime");
    public string ExecutablePath => executablePath ?? throw new InvalidOperationException("联机组件尚未准备完成。");
    public bool Ready => FindWindow() is var window && window != 0 && Native.GetProp(window, "BCCL_WORKSPACE_READY") == 1;

    internal void BeginCacheCheck()
    {
        if (closing || Running || startupTask is { IsCompleted: false } || cacheCheck is { IsCompleted: false }) return;
        if (cacheCheck is not null && Stopwatch.GetElapsedTime(cacheCheckStarted) < TimeSpan.FromSeconds(1)) return;
        cacheCheckStarted = Stopwatch.GetTimestamp();
        cacheCheck = Task.Run(() =>
        {
            try { return MCTierPayload.CheckInstalledCache(CachePath); }
            catch (Exception error)
            {
                ModBase.Log(error, "[Multiplayer] 下次打开时重新检查联机组件", ModBase.LogLevel.Debug);
                return null;
            }
        });
    }

    // UI-thread callers share one startup operation, including an early click during preloading.
    public Task EnsureReadyAsync(IProgress<string>? progress = null)
    {
        if (closing) return Task.FromCanceled(shutdown.Token);
        if (Ready) return Task.CompletedTask;
        if (startupTask == null || startupTask.IsCompleted) startupTask = StartAndWaitAsync(progress);
        return startupTask;
    }

    private async Task StartAndWaitAsync(IProgress<string>? progress)
    {
        var waiting = Stopwatch.StartNew();
        await PrepareAsync(progress);
        shutdown.Token.ThrowIfCancellationRequested();
        await MCTierPrerequisites.EnsureAvailableAsync(ExecutablePath, progress, shutdown.Token);
        ModBase.Log($"[Multiplayer] 联机组件校验和依赖检查用时：{waiting.ElapsedMilliseconds} ms", ModBase.LogLevel.Debug);
        waiting.Restart();
        await StartAsync();
        try
        {
            while (!Ready)
            {
                shutdown.Token.ThrowIfCancellationRequested();
                if (!Running)
                    throw new IOException($"联机组件启动失败（0x{process!.ExitCode:X8}），请重新打开重试。");
                if (waiting.Elapsed > TimeSpan.FromSeconds(60))
                {
                    var profile = ProfilePath;
                    throw new TimeoutException($"联机界面启动超时，请重新打开联机。详细记录位于 {Path.Combine(profile, "mctier.log")}。");
                }
                await Task.Delay(30, shutdown.Token);
            }
        }
        catch
        {
            // A failed preloader must not be reused forever by the retry button.
            try
            {
                if (!Ready && Running)
                {
                    process!.Kill();
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
                }
            }
            catch (Exception cleanupError)
            {
                ModBase.Log(cleanupError, "[Multiplayer] 关闭未就绪组件失败", ModBase.LogLevel.Debug);
            }
            Window = 0;
            throw;
        }
        ModBase.Log($"[Multiplayer] 联机 WebView 就绪用时：{waiting.ElapsedMilliseconds} ms", ModBase.LogLevel.Debug);
    }

    public async Task PrepareAsync(IProgress<string>? progress = null)
    {
        await preparationGate.WaitAsync();
        try
        {
            if (Running) return;
            var pendingCheck = cacheCheck;
            cacheCheck = null;
            var checkedPath = pendingCheck is not null &&
                (!pendingCheck.IsCompleted || Stopwatch.GetElapsedTime(cacheCheckStarted) < TimeSpan.FromSeconds(1))
                ? await pendingCheck : await Task.Run(() => MCTierPayload.CheckInstalledCache(CachePath));
            if (checkedPath is not null)
            {
                executablePath = checkedPath;
                return;
            }
            shutdown.Token.ThrowIfCancellationRequested();
            if (ModMain.MyMsgBox(Lang.Text("Multiplayer.ConfirmInit"), Lang.Text("Multiplayer.Init"),
                    Lang.Text("Common.Action.Download"), Lang.Text("Common.Action.Cancel")) != 1)
                throw new OperationCanceledException();
            progress?.Report(Lang.Text("Multiplayer.Downloading", 0));
            executablePath = await Task.Run(() => MCTierPayload.DownloadAsync(CachePath, progress, shutdown.Token));
        }
        finally { preparationGate.Release(); }
    }

    private MCTierEmbeddedSession()
    {
        Lifecycle.When(LifecycleState.Exiting, Close);
        ThemeManager.AppearanceChanged += MCTierAppearance.Publish;
        LiquidGlassTheme.Changed += MCTierAppearance.Publish;
        GlassBackdrop.Rebuilt += MCTierAppearance.Publish;
        BCCL.Core.App.Localization.LocalizationService.LanguageChanged += MCTierAppearance.Publish;
    }

    private async Task StartAsync()
    {
        if (closing) throw new OperationCanceledException(shutdown.Token);
        MCTierAppearance.Publish();
        if (Running) return;
        Window = 0;
        process?.Dispose();
        process = null;
        if (!File.Exists(ExecutablePath))
            throw new FileNotFoundException("联机组件准备失败，请点击重新打开重试。", ExecutablePath);
        var start = new ProcessStartInfo(ExecutablePath)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(ExecutablePath)!,
            RedirectStandardError = true,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        start.Environment["BCCL_MCTIER_EMBEDDED"] = "1";
        start.Environment["BCCL_MCTIER_PARENT_PID"] = Environment.ProcessId.ToString();
        start.Environment["BCCL_MCTIER_APPEARANCE_FILE"] = MCTierAppearance.FilePath;
        start.Environment["BCCL_WALLPAPERS"] = Path.Combine(Paths.Data, "Pictures");
        start.Environment["BCCL_VIDEO_CACHE"] = VideoWallpaper.Folder;
        if (RestrictedProfile is { } profile)
        {
            start.Environment["BCCL_MCTIER_DATA_ROOT"] = profile;
            start.Environment["WEBVIEW2_USER_DATA_FOLDER"] = profile;
            start.Environment["TMP"] = Paths.Temp;
            start.Environment["TEMP"] = Paths.Temp;
        }
        var startedProcess = await Task.Run(() => Process.Start(start), shutdown.Token)
            ?? throw new IOException("联机组件未能启动。");
        if (closing)
        {
            try { if (!startedProcess.HasExited) startedProcess.Kill(); }
            catch (InvalidOperationException) { }
            finally { startedProcess.Dispose(); }
            shutdown.Token.ThrowIfCancellationRequested();
        }
        process = startedProcess;
        process.ErrorDataReceived += (_, args) =>
        {
            if (!string.IsNullOrWhiteSpace(args.Data))
                ModBase.Log($"[Multiplayer] {args.Data}", ModBase.LogLevel.Debug);
        };
        process.BeginErrorReadLine();
    }

    public nint FindWindow()
    {
        if (!Running) { Window = 0; return 0; }
        if (Window != 0 && Native.IsWindow(Window)) return Window;
        Native.EnumWindows((window, _) =>
        {
            Native.GetWindowThreadProcessId(window, out var pid);
            if (pid != process!.Id) return true;
            var title = new System.Text.StringBuilder(256);
            Native.GetWindowText(window, title, title.Capacity);
            var caption = title.ToString();
            if (caption != "BCCL虚拟局域网联机" && !caption.StartsWith("MCTier", StringComparison.Ordinal)) return true;
            Window = window;
            return false;
        }, 0);
        return Window;
    }

    /// <summary>
    /// The component publishes 1 while idle and 2 while in a room, recording or transferring.
    /// A missing value means unknown, which must never close a room.
    /// </summary>
    internal bool IsIdle => FindWindow() is var window && window != 0 &&
        Native.GetProp(window, "BCCL_WORKSPACE_ACTIVITY") == 1 && Native.GetProp(window, "BCCL_WORKSPACE_SHARING") != 1;

    /// <summary>Asks an idle component to exit; the next visit starts it again.</summary>
    internal async Task StopIdleAsync()
    {
        if (closing || startupTask is { IsCompleted: false } || !IsIdle) return;
        var stopping = process!;
        Native.PostMessage(Window, 0x10, 0, 0);
        try { await stopping.WaitForExitAsync(shutdown.Token).WaitAsync(TimeSpan.FromSeconds(30)); }
        catch (TimeoutException) { ModBase.Log("[Multiplayer] 空闲组件未能按时退出", ModBase.LogLevel.Debug); }
        catch (OperationCanceledException) { return; }
        Window = 0;
        startupTask = null;
        ModBase.Log("[Multiplayer] 联机组件空闲，已退出", ModBase.LogLevel.Debug);
    }

    public void Close()
    {
        closing = true;
        shutdown.Cancel();
        if (FindWindow() is var window && window != 0)
            Native.PostMessage(window, 0x10, 0, 0); // Original MCTier close handler performs cleanup.
        // A native parent-process watcher also cleans up if the launcher crashes.
    }

    internal static class Native
    {
        internal delegate bool EnumWindowsCallback(nint window, nint parameter);
        [DllImport("user32.dll")] internal static extern bool EnumWindows(EnumWindowsCallback callback, nint parameter);
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint window, out int processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetWindowText(nint window, System.Text.StringBuilder text, int count);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern nint FindWindowEx(nint parent, nint after, string className, string? title);
        [DllImport("user32.dll")] internal static extern bool IsWindow(nint window);
        [DllImport("user32.dll")] internal static extern bool IsWindowVisible(nint window);
        [DllImport("user32.dll", EntryPoint = "GetPropW", CharSet = CharSet.Unicode)] internal static extern nint GetProp(nint window, string name);
        [DllImport("user32.dll", EntryPoint = "SetPropW", CharSet = CharSet.Unicode)] internal static extern bool SetProp(nint window, string name, nint value);
        [DllImport("user32.dll", EntryPoint = "RemovePropW", CharSet = CharSet.Unicode)] internal static extern nint RemoveProp(nint window, string name);
        [DllImport("user32.dll", SetLastError = true)] internal static extern nint SetParent(nint window, nint parent);
        [DllImport("user32.dll")] internal static extern nint GetAncestor(nint window, uint flags);
        [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern nint GetFocus();
        [DllImport("user32.dll")] internal static extern nint SetFocus(nint window);
        [DllImport("user32.dll")] internal static extern bool IsChild(nint parent, nint window);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] internal static extern nint GetWindowLong(nint window, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] internal static extern nint SetWindowLong(nint window, int index, nint value);
        [DllImport("user32.dll")] internal static extern bool ShowWindow(nint window, int command);
        [DllImport("user32.dll")] internal static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] internal static extern bool GetClientRect(nint window, out Rect rect);
        [DllImport("user32.dll")] internal static extern bool GetWindowRect(nint window, out Rect rect);
        [DllImport("user32.dll")] internal static extern int MapWindowPoints(nint from, nint to, ref Rect rect, uint count);
        [DllImport("user32.dll")] internal static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern nint CreateWindowEx(int exStyle, string className, string title, int style,
            int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
        [DllImport("user32.dll")] internal static extern bool DestroyWindow(nint window);
        [DllImport("user32.dll")] internal static extern nint BeginPaint(nint window, out PaintStruct paint);
        [DllImport("user32.dll")] internal static extern bool EndPaint(nint window, ref PaintStruct paint);
        [DllImport("user32.dll")] internal static extern int FillRect(nint dc, ref Rect rect, nint brush);
        [DllImport("gdi32.dll")] internal static extern nint CreateSolidBrush(uint color);
        [DllImport("gdi32.dll")] internal static extern bool DeleteObject(nint value);
        [DllImport("dwmapi.dll")] internal static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
        [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] internal struct PaintStruct
        {
            public nint Dc;
            public int Erase;
            public Rect Rect;
            public int Restore, IncrementalUpdate;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Reserved;
        }
    }
}
