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

    internal bool IsNewerThan(SemVer current) => UnavailableReason is null &&
        (this is WebsiteVersionDataModel website ? website.TagVersion > current : SemVer.Parse(VersionName) > current);
}
