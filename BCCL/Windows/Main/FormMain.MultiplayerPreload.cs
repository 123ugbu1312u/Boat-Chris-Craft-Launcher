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

    // Hovering only verifies files. The component's processes start when the page is opened.
    private void MultiplayerIntent(object sender, MouseEventArgs e) => MCTierEmbeddedSession.Current.BeginCacheCheck();
}
