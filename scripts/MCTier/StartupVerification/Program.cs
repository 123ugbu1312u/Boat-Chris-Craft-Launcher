using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using BCCL.Multiplayer.Original;

if (args.Contains("/silent"))
{
    if (!args.Contains("/install")) return 10;
    if (File.Exists("fail.flag")) return 23;
    File.WriteAllText("installer-started.flag", "started");
    if (File.Exists("wait.flag")) await Task.Delay(TimeSpan.FromMinutes(2));
    File.WriteAllText("installed.flag", "installed");
    return 0;
}

if (args is ["--native", var nativePath])
{
    if (Process.GetProcessesByName("MCTier").Length != 0) throw new Exception("A user multiplayer process is running; native verification must not interrupt it.");
    var directory = Path.GetDirectoryName(Path.GetFullPath(nativePath))!;
    await MCTierPrerequisites.EnsureAvailableAsync(nativePath, null, CancellationToken.None);
    var appearance = Path.Combine(directory, "verification-appearance.json");
    File.WriteAllText(appearance, """{"theme":"dark","language":"zh-CN","background":"#18202B","top":"#18202B","bottom":"#18202B"}""");
    var start = new ProcessStartInfo(nativePath) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory };
    start.Environment["BCCL_MCTIER_EMBEDDED"] = "1";
    start.Environment["BCCL_MCTIER_PARENT_PID"] = Environment.ProcessId.ToString();
    start.Environment["BCCL_MCTIER_APPEARANCE_FILE"] = appearance;
    start.Environment["WEBVIEW2_USER_DATA_FOLDER"] = Path.Combine(directory, "fresh-webview-profile");
    using var process = Process.Start(start)!;
    try
    {
        var watch = Stopwatch.StartNew();
        var ready = false;
        while (!ready && watch.Elapsed < TimeSpan.FromSeconds(60))
        {
            if (process.HasExited) throw new Exception($"Native renderer exited with 0x{process.ExitCode:X8}");
            Native.EnumWindows((window, _) => {
                Native.GetWindowThreadProcessId(window, out var pid);
                if (pid == process.Id && Native.GetProp(window, "BCCL_WORKSPACE_READY") == 1) ready = true;
                return !ready;
            }, 0);
            if (!ready) await Task.Delay(60);
        }
        if (!ready) throw new Exception("Fresh WebView profile did not reach the actual React-ready signal.");
        Console.WriteLine($"PASS: actual embedded UI reached React readiness with a new WebView profile in {watch.Elapsed.TotalSeconds:F2}s.");
        foreach (var name in new[] { "vcruntime140.dll", "vcruntime140_1.dll" })
        {
            var module = process.Modules.Cast<ProcessModule>().Single(m => m.ModuleName.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (!Path.GetDirectoryName(module.FileName)!.Equals(directory, StringComparison.OrdinalIgnoreCase))
                throw new Exception($"Native renderer used the machine's {name} instead of its bundled copy.");
            Console.WriteLine($"PASS: native renderer loaded its bundled {name}.");
        }
    }
    finally { if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } }
    return 0;
}

var root = Path.GetFullPath(args.Length == 1 ? args[0] : Path.Combine(Path.GetTempPath(), "BCCL-startup-" + Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(root);
var count = 0;
void Check(bool ok, string name) { if (!ok) throw new Exception(name); count++; Console.WriteLine("PASS: " + name); }
Check(!MCTierPrerequisites.IsInstalledVersion(null) && !MCTierPrerequisites.IsInstalledVersion(0) &&
      !MCTierPrerequisites.IsInstalledVersion("") && !MCTierPrerequisites.IsInstalledVersion("0.0.0.0") &&
      !MCTierPrerequisites.IsInstalledVersion("broken") && MCTierPrerequisites.IsInstalledVersion("131.0.2903.112"),
    "missing, corrupt and installed WebView2 registry versions are distinguished");
var executable = Path.Combine(root, "MCTier.exe");
try { await MCTierPrerequisites.EnsureAvailableAsync(executable, null, default, () => true); throw new Exception("Missing runtime was accepted"); }
catch (IOException error) { Check(error.Message.Contains("vcruntime140.dll"), "missing app-local VC runtime fails clearly"); }
foreach (var name in new[] { "vcruntime140.dll", "vcruntime140_1.dll" }) File.WriteAllText(Path.Combine(root, name), "fixture");
await MCTierPrerequisites.EnsureAvailableAsync(executable, null, default, () => true);
Check(!File.Exists(Path.Combine(root, "installed.flag")), "installed WebView2 skips installation entirely");
try { await MCTierPrerequisites.EnsureAvailableAsync(executable, null, default, () => false); throw new Exception("Missing installer was accepted"); }
catch (IOException error) { Check(error.Message.Contains("WebView2"), "an incomplete installer payload produces a clear failure"); }

var prerequisites = Directory.CreateDirectory(Path.Combine(root, "prerequisites")).FullName;
foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory))
    File.Copy(file, Path.Combine(prerequisites, Path.GetFileName(file)), true);
File.Copy(Environment.ProcessPath!, Path.Combine(prerequisites, "MicrosoftEdgeWebview2Setup.exe"), true);
bool Installed() => File.Exists(Path.Combine(root, "installed.flag"));
await MCTierPrerequisites.EnsureAvailableAsync(executable, null, default, Installed);
Check(Installed(), "a missing WebView2 runtime runs the silent installer and is checked again afterwards");
File.Delete(Path.Combine(root, "installed.flag"));
File.WriteAllText(Path.Combine(root, "fail.flag"), "fail");
try { await MCTierPrerequisites.EnsureAvailableAsync(executable, null, default, Installed); throw new Exception("Installer failure was accepted"); }
catch (IOException error) { Check(error.Message.Contains("0x00000017"), "installer failure reports its exit code instead of pretending readiness"); }
File.Delete(Path.Combine(root, "fail.flag"));
await MCTierPrerequisites.EnsureAvailableAsync(executable, null, default, Installed);
Check(Installed(), "retry after installer failure checks the runtime again and succeeds");
File.Delete(Path.Combine(root, "installed.flag"));
File.Delete(Path.Combine(root, "installer-started.flag"));
using (var canceled = new CancellationTokenSource())
{
    canceled.Cancel();
    try { await MCTierPrerequisites.EnsureAvailableAsync(executable, null, canceled.Token, Installed); throw new Exception("Pre-canceled work was started"); }
    catch (OperationCanceledException) { Check(!File.Exists(Path.Combine(root, "installer-started.flag")), "already canceled preparation does not start an installer"); }
}
File.WriteAllText(Path.Combine(root, "wait.flag"), "wait");
using (var canceled = new CancellationTokenSource(TimeSpan.FromMilliseconds(250)))
{
    try { await MCTierPrerequisites.EnsureAvailableAsync(executable, null, canceled.Token, Installed); throw new Exception("Cancellation was ignored"); }
    catch (OperationCanceledException) { Check(!Installed(), "canceling preparation stops the owned installer and leaves no false success"); }
}
Console.WriteLine($"All {count} startup checks passed.");
return 0;

static class Native
{
    internal delegate bool EnumCallback(nint window, nint parameter);
    [DllImport("user32.dll")] internal static extern bool EnumWindows(EnumCallback callback, nint parameter);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32.dll", EntryPoint = "GetPropW", CharSet = CharSet.Unicode)] internal static extern nint GetProp(nint window, string name);
}
