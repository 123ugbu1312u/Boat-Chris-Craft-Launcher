using System.IO;
using System.Security.Cryptography;
using System.Text;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace BCCL;

/// <summary>
/// Plays large video wallpapers from a 720p, 30 fps copy kept in the cache. Behind a launcher window it looks
/// the same at a fraction of the decoding cost. The user's own file is never changed.
/// </summary>
internal static class VideoWallpaper
{
    private const uint MaxHeight = 720;
    private const uint MaxFrameRate = 30;
    private static readonly HashSet<string> creating = [];

    internal static string Folder => Path.Combine(BCCL.Core.App.Paths.RestrictedLocalData ?? BCCL.Core.App.Paths.SharedLocalData, "Cache", "Wallpaper");

    /// <summary>The file to play now. A missing copy is made in the background and swapped in when ready.</summary>
    public static string Resolve(string source)
    {
        try
        {
            var file = new FileInfo(source);
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}")))[..24];
            var copy = Path.Combine(Folder, key + ".mp4");
            if (File.Exists(copy)) return copy;
            if (!File.Exists(copy + ".skip"))
                lock (creating)
                    if (creating.Add(copy)) _ = Task.Run(() => CreateAsync(file.FullName, source, copy));
        }
        catch (Exception ex) { ModBase.Log(ex, "[UI] 无法检查视频背景", ModBase.LogLevel.Debug); }
        return source;
    }

    private static async Task CreateAsync(string fullPath, string source, string copy)
    {
        var temporary = copy + ".part.mp4";
        try
        {
            Directory.CreateDirectory(Folder);
            var input = await StorageFile.GetFileFromPathAsync(fullPath);
            var video = (await MediaEncodingProfile.CreateFromFileAsync(input)).Video;
            var rate = video.FrameRate.Denominator == 0 ? 0d : (double)video.FrameRate.Numerator / video.FrameRate.Denominator;
            if (video.Height <= MaxHeight && rate <= MaxFrameRate + 1)
            {
                await File.WriteAllTextAsync(copy + ".skip", "");
                return;
            }

            var height = Math.Min(video.Height, MaxHeight);
            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD720p);
            profile.Audio = null; // Wallpapers play muted.
            profile.Video.Height = height & ~1u;
            profile.Video.Width = (uint)Math.Round((double)video.Width * height / video.Height) & ~1u;
            profile.Video.FrameRate.Numerator = rate > 0 ? (uint)Math.Round(Math.Min(rate, MaxFrameRate)) : MaxFrameRate;
            profile.Video.FrameRate.Denominator = 1;
            profile.Video.Bitrate = 5_000_000;

            var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetFullPath(Folder));
            var output = await folder.CreateFileAsync(Path.GetFileName(temporary), CreationCollisionOption.ReplaceExisting);
            var prepared = await new MediaTranscoder().PrepareFileTranscodeAsync(input, output, profile);
            if (!prepared.CanTranscode)
            {
                await File.WriteAllTextAsync(copy + ".skip", prepared.FailureReason.ToString());
                return;
            }
            await prepared.TranscodeAsync();
            File.Move(temporary, copy, true);
            ModBase.Log("[UI] 已生成低占用视频背景：" + copy);
            ModBase.RunInUi(() =>
            {
                var player = ModMain.frmMain.VideoBack;
                if (player.Source is null || !player.Source.LocalPath.Equals(fullPath, StringComparison.OrdinalIgnoreCase)) return;
                player.Source = new Uri(copy, UriKind.Absolute);
                ModVideoBack.VideoPlay();
            });
        }
        catch (Exception ex) { ModBase.Log(ex, "[UI] 生成低占用视频背景失败：" + source, ModBase.LogLevel.Debug); }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            lock (creating) creating.Remove(copy);
        }
    }
}
