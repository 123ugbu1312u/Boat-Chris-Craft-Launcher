using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using BCCL.Core.App;
using BCCL.Core.App.Localization;
using BCCL.Core.Logging;
using BCCL.Core.Utils;
using BCCL.Core.Utils.OS;

namespace BCCL;

public static class UpdateManager
{
    public static bool isUpdateWaitingRestart;

    public static string BcclVersion => Basics.VersionName;
    private static readonly UpdatesGitReleaseModel GitCodeSource = new UpdatesGitCodeModel();
    private static readonly UpdatesGitReleaseModel GitHubSource = new UpdatesGitHubModel();
    private static readonly UpdatesWrapperModel GitCodeServer = new([GitCodeSource]);
    private static readonly UpdatesWrapperModel GitHubServer = new([GitHubSource]);
    private static readonly UpdatesWebsiteModel WebsiteSource = new();
    private static readonly UpdatesWrapperModel WebsiteServer = new([WebsiteSource]);
    private static readonly object UpdateGate = new();
    private static readonly HashSet<Task> PendingDownloads = [];
    private static CancellationTokenSource? activeUpdate;
    private static int selectionRevision;
    internal const int WebsiteSourceIndex = 2;
    private static UpdateArch Arch => SystemInfo.IsArm64System ? UpdateArch.arm64 : UpdateArch.x64;
    private static string StagedUpdatePath => Path.Combine(ModBase.pathData, "Boat Chris Craft Launcher.exe");

    public static UpdatesWrapperModel remoteServer => Config.Update.UpdateSource switch
    {
        1 => GitHubServer,
        WebsiteSourceIndex => WebsiteServer,
        _ => GitCodeServer
    };

    public static string ReleasesUrl => Config.Update.UpdateSource switch
    {
        1 => "https://github.com/123ugbu1312u/Boat-Chris-Craft-Launcher/releases",
        WebsiteSourceIndex => UpdatesWebsiteModel.ReleasesUrl,
        _ => "https://gitcode.com/BoatMinecraft/BoatChrisCraftLauncher/releases"
    };

    internal static UpdateChannel DefaultChannel =>
        SemVer.TryParse(BcclVersion, out var version) && version is not null &&
        VersionDataModel.NormalizeReleaseTag(version).Prerelease.Length > 0
            ? UpdateChannel.beta : UpdateChannel.stable;

    private static UpdateChannel WebsiteChannel => Config.Update.WebsiteChannel switch
    {
        0 => UpdateChannel.stable,
        1 => UpdateChannel.beta,
        _ => DefaultChannel
    };

    private static UpdateChannel SelectedChannel => Config.Update.UpdateSource == WebsiteSourceIndex ? WebsiteChannel :
        Config.Update.UpdateChannel is Core.App.UpdateChannel.Beta or Core.App.UpdateChannel.Dev ? UpdateChannel.beta : UpdateChannel.stable;

    internal static (UpdatesWrapperModel Source, UpdateChannel Channel, UpdateArch Arch) GetUpdateSelection()
    {
        lock (UpdateGate)
        {
            return (remoteServer, SelectedChannel, Arch);
        }
    }

    internal static void SetUpdateSelection(int source, UpdateChannel? channel = null)
    {
        lock (UpdateGate)
        {
            var previousSource = Config.Update.UpdateSource;
            var previousChannel = SelectedChannel;
            Config.Update.UpdateSource = source;
            if (channel is { } selectedChannel)
            {
                if (source == WebsiteSourceIndex) Config.Update.WebsiteChannel = (int)selectedChannel;
                else Config.Update.UpdateChannel = (Core.App.UpdateChannel)selectedChannel;
            }
            if (previousSource == source && previousChannel == SelectedChannel) return;

            selectionRevision++;
            activeUpdate?.Cancel();
            activeUpdate = null;
            updateLoader = null;
            if (isUpdateWaitingRestart) DeleteUpdateFile(StagedUpdatePath);
            isUpdateWaitingRestart = false;
        }

        ModMain.frmMain?.BtnExtraUpdateRestart.ShowRefresh();
    }

    public static UpdateEnums.VersionStatus GetVersionStatus()
    {
        var (remoteServer, channel, arch) = GetUpdateSelection();
        try
        {
            var version = remoteServer.GetLatestVersion(channel, arch);
            if (version.UnavailableReason is not null) return UpdateEnums.VersionStatus.Unknown;
            return version.IsNewerThan(SemVer.Parse(BcclVersion))
                ? UpdateEnums.VersionStatus.NotLatest : UpdateEnums.VersionStatus.Latest;
        }
        catch (Exception ex)
        {
            LogWrapper.Warn(ex, Lang.Text("Update.Check.Failed"));
            return UpdateEnums.VersionStatus.Unknown;
        }
    }
    
    public static ModLoader.LoaderCombo<JsonObject> updateLoader;

    internal static void UpdateStart(UpdateEnums.UpdateType type, VersionDataModel? checkedVersion = null)
    {
        UpdatesWrapperModel source;
        UpdateChannel channel;
        UpdateArch arch;
        CancellationTokenSource attempt;
        int revision;
        lock (UpdateGate)
        {
            if (ModBase.isProgramEnded || isUpdateWaitingRestart) return;
            if (activeUpdate is not null)
            {
                if (type != UpdateEnums.UpdateType.UpdateNow || updateLoader?.State == ModBase.LoadState.Loading) return;
                activeUpdate.Cancel();
            }
            (source, channel, arch) = GetUpdateSelection();
            revision = selectionRevision;
            activeUpdate = attempt = new CancellationTokenSource();
        }

        var cancellationToken = attempt.Token;
        bool IsCurrentSelection() => !cancellationToken.IsCancellationRequested && revision == Volatile.Read(ref selectionRevision);
        var fromWebsite = source == WebsiteServer;
        ModBase.RunInNewThread(() =>
        {
            string? downloadedFile = null;
            TaskCompletionSource? downloadCompletion = null;
            try
            {
                var version = checkedVersion ?? source.GetLatestVersion(channel, arch);
                if (!IsCurrentSelection()) return;
                if (version.UnavailableReason is { } reason)
                {
                    ModBase.Log($"[Update] {reason}");
                    if (type == UpdateEnums.UpdateType.UpdateNow) HintService.Hint(reason, HintType.Info);
                    return;
                }

                ModBase.WriteFile($"{ModBase.pathTemp}CEUpdateLog.md", version.Changelog);
                ModBase.Log($"[Update] 远程最新版本: {version.VersionName}, 当前版本: {BcclVersion}");
                if (!version.IsNewerThan(SemVer.Parse(BcclVersion))) return;
                var displayVersion = (version as WebsiteVersionDataModel)?.DisplayVersion ?? version.VersionName;
                if (type == UpdateEnums.UpdateType.PromptOnly)
                {
                    ModBase.RunInUi(() =>
                    {
                        if (IsCurrentSelection() && ModMain.MyMsgBox(
                                Lang.Text("Update.Available", BcclVersion, displayVersion),
                                Lang.Text("Update.Title"), Lang.Text("Update.Action"),
                                Lang.Text("Common.Action.Cancel")) == 1 && IsCurrentSelection())
                            ModMain.frmMain.PageChange(FormMain.PageType.Setup, FormMain.PageSubType.SetupUpdate);
                    });
                    return;
                }

                downloadedFile = StagedUpdatePath + "." + Guid.NewGuid().ToString("N") + ".staged";
                var loaders = GetDownloadLoaders(source, version, downloadedFile, cancellationToken);
                var loader = new ModLoader.LoaderCombo<JsonObject>(Lang.Text("Update.Title"), loaders);
                lock (UpdateGate)
                {
                    if (!IsCurrentSelection()) return;
                    downloadCompletion = new TaskCompletionSource();
                    PendingDownloads.Add(downloadCompletion.Task);
                    updateLoader = loader;
                    loader.Start();
                }

                ModBase.RunInUi(() =>
                {
                    if (type == UpdateEnums.UpdateType.UpdateNow && IsCurrentSelection())
                    {
                        ModLoader.LoaderTaskbarAdd(loader);
                        ModMain.frmMain.BtnExtraDownload.ShowRefresh();
                        ModMain.frmMain.BtnExtraDownload.Ribble();
                    }
                    ModMain.frmSetupUpdate?.RefreshUpdateButton();
                });

                while (loader.State == ModBase.LoadState.Loading) Thread.Sleep(50);
                if (loader.State == ModBase.LoadState.Aborted) return;
                if (loader.State != ModBase.LoadState.Finished)
                    throw loader.Error?.InnerException ?? loader.Error ?? new IOException("更新包下载失败");

                lock (UpdateGate)
                {
                    if (!IsCurrentSelection()) return;
                    File.Move(downloadedFile, StagedUpdatePath, true);
                    isUpdateWaitingRestart = true;
                }

                ModBase.RunInUi(() =>
                {
                    if (!IsCurrentSelection()) return;
                    if (type == UpdateEnums.UpdateType.UpdateNow)
                        UpdateRestart(true);
                    else if (type == UpdateEnums.UpdateType.DownloadAndPrompt)
                    {
                        ModMain.frmMain.BtnExtraUpdateRestart.ToolTip =
                            Lang.Text("Main.Extra.UpdateRestart.ToolTipWithVersion", BcclVersion, displayVersion);
                        ModMain.frmMain.BtnExtraUpdateRestart.ShowRefresh();
                        ModMain.frmMain.BtnExtraUpdateRestart.Ribble();
                    }
                });
            }
            catch (Exception ex)
            {
                if (!IsCurrentSelection()) return;
                ModBase.Log(ex, "[Update] 获取启动器更新失败");
                if (downloadedFile is not null)
                    HintService.Hint($"{(fromWebsite ? "官网更新" : "更新")}下载失败：{ex.Message}", HintType.Error);
                else if (type == UpdateEnums.UpdateType.UpdateNow)
                    HintService.Hint(Lang.Text("Update.Error.FetchFailed"), HintType.Error);
            }
            finally
            {
                if (downloadedFile is not null) DeleteUpdateFile(downloadedFile);
                lock (UpdateGate)
                {
                    if (downloadCompletion is not null)
                    {
                        downloadCompletion.SetResult();
                        PendingDownloads.Remove(downloadCompletion.Task);
                    }
                    if (activeUpdate == attempt) activeUpdate = null;
                    attempt.Dispose();
                }

                ModBase.RunInUi(() => ModMain.frmSetupUpdate?.RefreshUpdateButton());
            }
        });
    }

    internal static void CancelDownloadsOnExit()
    {
        Task[] downloads;
        lock (UpdateGate)
        {
            activeUpdate?.Cancel();
            downloads = PendingDownloads.ToArray();
        }

        // Give a cancelled transfer a chance to close and remove its temporary file.
        Task.WaitAll(downloads, TimeSpan.FromSeconds(2));
    }

    private static List<ModLoader.LoaderBase> GetDownloadLoaders(UpdatesWrapperModel source, VersionDataModel version,
        string output, CancellationToken token = default) => version is WebsiteVersionDataModel website
        ? WebsiteSource.GetDownloadLoader(website, output, token)
        : (source == GitHubServer ? GitHubSource : GitCodeSource).GetDownloadLoader(version, output, token);

    private static void DeleteUpdateFile(string path)
    {
        try { File.Delete(path); }
        catch (IOException ex) { ModBase.Log(ex, "[Update] 清理更新文件失败"); }
        catch (UnauthorizedAccessException ex) { ModBase.Log(ex, "[Update] 清理更新文件失败"); }
    }

    public static void UpdateRestart(bool triggerRestartAndByEnd, bool triggerRestart = true)
    {
        try
        {
            lock (UpdateGate)
            {
                if (!isUpdateWaitingRestart) return;
                var fileName = StagedUpdatePath;
                if (!File.Exists(fileName))
                {
                    isUpdateWaitingRestart = false;
                    ModBase.Log("[System] 更新失败：未找到更新文件");
                    return;
                }

                var text = $"update {Process.GetCurrentProcess().Id} \"{Basics.ExecutablePath}\" \"{fileName}\" {(triggerRestart ? "true" : "false")}";
                ModBase.Log("[System] 更新程序启动，参数：" + text);
                Process.Start(new ProcessStartInfo(fileName)
                    { WindowStyle = ProcessWindowStyle.Hidden, CreateNoWindow = true, Arguments = text });
                isUpdateWaitingRestart = false;
            }

            if (triggerRestartAndByEnd)
            {
                ModMain.frmMain.EndProgram(false, true);
                ModBase.Log("[System] 已由于更新强制结束程序");
            }
        }
        catch (Win32Exception ex)
        {
            ModBase.Log(ex, "自动更新时触发 Win32 错误，疑似被拦截");
            ModMain.MyMsgBox(
                Lang.Text("Update.Error.UpdateBlockedMessage", ModBase.exePath),
                Lang.Text("Update.Error.UpdateBlocked"),
                Lang.Text("Common.Action.Confirm"),
                "",
                "",
                true);
        }
    }

    /// <summary>
    ///     确保 PathTemp 下的 Latest.exe 是最新正式版的 BCCL，它会被用于整合包打包。
    ///     如果不是，则下载一个。
    /// </summary>
    internal static void DownloadLatestBCCL(ModLoader.LoaderBase loaderToSyncProgress = null)
    {
        var remoteServer = UpdateManager.remoteServer;
        // 注意：如果要自行实现这个功能，请换用另一个文件路径，以免与官方版本冲突
        var latestBCCLPath = Path.Combine(ModBase.pathTemp, "CE-Latest.exe");
        var target = remoteServer.GetLatestVersion(UpdateChannel.stable,
            SystemInfo.IsArm64System ? UpdateArch.arm64 : UpdateArch.x64);
        if (target is null)
            throw new Exception(Lang.Text("Update.Error.UnableToGetUpdate"));
        if (!target.IsNewerThan(SemVer.Parse(BcclVersion)))
        {
            ModBase.CopyFile(Basics.ExecutablePath, latestBCCLPath);
            return;
        }
        if (File.Exists(latestBCCLPath) && (ModBase.GetFileSHA256(latestBCCLPath) ?? "") == (target.Sha256 ?? ""))
        {
            ModBase.Log("[System] 最新版 BCCL 已存在，跳过下载");
            return;
        }

        if ((ModBase.GetFileSHA256(Basics.ExecutablePath) ?? "") == (target.Sha256 ?? "")) // 正在使用的版本符合要求，直接拿来用
        {
            ModBase.CopyFile(Basics.ExecutablePath, latestBCCLPath);
            return;
        }

        var loaders = GetDownloadLoaders(remoteServer, target, latestBCCLPath);
        var loader = new ModLoader.LoaderCombo<int>(Lang.Text("Update.Task.DownloadLatestStable"), loaders);
        loader.Start();
        loader.WaitForExit();
    }

    public static ModLoader.LoaderTask<int, int> serverLoader =
        new(Lang.Text("Update.Service.Bccl"),
            _ => LoadOnlineInfo(),
            priority: ThreadPriority.BelowNormal);

    private static void LoadOnlineInfo()
    {
        ScheduleBasedOnConfig();
        AnnouncementService.Load();
    }

    private static void ScheduleBasedOnConfig()
    {
        switch (Config.Update.UpdateMode)
        {
            case LauncherAutoUpdateBehavior.DownloadAndInstall:
                ModBase.Log("[Update] 更新设置: 自动下载并安装更新");
                UpdateStart(UpdateEnums.UpdateType.Silent);
                break;
            case LauncherAutoUpdateBehavior.DownloadAndAnnounce:
                ModBase.Log("[Update] 更新设置: 自动下载并提示更新");
                UpdateStart(UpdateEnums.UpdateType.DownloadAndPrompt);
                break;
            case LauncherAutoUpdateBehavior.AnnounceOnly:
                ModBase.Log("[Update] 更新设置: 提示更新");
                UpdateStart(UpdateEnums.UpdateType.PromptOnly);
                break;
            default:
                ModBase.Log("[Update] 更新设置: 不自动检查更新");
                return;
        }
    }

}
