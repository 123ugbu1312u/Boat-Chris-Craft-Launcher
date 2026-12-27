using System.Windows;
using System.Windows.Media;
using BCCL.Core.App;
using BCCL.Core.App.Localization;

namespace BCCL;

/// <summary>Shared glass materials; no desktop capture or continuous rendering loop.</summary>
public static class LiquidGlassTheme
{
    private static readonly (string Name, Color Tint)[] ButtonBorderPalette =
    [
        ("Silver", Colors.Transparent),
        ("White", Colors.White),
        ("Slate", Color.FromRgb(121, 145, 170)),
        ("Charcoal", Color.FromRgb(65, 73, 87)),
        ("Rose", Color.FromRgb(247, 112, 169)),
        ("Coral", Color.FromRgb(245, 92, 81)),
        ("Tangerine", Color.FromRgb(255, 134, 47)),
        ("Amber", Color.FromRgb(242, 176, 44)),
        ("Lemon", Color.FromRgb(239, 226, 76)),
        ("Forest", Color.FromRgb(79, 140, 60)),
        ("Emerald", Color.FromRgb(57, 204, 104)),
        ("Mint", Color.FromRgb(75, 230, 192)),
        ("SkyBlue", Color.FromRgb(75, 197, 247)),
        ("Cobalt", Color.FromRgb(79, 127, 247)),
        ("Violet", Color.FromRgb(169, 82, 244)),
        ("Lavender", Color.FromRgb(189, 161, 240)),
    ];

    internal static string[] ButtonBorderColorNames => ButtonBorderPalette
        .Select(entry => Lang.Text("Setup.Ui.Theme.Color." + entry.Name)).ToArray();

    internal static int ButtonBorderColorIndex
    {
        get
        {
            var index = Config.Preference.GlassButtonBorderColor;
            return index >= 0 && index < ButtonBorderPalette.Length ? index : 0;
        }
    }

    /// <summary>The same material settings for the launcher's embedded web pages.</summary>
    internal static object WebAppearance()
    {
        var tint = ButtonBorderPalette[ButtonBorderColorIndex].Tint;
        return new
        {
            strength = IsEnabled ? EffectiveTransparency / 100d : 0d,
            rim = tint.A == 0 ? "#FFFFFF" : $"#{tint.R:X2}{tint.G:X2}{tint.B:X2}",
            border = Config.Preference.GlassButtonBorder,
            capsule = Config.Preference.CapsuleButtons
        };
    }

    internal static void ApplyBorders()
    {
        var resources = ThemeManager.AppResources;
        var visibility = Config.Preference.GlassButtonBorder ? Visibility.Visible : Visibility.Collapsed;
        if (!Equals(resources["GlassButtonBorderVisibility"], visibility))
            resources["GlassButtonBorderVisibility"] = visibility;
        var tint = ButtonBorderPalette[ButtonBorderColorIndex].Tint;
        var color = tint.A == 0 ? Colors.White : tint;
        var strength = EffectiveTransparency / 100d;
        var cardEdgeAlpha = visibility == Visibility.Visible && IsEnabled
            ? (byte)(40 + strength * (ThemeManager.IsDarkMode ? 50 : 170))
            : (byte)0;
        var cardEdge = Color.FromArgb(cardEdgeAlpha, color.R, color.G, color.B);
        if (resources["GlassEdgeBrush"] is not SolidColorBrush edgeBrush || edgeBrush.Color != cardEdge)
        {
            var brush = new SolidColorBrush(cardEdge);
            brush.Freeze();
            resources["GlassEdgeBrush"] = brush;
        }

        Changed?.Invoke();
        if (resources["GlassButtonBorderTint"] is Color current && current == tint) return;
        resources["GlassButtonBorderTint"] = tint;
        var splitter = new SolidColorBrush(color);
        splitter.Freeze();
        resources["CaptureSplitterBrush"] = splitter;

        var outline = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(0xf2, color.R, color.G, color.B), 0),
                new GradientStop(Color.FromArgb(0x35, color.R, color.G, color.B), 0.48),
                new GradientStop(Color.FromArgb(0xa6, color.R, color.G, color.B), 1),
            ],
        };
        outline.Freeze();
        resources["GlassNavigationButtonBorderBrush"] = outline;
    }

    public static bool IsEnabled => Config.Preference.LiquidGlass && !SystemParameters.HighContrast;

    public static event Action? Changed;
    /// <summary>Glass was switched on or off, so the shared backdrop must be drawn or released.</summary>
    internal static event Action? EnabledChanged;
    private static bool? lastEnabled;
    public static int EffectiveTransparency { get; private set; } = 60;
    public static string Status => !IsEnabled ? Lang.Text("Setup.Ui.Glass.Disabled") : Config.Preference.GlassAutomatic
        ? Lang.Text("Setup.Ui.Glass.Status.Automatic", EffectiveTransparency, GlassLoadMonitor.Detail)
        : Lang.Text("Setup.Ui.Glass.Status.Manual", EffectiveTransparency);
    public static void SettingsChanged()
    {
        ModBase.RunInUi(() => {
            EffectiveTransparency = Config.Preference.GlassAutomatic ? Math.Min(EffectiveTransparency, 60) : Math.Clamp(Config.Preference.GlassTransparency, 0, 100);
            GlassLoadMonitor.Configure();
            Apply();
        });
    }
    public static void SetAutomaticLevel(int value)
    {
        var next = Math.Clamp(value, 0, 100);
        if (next == EffectiveTransparency) { Changed?.Invoke(); return; }
        EffectiveTransparency = next;
        Apply();
    }
    public static void Apply()
    {
        var resources = ThemeManager.AppResources;
        var enabled = IsEnabled;
        if (!Config.Preference.GlassAutomatic) EffectiveTransparency = Math.Clamp(Config.Preference.GlassTransparency, 0, 100);
        var strength = enabled ? EffectiveTransparency / 100d : 0d;
        var glassButtons = enabled && Config.Preference.GlassButtons;
        resources["GlassButtonsEnabled"] = glassButtons;
        var capsuleButtons = Config.Preference.CapsuleButtons;
        resources["CapsuleButtonsEnabled"] = capsuleButtons;
        resources["LaunchCustomInfoCornerRadius"] = new CornerRadius(capsuleButtons ? 14d : 0d);
        resources["InputCornerRadius"] = new CornerRadius(capsuleButtons ? 14d : 6d);
        resources["GlassButtonVisibility"] = glassButtons ? Visibility.Visible : Visibility.Collapsed;
        ApplyBorders();
        resources["GlassStrength"] = strength;
        // Over video, WPF redraws every vector above it on each frame. Cached textures are only composited.
        if (ModMain.frmMain is { } window && window.VideoBack.Source is not null)
        {
            var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
            var cache = new BitmapCache(scale) { SnapsToDevicePixels = true };
            cache.Freeze();
            resources["GlassRasterCache"] = cache;
        }
        else resources.Remove("GlassRasterCache");
        resources["GlassSearchButtonCornerRadius"] = new CornerRadius(enabled ? 12d : 3d);
        GlassLoadMonitor.ConfigureIfNeeded();
        var dark = ThemeManager.IsDarkMode;
        var baseColor = WorkbenchTheme.Apply(dark, SystemParameters.HighContrast);
        // The scene already uses soft gradients. Re-sampling the complete visual tree
        // in every card duplicates work and causes recursive backdrop rendering.
        const double blur = 0d;

        SolidColorBrush Tint(byte alpha)
        {
            var brush = new SolidColorBrush(Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B));
            brush.Freeze();
            return brush;
        }
        resources["LiquidGlassVisibility"] = enabled ? Visibility.Visible : Visibility.Collapsed;
        resources["GlassBlurRadius"] = blur;
        resources["GlassCardBlurRadius"] = enabled ? blur : resources["BlurRadius"];
        resources["GlassNavigationBackground"] = Brushes.Transparent;
        var workspace = Tint((byte)Math.Round(255 * (1 - strength)));
        resources["GlassHeaderBackground"] = workspace;
        resources["GlassShellFill"] = workspace;
        resources["GlassLeftFill"] = enabled ? workspace : resources["ColorBrushTransparentBackground"];
        resources["GlassCardFill"] = workspace;
        if (enabled)
        {
            resources["WorkbenchRailFill"] = workspace;
            resources["WorkbenchContextFill"] = workspace;
        }

        if (ModMain.frmMain?.PanForm is { } surface)
        {
            var local = surface.Resources;
            // Over video, every effect above it is recomputed on each frame, which costs far more than the video.
            if (strength > 0)
            {
                var shadow = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = dark ? Colors.Black : Colors.White,
                    ShadowDepth = 0, BlurRadius = 3, Opacity = Math.Min(1, strength * 2)
                };
                shadow.Freeze();
                local["GlassNavigationShadow"] = shadow;
                if (ModMain.frmMain.VideoBack.Source is null) local["GlassTextShadow"] = shadow;
                else local.Remove("GlassTextShadow");
            }
            else
            {
                local.Remove("GlassNavigationShadow");
                local.Remove("GlassTextShadow");
            }
            foreach (var key in new[] { "ColorBrushGray2", "ColorBrushGray3", "ColorBrushGray4" })
            {
                if (strength >= 0.5) local[key] = resources["ColorBrushGray1"];
                else local.Remove(key);
            }
        }
        resources["LaunchAccentText"] = enabled ? resources["ColorBrush1"] : resources["ColorBrush2"];
        resources["LaunchSecondaryText"] = enabled ? (dark ? Brushes.White : Brushes.Black) : resources["ColorBrushGray3"];
        resources["GlassButtonFill"] = Tint((byte)(100 - strength * 55));
        SolidColorBrush ButtonHover(string colorKey)
        {
            var color = ((SolidColorBrush)resources[colorKey]).Color;
            var brush = new SolidColorBrush(Color.FromArgb((byte)(145 - strength * 35), color.R, color.G, color.B));
            brush.Freeze();
            return brush;
        }
        resources["GlassButtonHoverFill"] = ButtonHover("ColorBrush7");
        resources["GlassButtonRedHoverFill"] = ButtonHover("ColorBrushRedBack");
        resources["GlassNavigationForeground"] = enabled ? resources["ColorBrush1"] : Brushes.White;

        if (lastEnabled != enabled)
        {
            lastEnabled = enabled;
            EnabledChanged?.Invoke();
        }

        var form = ModMain.frmMain;
        Changed?.Invoke();
        if (form?.PanTitleSelect is null) return;
        foreach (var button in form.PanTitleSelect.Children.OfType<MyRadioButton>())
            button.RefreshMyRadioButtonColor();
        foreach (var button in new[] { form.BtnTitleMin, form.BtnTitleClose, form.BtnTitleHelp })
        {
            if (button is null) continue;
            button.Theme = MyIconButton.Themes.Black; // Uses dark glyphs on a light header and light glyphs in dark mode.
            button.RefreshAnim();
        }
    }
}
