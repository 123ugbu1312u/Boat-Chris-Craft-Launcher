using System.Net.Http;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using BCCL.Core.Utils;

namespace BCCL;

/// <summary>Updates published by the BCCL owner, including alpha releases.</summary>
public sealed class UpdatesGitCodeModel : UpdatesGitReleaseModel
{
    public UpdatesGitCodeModel() : base("https://api.gitcode.com/api/v5/repos/BoatMinecraft/BoatChrisCraftLauncher/releases?per_page=100",
        "https://gitcode.com/BoatMinecraft/BoatChrisCraftLauncher", "BCCL GitCode") { }
}

public sealed class UpdatesGitHubModel : UpdatesGitReleaseModel
{
    public UpdatesGitHubModel() : base("https://api.github.com/repos/123ugbu1312u/Boat-Chris-Craft-Launcher/releases?per_page=100",
        "https://github.com/123ugbu1312u/Boat-Chris-Craft-Launcher", "BCCL GitHub") { }
}

public class UpdatesGitReleaseModel : IUpdateSource
{
    private readonly string apiUrl;
    private readonly Uri repository;
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(5) };
    public string SourceName { get; set; }

    protected UpdatesGitReleaseModel(string apiUrl, string repositoryUrl, string sourceName)
    {
        this.apiUrl = apiUrl;
        repository = new Uri(repositoryUrl);
        SourceName = sourceName;
    }

    public bool IsAvailable() => true;
    public bool RefreshCache() { FetchRelease(UpdateChannel.beta); return true; }
    public VersionDataModel GetLatestVersion(UpdateChannel channel, UpdateArch arch)
    {
        if (arch != UpdateArch.x64) throw new NotSupportedException("此更新源暂未提供 ARM64 更新包");
        return FetchRelease(channel);
    }
    public bool IsLatest(UpdateChannel channel, UpdateArch arch, SemVer currentVersion, int currentVersionCode) =>
        !GetLatestVersion(channel, arch).IsNewerThan(currentVersion);
    public VersionAnnouncementDataModel GetAnnouncementList() => new() { Content = new() };

    public List<ModLoader.LoaderBase> GetDownloadLoader(UpdateChannel channel, UpdateArch arch, string output) =>
        GetDownloadLoader(GetLatestVersion(channel, arch), output);

    internal List<ModLoader.LoaderBase> GetDownloadLoader(VersionDataModel release, string output,
        CancellationToken selectionToken = default)
    {
        if (release.UnavailableReason is { } reason) throw new InvalidDataException(reason);
        return new List<ModLoader.LoaderBase>
        {
            new ModLoader.LoaderTask<int, int>("下载 BCCL 更新", loader =>
            {
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(loader.AbortedToken, selectionToken);
                cancellation.CancelAfter(TimeSpan.FromMinutes(5));
                var token = cancellation.Token;
                var temp = output + ".download";
                try
                {
                    using var response = Client.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, token).GetAwaiter().GetResult();
                    response.EnsureSuccessStatusCode();
                    using var input = response.Content.ReadAsStream(token);
                    using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                        input.CopyToAsync(file, token).GetAwaiter().GetResult();
                    using var stream = File.OpenRead(temp);
                    var hash = Convert.ToHexString(SHA256.HashDataAsync(stream, token).AsTask().GetAwaiter().GetResult());
                    if (!string.Equals(hash, release.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("更新包 SHA-256 校验失败");
                    stream.Dispose();
                    token.ThrowIfCancellationRequested();
                    File.Move(temp, output, true);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            })
        };
    }

    private VersionDataModel FetchRelease(UpdateChannel channel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
        request.Headers.UserAgent.ParseAdd("BCCL-Updater/1.0");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var response = Client.Send(request, timeout.Token);
        response.EnsureSuccessStatusCode();
        using var content = response.Content.ReadAsStream(timeout.Token);
        var releases = JsonNode.Parse(content) as JsonArray
            ?? throw new InvalidDataException(SourceName + " 发行版信息无效");
        return SelectRelease(releases, channel);
    }

    internal VersionDataModel SelectRelease(JsonArray releases, UpdateChannel channel)
    {
        VersionDataModel? best = null;
        SemVer? bestVersion = null;
        foreach (var item in releases)
        {
            if (item?["draft"]?.GetValue<bool>() == true) continue;
            var tag = item?["tag_name"]?.GetValue<string>() ?? "";
            if (!SemVer.TryParse(tag, out var parsed) || parsed is null) continue;
            var version = VersionDataModel.NormalizeReleaseTag(parsed);
            if (channel == UpdateChannel.stable &&
                (item?["prerelease"]?.GetValue<bool>() == true || version.Prerelease.Length > 0)) continue;
            if (bestVersion is not null && version <= bestVersion) continue;
            var assets = item?["assets"] as JsonArray;
            var asset = assets?.FirstOrDefault(a => a?["name"]?.GetValue<string>() is
                "Boat Chris Craft Launcher.exe" or "Boat.Chris.Craft.Launcher.exe");
            var digest = asset?["digest"]?.GetValue<string>() ?? "";
            var address = asset?["browser_download_url"]?.GetValue<string>() ?? "";
            if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) || digest.Length != 71 ||
                !digest[7..].All(Uri.IsHexDigit) || !Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
                uri.Scheme != Uri.UriSchemeHttps || !string.Equals(uri.Host, repository.Host, StringComparison.OrdinalIgnoreCase) ||
                !uri.AbsolutePath.StartsWith(repository.AbsolutePath + "/releases/download/", StringComparison.Ordinal)) continue;
            bestVersion = version;
            best = new VersionDataModel { VersionName = version.ToString(), Sha256 = digest[7..].ToUpperInvariant(),
                DownloadUrl = address, Changelog = item?["body"]?.GetValue<string>() ?? "", Source = SourceName };
        }
        if (best is not null) return best;
        if (channel == UpdateChannel.stable) return new VersionDataModel { UnavailableReason = "暂无正式版" };
        throw new InvalidDataException("没有找到包含有效校验值的 BCCL 更新包");
    }
}
