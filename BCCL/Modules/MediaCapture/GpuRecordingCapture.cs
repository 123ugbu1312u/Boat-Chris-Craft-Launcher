using System.Runtime.InteropServices;
using System.Windows;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;
using ApiInformation = Windows.Foundation.Metadata.ApiInformation;

namespace BCCL;

internal sealed class GpuRecordingCapture : IDisposable
{
    private readonly CaptureTarget target;
    private readonly Int32Rect region;
    private readonly int width, height;
    private readonly (int Start, int Length, byte Value)[]? mask;
    private readonly AutoResetEvent available = new(false);
    private ID3D11Device? device;
    private ID3D11DeviceContext? context;
    private IDirect3DDevice? winrtDevice;
    private Direct3D11CaptureFramePool? pool;
    private GraphicsCaptureSession? session;
    private GraphicsCaptureItem? item;
    private ID3D11Texture2D? staging;
    private GpuRecordingScaler? scaler;
    private SizeInt32 poolSize;
    private volatile bool closed;

    public GpuRecordingCapture(CaptureTarget target, int requestedWidth, int requestedHeight, bool pointer, bool exactSize)
    {
        this.target = target;
        try
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) || !GraphicsCaptureSession.IsSupported())
                throw new CaptureGpuUnavailableException();
            var bounds = target.Bounds;
            if (target.Window == 0)
            {
                var monitor = DesktopCapture.MonitorHandle(new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2));
                var desktop = DesktopCapture.MonitorBounds(monitor);
                region = new Int32Rect(bounds.X - desktop.X, bounds.Y - desktop.Y, bounds.Width, bounds.Height);
                item = CreateItem(monitor, false);
            }
            else item = CreateItem(target.Window, true);
            poolSize = item.Size;
            var sourceWidth = target.Window == 0 ? bounds.Width : poolSize.Width;
            var sourceHeight = target.Window == 0 ? bounds.Height : poolSize.Height;
            if (exactSize && (sourceWidth < requestedWidth || sourceHeight < requestedHeight ||
                              requestedWidth % 2 != 0 || requestedHeight % 2 != 0))
                throw new CaptureQualityUnavailableException(requestedWidth, requestedHeight);
            var fitted = DesktopCapture.Fit(sourceWidth, sourceHeight, requestedWidth, requestedHeight, allowUpscale: false);
            width = exactSize ? requestedWidth : Math.Max(2, fitted.Width & ~1);
            height = exactSize ? requestedHeight : Math.Max(2, fitted.Height & ~1);
            if (target.Polygon is { } polygon) mask = CreateMask(polygon, bounds, width, height);
            D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
                [FeatureLevel.Level_11_0], out device, out context).CheckError();
            using var dxgi = device.QueryInterface<IDXGIDevice>();
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out var rawDevice));
            try { winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(rawDevice); }
            finally { Marshal.Release(rawDevice); }
            staging = device.CreateTexture2D(new Texture2DDescription(Format.NV12, (uint)width, (uint)height,
                1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
            pool = Direct3D11CaptureFramePool.CreateFreeThreaded(winrtDevice,
                DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, poolSize);
            session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = pointer;
            if (ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "MinUpdateInterval"))
                session.MinUpdateInterval = TimeSpan.FromMilliseconds(1);
            item.Closed += TargetClosed;
            pool.FrameArrived += FrameArrived;
        }
        catch { Dispose(); throw; }
    }

    public int Width => width;
    public int Height => height;
    public bool Closed => closed;
    public void Start() => session!.StartCapture();

    public Direct3D11CaptureFrame? Read(int wait)
    {
        if (closed) return null;
        var frame = pool!.TryGetNextFrame();
        if (frame is null && available.WaitOne(wait) && !closed) frame = pool.TryGetNextFrame();
        if (frame is null) return null;
        var size = frame.ContentSize;
        if (size.Width == poolSize.Width && size.Height == poolSize.Height) return frame;
        frame.Dispose();
        if (size.Width > 0 && size.Height > 0)
        {
            pool.Recreate(winrtDevice!, DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, size);
            poolSize = size;
        }
        return null;
    }

    public void Copy(Direct3D11CaptureFrame frame, byte[] destination, bool exactSize)
    {
        var size = frame.ContentSize;
        var crop = target.Window == 0 ? region : new Int32Rect(0, 0, size.Width, size.Height);
        if (crop.X < 0 || crop.Y < 0 || crop.X + crop.Width > size.Width || crop.Y + crop.Height > size.Height)
            throw new CaptureUnavailableException();
        var fit = DesktopCapture.Fit(crop.Width, crop.Height, width, height, allowUpscale: false);
        if (exactSize && (crop.Width < width || crop.Height < height)) throw new CaptureQualityUnavailableException(width, height);

        using var texture = GetTexture(frame.Surface);
        if (scaler is null || scaler.SourceWidth != size.Width || scaler.SourceHeight != size.Height)
        {
            scaler?.Dispose();
            scaler = new GpuRecordingScaler(device!, context!, size.Width, size.Height, width, height);
        }
        context!.CopyResource(staging!, scaler.Scale(texture, crop, fit));
        context!.Map(staging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None, out var mapped).CheckError();
        try
        {
            var rows = height + height / 2;
            if (mapped.RowPitch == width) Marshal.Copy(mapped.DataPointer, destination, 0, width * rows);
            else
                for (var y = 0; y < rows; y++)
                    Marshal.Copy(mapped.DataPointer + y * (int)mapped.RowPitch, destination, y * width, width);
        }
        finally { context.Unmap(staging!, 0); }
        if (mask is not null)
            foreach (var run in mask) destination.AsSpan(run.Start, run.Length).Fill(run.Value);
    }

    private static (int Start, int Length, byte Value)[] CreateMask(Point[] polygon, Int32Rect bounds, int width, int height)
    {
        var fit = DesktopCapture.Fit(bounds.Width, bounds.Height, width, height, allowUpscale: false);
        var points = polygon.Select(p => new Point(fit.X + (p.X - bounds.X) * fit.Width / bounds.Width,
            fit.Y + (p.Y - bounds.Y) * fit.Height / bounds.Height)).ToArray();
        var runs = new List<(int, int, byte)>();
        var intersections = new List<double>();
        for (var y = 0; y < height; y++)
        {
            var center = y + 0.5;
            for (var i = 0; i < points.Length; i++)
            {
                var a = points[i];
                var b = points[(i + 1) % points.Length];
                if ((a.Y > center) == (b.Y > center)) continue;
                intersections.Add(a.X + (b.X - a.X) * (center - a.Y) / (b.Y - a.Y));
            }
            intersections.Sort();
            var left = 0;
            for (var i = 0; i + 1 < intersections.Count; i += 2)
            {
                var start = Math.Clamp((int)Math.Ceiling(intersections[i] - 0.5), 0, width);
                AddRun(y, left, start);
                left = Math.Clamp((int)Math.Ceiling(intersections[i + 1] - 0.5), 0, width);
            }
            AddRun(y, left, width);
            intersections.Clear();
        }
        return runs.ToArray();

        void AddRun(int y, int left, int right)
        {
            if (right <= left) return;
            runs.Add((y * width + left, right - left, 16));
            var first = (left + 1) & ~1;
            var last = right & ~1;
            if (y % 2 == 0 && last > first) runs.Add(((height + y / 2) * width + first, last - first, 128));
        }
    }

    private static GraphicsCaptureItem CreateItem(nint handle, bool window)
    {
        using var factory = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem");
        var interop = (ICaptureItemInterop)Marshal.GetObjectForIUnknown(factory.ThisPtr);
        var iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        var raw = window ? interop.CreateForWindow(handle, iid) : interop.CreateForMonitor(handle, iid);
        try { return GraphicsCaptureItem.FromAbi(raw); }
        finally { Marshal.Release(raw); }
    }

    private static ID3D11Texture2D GetTexture(IDirect3DSurface surface)
    {
        var pointer = ((IWinRTObject)surface).NativeObject.ThisPtr;
        var interop = (IDirect3DDxgiInterfaceAccess)Marshal.GetObjectForIUnknown(pointer);
        try { return new ID3D11Texture2D(interop.GetInterface(typeof(ID3D11Texture2D).GUID)); }
        finally { Marshal.ReleaseComObject(interop); }
    }

    private void FrameArrived(Direct3D11CaptureFramePool _, object args)
    {
        try { available.Set(); }
        catch (ObjectDisposedException) { }
    }

    private void TargetClosed(GraphicsCaptureItem _, object args)
    {
        closed = true;
        try { available.Set(); }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        if (pool is not null) pool.FrameArrived -= FrameArrived;
        if (item is not null) item.Closed -= TargetClosed;
        session?.Dispose();
        pool?.Dispose();
        scaler?.Dispose();
        staging?.Dispose();
        winrtDevice?.Dispose();
        context?.Dispose();
        device?.Dispose();
        available.Dispose();
    }

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICaptureItemInterop
    {
        nint CreateForWindow(nint window, in Guid iid);
        nint CreateForMonitor(nint monitor, in Guid iid);
    }

    [ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDirect3DDxgiInterfaceAccess
    {
        nint GetInterface(in Guid iid);
    }

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint device, out nint result);
}
