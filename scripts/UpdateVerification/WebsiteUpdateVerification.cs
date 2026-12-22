using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using BCCL;
using BCCL.Core.Utils;

internal static class WebsiteUpdateVerification
{
    private const string ManifestUrl = "https://bccl.dpdns.org/downloads/release.json";
    private const string LatestFile = "https://bccl.dpdns.org/downloads/BoatChrisCraftLauncher-windowsx64.exe";
    private const string StableFile = "https://bccl.dpdns.org/downloads/stable/BoatChrisCraftLauncher-windowsx64.exe";
    private static readonly Type SourceType = typeof(IUpdateSource).Assembly.GetType("BCCL.UpdatesWebsiteModel")!;
    private static readonly MethodInfo Download = SourceType.GetMethod("DownloadAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;

    public static async Task RunAsync()
    {
        var betaBytes = Encoding.UTF8.GetBytes("Beta download");
        var stableBytes = Encoding.UTF8.GetBytes("Stable download");
        var originalBytes = Encoding.UTF8.GetBytes("Current launcher");
        const string betaMirror = "https://cnb.cool/releases/beta.exe";
        const string stableMirror = "https://cnb.cool/releases/stable.exe";
        var manifest = Release("v0.3.1-beta", "Beta 0.3.1", "beta-release", betaMirror, betaBytes);
        manifest["latestAvailable"] = true;
        manifest["stable"] = Release("v0.3.0", "正式版 0.3.0", "stable-release", stableMirror, stableBytes);
        var handler = new WebsiteHandler(manifest, new() { [betaMirror] = betaBytes, [stableMirror] = stableBytes });
        using var client = new HttpClient(handler);
        var source = (IUpdateSource)Activator.CreateInstance(SourceType, client)!;
        var stable = source.GetLatestVersion(UpdateChannel.stable, UpdateArch.x64);
        var beta = source.GetLatestVersion(UpdateChannel.beta, UpdateArch.x64);
        Verify(handler.Requests.SequenceEqual([ManifestUrl, ManifestUrl]), "Checks made unexpected network requests");
        Verify(stable.VersionName == "0.3.0" && beta.VersionName == "0.3.1-beta", "Channel did not select its release tag");
        Verify((string?)beta.GetType().GetProperty("DisplayVersion")!.GetValue(beta) == "Beta 0.3.1", "Display release name was lost");
        Verify(source.IsLatest(UpdateChannel.stable, UpdateArch.x64, SemVer.Parse("0.3.0"), 0), "Same version offered for replacement");
        Verify(source.IsLatest(UpdateChannel.stable, UpdateArch.x64, SemVer.Parse("0.3.1-alpha"), 0), "Downgrade offered");
        Verify(!source.IsLatest(UpdateChannel.beta, UpdateArch.x64, SemVer.Parse("0.3.1-alpha"), 0), "Newer beta was missed");

        var limited = new WebsiteHandler(manifest, new());
        using var limitedClient = new HttpClient(limited);
        var preferred = (IUpdateSource)Activator.CreateInstance(SourceType, limitedClient)!;
        var wrapper = new UpdatesWrapperModel([preferred, source]);
        wrapper.GetLatestVersion(UpdateChannel.stable, UpdateArch.x64);
        limited.RateLimited = true;
        var fallback = wrapper.GetLatestVersion(UpdateChannel.stable, UpdateArch.x64);
        Verify(limited.Requests.Count == 2 && fallback.VersionName == stable.VersionName,
            "Rate-limited source was retried in the same check or fallback failed");

        var directory = Path.Combine(AppContext.BaseDirectory, "website-download-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var output = Path.Combine(directory, "launcher.exe");
            var replacement = Release("v0.4.0-rc.1", "RC 0.4.0", "later-release", null, stableBytes);
            replacement["latestAvailable"] = true;
            handler.Manifest = replacement;
            foreach (var (record, expected, mirror) in new[] { (stable, stableBytes, stableMirror), (beta, betaBytes, betaMirror) })
            {
                var requestCount = handler.Requests.Count;
                await DownloadRelease(source, record, output);
                Verify(File.ReadAllBytes(output).SequenceEqual(expected) && handler.Requests.Skip(requestCount).SequenceEqual([mirror]),
                    "A checked record changed before download");
            }

            Verify(Message(UpdateChannel.stable) == "暂无正式版", "Missing stable channel was not reported");
            Verify(!source.IsLatest(UpdateChannel.beta, UpdateArch.x64, SemVer.Parse("0.3.1"), 0), "RC was missed");
            replacement["latestAvailable"] = false;
            Verify(Message(UpdateChannel.beta) == "最新版暂无 Windows x64 下载", "Missing latest Windows x64 asset was not reported");
            replacement["latestAvailable"] = true;
            replacement["tag"] = "not-a-version";
            Verify(Message(UpdateChannel.beta) == "官网版本信息不可用", "Invalid tag was not reported");

            handler.Manifest = manifest;
            handler.Files.Remove(stableMirror);
            handler.Files[StableFile] = stableBytes;
            await DownloadRelease(source, stable, output);
            Verify(handler.Requests.TakeLast(2).SequenceEqual([stableMirror, StableFile]) && File.ReadAllBytes(output).SequenceEqual(stableBytes),
                "Distinct stable fallback did not use the stable file");
            var sameRelease = Release("v0.3.1-Release", "正式版 0.3.1", "same-file", null, stableBytes);
            sameRelease["stable"] = sameRelease.DeepClone();
            sameRelease["latestAvailable"] = true;
            handler.Manifest = sameRelease;
            handler.Files[LatestFile] = stableBytes;
            await DownloadRelease(source, source.GetLatestVersion(UpdateChannel.stable, UpdateArch.x64), output);
            Verify(handler.Requests[^1] == LatestFile && File.ReadAllBytes(output).SequenceEqual(stableBytes),
                "Shared stable/latest sync key did not use the latest file");
            Verify(!source.IsLatest(UpdateChannel.beta, UpdateArch.x64, SemVer.Parse("0.3.1-beta"), 0), "Testing channel missed a stable release");
            Verify(!source.IsLatest(UpdateChannel.stable, UpdateArch.x64, SemVer.Parse("0.3.1-rc.1"), 0), "RC ranked ahead of the official release");
            Verify(source.IsLatest(UpdateChannel.stable, UpdateArch.x64, SemVer.Parse("0.3.1"), 0), "Equivalent release tag offered a replacement");

            handler.Manifest = manifest;
            handler.Files.Remove(LatestFile);
            foreach (var (payload, interrupted, error) in new[]
            {
                (new byte[betaBytes.Length - 1], false, "大小校验失败"),
                (new byte[betaBytes.Length], false, "SHA-256 校验失败"),
                (betaBytes, true, "模拟下载中断")
            })
            {
                File.WriteAllBytes(output, originalBytes);
                handler.Files[betaMirror] = payload;
                handler.InterruptDownload = interrupted;
                try
                {
                    await DownloadRelease(source, beta, output);
                    throw new InvalidOperationException("Broken download succeeded");
                }
                catch (IOException ex)
                {
                    Verify(ex.Message.Contains(error, StringComparison.Ordinal), "The download failure reason was lost");
                    Verify(File.ReadAllBytes(output).SequenceEqual(originalBytes) && Directory.GetFiles(directory).Length == 1,
                        "A failed download replaced the existing file or left a temporary file");
                }
            }
        }
        finally { Directory.Delete(directory, recursive: true); }

        Console.WriteLine("PASS: website channel selection, SemVer, unavailable status, pinned downloads, fallback, and failed download cleanup");
        return;

        string? Message(UpdateChannel channel)
        {
            var release = source.GetLatestVersion(channel, UpdateArch.x64);
            return (string?)typeof(VersionDataModel).GetProperty("UnavailableReason", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(release);
        }
    }

    private static JsonObject Release(string tag, string name, string key, string? mirror, byte[] bytes) => new()
    {
        ["tag"] = tag,
        ["version"] = name,
        ["syncKey"] = key,
        ["bytes"] = bytes.LongLength,
        ["sha256"] = Convert.ToHexString(SHA256.HashData(bytes)),
        ["cnbMirror"] = mirror
    };

    private static Task DownloadRelease(IUpdateSource source, VersionDataModel version, string output) =>
        (Task)Download.Invoke(source, [version, output, CancellationToken.None, null])!;

    private static void Verify(bool condition, string failure)
    {
        if (!condition) throw new InvalidOperationException(failure);
    }

    private sealed class WebsiteHandler(JsonObject manifest, Dictionary<string, byte[]> files) : HttpMessageHandler
    {
        public JsonObject Manifest { get; set; } = manifest;
        public Dictionary<string, byte[]> Files { get; } = files;
        public List<string> Requests { get; } = [];
        public bool InterruptDownload { get; set; }
        public bool RateLimited { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);
            if (RateLimited) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
            if (url == ManifestUrl)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Manifest.ToJsonString()) });
            if (!Files.TryGetValue(url, out var bytes)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = InterruptDownload ? new StreamContent(new InterruptedStream(bytes)) : new ByteArrayContent(bytes)
            });
        }
    }

    private sealed class InterruptedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            Position == 0 ? base.ReadAsync(buffer[..1], token) : ValueTask.FromException<int>(new IOException("模拟下载中断"));
    }
}
