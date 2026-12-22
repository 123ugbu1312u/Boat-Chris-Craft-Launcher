using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using BCCL.Core.Utils;

namespace BCCL;

internal sealed class WebsiteVersionDataModel : VersionDataModel
{
    public SemVer? TagVersion { get; init; }
    public string? DisplayVersion { get; init; }
    public long Bytes { get; init; }
    public Uri? Mirror { get; init; }
    public Uri? Fallback { get; init; }
}

internal sealed class UpdatesWebsiteModel(HttpClient client) : IUpdateSource
{
    private const string Downloads = "https://bccl.dpdns.org/downloads/";
    private const string FileName = "BoatChrisCraftLauncher-windowsx64.exe";
    internal const string ReleasesUrl = Downloads + "#release-notes";

    public UpdatesWebsiteModel() : this(new HttpClient()) { }

    public string SourceName { get; set; } = "BCCL官网更新";
    public bool IsAvailable() => true;
    public bool RefreshCache() { FetchManifest(); return true; }
    public VersionAnnouncementDataModel GetAnnouncementList() => new() { Content = new() };

    public VersionDataModel GetLatestVersion(UpdateChannel channel, UpdateArch arch)
    {
        if (arch != UpdateArch.x64)
            return new WebsiteVersionDataModel { UnavailableReason = "官网暂无 ARM64 下载" };
        return SelectRelease(FetchManifest(), channel);
    }

    public bool IsLatest(UpdateChannel channel, UpdateArch arch, SemVer currentVersion, int currentVersionCode) =>
        !((WebsiteVersionDataModel)GetLatestVersion(channel, arch)).IsNewerThan(currentVersion);

    public List<ModLoader.LoaderBase> GetDownloadLoader(UpdateChannel channel, UpdateArch arch, string output) =>
        GetDownloadLoader((WebsiteVersionDataModel)GetLatestVersion(channel, arch), output);

    internal List<ModLoader.LoaderBase> GetDownloadLoader(WebsiteVersionDataModel release, string output,
        CancellationToken selectionToken = default)
    {
        if (release.UnavailableReason is { } reason) throw new InvalidDataException(reason);
        return [new ModLoader.LoaderTask<int, int>("下载 BCCL 官网更新", loader =>
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(loader.AbortedToken, selectionToken);
            DownloadAsync(release, output, cancellation.Token, progress => loader.Progress = progress)
                .GetAwaiter().GetResult();
        })];
    }

    private JsonObject FetchManifest()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(HttpMethod.Get, Downloads + "release.json");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        using var response = client.SendAsync(request, timeout.Token).GetAwaiter().GetResult();
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(response.Content.ReadAsStringAsync(timeout.Token).GetAwaiter().GetResult()) as JsonObject
            ?? throw new InvalidDataException("官网版本信息不可用");
    }

    internal WebsiteVersionDataModel SelectRelease(JsonObject manifest, UpdateChannel channel)
    {
        var latestAvailable = manifest["latestAvailable"] is JsonValue availableValue &&
                              availableValue.TryGetValue<bool>(out var available) && available;
        var stable = channel == UpdateChannel.stable;
        var record = stable ? manifest["stable"] as JsonObject : manifest;
        if (stable && manifest["stable"] is null)
            return new WebsiteVersionDataModel { UnavailableReason = "暂无正式版" };
        if (!stable && !latestAvailable)
            return new WebsiteVersionDataModel { UnavailableReason = "最新版暂无 Windows x64 下载" };

        var tag = GetString(record?["tag"]) ?? "";
        SemVer? version;
        try { SemVer.TryParse(tag, out version); }
        catch (OverflowException) { version = null; }
        if (version is null)
            return new WebsiteVersionDataModel { UnavailableReason = "官网版本信息不可用" };
        version = VersionDataModel.NormalizeReleaseTag(version);

        var bytes = record!["bytes"] is JsonValue size && size.TryGetValue<long>(out var length) ? length : 0;
        var hash = GetString(record["sha256"]) ?? "";
        var key = GetString(record["syncKey"]);
        if (bytes <= 0 || hash.Length != 64 || !hash.All(Uri.IsHexDigit) || string.IsNullOrWhiteSpace(key))
            return new WebsiteVersionDataModel { UnavailableReason = "官网更新包信息不可用" };

        var usesLatestFile = !stable || string.Equals(key, GetString(manifest["syncKey"]), StringComparison.Ordinal);
        var fallback = usesLatestFile && !latestAvailable
            ? null
            : new Uri(Downloads + (usesLatestFile ? "" : "stable/") + FileName);
        var mirror = Uri.TryCreate(GetString(record["cnbMirror"]), UriKind.Absolute, out var uri) &&
                     uri.Scheme == Uri.UriSchemeHttps && uri.Host == "cnb.cool" ? uri : null;
        if (mirror is null && fallback is null)
            return new WebsiteVersionDataModel { UnavailableReason = "官网暂无 Windows x64 下载" };

        return new WebsiteVersionDataModel
        {
            VersionName = version.ToString(),
            TagVersion = version,
            DisplayVersion = GetString(record["version"]),
            Changelog = "",
            Source = SourceName,
            DownloadUrl = (mirror ?? fallback)!.AbsoluteUri,
            Sha256 = hash,
            Bytes = bytes,
            Mirror = mirror,
            Fallback = fallback
        };
    }

    private static string? GetString(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var result) && !string.IsNullOrWhiteSpace(result) ? result : null;

    internal async Task DownloadAsync(WebsiteVersionDataModel release, string output, CancellationToken cancellationToken,
        Action<double>? reportProgress = null)
    {
        var temp = output + "." + Guid.NewGuid().ToString("N") + ".download";
        try
        {
            if (release.Mirror is null)
            {
                await DownloadFileAsync(release.Fallback!);
            }
            else
            {
                try { await DownloadFileAsync(release.Mirror); }
                catch (Exception ex) when (release.Fallback is not null && !cancellationToken.IsCancellationRequested &&
                                           ex is HttpRequestException or IOException or InvalidDataException or TimeoutException)
                {
                    ModBase.Log(ex, "[Update] CNB 下载失败，尝试官网备用地址");
                    try { await DownloadFileAsync(release.Fallback); }
                    catch (Exception fallbackError) when (!cancellationToken.IsCancellationRequested)
                    {
                        throw new IOException($"CNB：{ex.Message}；官网备用地址：{fallbackError.Message}", fallbackError);
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temp, output, true);
        }
        finally { File.Delete(temp); }

        async Task DownloadFileAsync(Uri address)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            var token = timeout.Token;
            try
            {
                reportProgress?.Invoke(0);
                using var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength is { } length && length != release.Bytes)
                    throw new InvalidDataException($"更新包大小校验失败（预期 {release.Bytes} 字节，收到 {length} 字节）");

                using (var input = await response.Content.ReadAsStreamAsync(token))
                using (var file = File.Create(temp))
                {
                    var buffer = new byte[128 * 1024];
                    long total = 0;
                    int read;
                    while ((read = await input.ReadAsync(buffer.AsMemory(), token)) > 0)
                    {
                        total += read;
                        if (total > release.Bytes) throw new InvalidDataException("更新包超过清单记录的大小");
                        await file.WriteAsync(buffer.AsMemory(0, read), token);
                        reportProgress?.Invoke(total / (double)release.Bytes);
                    }
                }

                using var downloaded = File.OpenRead(temp);
                if (downloaded.Length != release.Bytes)
                    throw new InvalidDataException($"更新包大小校验失败（预期 {release.Bytes} 字节，收到 {downloaded.Length} 字节）");
                var digest = Convert.ToHexString(await SHA256.HashDataAsync(downloaded, token));
                if (!string.Equals(digest, release.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("更新包 SHA-256 校验失败");
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("下载更新包超时", ex);
            }
        }
    }
}
