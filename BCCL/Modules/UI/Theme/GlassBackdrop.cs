using System.Buffers;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace BCCL;

/// <summary>
/// What every piece of glass bends and frosts: one small snapshot of the window's backdrop,
/// redrawn only when the backdrop itself changes. Surfaces share it and just move their brushes.
/// </summary>
internal static class GlassBackdrop
{
    private const int SceneDivisor = 2;
    private const int FrostDivisor = 4; // On top of SceneDivisor.
    private static readonly HashSet<LiquidGlassSurface> surfaces = [];
    private static FormMain? form;
    private static DispatcherTimer? rebuildTimer, settleTimer;

    public static BitmapSource? Scene { get; private set; }
    public static BitmapSource? Frost { get; private set; }
    public static Size Size { get; private set; }
    internal static event Action? Rebuilt;
    public static Visual? Root => form?.PanForm;

    public static void Attach(FormMain owner)
    {
        if (form is not null) return;
        form = owner;
        rebuildTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
        rebuildTimer.Tick += (_, _) => { rebuildTimer.Stop(); Rebuild(); };
        // Page transitions move glass with render transforms, which raise no layout event.
        settleTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(450) };
        settleTimer.Tick += (_, _) => { settleTimer.Stop(); PlaceAll(); };

        owner.PanForm.SizeChanged += (_, _) => Invalidate();
        owner.PanForm.LayoutUpdated += (_, _) =>
        {
            if (surfaces.Count == 0 || Scene is null) return;
            PlaceAll();
            settleTimer.Stop();
            settleTimer.Start();
        };
        ThemeManager.AppearanceChanged += Invalidate;
        LiquidGlassTheme.EnabledChanged += Invalidate;
        foreach (var property in new[]
                 {
                     Panel.BackgroundProperty, UIElement.OpacityProperty, UIElement.EffectProperty,
                     UIElement.VisibilityProperty, FrameworkElement.WidthProperty, FrameworkElement.HeightProperty
                 })
            DependencyPropertyDescriptor.FromProperty(property, typeof(Canvas))
                .AddValueChanged(owner.ImgBack, (_, _) => Invalidate());
        DependencyPropertyDescriptor.FromProperty(MediaElement.SourceProperty, typeof(MediaElement))
            .AddValueChanged(owner.VideoBack, (_, _) =>
            {
                LiquidGlassTheme.Apply();
                Invalidate();
            });
        Invalidate();
    }

    public static void Register(LiquidGlassSurface surface) => surfaces.Add(surface);
    public static void Unregister(LiquidGlassSurface surface) => surfaces.Remove(surface);

    public static void Invalidate()
    {
        if (rebuildTimer is null) return;
        rebuildTimer.Stop();
        rebuildTimer.Start();
    }

    private static void PlaceAll()
    {
        foreach (var surface in surfaces) surface.Place();
    }

    private static void Rebuild()
    {
        Scene = Frost = null;
        var root = form!.PanForm;
        // A moving picture would need sampling every frame; glass over video keeps its tint and light only.
        if (LiquidGlassTheme.IsEnabled && form.VideoBack.Source is null && root.ActualWidth >= 16 && root.ActualHeight >= 16)
        {
            try { Render(root); }
            catch (Exception ex) { ModBase.Log(ex, "[UI] 生成玻璃背景失败", ModBase.LogLevel.Debug); }
        }
        foreach (var surface in surfaces) surface.RefreshBackdrop();
        Rebuilt?.Invoke();
    }

    private static void Render(Grid root)
    {
        Size = new Size(root.ActualWidth, root.ActualHeight);
        var width = (int)Math.Ceiling(Size.Width / SceneDivisor);
        var height = (int)Math.Ceiling(Size.Height / SceneDivisor);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(width / Size.Width, height / Size.Height));
            dc.DrawRectangle(root.Background, null, new Rect(Size));
            Draw(form!.GlowBack);
            Draw(form.ImgBack);

            void Draw(FrameworkElement layer)
            {
                if (layer.Visibility != Visibility.Visible || layer.ActualWidth < 1 || layer.ActualHeight < 1) return;
                var bounds = layer.TransformToAncestor(root).TransformBounds(new Rect(layer.RenderSize));
                dc.DrawRectangle(new VisualBrush(layer)
                {
                    Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(layer.RenderSize)
                }, null, bounds);
            }
        }
        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        var pixels = ArrayPool<byte>.Shared.Rent(width * height * 4);
        try
        {
            target.CopyPixels(pixels, width * 4, 0);
            Frost = CreateFrost(pixels, width, height);
            Scene = Create(pixels, width, height);
        }
        finally { ArrayPool<byte>.Shared.Return(pixels); }
    }

    private static BitmapSource Create(byte[] pixels, int width, int height)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static BitmapSource CreateFrost(byte[] source, int sourceWidth, int sourceHeight)
    {
        var width = Math.Max(2, sourceWidth / FrostDivisor);
        var height = Math.Max(2, sourceHeight / FrostDivisor);
        var small = ArrayPool<float>.Shared.Rent(width * height * 3);
        var buffer = ArrayPool<float>.Shared.Rent(width * height * 3);
        try { return CreateFrost(source, sourceWidth, sourceHeight, width, height, small, buffer); }
        finally
        {
            ArrayPool<float>.Shared.Return(buffer);
            ArrayPool<float>.Shared.Return(small);
        }
    }

    private static BitmapSource CreateFrost(byte[] source, int sourceWidth, int sourceHeight,
        int width, int height, float[] small, float[] buffer)
    {
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            int x0 = x * sourceWidth / width, x1 = Math.Max(x0 + 1, (x + 1) * sourceWidth / width);
            int y0 = y * sourceHeight / height, y1 = Math.Max(y0 + 1, (y + 1) * sourceHeight / height);
            float b = 0, g = 0, r = 0;
            for (var sy = y0; sy < y1; sy++)
            for (var sx = x0; sx < x1; sx++)
            {
                var i = (sy * sourceWidth + sx) * 4;
                b += source[i]; g += source[i + 1]; r += source[i + 2];
            }
            var count = (x1 - x0) * (y1 - y0);
            var o = (y * width + x) * 3;
            small[o] = b / count; small[o + 1] = g / count; small[o + 2] = r / count;
        }
        for (var pass = 0; pass < 3; pass++) // Three box passes approximate a Gaussian.
        {
            Blur(small, buffer, width, height, true);
            Blur(buffer, small, width, height, false);
        }
        var result = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            float b = small[i * 3], g = small[i * 3 + 1], r = small[i * 3 + 2];
            var luma = 0.114f * b + 0.587f * g + 0.299f * r;
            // Averaging dulls colour; glass keeps what's behind it vivid.
            result[i * 4] = Vivid(b); result[i * 4 + 1] = Vivid(g); result[i * 4 + 2] = Vivid(r); result[i * 4 + 3] = 255;
            byte Vivid(float channel) => (byte)Math.Clamp(luma + (channel - luma) * 1.25f, 0, 255);
        }
        return Create(result, width, height);
    }

    private static void Blur(float[] from, float[] to, int width, int height, bool horizontal)
    {
        const int radius = 2;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            float b = 0, g = 0, r = 0;
            for (var d = -radius; d <= radius; d++)
            {
                var sx = horizontal ? Math.Clamp(x + d, 0, width - 1) : x;
                var sy = horizontal ? y : Math.Clamp(y + d, 0, height - 1);
                var i = (sy * width + sx) * 3;
                b += from[i]; g += from[i + 1]; r += from[i + 2];
            }
            var o = (y * width + x) * 3;
            to[o] = b / (radius * 2 + 1); to[o + 1] = g / (radius * 2 + 1); to[o + 2] = r / (radius * 2 + 1);
        }
    }
}
