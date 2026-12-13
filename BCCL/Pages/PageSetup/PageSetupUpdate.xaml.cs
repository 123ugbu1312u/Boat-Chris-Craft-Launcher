using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BCCL.Core.App;
using BCCL.Core.Utils;
using BCCL.Core.App.Localization;

namespace BCCL;

public partial class PageSetupUpdate
{
    private VersionDataModel? updateInfo;
    private bool restoringChannel;

    public PageSetupUpdate()
    {
        InitializeComponent();
        TextCurrentVersion.Text = "BCCL " + VersionNameFormat(UpdateManager.BcclVersion);
        _ = ShowDeviceInfoAsync();
        Loaded += (_, _) => Init();
    }

    private async void BtnDetectDevice_Click(object sender, MouseButtonEventArgs e)
    {
        await ShowDeviceInfoAsync(true);
    }

    private async Task ShowDeviceInfoAsync(bool refresh = false)
    {
        BtnDetectDevice.IsEnabled = false;
        TextPerformance.Text = "正在检测 Minecraft 运行表现…";
        try
        {
            var info = await MinecraftPerformance.DetectAsync(refresh);
            TextDeviceSystem.Text = info.SystemName;
            TextDeviceCpu.Text = info.Cpu;
            TextDeviceGpu.Text = info.Gpu;
            TextDeviceRam.Text = info.Ram;
            TextDeviceDisk.Text = info.Disk;
            TextPerformance.Text = $"Minecraft 运行预估  ·  {info.Rating}";
        }
        catch (Exception ex)
        {
            TextPerformance.Text = "设备检测失败，请重新检测";
            ModBase.Log(ex, "设备检测失败");
        }
        finally
        {
            BtnDetectDevice.IsEnabled = true;
        }
    }

    private void Init()
    {
        ModAnimation.AniControlEnabled += 1;
        TextMirrorCDK.Password = Config.Update.MirrorChyanKey;

        ComboSystemUpdateMode.SelectedIndex = (int)Config.Update.UpdateMode;
        ComboSystemUpdateSource.SelectedIndex = Config.Update.UpdateSource is >= 0 and <= UpdateManager.WebsiteSourceIndex
            ? Config.Update.UpdateSource : 0;
        RestoreChannel();

        ModAnimation.AniControlEnabled -= 1;
        CheckUpdate();
    }

    private int checkRequestId;
    private int buttonRefreshId;

    public async void CheckUpdate()
    {
        var requestId = ++checkRequestId;
        var (source, channel, arch) = UpdateManager.GetUpdateSelection();
        updateInfo = null;
        ModBase.Log("[Update] 开始检查更新");
        CardUpdate.Visibility = Visibility.Collapsed;
        CardCheck.Visibility = Visibility.Visible;
        TextCurrentDesc.Text = Lang.Text("Setup.Update.Checking");
        BtnCheckAgain.IsEnabled = false;

        try
        {
            var release = await Task.Run(() => source.GetLatestVersion(channel, arch));
            if (requestId != checkRequestId) return;
            if (release.UnavailableReason is { } reason)
            {
                TextCurrentDesc.Text = reason;
                return;
            }

            if (!release.IsNewerThan(SemVer.Parse(UpdateManager.BcclVersion)))
            {
                ModBase.Log("[Update] 已是最新版本");
                TextCurrentDesc.Text = Lang.Text("Setup.Update.Latest");
                return;
            }

            ModBase.Log("[Update] 有可用的新版本");
            updateInfo = release;
            TextUpdateName.Text = "BCCL " +
                                  ((release as WebsiteVersionDataModel)?.DisplayVersion ?? VersionNameFormat(release.VersionName));
            var summary = release.Changelog.Between("<summary>", "</summary>");
            TextChangelog.Text = release.Changelog.Contains("<summary>") && !string.IsNullOrWhiteSpace(summary) ? summary :
                string.IsNullOrWhiteSpace(release.Changelog) ? Lang.Text("Setup.Update.Changelog.Empty") : release.Changelog;
            BtnChangelogDetail.SetResourceReference(MyTextButton.TextProperty, release is WebsiteVersionDataModel
                ? "Setup.Update.Changelog.View" : "Setup.Update.Changelog.MoreInfo");
            CardUpdate.Visibility = Visibility.Visible;
            CardCheck.Visibility = Visibility.Collapsed;
            RefreshUpdateButton();
        }
        catch (Exception ex)
        {
            if (requestId != checkRequestId) return;
            TextCurrentDesc.Text = Lang.Text("Setup.Update.CheckFailed");
            ModBase.Log(ex, Lang.Text("Setup.Update.Error.NetworkFailed"), ModBase.LogLevel.Hint,
                userSummary: Lang.Text("Setup.Update.Error.NetworkFailed"));
        }
        finally
        {
            if (requestId == checkRequestId) BtnCheckAgain.IsEnabled = true;
        }
    }

    internal async void RefreshUpdateButton()
    {
        var refreshId = ++buttonRefreshId;
        var requestId = checkRequestId;
        while (refreshId == buttonRefreshId && requestId == checkRequestId && CardUpdate.Visibility == Visibility.Visible)
        {
            if (UpdateManager.updateLoader is { State: ModBase.LoadState.Loading } loader)
            {
                BtnUpdate.Text = Lang.Number(loader.Progress, "P2");
                BtnUpdate.IsEnabled = false;
                await Task.Delay(200);
                continue;
            }

            BtnUpdate.Text = Lang.Text(UpdateManager.isUpdateWaitingRestart ? "Setup.Update.RestartInstall" : "Setup.Update.Install");
            BtnUpdate.IsEnabled = true;
            return;
        }
    }

    private void BtnUpdate_Click(object sender, MouseButtonEventArgs e)
    {
        if (UpdateManager.isUpdateWaitingRestart)
        {
            UpdateManager.UpdateRestart(true);
            return;
        }

        BtnUpdate.IsEnabled = false;
        UpdateManager.UpdateStart(UpdateEnums.UpdateType.UpdateNow, updateInfo);
    }

    private void BtnChangelogDetail_Click(object sender, EventArgs e)
    {
        if (updateInfo is null)
            ModMain.MyMsgBox(Lang.Text("Setup.Update.Changelog.Unavailable"), Lang.Text("Setup.Update.Changelog.Title"));
        else if (updateInfo is WebsiteVersionDataModel)
            ModBase.OpenWebsite(UpdateManager.ReleasesUrl);
        else
            ModMain.MyMsgBoxMarkdown(updateInfo.Changelog, Lang.Text("Setup.Update.Changelog.Title"));
    }

    private void ComboSystemUpdateMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModAnimation.AniControlEnabled == 0)
            Config.Update.UpdateMode = (LauncherAutoUpdateBehavior)ComboSystemUpdateMode.SelectedIndex;
    }

    private void ComboSystemUpdateSource_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModAnimation.AniControlEnabled != 0 || ComboSystemUpdateSource.SelectedIndex < 0) return;
        UpdateManager.SetUpdateSelection(ComboSystemUpdateSource.SelectedIndex);
        RestoreChannel();
        CheckUpdate();
    }

    private void ComboSystemUpdateChannel_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (restoringChannel || !SaveSelectedChannel()) return;
        CheckUpdate();
    }

    private void UpdateChannelItem_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (ComboSystemUpdateChannel.IsDropDownOpen && ReferenceEquals(sender, ComboSystemUpdateChannel.SelectedItem))
            SaveSelectedChannel();
    }

    private void ComboSystemUpdateChannel_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ComboSystemUpdateChannel.IsDropDownOpen && e.Key == Key.Enter) SaveSelectedChannel();
    }

    private bool SaveSelectedChannel()
    {
        if (ModAnimation.AniControlEnabled != 0 || ComboSystemUpdateSource.SelectedIndex < 0 ||
            ComboSystemUpdateChannel.SelectedIndex < 0) return false;
        UpdateManager.SetUpdateSelection(ComboSystemUpdateSource.SelectedIndex, (UpdateChannel)ComboSystemUpdateChannel.SelectedIndex);
        return true;
    }

    private void RestoreChannel()
    {
        restoringChannel = true;
        ComboSystemUpdateChannel.SelectedIndex = (int)UpdateManager.GetUpdateSelection().Channel;
        restoringChannel = false;
    }

    private void TextMirrorCDK_PasswordChanged(object sender, EventArgs e)
    {
        Config.Update.MirrorChyanKey = TextMirrorCDK.Password;
    }

    private void BtnGetMirrorCDK_Click(object sender, MouseButtonEventArgs e)
    {
        ModBase.OpenWebsite("https://mirrorchyan.com/");
    }

    private void BtnChangelog_Click(object sender, MouseButtonEventArgs e)
    {
        ModBase.OpenWebsite(UpdateManager.ReleasesUrl);
    }

    public string VersionNameFormat(string str)
    {
        str = str.Replace("v", "");
        if (!str.Contains("-"))
            return $"Release {str}";
        var add = str.AfterLast("-");
        str = str.BeforeLast("-");
        var channel = add.Replace(".", " ").Replace("alpha", "Alpha").Replace("beta", "Beta").Replace("rc", "RC");
        return $"{channel} {str}";
    }

    private void BtnCheckAgain_OnClick(object sender, MouseButtonEventArgs e)
    {
        CheckUpdate();
    }
}
