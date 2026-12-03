using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace BCCL.Multiplayer.Original;

internal static class MCTierPrerequisites
{
    private const string WebViewClient = @"Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";

    internal static bool IsInstalledVersion(object? value) =>
        value is string text && Version.TryParse(text, out var version) && version > new Version(0, 0, 0, 0);

    internal static bool HasWebView2()
    {
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var key = root.OpenSubKey(WebViewClient);
            if (IsInstalledVersion(key?.GetValue("pv"))) return true;
        }
        return false;
    }

    internal static Task EnsureAvailableAsync(string executable, IProgress<string>? progress, CancellationToken token) =>
        EnsureAvailableAsync(executable, progress, token, HasWebView2);

    // Like the payload extractor, allow verification without changing the machine's installed runtimes.
    internal static async Task EnsureAvailableAsync(string executable, IProgress<string>? progress,
        CancellationToken token, Func<bool> hasWebView2)
    {
        token.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(executable)!;
        foreach (var file in new[] { "vcruntime140.dll", "vcruntime140_1.dll" })
            if (!File.Exists(Path.Combine(directory, file)))
                throw new IOException($"联机组件缺少 {file}，请重新下载完整启动器。");
        if (hasWebView2()) return;

        progress?.Report("首次使用：正在自动安装联机界面所需的 WebView2，请保持网络连接…");
        var installer = Path.Combine(directory, "prerequisites", "MicrosoftEdgeWebview2Setup.exe");
        if (!File.Exists(installer)) throw new IOException("联机组件缺少 WebView2 安装程序，请重新下载完整启动器。");
        var start = new ProcessStartInfo(installer)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = directory,
        };
        start.ArgumentList.Add("/silent");
        start.ArgumentList.Add("/install");
        using var process = Process.Start(start) ?? throw new IOException("无法启动 WebView2 安装程序。");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        try { await process.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { /* The installer finished as cancellation arrived. */ }
            token.ThrowIfCancellationRequested();
            throw new TimeoutException("WebView2 安装超时，请检查网络后重新打开联机。");
        }
        if (!hasWebView2())
            throw new IOException($"WebView2 安装未完成（0x{process.ExitCode:X8}），请检查网络或系统安装限制后重试。");
    }
}
