using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BCCL;

internal enum CaptureMode { Screen, Rectangle, Window, Polygon }

internal sealed record CaptureTarget(Int32Rect Bounds, nint Window = 0, Point[]? Polygon = null);

internal sealed class DesktopCapture : IDisposable
{
    private const uint Copy = 0x00CC0020, CopyLayered = 0x40CC0020, Clear = 0x00000042;
    private readonly CaptureTarget target;
    private readonly bool includePointer;
    private readonly nint desktop;
    private readonly Surface output;
    private Surface? window;
    private nint clip;
    private readonly Int32Rect fit;

    public DesktopCapture(CaptureTarget target, int width, int height, bool includePointer = false)
    {
        this.target = target;
        this.includePointer = includePointer;
        fit = Fit(target.Bounds.Width, target.Bounds.Height, width, height);
        desktop = GetDC(0);
        try
        {
            output = new Surface(desktop, width, height);
            if (target.Polygon is { } outline)
            {
                var points = outline.Select(p => new NativePoint(
                    fit.X + (int)Math.Round((p.X - target.Bounds.X) * fit.Width / target.Bounds.Width),
                    fit.Y + (int)Math.Round((p.Y - target.Bounds.Y) * fit.Height / target.Bounds.Height))).ToArray();
                clip = CreatePolygonRgn(points, points.Length, 1);
                if (clip == 0) throw new IOException("CreatePolygonRgn failed.");
            }
        }
        catch { Dispose(); throw; }
    }

    internal static Int32Rect Fit(int sourceWidth, int sourceHeight, int width, int height)
    {
        var scale = Math.Min((double)width / sourceWidth, (double)height / sourceHeight);
        var w = Math.Clamp((int)Math.Round(sourceWidth * scale), 1, width);
        var h = Math.Clamp((int)Math.Round(sourceHeight * scale), 1, height);
        return new Int32Rect((width - w) / 2, (height - h) / 2, w, h);
    }

    public int ByteCount => checked(output.Width * output.Height * 4);

    public nint Grab()
    {
        var bounds = target.Bounds;
        var screenBounds = bounds;
        var source = desktop;
        var stretch = fit;
        var copyMode = CopyLayered;
        if (target.Window != 0)
        {
            if (!TryGetWindowBounds(target.Window, out var frame) || IsIconic(target.Window) || IsHungAppWindow(target.Window))
                return 0;
            if (window is null || window.Width != frame.Width || window.Height != frame.Height)
            {
                window?.Dispose();
                window = null;
                window = new Surface(desktop, frame.Width, frame.Height);
            }
            PatBlt(window.Dc, 0, 0, frame.Width, frame.Height, Clear);
            if (!PrintWindow(target.Window, window.Dc, 2) && !PrintWindow(target.Window, window.Dc, 0)) return 0;
            screenBounds = frame;
            bounds = new Int32Rect(0, 0, frame.Width, frame.Height);
            stretch = Fit(frame.Width, frame.Height, output.Width, output.Height);
            source = window.Dc;
            copyMode = Copy;
        }

        if (clip != 0 || stretch.Width != output.Width || stretch.Height != output.Height)
            PatBlt(output.Dc, 0, 0, output.Width, output.Height, Clear);
        if (clip != 0) SelectClipRgn(output.Dc, clip);
        var ok = StretchBlt(output.Dc, stretch.X, stretch.Y, stretch.Width, stretch.Height,
            source, bounds.X, bounds.Y, bounds.Width, bounds.Height, copyMode);
        if (ok && includePointer) DrawPointer(screenBounds, stretch);
        if (clip != 0) SelectClipRgn(output.Dc, 0);
        if (!ok) throw new IOException("StretchBlt failed.");
        GdiFlush();
        return output.Pixels;
    }

    private void DrawPointer(Int32Rect source, Int32Rect destination)
    {
        var cursor = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        if (!GetCursorInfo(ref cursor) || (cursor.Flags & 1) == 0) return;
        var x = cursor.Position.X - source.X;
        var y = cursor.Position.Y - source.Y;
        if (x < 0 || y < 0 || x >= source.Width || y >= source.Height) return;
        var sx = (double)destination.Width / source.Width;
        var sy = (double)destination.Height / source.Height;
        if (clip != 0 && !PtInRegion(clip, destination.X + (int)(x * sx), destination.Y + (int)(y * sy))) return;
        if (!GetIconInfo(cursor.Handle, out var icon)) return;
        try
        {
            var color = icon.Color != 0;
            if (GetObject(color ? icon.Color : icon.Mask, Marshal.SizeOf<NativeBitmap>(), out var size) == 0) return;
            var dc = SaveDC(output.Dc);
            if (dc == 0) return;
            try
            {
                IntersectClipRect(output.Dc, destination.X, destination.Y,
                    destination.X + destination.Width, destination.Y + destination.Height);
                DrawIconEx(output.Dc, destination.X + (int)Math.Round((x - icon.HotX) * sx),
                    destination.Y + (int)Math.Round((y - icon.HotY) * sy), cursor.Handle,
                    Math.Max(1, (int)Math.Round(size.Width * sx)),
                    Math.Max(1, (int)Math.Round(size.Height * sy / (color ? 1 : 2))), 0, 0, 3);
            }
            finally { RestoreDC(output.Dc, dc); }
        }
        finally
        {
            if (icon.Mask != 0) DeleteObject(icon.Mask);
            if (icon.Color != 0) DeleteObject(icon.Color);
        }
    }

    public void SavePng(string path)
    {
        if (Grab() == 0) throw new CaptureUnavailableException();
        var stride = output.Width * 4;
        var pixels = new byte[ByteCount];
        Marshal.Copy(output.Pixels, pixels, 0, pixels.Length);
        BitmapSource source = BitmapSource.Create(output.Width, output.Height, 96, 96,
            PixelFormats.Bgr32, null, pixels, stride);
        if (target.Polygon is { } polygon)
        {
            var geometry = new StreamGeometry();
            var points = polygon.Select(p => new Point(fit.X + (p.X - target.Bounds.X) * fit.Width / target.Bounds.Width,
                fit.Y + (p.Y - target.Bounds.Y) * fit.Height / target.Bounds.Height)).ToArray();
            using (var context = geometry.Open())
            {
                context.BeginFigure(points[0], true, true);
                context.PolyLineTo(points[1..], true, false);
            }
            var drawing = new DrawingVisual();
            using (var context = drawing.RenderOpen())
            {
                context.PushClip(geometry);
                context.DrawImage(source, new Rect(0, 0, output.Width, output.Height));
            }
            var masked = new RenderTargetBitmap(output.Width, output.Height, 96, 96, PixelFormats.Pbgra32);
            masked.Render(drawing);
            source = masked;
        }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var file = new FileStream(path, FileMode.CreateNew);
        encoder.Save(file);
    }

    public void Dispose()
    {
        window?.Dispose();
        output?.Dispose();
        if (clip != 0) DeleteObject(clip);
        if (desktop != 0) ReleaseDC(0, desktop);
    }

    public static Int32Rect VirtualDesktop => new(GetSystemMetrics(76), GetSystemMetrics(77),
        GetSystemMetrics(78), GetSystemMetrics(79));

    public static Int32Rect MonitorBounds(Point point)
    {
        var monitor = MonitorFromPoint(new NativePoint((int)point.X, (int)point.Y), 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) throw new CaptureUnavailableException();
        return info.Monitor.ToRect();
    }

    public static Int32Rect MonitorAtCursor() => GetCursorPos(out var point)
        ? MonitorBounds(new Point(point.X, point.Y)) : MonitorBounds(new Point());

    public static int RefreshRate(Int32Rect bounds)
    {
        var point = new NativePoint(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
        var dc = GetMonitorInfoEx(MonitorFromPoint(point, 2), ref info) ? CreateDC("DISPLAY", info.Device, null, 0) : 0;
        var hz = dc != 0 ? GetDeviceCaps(dc, 116) : 0;
        if (dc != 0) DeleteDC(dc);
        return hz > 1 ? Math.Min(hz, 500) : 60;
    }

    internal static bool TryGetWindowBounds(nint handle, out Int32Rect bounds)
    {
        bounds = GetWindowRect(handle, out var rect) ? rect.ToRect() : Int32Rect.Empty;
        return bounds.Width > 0 && bounds.Height > 0;
    }

    public static IReadOnlyList<(nint Handle, string Title)> ListWindows()
    {
        var windows = new List<(nint, string)>();
        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle)) return true;
            if (DwmGetWindowAttribute(handle, 14, out var cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            var title = new StringBuilder(512);
            if (GetWindowText(handle, title, title.Capacity) != 0) windows.Add((handle, title.ToString()));
            return true;
        }, 0);
        return windows;
    }

    public static void RestoreIfMinimized(nint handle)
    {
        if (IsIconic(handle)) ShowWindowAsync(handle, 9);
    }

    public static void PlaceOverlay(Window overlay, Int32Rect bounds) => SetWindowPos(
        new WindowInteropHelper(overlay).Handle, -1, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0);

    private sealed class Surface : IDisposable
    {
        public readonly nint Dc, Pixels;
        public readonly int Width, Height;
        private readonly nint bitmap, previous;

        public Surface(nint compatible, int width, int height)
        {
            Width = width;
            Height = height;
            Dc = CreateCompatibleDC(compatible);
            var info = new BitmapInfo { Size = Marshal.SizeOf<BitmapInfo>(), Width = width, Height = -height, Planes = 1, Bits = 32 };
            bitmap = CreateDIBSection(Dc, ref info, 0, out Pixels, 0, 0);
            previous = bitmap != 0 ? SelectObject(Dc, bitmap) : 0;
            if (compatible == 0 || Dc == 0 || Pixels == 0 || previous == 0 || previous == -1)
            {
                Dispose();
                throw new IOException("CreateDIBSection failed.");
            }
            SetStretchBltMode(Dc, 4);
            SetBrushOrgEx(Dc, 0, 0, 0);
        }

        public void Dispose()
        {
            if (previous != 0 && previous != -1) SelectObject(Dc, previous);
            if (bitmap != 0) DeleteObject(bitmap);
            if (Dc != 0) DeleteDC(Dc);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private readonly record struct NativePoint(int X, int Y);
    [StructLayout(LayoutKind.Sequential)] private struct CursorInfo { public int Size, Flags; public nint Handle; public NativePoint Position; }
    [StructLayout(LayoutKind.Sequential)] private struct IconInfo { public int IsIcon, HotX, HotY; public nint Mask, Color; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeBitmap
    {
        public int Type, Width, Height, WidthBytes;
        public ushort Planes, BitsPerPixel;
        public nint Bits;
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly Int32Rect ToRect() => new(Left, Top, Right - Left, Bottom - Top);
    }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public int Flags; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct MonitorInfoEx
    {
        public int Size;
        public NativeRect Monitor, Work;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo
    {
        public int Size, Width, Height;
        public ushort Planes, Bits;
        public int Compression, ImageSize, XPelsPerMeter, YPelsPerMeter, ColorsUsed, ColorsImportant;
    }
    private delegate bool EnumWindowCallback(nint handle, nint state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowCallback callback, nint state);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint handle);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint handle);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(nint handle);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint handle, int command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint handle, StringBuilder text, int length);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint handle, out NativeRect rect);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(NativePoint point, uint flags);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo cursor);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(nint handle, out IconInfo icon);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(nint dc, int x, int y, nint icon, int width, int height, uint frame, nint brush, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfoEx(nint monitor, ref MonitorInfoEx info);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint hwnd, nint dc, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateDC(string driver, string device, string? port, nint settings);
    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(nint dc, int index);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint pixels, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern int SelectClipRgn(nint dc, nint region);
    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")] private static extern int GetObject(nint obj, int size, out NativeBitmap bitmap);
    [DllImport("gdi32.dll")] private static extern int SaveDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool RestoreDC(nint dc, int saved);
    [DllImport("gdi32.dll")] private static extern int IntersectClipRect(nint dc, int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern bool PtInRegion(nint region, int x, int y);
    [DllImport("gdi32.dll")] private static extern nint CreatePolygonRgn(NativePoint[] points, int count, int mode);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(nint dc, int mode);
    [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(nint dc, int x, int y, nint previous);
    [DllImport("gdi32.dll")] private static extern bool PatBlt(nint dc, int x, int y, int width, int height, uint operation);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(nint dest, int x, int y, int width, int height, nint source, int sx, int sy, int sw, int sh, uint operation);
}

internal sealed class CaptureUnavailableException : IOException;
