using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using BCCL.Core.Utils.OS;

namespace BCCL;

public partial class FormMain
{
    internal static bool TryPlayCloseAnimation(Window window, TimeSpan duration, Action completed)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0) return false;
        var (_, _, width, height) = WindowInterop.GetWindowRectangle(handle).ToWindowBounds();
        if (width <= 0 || height <= 0) return false;
        var dpi = VisualTreeHelper.GetDpi(window);
        var clock = Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += (_, _) =>
        {
            var progress = Math.Clamp(clock.Elapsed.TotalMilliseconds / duration.TotalMilliseconds, 0, 1);
            if (progress >= 1 || !ApplyCloseRegion(handle, width, height, dpi, progress))
            {
                timer.Stop();
                completed();
            }
        };
        timer.Start();
        return true;
    }

    private static bool ApplyCloseRegion(nint handle, int width, int height, DpiScale dpi, double progress)
    {
        // Close over the existing window surface, including its native child windows.
        // The visible region only shrinks, so it does not need to repaint the page.
        var tuck = Smooth(Math.Min(1, progress / 0.24));
        var fold = Smooth(Math.Max(0, (progress - 0.24) / 0.76));
        var insetX = (int)Math.Round(width * (0.014 * tuck + 0.478 * fold * fold));
        var insetTop = (int)Math.Round(height * (0.014 * tuck + 0.427 * fold));
        var insetBottom = (int)Math.Round(height * (0.014 * tuck + 0.537 * fold));
        var diameter = Math.Min(height - insetTop - insetBottom, (int)Math.Round((12 + 28 * fold) * dpi.DpiScaleY));
        var region = CreateRoundRectRgn(insetX, insetTop, width - insetX, height - insetBottom, diameter, diameter);
        if (region == 0) return false;
        if (SetWindowRgn(handle, region, false) != 0) return true; // Windows owns the region after success.
        DeleteObject(region);
        return false;
    }

    private static double Smooth(double fraction) => fraction * fraction * (3 - 2 * fraction);

    [DllImport("gdi32.dll")]
    private static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(nint hwnd, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint handle);
}
