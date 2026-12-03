using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using BCCL.Core.App.IoC;
using BCCL.Core.App.Localization;
using BCCL.Core.UI;

namespace BCCL.Core.App.Tools;

[LifecycleScope("dependency-check", "依赖检查")]
[LifecycleService(LifecycleState.Running)]
public sealed partial class DependencyCheckService
{
    [LifecycleStart]
    private static async Task _StartAsync()
    {
        if (Paths.IsLowIntegrity)
        {
            Context.Debug("受限会话跳过 Microsoft Store 依赖提示");
            return;
        }
        Context.Info(Lang.Text("Tools.Test.Dependency.Checking"));

        if (RuntimeInformation.OSArchitecture.Equals(Architecture.Arm64))
            await _CheckAndAskAsync("Microsoft.D3DMappingLayers", "OpenGL 兼容包", "9nqpsl29bfff")
                .ConfigureAwait(false);

        await _CheckAndAskAsync("Microsoft.WebpImageExtension", "WebP 组件包", "9pg2dk419drg")
            .ConfigureAwait(false);
    }

    private static async Task _CheckAndAskAsync(string packageId, string packageName, string storeId)
    {
        if (await _CheckPackageAsync(packageId).ConfigureAwait(false) == false)
        {
            Context.Info($"检测到依赖缺失 (package-id = {packageId})");
            var selection = MsgBoxWrapper.Show(
                Lang.Text("Tools.Test.Dependency.MissingMessage", packageName),
                buttons: [Lang.Text("Common.Action.Confirm"), Lang.Text("Tools.Test.Dependency.Later")]);
            if (selection != 1) return;
            try { _LaunchMsStore(storeId); }
            catch (Exception error) when (error is Win32Exception or UnauthorizedAccessException or InvalidOperationException)
            {
                Context.Warn("无法打开 Microsoft Store", error);
                HintWrapper.Show(Lang.Text("Tools.Test.Dependency.StoreUnavailable"), HintTheme.Warning);
            }
        }
    }

    private static void _LaunchMsStore(string id)
    {
        Context.Info($"正在打开微软应用商店 (id = {id})");
        var psi = new ProcessStartInfo()
        {
            FileName = $"ms-windows-store://pdp?launch=true&productid={id}&mode=full",
            UseShellExecute = true
        };
        using var ps = new Process() { StartInfo = psi };
        ps.Start();
    }

    private static async Task<bool?> _CheckPackageAsync(string id)
    {
        var command = $"$ErrorActionPreference='Stop'; if (Get-AppxPackage -Name '{id}') {{ 'Installed' }}";

        var psi = new ProcessStartInfo()
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -Command \"{command}\"",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        try
        {
            using var ps = new Process() { StartInfo = psi };
            if (!ps.Start()) return null;
            var output = ps.StandardOutput.ReadToEndAsync();
            var error = ps.StandardError.ReadToEndAsync();
            await ps.WaitForExitAsync().ConfigureAwait(false);
            if (ps.ExitCode == 0) return (await output.ConfigureAwait(false)).Trim() == "Installed";
            Context.Debug($"无法判断组件 {id} 是否已安装：{await error.ConfigureAwait(false)}");
        }
        catch (Exception error) when (error is Win32Exception or UnauthorizedAccessException or InvalidOperationException)
        {
            Context.Warn($"无法检查组件 {id}", error);
        }
        return null;
    }
}
