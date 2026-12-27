using Microsoft.Extensions.Caching.Memory;
using MSLX.Daemon.Utils;
using MSLX.Daemon.Utils.ConfigUtils;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;

internal static class LauncherPipe
{
    public static async Task ServeAsync(WebApplication app)
    {
        var name = "BCCL.MSLX." + WindowsIdentity.GetCurrent().User;
        var cache = app.Services.GetRequiredService<IMemoryCache>();
        var stop = app.Lifetime.ApplicationStopping;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop);
                IdleShutdown.Touch();
                var ticket = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                var user = IConfigBase.UserList.GetUserById("system-admin")!;
                cache.Set("BROWSER_LAUNCH_" + ticket, JwtUtils.GenerateToken(user),
                    new MemoryCacheEntryOptions().SetSize(1).SetAbsoluteExpiration(TimeSpan.FromSeconds(60)));
                await using var writer = new StreamWriter(pipe);
                await writer.WriteLineAsync($"{app.Urls.Single()}/api/auth/browser-launch?token={ticket}");
            }
            catch (IOException ex)
            {
                app.Logger.LogWarning(ex, "BCCL panel pipe");
                await Task.Delay(500, stop);
            }
        }
    }
}
