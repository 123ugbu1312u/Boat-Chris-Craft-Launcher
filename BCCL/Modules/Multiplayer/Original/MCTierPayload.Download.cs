using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using BCCL.Core.App.Localization;

namespace BCCL.Multiplayer.Original;

internal static partial class MCTierPayload
{
    private static readonly HttpClient downloads = new() { Timeout = TimeSpan.FromMinutes(15) };

    internal static async Task<string> DownloadAsync(string cache, IProgress<string>? progress, CancellationToken stop)
    {
        var manifest = ReadManifest(OpenBundledResource);
        var name = $"BCCL-Multiplayer-{manifest.PackageSha256[..16].ToLowerInvariant()}.gz";
        var tag = manifest.DownloadSha256[..16].ToLowerInvariant();
        var urls = new[] {
            $"https://cnb.cool/bccl.dpdns.org/bccl-downloads/-/releases/download/multiplayer-{tag}/{name}",
            $"https://bccl.dpdns.org/downloads/{name}"
        };
        using var file = TemporaryFile();
        foreach (var url in urls)
        {
            try
            {
                file.SetLength(0);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromMinutes(15));
                using var response = await downloads.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                response.EnsureSuccessStatusCode();
                using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
                var buffer = new byte[128 * 1024];
                var last = -1;
                int count;
                while ((count = await input.ReadAsync(buffer, timeout.Token)) > 0)
                {
                    if (file.Length + count > manifest.DownloadBytes) throw new InvalidDataException();
                    await file.WriteAsync(buffer.AsMemory(0, count), timeout.Token);
                    var percent = (int)(file.Length * 100 / manifest.DownloadBytes);
                    if (percent != last) progress?.Report(Lang.Text("Multiplayer.Downloading", percent));
                    last = percent;
                }
                VerifyPackage(file, manifest);
            }
            catch (Exception e) when (!stop.IsCancellationRequested &&
                e is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
            {
                ModBase.Log(e, "[Multiplayer] " + url, ModBase.LogLevel.Debug);
                continue;
            }
            stop.ThrowIfCancellationRequested();
            return InstallVerified(cache, file, manifest, progress);
        }
        throw new IOException(Lang.Text("Multiplayer.DownloadFailed"));
    }

    internal static string Import(string cache, string path)
    {
        var manifest = ReadManifest(OpenBundledResource);
        using var file = File.OpenRead(path);
        VerifyPackage(file, manifest);
        return InstallVerified(cache, file, manifest, null);
    }

    private static FileStream TemporaryFile() => new(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 131072, FileOptions.DeleteOnClose);

    private static void VerifyPackage(Stream file, Manifest manifest)
    {
        file.Position = 0;
        if (file.Length != manifest.DownloadBytes ||
            !Convert.ToHexString(SHA256.HashData(file)).Equals(manifest.DownloadSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Lang.Text("Multiplayer.InvalidPackage"));
    }

    private static string InstallVerified(string cache, Stream file, Manifest manifest, IProgress<string>? progress)
    {
        file.Position = 0;
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var archive = TemporaryFile();
        CopyLength(gzip, archive, manifest.ArchiveBytes);
        if (gzip.ReadByte() != -1) throw new InvalidDataException();
        archive.Position = 0;
        progress?.Report(Lang.Text("Main.Multiplayer.Preparing"));
        return EnsureAvailable(cache, key => key == ArchiveResource ? archive : OpenBundledResource(key));
    }
}
