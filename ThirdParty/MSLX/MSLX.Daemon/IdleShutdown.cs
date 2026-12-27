using MSLX.Daemon.Services;
using MSLX.Daemon.Services.InstanceServices;
using MSLX.Daemon.Services.NodeServices;
using MSLX.Daemon.Services.PluginsService;
using MSLX.Daemon.Utils.BackgroundTasks;
using MSLX.Daemon.Utils.ConfigUtils;

/// <summary>Exits the embedded daemon once no panel is open and it has nothing left to do.</summary>
internal static class IdleShutdown
{
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(60);
    private static int activeRequests;
    private static long lastActive = Environment.TickCount64;

    internal static void Touch() => Volatile.Write(ref lastActive, Environment.TickCount64);

    // An open panel holds a SignalR connection, which counts as one long request.
    public static void Track(WebApplication app) => app.Use(async (context, next) =>
    {
        Interlocked.Increment(ref activeRequests);
        try { await next(context); }
        finally
        {
            Touch();
            Interlocked.Decrement(ref activeRequests);
        }
    });

    public static async Task WatchAsync(WebApplication app)
    {
        var stop = app.Lifetime.ApplicationStopping;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                if (IsBusy(app)) Touch();
                else if (Environment.TickCount64 - Volatile.Read(ref lastActive) >= Grace.TotalMilliseconds)
                {
                    app.Logger.LogInformation("没有打开的面板或运行中的任务，MSLX 自动退出");
                    app.Lifetime.StopApplication();
                    return;
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private static bool IsBusy(WebApplication app)
    {
        try
        {
            return Volatile.Read(ref activeRequests) > 0
                || app.Services.GetRequiredService<InstanceStateStore>().HasAnyActive
                || app.Services.GetRequiredService<BackgroundTaskManager>().HasUnfinishedTasks
                || app.Services.GetRequiredService<CreationTaskTracker>().HasActiveTasks
                || IsResident(app);
        }
        catch (Exception ex)
        {
            app.Logger.LogWarning(ex, "无法判断空闲状态，继续运行");
            return true;
        }
    }

    // Keep in step with MslxLauncher.NeedsResident in the launcher.
    private static bool IsResident(WebApplication app) =>
        IConfigBase.ServerList.GetServerList().Any(server => server.RunOnStartup)
        || IConfigBase.TaskList.GetTaskList().Any(task => task.Enable)
        || NodeModeService.IsSlaveMode
        || IConfigBase.NodeList.GetAllNodes().Count > 0
        || IConfigBase.MasterNodes.GetAllMasters().Any()
        || app.Services.GetRequiredService<PluginManager>().Plugins.Count > 0;
}
