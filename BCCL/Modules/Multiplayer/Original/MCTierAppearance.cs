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

    private static object? ReadWallpaper()
    {
        var form = ModMain.frmMain;
        if (form is null || !LiquidGlassTheme.IsEnabled || LiquidGlassTheme.EffectiveTransparency == 0)
            return null;
        var layer = form.ImgBack;
        if (layer.Visibility != Visibility.Visible || layer.ActualWidth <= 0 || layer.ActualHeight <= 0)
            return null;
        var image = layer.Background as ImageBrush;
        var player = form.VideoBack;
        var video = player.Source is not null;
        var path = video ? player.Source!.LocalPath : image is null ? null : Wallpaper.CurrentImage;
        if (path is null) return null;

        // The embedded HWND stays at the collapsed rail's origin even when the rail expands.
        var offset = layer.TranslatePoint(new Point(), form.MultiplayerSurface);
        return new
        {
            path, video,
            opacity = layer.Opacity * LiquidGlassTheme.EffectiveTransparency / 100d,
            blur = (layer.Effect as System.Windows.Media.Effects.BlurEffect)?.Radius / 3 ?? 0,
            fit = image?.TileMode == TileMode.Tile ? "tile" : image?.Stretch == Stretch.Fill ? "fill" : "cover",
            left = offset.X, top = offset.Y, width = layer.ActualWidth, height = layer.ActualHeight,
            position = video ? ModVideoBack.Position.TotalSeconds : 0,
            timestamp = video ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : 0,
            playing = video && ModVideoBack.IsPlaying
        };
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
                glass = LiquidGlassTheme.WebAppearance(),
                wallpaper = ReadWallpaper()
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
