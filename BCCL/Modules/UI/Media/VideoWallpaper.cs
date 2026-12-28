using System.IO;
using System.Security.Cryptography;
using System.Text;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace BCCL;

/// <summary>
/// Cache a muted, bounded video for playback without touching the original.
/// </summary>
internal static class VideoWallpaper
{
    private const uint MaxHeight = 720;
    private const uint MaxWidth = 1280;
    private const uint MaxFrameRate = 40;
    private static readonly SemaphoreSlim encoder = new(1);
    private static CancellationTokenSource? pending;

    internal static void ClearRequest()
    {
        pending?.Cancel();
        pending?.Dispose();
        pending = null;
    }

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
            ClearRequest();
            if (File.Exists(copy)) return copy;
            if (!File.Exists(copy + ".skip"))
            {
                pending = new CancellationTokenSource();
                var token = pending.Token;
                _ = Task.Run(() => CreateAsync(file.FullName, source, copy, token), token);
            }
        }
        catch (Exception ex) { ModBase.Log(ex, "[UI] 无法检查视频背景", ModBase.LogLevel.Debug); }
        return source;
    }

    private static async Task CreateAsync(string fullPath, string source, string copy, CancellationToken token)
    {
        var temporary = copy + $".{Environment.ProcessId}.part.mp4";
        await encoder.WaitAsync();
        try
        {
            if (token.IsCancellationRequested || File.Exists(copy)) return;
            Directory.CreateDirectory(Folder);
            var input = await StorageFile.GetFileFromPathAsync(fullPath);
            var video = (await MediaEncodingProfile.CreateFromFileAsync(input)).Video;
            var rate = video.FrameRate.Denominator == 0 ? 0d : (double)video.FrameRate.Numerator / video.FrameRate.Denominator;
            var longSide = Math.Max(video.Width, video.Height);
            var shortSide = Math.Min(video.Width, video.Height);
            if (shortSide == 0) return;
            var scale = Math.Min(1d, Math.Min((double)MaxWidth / longSide, (double)MaxHeight / shortSide));
            if (scale == 1 && rate <= MaxFrameRate)
            {
                await File.WriteAllTextAsync(copy + ".skip", "");
                return;
            }

            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD720p);
            profile.Audio = null; // Wallpapers play muted.
            profile.Video.Height = Math.Max(2u, (uint)Math.Round(video.Height * scale / 2) * 2);
            profile.Video.Width = Math.Max(2u, (uint)Math.Round(video.Width * scale / 2) * 2);
            // Keep fractional rates and use a whole frame divisor for regular motion.
            if (rate > 0 && rate <= MaxFrameRate)
            {
                profile.Video.FrameRate.Numerator = video.FrameRate.Numerator;
                profile.Video.FrameRate.Denominator = video.FrameRate.Denominator;
            }
            else
            {
                // Windows may report 120 fps as 10,000,000 / 83,333.
                var divisor = Math.Max(1, Math.Ceiling(Math.Round(rate, 2) / MaxFrameRate));
                profile.Video.FrameRate.Numerator = rate > 0 && rate / divisor >= 29
                    ? (uint)Math.Round(rate / divisor) : MaxFrameRate;
                profile.Video.FrameRate.Denominator = 1;
            }
            profile.Video.Bitrate = 5_000_000;

            var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetFullPath(Folder));
            var output = await folder.CreateFileAsync(Path.GetFileName(temporary), CreationCollisionOption.ReplaceExisting);
            var prepared = await new MediaTranscoder().PrepareFileTranscodeAsync(input, output, profile);
            if (!prepared.CanTranscode)
            {
                await File.WriteAllTextAsync(copy + ".skip", prepared.FailureReason.ToString());
                return;
            }
            token.ThrowIfCancellationRequested();
            await prepared.TranscodeAsync().AsTask(token);
            File.Move(temporary, copy, true);
            ModBase.Log("[UI] 已生成低占用视频背景：" + copy);
            ModBase.RunInUi(() =>
            {
                if (token.IsCancellationRequested) return;
                var player = ModMain.frmMain?.VideoBack;
                if (player?.Source is null || !player.Source.LocalPath.Equals(fullPath, StringComparison.OrdinalIgnoreCase)) return;
                var position = ModVideoBack.Position;
                ModVideoBack.VideoStop();
                player.Source = new Uri(copy, UriKind.Absolute);
                player.Position = position;
                ModVideoBack.VideoPlay();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ModBase.Log(ex, "[UI] 生成低占用视频背景失败：" + source, ModBase.LogLevel.Debug); }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            finally { encoder.Release(); }
        }
    }
}
