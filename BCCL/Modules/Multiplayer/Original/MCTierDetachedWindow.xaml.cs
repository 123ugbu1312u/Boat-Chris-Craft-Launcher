using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Threading;
using static BCCL.Multiplayer.Original.MCTierEmbeddedSession;

namespace BCCL.Multiplayer.Original;

internal partial class MCTierDetachedWindow : Window
{
    private bool sharing;
    private bool fullscreen;
    private WindowState restoreState;
    private Native.Rect restoreRect;

    internal MCTierDetachedWindow()
    {
        InitializeComponent();
        SetLabel(MinimizeButton, "Main.Multiplayer.Window.Minimize");
        SetLabel(CloseButton, "Common.Action.Close");
        StateChanged += (_, _) => RefreshMaximizeButton();
        RefreshMaximizeButton();
    }

    internal MCTierDetachedWindow(MCTierWindowHost owner) : this()
    {
        Workspace.Child = new MCTierWindowHost(owner);
        Activated += ModMain.frmMain.WindowStateChanged;
        Deactivated += ModMain.frmMain.WindowStateChanged;
        StateChanged += ModMain.frmMain.WindowStateChanged;
        Closed += ModMain.frmMain.WindowStateChanged;
        bool foreground = false;
        var shareTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(160), DispatcherPriority.Background,
            (_, _) =>
            {
                // WebView2 can take foreground focus without a WPF activation event.
                var active = HasWallpaperFocus;
                if (foreground != active)
                {
                    foreground = active;
                    ModMain.frmMain.WindowStateChanged(this, EventArgs.Empty);
                }
                var isSharing = owner.IsSharing;
                if (sharing == isSharing) return;
                sharing = isSharing;
                if (sharing) EnterFullscreen();
                else ExitFullscreen();
            }, Dispatcher);
        Closed += (_, _) => shareTimer.Stop();
    }

    internal MCTierWindowHost Surface => (MCTierWindowHost)Workspace.Child;

    internal bool HasWallpaperFocus
    {
        get
        {
            if (!IsVisible || WindowState == WindowState.Minimized) return false;
            if (IsActive) return true;
            var foreground = Native.GetForegroundWindow();
            return foreground != 0 && Native.GetAncestor(foreground, 2) == new WindowInteropHelper(this).Handle;
        }
    }

    internal void BringToFront(Action restoreFocus)
    {
        // Finish the launcher's click before transferring focus. Keep fullscreen sharing pinned.
        Dispatcher.InvokeAsync(() =>
        {
            if (!IsVisible) return;
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            if (!Topmost)
            {
                Topmost = true;
                Topmost = false;
            }
            Activate();
            restoreFocus();
        }, DispatcherPriority.Input);
    }

    private static void SetLabel(FrameworkElement button, string key)
    {
        button.SetResourceReference(FrameworkElement.ToolTipProperty, key);
        button.SetResourceReference(AutomationProperties.NameProperty, key);
    }

    private void RefreshMaximizeButton()
    {
        var restore = fullscreen || WindowState == WindowState.Maximized;
        MaximizeButton.Content = FindResource(restore ? "RestoreGlyph" : "MaximizeGlyph");
        SetLabel(MaximizeButton, restore ? "Main.Multiplayer.Window.Restore" : "Main.Multiplayer.Window.Maximize");
    }

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        ExitFullscreen();
        WindowState = WindowState.Minimized;
    }

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        if (fullscreen) ExitFullscreen();
        else WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void EnterFullscreen()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (handle == 0 || !GetMonitorInfo(MonitorFromWindow(handle, 2), ref info)) return;
        restoreState = WindowState;
        WindowState = WindowState.Normal;
        if (!Native.GetWindowRect(handle, out restoreRect))
        {
            WindowState = restoreState;
            return;
        }
        fullscreen = true;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        Place(handle, info.Screen);
        RefreshMaximizeButton();
    }

    private void ExitFullscreen()
    {
        if (!fullscreen) return;
        fullscreen = false;
        ResizeMode = ResizeMode.CanResize;
        Topmost = false;
        Place(new WindowInteropHelper(this).Handle, restoreRect);
        WindowState = restoreState;
        RefreshMaximizeButton();
    }

    private static void Place(nint handle, Native.Rect rect) =>
        Native.SetWindowPos(handle, 0, rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, 0x14);

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal int Size;
        internal Native.Rect Screen;
        internal Native.Rect Work;
        internal uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
}
