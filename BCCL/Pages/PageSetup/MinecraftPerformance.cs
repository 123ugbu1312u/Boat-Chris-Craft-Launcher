using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using BCCL.Core.Utils.OS;

using BCCL.Core.App.Localization;

namespace BCCL;

internal sealed record MinecraftPerformance(string SystemName, string CpuName, int Threads, string[] Gpus,
    double Total, double Available, List<(string Name, double Total, double Free)> Drives)
{
    public string Cpu => Lang.Text("Setup.Device.Threads", CpuName == "Unknown" ? Lang.Text("Setup.Device.Unknown") : CpuName, Threads);
    public string Gpu => Gpus.Length == 0 ? Lang.Text("Setup.Device.Unknown") : string.Join(Environment.NewLine, Gpus);
    public string Ram => Lang.Text("Setup.Device.Memory", Total.ToString("F1", Lang.Culture), Available.ToString("F1", Lang.Culture));
    public string Disk => Drives.Count == 0 ? Lang.Text("Setup.Device.Unknown") : string.Join(Environment.NewLine,
        Drives.Select(d => d.Total < 0 ? Lang.Text("Setup.Device.Unreadable", d.Name)
            : Lang.Text("Setup.Device.Disk", d.Name, d.Total.ToString("F1", Lang.Culture), d.Free.ToString("F1", Lang.Culture))));
    public string Rating => Estimate(CpuName, Threads, Gpus, Total, Available);

    private static readonly object Gate = new();
    private static Task<MinecraftPerformance>? detection;

    internal static Task<MinecraftPerformance> DetectAsync(bool refresh = false)
    {
        lock (Gate)
        {
            if (detection == null || detection.IsFaulted || (refresh && detection.IsCompleted))
            {
                detection = Task.Run(Detect);
            }
            return detection;
        }
    }

    private static MinecraftPerformance Detect()
    {
        HardwareInfo.GetHardwareInfo();
        var os = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? "Windows 11" :
            OperatingSystem.IsWindowsVersionAtLeast(10) ? "Windows 10" : "Windows";
        var cpu = HardwareInfo.CPUName;
        var threads = Environment.ProcessorCount;
        var gpus = HardwareInfo.GPUs.Select(g => g.Name.Trim())
            .Where(name => name.Length > 0 && !Regex.IsMatch(name, "Virtual|Remote Display|Indirect Display|虚拟|远程显示", RegexOptions.IgnoreCase))
            .Distinct().ToArray();
        var (total, available) = KernelInterop.GetPhysicalMemoryBytes();
        const double gib = 1024d * 1024 * 1024;
        var disks = new List<(string, double, double)>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType != DriveType.Fixed) continue;
            var label = drive.Name[..2];
            try
            {
                disks.Add((label, drive.TotalSize / gib, drive.AvailableFreeSpace / gib));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                disks.Add((label, -1, 0));
            }
        }
        return new($"{os}  {RuntimeInformation.OSArchitecture}  ·  Build {Environment.OSVersion.Version.Build}",
            cpu, threads, gpus, total / gib, available / gib, disks);
    }

    // 原版 Java 版，16 区块视距，无光影。双显卡按性能较强的一块估算。
    internal static string Estimate(string cpu, int threads, string[] gpus, double total, double available)
    {
        if (gpus.Length == 0 || string.IsNullOrWhiteSpace(cpu) || cpu == "Unknown" || total == 0)
            return Lang.Text("Setup.Device.NoData");
        if (threads < 4 || total < 7 || available < 3)
            return Lang.Text("Setup.Device.Slow");

        var gpuTier = gpus.Max(name =>
        {
            if (Regex.IsMatch(name, @"Basic Display|基本显示|Intel.*\bHD Graphics|GeForce GT \d{3}\b", RegexOptions.IgnoreCase))
                return 0;
            if (Regex.IsMatch(name, @"\bRTX\b|GTX (9[5-9]0|10[5-8]0|16\d\d)|Radeon.*\b(RX\s*(4[78]0|5[78]0|[5-9]\d{3})|[678][68]0M)\b|Intel.*\bArc\b", RegexOptions.IgnoreCase)
                || (Regex.IsMatch(name, @"Radeon(\(TM\))? Graphics", RegexOptions.IgnoreCase) &&
                    Regex.IsMatch(cpu, @"Ryzen [79] (6[89]\d\d|[789][789][34][05])[UH]", RegexOptions.IgnoreCase)))
                return 2;
            return 1;
        });
        if (gpuTier == 0) return Lang.Text("Setup.Device.Slow");
        return gpuTier == 2 && threads >= 8 && total >= 12 && available >= 5 &&
               !Regex.IsMatch(cpu, "Celeron|Pentium|Atom", RegexOptions.IgnoreCase)
            ? Lang.Text("Setup.Device.Good") : Lang.Text("Setup.Device.Fair");
    }
}
