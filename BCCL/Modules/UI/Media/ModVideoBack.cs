namespace BCCL;

public static class ModVideoBack
{
    public static bool isMinimized = false; // 窗口是否被最小化
    public static bool inBackground = false; // 窗口是否在其他窗口后面
    internal static bool IsPlaying => !isMinimized && !inBackground && (!IsGaming || ForcePlay);

    // Only the detached WebView needs to decode while the launcher is minimized.
    private static readonly System.Diagnostics.Stopwatch detachedClock = new();
    private static TimeSpan detachedStart, loopLength;
    internal static TimeSpan Position => detachedClock.IsRunning
        ? TimeSpan.FromTicks((detachedStart + detachedClock.Elapsed).Ticks % loopLength.Ticks)
        : ModMain.frmMain?.VideoBack.Position ?? TimeSpan.Zero;

    internal static void SyncPlayback()
    {
        if (ModMain.frmMain is not { } form) return;
        var video = form.VideoBack;
        if (video.Source is null) return;
        if (IsPlaying && form.WindowState == System.Windows.WindowState.Minimized &&
            video.NaturalDuration.HasTimeSpan && video.NaturalDuration.TimeSpan > TimeSpan.Zero)
        {
            if (detachedClock.IsRunning) return;
            video.Pause();
            detachedStart = video.Position;
            loopLength = video.NaturalDuration.TimeSpan;
            detachedClock.Restart();
            return;
        }
        if (detachedClock.IsRunning)
        {
            var position = Position;
            detachedClock.Reset();
            video.Position = position;
        }
        if (IsPlaying) video.Play();
        else video.Pause();
    }

    public static bool IsGaming // 判断用户是否在游戏中
    {
        get => field;
        set
        {
            if (field != value)
            {
                field = value;
                GamingStateChanged?.Invoke(null, new BooleanEventArgs(value));
            }
        }
    }

    public static bool ForcePlay // 判断是否强行播放
    {
        get => field;
        set
        {
            if (field != value)
            {
                field = value;
                ForcePlayChanged?.Invoke(null, new BooleanEventArgs(value));
            }
        }
    }

    public static event EventHandler<BooleanEventArgs>? GamingStateChanged;
    public static event EventHandler<BooleanEventArgs>? ForcePlayChanged;

    public static void OnGamingStateChanged(object sender, BooleanEventArgs e) // 用户是否在游戏中 事件
    {
        ModBase.RunInUi(() =>
        {
            if (IsGaming)
            {
                if (ForcePlay)
                {
                    if (ModMain.frmSetupUI is not null) ModMain.frmSetupUI.BtnBackgroundRefresh.IsEnabled = true;
                }
                else if (ModMain.frmSetupUI is not null)
                {
                    ModMain.frmSetupUI.BtnBackgroundRefresh.IsEnabled = false;
                }
            }
            else if (ModMain.frmSetupUI is not null)
            {
                ModMain.frmSetupUI.BtnBackgroundRefresh.IsEnabled = true;
            }
        });
    }

    public static void OnForcePlayChanged(object sender, BooleanEventArgs e) // 是否强行播放 事件
    {
        ModBase.RunInUi(() =>
        {
            if (IsGaming)
            {
                if (ForcePlay)
                {
                    if (ModMain.frmSetupUI is not null) ModMain.frmSetupUI.BtnBackgroundRefresh.IsEnabled = true;
                }
                else if (ModMain.frmSetupUI is not null)
                {
                    ModMain.frmSetupUI.BtnBackgroundRefresh.IsEnabled = false;
                }
            }
            else if (ModMain.frmSetupUI is not null)
            {
                ModMain.frmSetupUI.BtnBackgroundRefresh.IsEnabled = true;
            }
        });
    }

    /// <summary>
    ///     尝试开始视频背景播放
    /// </summary>
    public static void VideoPlay()
    {
        ModBase.RunInUi(() =>
        {
            if (ModMain.frmMain.VideoBack.Source is not null && !isMinimized && !inBackground)
                if (!IsGaming || ForcePlay)
                    try
                    {
                        SyncPlayback();
                        GlassBackdrop.Invalidate();
                        ModBase.Log("[UI] 已开始视频背景播放");
                    }
                    catch (Exception ex)
                    {
                        ModBase.Log(ex, "[UI] 开始视频背景播放失败");
                    }
        });
    }

    /// <summary>
    ///     尝试停止视频背景播放
    /// </summary>
    public static void VideoStop()
    {
        ModBase.RunInUi(() =>
        {
            try
            {
                VideoWallpaper.ClearRequest();
                detachedClock.Reset();
                ModMain.frmMain.VideoBack.Source = null;
                ModMain.frmMain.VideoBack.Stop();
                ModMain.frmMain.VideoBack.Position = TimeSpan.Zero;
                ModBase.Log("[UI] 已停止视频背景播放");
            }
            catch (Exception ex)
            {
                ModBase.Log(ex, "[UI] 停止视频背景播放失败");
            }
        });
    }

    /// <summary>
    ///     尝试暂停视频背景播放
    /// </summary>
    public static void VideoPause()
    {
        // 窗口最小化后暂停
        // 游戏启动后暂停
        ModBase.RunInUi(() =>
        {
            if (isMinimized || inBackground)
            {
                if (ModMain.frmMain.VideoBack.Source is not null)
                    try
                    {
                        SyncPlayback();
                        GlassBackdrop.Invalidate();
                        ModBase.Log("[UI] 已暂停视频背景播放");
                    }
                    catch (Exception ex)
                    {
                        ModBase.Log(ex, "[UI] 暂停视频背景播放失败");
                    }
            }
            else if (ForcePlay)
            {
            }
            else if (ModMain.frmMain.VideoBack.Source is not null)
            {
                try
                {
                    if (ModMain.frmSetupUI is not null) ModMain.frmSetupUI.BtnBackgroundRefresh.IsEnabled = false;
                    SyncPlayback();
                    GlassBackdrop.Invalidate();
                    ModBase.Log("[UI] 已暂停视频背景播放");
                }
                catch (Exception ex)
                {
                    ModBase.Log(ex, "[UI] 暂停视频背景播放失败");
                }
            }
        });
    }

    public class BooleanEventArgs : EventArgs
    {
        public BooleanEventArgs(bool value)
        {
            Value = value;
        }

        public bool Value { get; set; }
    }
}
