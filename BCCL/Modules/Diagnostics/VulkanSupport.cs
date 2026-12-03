using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using BCCL.Core.Logging;

namespace BCCL.Diagnostics;

internal static class VulkanSupport
{
    internal const string ProbeArgument = "--probe-vulkan";
    private static readonly Lazy<Task<bool>> Result = new(() => Task.Run(CheckInHelperAsync));

    internal static Task<bool> CheckAsync() => Result.Value;

    private static async Task<bool> CheckInHelperAsync()
    {
        if (Environment.ProcessPath is not { } executable) return false;
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
        start.ArgumentList.Add(ProbeArgument);

        // A stalled or crashing graphics driver stays outside the launcher's process.
        try
        {
            using var child = Process.Start(start);
            if (child is null) return false;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try
            {
                await child.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                return child.ExitCode == 0;
            }
            catch (OperationCanceledException)
            {
                LogWrapper.Debug("[Vulkan] 硬件检测超时");
                try { child.Kill(); }
                catch (InvalidOperationException) { } // The probe exited at the deadline.
                return false;
            }
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException)
        {
            LogWrapper.Debug(error, "Vulkan", "无法运行硬件检测");
            return false;
        }
    }

    internal static bool ProbeHardware()
    {
        try
        {
            var info = new InstanceCreateInfo { Type = 1 }; // VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO
            if (vkCreateInstance(in info, 0, out var instance) != 0) return false;
            try
            {
                uint count = 0;
                if (vkEnumeratePhysicalDevices(instance, ref count, null) != 0 || count == 0) return false;
                var devices = new nint[count];
                const int incomplete = 5; // VK_INCOMPLETE
                if (vkEnumeratePhysicalDevices(instance, ref count, devices) is not (0 or incomplete)) return false;
                for (var i = 0; i < count; i++)
                {
                    vkGetPhysicalDeviceProperties(devices[i], out var properties);
                    if (properties.Type is DeviceType.IntegratedGpu or DeviceType.DiscreteGpu or DeviceType.VirtualGpu)
                        return true;
                }
                return false;
            }
            finally { vkDestroyInstance(instance, 0); }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InstanceCreateInfo
    {
        public uint Type;
        public nint Next;
        public uint Flags;
        public nint ApplicationInfo;
        public uint LayerCount;
        public nint LayerNames;
        public uint ExtensionCount;
        public nint ExtensionNames;
    }

    private enum DeviceType { IntegratedGpu = 1, DiscreteGpu = 2, VirtualGpu = 3 }

    // Use the fixed Vulkan 1.0 prefix and reserve space for the entire native properties structure.
    [StructLayout(LayoutKind.Sequential, Size = 1024)]
    private struct PhysicalDeviceProperties
    {
        public uint ApiVersion;
        public uint DriverVersion;
        public uint VendorId;
        public uint DeviceId;
        public DeviceType Type;
    }

    [DllImport("vulkan-1.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int vkCreateInstance(in InstanceCreateInfo createInfo, nint allocator, out nint instance);

    [DllImport("vulkan-1.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int vkEnumeratePhysicalDevices(nint instance, ref uint count, [Out] nint[]? devices);

    [DllImport("vulkan-1.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void vkGetPhysicalDeviceProperties(nint device, out PhysicalDeviceProperties properties);

    [DllImport("vulkan-1.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void vkDestroyInstance(nint instance, nint allocator);
}
