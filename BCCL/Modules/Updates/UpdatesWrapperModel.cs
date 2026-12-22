using BCCL.Core.App.Localization;
using BCCL.Core.Utils;

namespace BCCL;

public class UpdatesWrapperModel : IUpdateSource
{
    private readonly IEnumerable<IUpdateSource> _sources;
    private IUpdateSource? _announcementSource;
    private IUpdateSource? _versionSource;

    public UpdatesWrapperModel(IEnumerable<IUpdateSource> sources)
    {
        _sources = sources;
    }

    public string SourceName
    {
        get => _versionSource?.SourceName ?? "";
        set
        {
            if (_versionSource is null)
                return;
            _versionSource.SourceName = value;
        }
    }

    public bool IsAvailable()
    {
        return _sources.Any(x => x.IsAvailable());
    }

    public bool RefreshCache()
    {
        foreach (var item in _sources)
            try
            {
                item.RefreshCache();
                _versionSource = item;
                break;
            }
            catch (Exception ex)
            {
                ModBase.Log(ex, $"[Update] {item.SourceName} 暂不可用");
            }

        return _versionSource is not null;
    }

    public VersionDataModel GetLatestVersion(UpdateChannel channel, UpdateArch arch) =>
        Query(ref _versionSource, source => source.GetLatestVersion(channel, arch));

    public bool IsLatest(UpdateChannel channel, UpdateArch arch, SemVer currentVersion, int currentVersionCode) =>
        Query(ref _versionSource, source => source.IsLatest(channel, arch, currentVersion, currentVersionCode));

    public VersionAnnouncementDataModel GetAnnouncementList() =>
        Query(ref _announcementSource, source => source.GetAnnouncementList(), "Update.Task.GetAnnouncementFailed");

    public List<ModLoader.LoaderBase> GetDownloadLoader(UpdateChannel channel, UpdateArch arch, string output) =>
        Query(ref _versionSource, source => source.GetDownloadLoader(channel, arch, output));

    private T Query<T>(ref IUpdateSource? cached, Func<IUpdateSource, T> action,
        string errorKey = "Update.Task.GetVersionInfoFailed")
    {
        // 同一次检查只尝试一次上次成功的源，避免限流时立即重复请求。
        var preferred = cached;
        Exception? lastError = null;
        if (preferred is not null)
        {
            try { return action(preferred); }
            catch (Exception ex)
            {
                lastError = ex;
                ModBase.Log(ex, $"[Update] 缓存的源 {preferred.SourceName} 不可用");
            }
        }

        foreach (var source in _sources)
        {
            if (source == preferred) continue;
            try
            {
                var result = action(source);
                cached = source;
                return result;
            }
            catch (Exception ex)
            {
                lastError = ex;
                ModBase.Log(ex, $"[Update] {source.SourceName} 不可用");
            }
        }
        throw new Exception(Lang.Text(errorKey), lastError);
    }

    public async Task<bool> IsLatestAsync(UpdateChannel channel, UpdateArch arch, SemVer currentVersion,
        int currentVersionCode)
    {
        return await Task.Run(() => IsLatest(channel, arch, currentVersion, currentVersionCode));
    }
}
