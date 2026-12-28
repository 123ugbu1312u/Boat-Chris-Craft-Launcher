using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BCCL.Core.App.IoC;
using BCCL.Core.App.Localization;
using BCCL.Multiplayer.Original;

namespace BCCL;

/// <summary>Page lifecycle and inline errors; the native surface stays in the main window.</summary>
public sealed class PageMultiplayerOriginal : MyPageRight
{
    private readonly Border surface;
    private readonly Action returnToLauncher;
    private readonly Grid placeholder = new();
    private readonly StackPanel status = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 560, Margin = new Thickness(28) };
    private readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) };
    private readonly Button retry = new() { Visibility = Visibility.Collapsed, Padding = new Thickness(18, 7, 18, 7), HorizontalAlignment = HorizontalAlignment.Center };
    private MCTierWindowHost? host;
    private MCTierDetachedWindow? detachedWindow;
    private Task? preparation;
    private Task? releasing;
    private readonly DispatcherTimer idleTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
    private bool active;
    private bool restoreDetached = MCTierWindowPreference.Load();
    private string? lastHostError;

    internal PageMultiplayerOriginal(Border surface, Action returnToLauncher)
    {
        this.surface = surface;
        this.returnToLauncher = returnToLauncher;
        Child = placeholder;
        placeholder.Children.Add(status);
        status.Children.Add(message);
        retry.SetResourceReference(ContentControl.ContentProperty, "Multiplayer.Reopen");
        status.Children.Add(retry);
        disabledPageAnimControls.Add(message);
        retry.Click += async (_, _) => await PrepareAsync(force: true);
        PageExit += () => SetWorkspaceActive(false);
        idleTimer.Tick += (_, _) => ReleaseWhenIdle();
    }

    internal void SetWorkspaceActive(bool value)
    {
        active = value;
        surface.IsHitTestVisible = value && detachedWindow is null;
        host?.SetWorkspaceActive(value && lastHostError == null);
        if (value)
        {
            idleTimer.Stop();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(MCTierAppearance.Publish));
            RestoreDetachedWhenReady();
        }
        else if (host is not null) idleTimer.Start();
    }

    private void ReleaseWhenIdle()
    {
        if (active || host is null || Lifecycle.HasShutdownStarted) { idleTimer.Stop(); return; }
        // Keep checking: a room can end while another page is open.
        if (detachedWindow is not null || preparation is { IsCompleted: false } ||
            !MCTierEmbeddedSession.Current.IsIdle) return;
        idleTimer.Stop();
        preparation = null;
        releasing = ReleaseAsync(host);
    }

    private async Task ReleaseAsync(MCTierWindowHost idleHost)
    {
        idleHost.StopPreparing();
        host = null;
        try { await MCTierEmbeddedSession.Current.StopIdleAsync(); }
        catch (Exception error) { ModBase.Log(error, "[Multiplayer] 空闲退出失败", ModBase.LogLevel.Debug); }
        if (ReferenceEquals(surface.Child, idleHost)) surface.Child = null;
        idleHost.Dispose();
    }

    private void RestoreDetachedWhenReady()
    {
        if (!restoreDetached || !active || host is not { HasPreparedFrame: true } owner || lastHostError is not null)
            return;

        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (!restoreDetached || !active || host != owner || !owner.HasPreparedFrame || lastHostError is not null)
                return;
            restoreDetached = false;
            SetDetached(owner, true);
        }));
    }

    private bool SetDetached(MCTierWindowHost owner, bool detach)
    {
        if (host != owner) return false;
        if (!detach)
        {
            detachedWindow?.Close();
            return detachedWindow is null;
        }
        if (detachedWindow is not null) return true;
        var window = new MCTierDetachedWindow(owner);
        window.Show();
        window.UpdateLayout();
        if (!owner.SetDetachedSurface(window.Surface))
        {
            window.Close();
            return false;
        }
        detachedWindow = window;
        surface.IsHitTestVisible = false;
        message.SetResourceReference(TextBlock.TextProperty, "Main.Multiplayer.Detached");
        var showWindow = new Button
        {
            Style = (Style)FindResource("LauncherActionButton"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(22, 10, 22, 10),
            MinHeight = 40
        };
        showWindow.SetResourceReference(ContentControl.ContentProperty, "Main.Multiplayer.ShowWindow");
        showWindow.Click += (_, _) => window.BringToFront(window.Surface.RestoreInputFocus);
        status.Children.Add(showWindow);
        status.Visibility = Visibility.Visible;
        window.Closing += (_, args) => args.Cancel = !owner.SetDetachedSurface(null);
        window.Closed += (_, _) =>
        {
            detachedWindow = null;
            status.Children.Remove(showWindow);
            surface.IsHitTestVisible = active;
            if (lastHostError is null) status.Visibility = Visibility.Hidden;
            returnToLauncher();
            owner.RestoreInputFocus();
        };
        window.Activate();
        window.Surface.RestoreInputFocus();
        return true;
    }

    internal Task PrepareAsync(bool force = false)
    {
        if (preparation is { IsCompleted: false } ||
            (!force && preparation != null && lastHostError == null)) return preparation;
        return preparation = OpenAsync();
    }

    private async Task OpenAsync()
    {
        message.SetResourceReference(TextBlock.TextProperty, "Main.Multiplayer.Preparing");
        if (releasing is { IsCompleted: false }) await releasing;
        if (host != null) { surface.Child = null; host.Dispose(); }
        lastHostError = null;
        status.Visibility = Visibility.Visible;
        retry.Visibility = Visibility.Collapsed;
        var nextHost = new MCTierWindowHost();
        nextHost.SizeChanged += (_, _) => ModMain.frmMain.UpdateMultiplayerClip();
        host = nextHost;
        nextHost.DetachRequested += value =>
        {
            restoreDetached = false;
            if (SetDetached(nextHost, value)) MCTierWindowPreference.Save(value);
        };
        nextHost.StatusChanged += error =>
        {
            if (host != nextHost) return;
            if (error != null && error != lastHostError)
                ModBase.Log("[Multiplayer] " + error, ModBase.LogLevel.Debug);
            lastHostError = error;
            // Retain the measured placeholder during the native-window handoff.
            status.Visibility = error == null && detachedWindow is null ? Visibility.Hidden : Visibility.Visible;
            nextHost.SetWorkspaceActive(active && error == null);
            if (error != null) message.Text = error;
            retry.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
            if (error != null) detachedWindow?.Close();
        };
        try
        {
            // A permanent, measured host is connected before the process starts.
            surface.Child = nextHost;
            ModBase.Log("[Multiplayer] 开始准备联机界面", ModBase.LogLevel.Debug);
            await MCTierEmbeddedSession.Current.EnsureReadyAsync(new Progress<string>(text => message.Text = text));
            await nextHost.PrepareFrameAsync();
            if (active && ModMain.frmMain.VideoBack.Source is not null) MCTierAppearance.Publish();
            ModBase.Log("[Multiplayer] 联机界面首帧已绘制", ModBase.LogLevel.Debug);
            RestoreDetachedWhenReady();
        }
        catch (OperationCanceledException)
        {
            nextHost.StopPreparing();
            lastHostError = Lang.Text("Multiplayer.OfflineHint");
            message.SetResourceReference(TextBlock.TextProperty, "Multiplayer.OfflineHint");
            retry.Visibility = Visibility.Visible;
        }
        catch (Exception error)
        {
            nextHost.StopPreparing();
            ModBase.Log(error, "[Multiplayer] 联机组件准备失败", ModBase.LogLevel.Debug);
            lastHostError = error.Message;
            message.Text = Lang.Text("Multiplayer.PrepareError") + error.Message;
            retry.Visibility = Visibility.Visible;
            status.Visibility = Visibility.Visible;
        }
    }
}
