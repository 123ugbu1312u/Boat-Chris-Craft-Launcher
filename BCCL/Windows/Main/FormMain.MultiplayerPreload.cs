using System.Windows.Input;
using BCCL.Core.App.Essentials;
using BCCL.Core.App.IoC;
using BCCL.Multiplayer.Original;

namespace BCCL;

public partial class FormMain
{
    private PageMultiplayerOriginal InitializeMultiplayerWorkspace()
    {
        return multiplayerPage ??= new PageMultiplayerOriginal(MultiplayerSurface, ReturnMultiplayerToLauncher);
    }

    private void ReturnMultiplayerToLauncher()
    {
        if (closeRequested || Lifecycle.HasShutdownStarted) return;
        if (Hidden) Hidden = false;
        else if (WindowState == System.Windows.WindowState.Minimized) WindowState = System.Windows.WindowState.Normal;
        PageChange(PageType.Multiplayer);
        Activate();
    }

    private void MultiplayerIntent(object sender, MouseEventArgs e) => MCTierEmbeddedSession.Current.BeginCacheCheck();

    private void PreloadMultiplayerWorkspace()
    {
        if (closeRequested || Lifecycle.HasShutdownStarted || SingleInstanceService.IsAdditionalWindow || multiplayerPage is not null ||
            !MCTierPrerequisites.HasWebView2()) return;

        ModBase.Log("[Multiplayer] 开始后台预加载联机界面", ModBase.LogLevel.Debug);
        _ = InitializeMultiplayerWorkspace().PrepareAsync();
    }
}
