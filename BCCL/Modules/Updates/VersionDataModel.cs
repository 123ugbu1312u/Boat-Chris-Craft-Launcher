using BCCL.Core.Utils;

namespace BCCL;

public class VersionDataModel
{
    public string Changelog { get; set; }
    public string Sha256 { get; set; }
    public string Source { get; set; }
    public int VersionCode { get; set; }
    public string VersionName { get; set; }
    public string DownloadUrl { get; set; }
    internal string? UnavailableReason { get; init; }

    // BCCL publishes some final releases with a -release tag suffix.
    internal static SemVer NormalizeReleaseTag(SemVer version) =>
        string.Equals(version.Prerelease, "release", StringComparison.OrdinalIgnoreCase)
            ? new SemVer(version.Major, version.Minor, version.Patch, buildMetadata: version.BuildMetadata)
            : version;

    internal bool IsNewerThan(SemVer current) => UnavailableReason is null &&
        (this is WebsiteVersionDataModel website ? website.TagVersion : SemVer.Parse(VersionName)) > NormalizeReleaseTag(current);
}
