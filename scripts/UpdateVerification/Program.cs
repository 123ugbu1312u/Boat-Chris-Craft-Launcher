using System.Reflection;
using System.IO;
using System.Security.Cryptography;
using BCCL;
using BCCL.Core.Utils;
using System.Text.Json.Nodes;

var config = typeof(BCCL.Core.App.Configuration.ConfigService);
const BindingFlags hidden = BindingFlags.Static | BindingFlags.NonPublic;
config.GetMethod("_InitializeConfigItems", hidden)!.Invoke(null, null);
config.GetField("_isConfigItemsInitialized", hidden)!.SetValue(null, true);
if (args.Contains("--website"))
{
    await WebsiteUpdateVerification.RunAsync();
    return;
}
if (args.Contains("--download")) config.GetMethod("_InitializeProviders", hidden)!.Invoke(null, null);
foreach (var source in new UpdatesGitReleaseModel[] { new UpdatesGitCodeModel(), new UpdatesGitHubModel() })
{
var repository = source is UpdatesGitHubModel
    ? "https://github.com/123ugbu1312u/Boat-Chris-Craft-Launcher"
    : "https://gitcode.com/BoatMinecraft/BoatChrisCraftLauncher";
var select = typeof(UpdatesGitReleaseModel).GetMethod("SelectRelease", BindingFlags.Instance | BindingFlags.NonPublic)!;
JsonObject Release(string version, string assetName = "Boat Chris Craft Launcher.exe", string? url = null,
    string? digest = null, bool draft = false, bool prerelease = false) => new()
{
    ["tag_name"] = "v" + version, ["draft"] = draft, ["prerelease"] = prerelease,
    ["assets"] = new JsonArray(new JsonObject { ["name"] = assetName,
        ["browser_download_url"] = url ?? repository + "/releases/download/v" + version + "/launcher.exe",
        ["digest"] = digest ?? "sha256:" + new string('a', 64) })
};
var fixture = new JsonArray(Release("0.1.0-beta"), Release("0.1.1-alpha", "Boat.Chris.Craft.Launcher.exe"), Release("0.1.0"),
    Release("9.0.0", draft: true), Release("8.0.0", url: "https://example.com/launcher.exe"),
    Release("7.0.0", digest: "sha256:invalid"), Release("6.0.0", url: repository + "-other/releases/download/launcher.exe"));
var chosen = (VersionDataModel)select.Invoke(source, [fixture, UpdateChannel.beta])!;
if (chosen.VersionName != "0.1.1-alpha" || chosen.Sha256.Length != 64)
    throw new Exception("Release selection, filename compatibility or validation failed");
fixture.Add(Release("0.1.2", prerelease: true));
var stable = (VersionDataModel)select.Invoke(source, [fixture, UpdateChannel.stable])!;
if (stable.VersionName != "0.1.0") throw new Exception("Stable channel accepted a prerelease");
var noStable = (VersionDataModel)select.Invoke(source, [new JsonArray(Release("0.1.0-alpha")), UpdateChannel.stable])!;
if (noStable.DownloadUrl is not null) throw new Exception("Stable channel offered a download with no stable releases");
var releaseTags = new JsonArray(Release("1.0.0-release"), Release("1.0.0-rc.1"), Release("1.0.1-release", prerelease: true));
var taggedStable = (VersionDataModel)select.Invoke(source, [releaseTags, UpdateChannel.stable])!;
if (taggedStable.VersionName != "1.0.0" || !taggedStable.DownloadUrl.Contains("/v1.0.0-release/"))
    throw new Exception("The official -release tag was not selected as stable");
releaseTags.RemoveAt(2);
var taggedLatest = (VersionDataModel)select.Invoke(source, [releaseTags, UpdateChannel.beta])!;
if (taggedLatest.VersionName != "1.0.0") throw new Exception("RC ranked ahead of the final release");
if (args.Contains("--fixtures"))
{
    Console.WriteLine($"PASS: {source.SourceName}: stable and testing channel fixtures");
    continue;
}
try { source.GetLatestVersion(UpdateChannel.stable, UpdateArch.arm64); throw new Exception("Accepted x64 asset on ARM64"); }
catch (NotSupportedException) { }
var release = source.GetLatestVersion(UpdateChannel.beta, UpdateArch.x64);
if (release.Sha256.Length != 64 || !release.DownloadUrl.StartsWith(repository + "/releases/download/"))
    throw new Exception("Unexpected public release metadata");
if (!source.IsLatest(UpdateChannel.beta, UpdateArch.x64, SemVer.Parse("99.0.0"), 0))
    throw new Exception("Older release was incorrectly offered as an update");
if (source.IsLatest(UpdateChannel.beta, UpdateArch.x64, SemVer.Parse("0.0.0-alpha"), 0))
    throw new Exception("Newer release was not detected");
Console.WriteLine($"PASS: {source.SourceName}: release validation, alpha versions, filenames, live API: {release.VersionName}");
if (!args.Contains("--download")) continue;
var output = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, source.SourceName + "-verification-download.exe"));
var loader = source.GetDownloadLoader(UpdateChannel.beta, UpdateArch.x64, output).Single();
loader.WaitForExit();
using var file = File.OpenRead(output);
var digest = Convert.ToHexString(SHA256.HashData(file));
if (!string.Equals(digest, release.Sha256, StringComparison.OrdinalIgnoreCase))
    throw new Exception("Release checksum did not match downloaded file");
Console.WriteLine($"PASS: {source.SourceName}: anonymous download and SHA-256: {release.VersionName}");
}

