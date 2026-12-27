using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BCCL.Core.App;

namespace BCCL;

/// <summary>Loads an image wallpaper once, no larger than the screen can show.</summary>
internal static class Wallpaper
{
    internal static string? CurrentImage { get; private set; }

    /// <summary>Throws for files that are not images, which the caller then plays as video.</summary>
    public static ImageBrush Load(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        var width = frame.PixelWidth;

        // Centred and corner modes show the picture at its own size; only filling modes may shrink it.
        var mode = (int)Config.Preference.Background.WallpaperSuitMode;
        var decodeWidth = 0;
        if (mode is 0 or 2 or 3)
        {
            var screen = ModBase.dpi / 96d;
            var scale = Math.Max(SystemParameters.PrimaryScreenWidth * screen / width,
                SystemParameters.PrimaryScreenHeight * screen / frame.PixelHeight);
            if (scale < 1) decodeWidth = (int)Math.Ceiling(width * scale);
        }

        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad; // Releases the file.
        image.DecodePixelWidth = decodeWidth;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        CurrentImage = path;
        return new ImageBrush(image);
    }
}


