using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using BCCL.Core.Utils.OS;

namespace BCCL;

internal sealed record MinecraftPerformance(string SystemName, string Cpu, string Gpu, string Ram, string Disk, string Rating)
{
    private static readonly object Gate = new();
    private static Task<MinecraftPerformance>? detection;

    internal static Task<MinecraftPerformance> DetectAsync(bool refresh = false)
    {
        lock (Gate)
        {
            if (detection == null || detection.IsFaulted || (refresh && detection.IsCompleted))
                detection = Task.Run(Detect);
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
        var disks = new List<string>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType != DriveType.Fixed) continue;
            var label = drive.Name[..2];
            try
            {
                disks.Add($"{label}  共 {drive.TotalSize / gib:F1} GB  ·  可用 {drive.AvailableFreeSpace / gib:F1} GB");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                disks.Add($"{label}  无法读取");
            }
        }
        return new($"{os}  {RuntimeInformation.OSArchitecture}  ·  Build {Environment.OSVersion.Version.Build}",
            $"{(cpu == "Unknown" ? "未识别" : cpu)}  ·  {threads} 个逻辑处理器",
            gpus.Length == 0 ? "未识别" : string.Join(Environment.NewLine, gpus),
            $"{total / gib:F1} GB  ·  检测时可用 {available / gib:F1} GB",
            disks.Count == 0 ? "未识别" : string.Join(Environment.NewLine, disks),
            Estimate(cpu, threads, gpus, total / gib, available / gib));
    }

    // 原版 Java 版，16 区块视距，无光影。双显卡按性能较强的一块估算。
    internal static string Estimate(string cpu, int threads, string[] gpus, double total, double available)
    {
        if (gpus.Length == 0 || string.IsNullOrWhiteSpace(cpu) || cpu == "Unknown" || total == 0)
            return "信息不足，请重新检测";
        if (threads < 4 || total < 7 || available < 3)
            return "无法流畅运行";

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
        if (gpuTier == 0) return "无法流畅运行";
        return gpuTier == 2 && threads >= 8 && total >= 12 && available >= 5 &&
               !Regex.IsMatch(cpu, "Celeron|Pentium|Atom", RegexOptions.IgnoreCase)
            ? "流畅运行" : "勉强运行";
    }
}
