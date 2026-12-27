using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using BCCL.Core.App;
using BCCL.Core.App.Localization;

namespace BCCL.Multiplayer.Original;

/// <summary>Publishes the launcher's palette and UI language to its embedded workspace.</summary>
internal static class MCTierAppearance
{
    private static string? published;
    public static string FilePath => Path.Combine(Paths.RestrictedLocalData ?? Paths.SharedLocalData, "Multiplayer", "appearance.json");
    public static Color BackgroundColor => ThemeManager.AppResources["WorkbenchSceneFill"] is SolidColorBrush fill
        ? fill.Color : ThemeManager.IsDarkMode ? Color.FromRgb(24, 32, 43) : Colors.White;

    private static (Color Top, Color Bottom) GetWorkspaceColors(Color background) =>
        ModMain.frmMain?.PanForm.Background is LinearGradientBrush scene && scene.GradientStops.Count > 0
            ? (scene.GradientStops[0].Color, scene.GradientStops[^1].Color)
            : (background, background);

    internal static Brush CreateWorkspaceBackground(Size size)
    {
        var (top, bottom) = GetWorkspaceColors(BackgroundColor);
        if (top == bottom || size.Width <= 0 || size.Height <= 0)
            return new SolidColorBrush(top);

        // Match the embedded WebView's CSS linear-gradient(150deg, top, bottom).
        var direction = new Vector(0.5, Math.Sqrt(3) / 2);
        var halfLine = direction * ((size.Width * direction.X + size.Height * direction.Y) / 2);
        var center = new Point(size.Width / 2, size.Height / 2);
        var brush = new LinearGradientBrush(top, bottom, center - halfLine, center + halfLine)
        {
            MappingMode = BrushMappingMode.Absolute
        };
        brush.Freeze();
        return brush;
    }

    public static void Publish()
    {
        try
        {
            var background = BackgroundColor;
            var (top, bottom) = GetWorkspaceColors(background);
            string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
            var json = JsonSerializer.Serialize(new
            {
                theme = ThemeManager.IsDarkMode ? "dark" : "light",
                language = LocalizationService.CurrentLanguage.CultureName,
                background = Hex(background), top = Hex(top), bottom = Hex(bottom),
                accent = ThemeManager.AppResources["ColorBrush3"] is SolidColorBrush brush ? Hex(brush.Color) : null,
                glass = LiquidGlassTheme.WebAppearance()
            });
            if (json == published && File.Exists(FilePath)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var pending = FilePath + ".tmp";
            File.WriteAllText(pending, json);
            File.Move(pending, FilePath, overwrite: true);
            published = json;
        }
        catch (Exception error)
        {
            // A palette update must never interrupt an active room or show a popup.
            System.Diagnostics.Debug.WriteLine($"MCTier palette update: {error.Message}");
        }
    }
}
