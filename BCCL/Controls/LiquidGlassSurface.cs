using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace BCCL;

/// <summary>
/// The launcher's one glass material, after Glisse: frosted backdrop, a rim that bends it, tint, then light.
/// It draws once per size or setting. Scrolling, pointer light and presses only change brush properties.
/// </summary>
public sealed class LiquidGlassSurface : FrameworkElement
{
    // Bevel rings from the edge inwards: share of the bevel, how far it bends, and opacity.
    private static readonly (double Width, double Bend, double Opacity)[] Bevel =
        [(0.38, 1.45, 0.96), (0.62, 0.36, 0.42)];
    // Below this strength the glass is nearly opaque, so bending would be invisible work.
    private const double BendThreshold = 0.25;

    private static DependencyProperty Register<T>(string name, T value) => DependencyProperty.Register(name, typeof(T),
        typeof(LiquidGlassSurface), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrengthProperty = Register(nameof(Strength), 0.6);
    public static readonly DependencyProperty RimVisibilityProperty = Register(nameof(RimVisibility), Visibility.Visible);
    public static readonly DependencyProperty RimTintProperty = Register(nameof(RimTint), Colors.Transparent);
    public static readonly DependencyProperty RadiusProperty = Register(nameof(Radius), 16d);
    public static readonly DependencyProperty FillProperty = Register<Brush?>(nameof(Fill), null);
    public static readonly DependencyProperty HasBackdropProperty = Register(nameof(HasBackdrop), true);
    public static readonly DependencyProperty InteractionHostProperty = DependencyProperty.Register(nameof(InteractionHost),
        typeof(FrameworkElement), typeof(LiquidGlassSurface), new PropertyMetadata(null, (owner, _) =>
        {
            var surface = (LiquidGlassSurface)owner;
            if (surface.IsLoaded) surface.AttachHost();
        }));

    public double Strength { get => (double)GetValue(StrengthProperty); set => SetValue(StrengthProperty, value); }
    public Visibility RimVisibility { get => (Visibility)GetValue(RimVisibilityProperty); set => SetValue(RimVisibilityProperty, value); }
    public Color RimTint { get => (Color)GetValue(RimTintProperty); set => SetValue(RimTintProperty, value); }
    /// <summary>Corner radius; anything larger than half the shorter side makes a capsule.</summary>
    public double Radius { get => (double)GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }
    /// <summary>The tint over the frost. Bind it to the host's animated background.</summary>
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    /// <summary>False for accent-filled buttons and fields already lying on glass: light, no frost or bend.</summary>
    public bool HasBackdrop { get => (bool)GetValue(HasBackdropProperty); set => SetValue(HasBackdropProperty, value); }
    public FrameworkElement? InteractionHost { get => (FrameworkElement?)GetValue(InteractionHostProperty); set => SetValue(InteractionHostProperty, value); }

    private static readonly Point RestingLight = new(0.2, 0);
    private readonly MatrixTransform frostPlace = new();
    private MatrixTransform[]? bendPlaces;
    private readonly RadialGradientBrush glow = new(Color.FromArgb(150, 255, 255, 255), Color.FromArgb(0, 255, 255, 255))
        { Opacity = 0, RadiusX = 0.6, RadiusY = 0.9 };
    private RadialGradientBrush? glint;
    private FrameworkElement? host;
    private Point placedAt = new(double.NaN, double.NaN);
    private bool placed;
    private long lastMove;

    public LiquidGlassSurface()
    {
        IsHitTestVisible = false;
        SetResourceReference(StrengthProperty, "GlassStrength");
        SetResourceReference(VisibilityProperty, "LiquidGlassVisibility");
        SetResourceReference(RimVisibilityProperty, "GlassButtonBorderVisibility");
        SetResourceReference(RimTintProperty, "GlassButtonBorderTint");
        Loaded += (_, _) =>
        {
            AttachHost();
            if (HasBackdrop) GlassBackdrop.Register(this);
            RefreshBackdrop();
        };
        Unloaded += (_, _) =>
        {
            DetachHost();
            GlassBackdrop.Unregister(this);
            glow.BeginAnimation(Brush.OpacityProperty, null);
        };
    }

    #region Backdrop

    internal void RefreshBackdrop()
    {
        placedAt = new Point(double.NaN, double.NaN);
        Place();
        InvalidateVisual();
    }

    /// <summary>Keeps the shared backdrop still while this glass moves over it.</summary>
    internal void Place()
    {
        if (!HasBackdrop || !IsVisible || ActualWidth < 4 || ActualHeight < 4) return;
        // Glass in a popup or a detached window has no shared backdrop behind it.
        var visible = GlassBackdrop.Root is { } root && root.IsAncestorOf(this);
        if (visible != placed)
        {
            placed = visible;
            InvalidateVisual();
        }
        if (!visible) return;
        var origin = TransformToAncestor(GlassBackdrop.Root!).Transform(default);
        if (Math.Abs(origin.X - placedAt.X) < 0.1 && Math.Abs(origin.Y - placedAt.Y) < 0.1) return;
        placedAt = origin;
        frostPlace.Matrix = new Matrix(1, 0, 0, 1, -origin.X, -origin.Y);
        if (bendPlaces is not null) PlaceBend(bendPlaces);
    }

    private double BevelWidth => Math.Min(12, Math.Min(ActualWidth, ActualHeight) * 0.2);

    private void PlaceBend(MatrixTransform[] places)
    {
        // The outer lip pulls in a much deeper sample than the shoulder of the lens.
        var width = BevelWidth;
        for (var i = 0; i < Bevel.Length; i++)
        {
            var offset = width * Bevel[i].Bend;
            var sx = 1 + 2 * offset / ActualWidth;
            var sy = 1 + 2 * offset / ActualHeight;
            places[i].Matrix = new Matrix(sx, 0, 0, sy, -offset - placedAt.X * sx, -offset - placedAt.Y * sy);
        }
    }

    private static ImageBrush BackdropBrush(BitmapSource image, MatrixTransform place, double opacity)
    {
        var brush = new ImageBrush(image)
        {
            Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(GlassBackdrop.Size), Transform = place, Opacity = opacity
        };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.LowQuality);
        return brush;
    }

    #endregion

    #region Interaction

    private void AttachHost()
    {
        DetachHost();
        // Keep the nearest owner: a shared ancestor would light every sibling at once.
        host = InteractionHost ?? Parent as FrameworkElement ?? TemplatedParent as FrameworkElement;
        if (host is null) return;
        host.MouseMove += Move;
        host.MouseLeave += Leave;
        host.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(Press), true);
        host.AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler(Release), true);
    }

    private void DetachHost()
    {
        if (host is null) return;
        host.MouseMove -= Move;
        host.MouseLeave -= Leave;
        host.RemoveHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(Press));
        host.RemoveHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler(Release));
        host = null;
    }

    private bool IsResponsive => IsVisible && IsEnabled && Strength > 0 && host is { IsHitTestVisible: true, IsEnabled: true };

    private void Move(object sender, MouseEventArgs e)
    {
        if (glint is null || Environment.TickCount64 - lastMove < 33 || !IsResponsive || !TryGetPointer(e, out var point)) return;
        lastMove = Environment.TickCount64;
        glint.Center = glint.GradientOrigin = point;
    }

    private void Leave(object sender, MouseEventArgs e)
    {
        if (glint is not null) glint.Center = glint.GradientOrigin = RestingLight;
        Dim();
    }

    private void Press(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || !IsResponsive || !TryGetPointer(e, out var point)) return;
        glow.Center = glow.GradientOrigin = point;
        // A large panel lights around the pointer instead of flashing as a whole.
        glow.RadiusX = Math.Min(0.6, 110 / ActualWidth);
        glow.RadiusY = Math.Min(0.9, 110 / ActualHeight);
        glow.BeginAnimation(Brush.OpacityProperty, new DoubleAnimation(Strength, TimeSpan.FromMilliseconds(90)));
    }

    private void Release(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) Dim();
    }

    private void Dim()
    {
        if (glow.Opacity <= 0) return;
        glow.BeginAnimation(Brush.OpacityProperty,
            new DoubleAnimation(glow.Opacity, 0, TimeSpan.FromMilliseconds(320)) { FillBehavior = FillBehavior.Stop });
    }

    private bool TryGetPointer(MouseEventArgs e, out Point position)
    {
        position = default;
        var point = e.GetPosition(this);
        if (ActualWidth <= 0 || ActualHeight <= 0 || !new Rect(RenderSize).Contains(point)) return false;
        position = new Point(point.X / ActualWidth, point.Y / ActualHeight);
        return true;
    }

    #endregion

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        placedAt = new Point(double.NaN, double.NaN); // The bend depends on the size.
        Place();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var strength = Math.Clamp(Strength, 0, 1);
        if (strength <= 0 || ActualWidth < 4 || ActualHeight < 4) return;
        var bounds = new Rect(RenderSize);
        var radius = Math.Min(Math.Max(0, Radius), Math.Min(bounds.Width, bounds.Height) / 2);
        var outline = Shape(bounds, radius);

        if (HasBackdrop && placed && GlassBackdrop.Frost is { } frost && GlassBackdrop.Scene is { } scene)
        {
            // More transparency means thinner frost, never none: text must read over any picture.
            dc.DrawGeometry(BackdropBrush(frost, frostPlace, 0.95 - 0.5 * strength), null, outline);
            if (strength >= BendThreshold && radius > 0) DrawBend(dc, scene, bounds, radius, strength);
        }
        if (Fill is { } fill) dc.DrawGeometry(fill, null, outline);
        dc.DrawGeometry(GlassLight.Sheen(ThemeManager.IsDarkMode), null, outline);
        dc.DrawGeometry(glow, null, outline);
        if (RimVisibility == Visibility.Visible && radius > 0) DrawRim(dc, bounds, radius, strength);
        else glint = null;
    }

    private void DrawBend(DrawingContext dc, BitmapSource scene, Rect bounds, double radius, double strength)
    {
        if (bendPlaces is null)
        {
            bendPlaces = [new(), new()];
            PlaceBend(bendPlaces);
        }
        // A centred stroke follows the rounded edge without building pairs of nested paths.
        var width = Math.Min(BevelWidth, radius);
        double inset = 0;
        for (var i = 0; i < Bevel.Length; i++)
        {
            var thickness = width * Bevel[i].Width;
            var depth = inset + thickness / 2;
            var pen = new Pen(BackdropBrush(scene, bendPlaces[i], Bevel[i].Opacity * strength), thickness);
            dc.DrawRoundedRectangle(null, pen, Inset(bounds, depth), radius - depth, radius - depth);
            inset += thickness;
        }
    }

    private void DrawRim(DrawingContext dc, Rect bounds, double radius, double strength)
    {
        var tint = RimTint;
        dc.DrawGeometry(null, GlassLight.Inner(tint, strength), Shape(Inset(bounds, 1.8), Math.Max(0, radius - 1.8)));
        var edge = Shape(Inset(bounds, 0.6), Math.Max(0, radius - 0.6));
        dc.DrawGeometry(null, GlassLight.Rim(tint, strength), edge);
        // A narrow, white specular reflection lets the chosen rim colour show through either side.
        glint ??= new RadialGradientBrush(Colors.White, Colors.Transparent)
            { Center = RestingLight, GradientOrigin = RestingLight, RadiusX = 0.26, RadiusY = 0.55 };
        glint.Opacity = 0.8 * strength;
        dc.DrawGeometry(null, new Pen(glint, 1), edge);
    }

    private static Rect Inset(Rect bounds, double depth)
    {
        depth = Math.Min(depth, Math.Min(bounds.Width, bounds.Height) / 2 - 0.5);
        return new Rect(bounds.X + depth, bounds.Y + depth, bounds.Width - depth * 2, bounds.Height - depth * 2);
    }

    private static RectangleGeometry Shape(Rect bounds, double radius)
    {
        var shape = new RectangleGeometry(bounds, radius, radius);
        shape.Freeze();
        return shape;
    }
}

/// <summary>Light on the glass, shared by every surface with the same settings.</summary>
internal static class GlassLight
{
    private static readonly Dictionary<(Color, double, bool), Pen> pens = [];
    private static readonly Brush lightSheen = CreateSheen(0x70, 0x3c), darkSheen = CreateSheen(0x50, 0x30);

    public static Brush Sheen(bool dark) => dark ? darkSheen : lightSheen;

    private static Brush CreateSheen(byte top, byte bottom)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(top, 255, 255, 255), 0),
                new GradientStop(Color.FromArgb((byte)(top / 3), 255, 255, 255), 0.065),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.38),
                new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.70),
                new GradientStop(Color.FromArgb(20, 0, 0, 0), 0.89),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.95),
                new GradientStop(Color.FromArgb(bottom, 255, 255, 255), 1)
            ]
        };
        brush.Freeze();
        return brush;
    }

    /// <summary>White light, coloured by the border colour chosen in personalization.</summary>
    private static Color Colour(Color tint, double opacity)
    {
        var alpha = (byte)Math.Clamp(255 * opacity, 0, 255);
        return tint.A == 0
            ? Color.FromArgb(alpha, 255, 255, 255)
            : Color.FromArgb(alpha, (byte)(tint.R * 0.8 + 51), (byte)(tint.G * 0.8 + 51), (byte)(tint.B * 0.8 + 51));
    }

    public static Pen Rim(Color tint, double strength) => Get(tint, strength, false);
    public static Pen Inner(Color tint, double strength) => Get(tint, strength, true);

    private static Pen Get(Color tint, double strength, bool inner)
    {
        var key = (tint, Math.Round(strength, 2), inner);
        if (pens.TryGetValue(key, out var pen)) return pen;
        if (pens.Count > 32) pens.Clear(); // Dragging the slider passes through many strengths.
        var share = 0.45 + 0.55 * strength;
        // Reflections peak on opposite corners. The recessed edge is dark under each highlight.
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(1, 1),
            GradientStops = inner ?
            [
                new GradientStop(Color.FromArgb((byte)(48 * share), 0, 0, 0), 0),
                new GradientStop(Colour(tint, 0.04 * share), 0.32),
                new GradientStop(Colour(tint, 0.26 * share), 0.55),
                new GradientStop(Color.FromArgb((byte)(45 * share), 0, 0, 0), 1)
            ] :
            [
                new GradientStop(Colour(tint, share), 0),
                new GradientStop(Colour(tint, 0.68 * share), 0.19),
                new GradientStop(Colour(tint, 0.08 * share), 0.43),
                new GradientStop(Colour(tint, 0.22 * share), 0.73),
                new GradientStop(Colour(tint, 0.94 * share), 1)
            ]
        };
        pen = new Pen(brush, inner ? 2.4 : 1.2);
        pen.Freeze();
        return pens[key] = pen;
    }
}
