namespace BCCL;

public partial class FormMain
{
    private PageMultiplayerOriginal InitializeMultiplayerWorkspace()
    {
        return multiplayerPage ??= new PageMultiplayerOriginal(MultiplayerSurface);
    }

}
