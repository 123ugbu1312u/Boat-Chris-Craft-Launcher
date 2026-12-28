using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using BCCL.Core.App;
using BCCL.Multiplayer.Original;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

using BCCL.Core.App.Localization;

namespace BCCL;

public partial class PageToolsServerLauncher
{
    // The HWND-backed control reparents its browser when Workspace moves between windows.
    private WebView2? browser;
    private string? origin;
    private bool connecting;
    private long lastWrite;
    private readonly System.Windows.Threading.DispatcherTimer idleTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private static string SettingsPath => Path.Combine(Paths.RestrictedLocalData ?? Paths.SharedLocalData, "setting.server.json");
    private static string LegacySettingsPath => Path.Combine(Paths.Data, "setting.server.json");
    private bool restoreDetached = MCTierWindowPreference.Load(File.Exists(SettingsPath) ? SettingsPath : LegacySettingsPath);
    private MCTierDetachedWindow? detached;

    public PageToolsServerLauncher()
    {
        InitializeComponent();
        disabledPageAnimControls.Add(Status);
        WeakLanguageChanged.Add(this, RefreshLanguage);
        Loaded += OnLoaded;
        Unloaded += (_, _) =>
        {
            ModMain.frmMain.UpdateWorkspaceViewport();
            idleTimer.Start();
        };
        idleTimer.Tick += (_, _) => ReleaseWhenIdle();
        Workspace.Loaded += (_, _) =>
        {
            ThemeManager.AppearanceChanged += SyncTheme;
            LiquidGlassTheme.Changed += SyncTheme;
        };
        Workspace.Unloaded += (_, _) =>
        {
            ThemeManager.AppearanceChanged -= SyncTheme;
            LiquidGlassTheme.Changed -= SyncTheme;
        };
    }

    /// <summary>Closes the panel's browser after leaving; running servers stay in the daemon.</summary>
    private void ReleaseWhenIdle()
    {
        if (IsLoaded || browser == null) { idleTimer.Stop(); return; }
        // Chunked uploads run inside the page, so wait until it stops sending data.
        if (detached != null || connecting || Environment.TickCount64 - lastWrite < 120_000) return;
        idleTimer.Stop();
        PanelHost.Children.Clear();
        browser.Dispose();
        browser = null;
        origin = null;
        Overlay.Visibility = Visibility.Visible;
        ModBase.Log("[MSLX] 开服器面板空闲，已关闭", ModBase.LogLevel.Debug);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        idleTimer.Stop();
        ModMain.frmMain.UpdateWorkspaceViewport();
        if (browser == null) await ConnectAsync();
        else if (!connecting)
        {
            SyncTheme();
            RestoreWindow();
        }
    }

    private void RestoreWindow()
    {
        if (!restoreDetached || !IsLoaded || Overlay.Visibility != Visibility.Collapsed) return;
        restoreDetached = false;
        SetDetached(true);
    }

    private void ActivateWindow(object sender, RoutedEventArgs e)
    {
        detached?.BringToFront(() => browser?.Focus());
    }

    private void SetDetached(bool value)
    {
        if (!value)
        {
            detached?.Close();
            return;
        }
        if (detached != null) return;
        var window = new MCTierDetachedWindow { MinWidth = 620 };
        window.SetResourceReference(Window.TitleProperty, "Tools.Server.Window");
        window.Workspace.Padding = new Thickness(16, 14, 8, 10);
        window.Show();
        detached = window;
        Dock.Children.Remove(Workspace);
        window.Workspace.Child = Workspace;
        DetachedNotice.Visibility = Visibility.Visible;
        window.Closing += (_, _) =>
        {
            window.Workspace.Child = null;
            detached = null;
            DetachedNotice.Visibility = Visibility.Collapsed;
            Dock.Children.Add(Workspace);
            SyncWindow();
        };
        window.Closed += (_, _) =>
        {
            if (!IsLoaded) return;
            Window.GetWindow(this)?.Activate();
            browser?.Focus();
        };
        browser?.Focus();
        SyncWindow();
    }

    private void SyncWindow()
    {
        if (browser?.CoreWebView2 is not { } core || !IsPanel(core.Source)) return;
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "server-window", detached = detached != null }));
    }

    private async void RetryClick(object sender, RoutedEventArgs e) => await ConnectAsync();

    private async Task ConnectAsync()
    {
        if (connecting) return;
        connecting = true;
        Overlay.Visibility = Visibility.Visible;
        Retry.Visibility = Visibility.Collapsed;
        Status.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "Tools.Server.Opening");
        try
        {
            PanelHost.Children.Clear();
            browser?.Dispose();
            browser = new WebView2
            {
                Visibility = Visibility.Hidden,
                DefaultBackgroundColor = System.Drawing.Color.Transparent,
                CreationProperties = new CoreWebView2CreationProperties
                {
                    UserDataFolder = Path.Combine(Paths.RestrictedLocalData ?? Paths.SharedLocalData, "Cache", "MSLX")
                }
            };
            PanelHost.Children.Add(browser);
            await browser.EnsureCoreWebView2Async();
            var uri = await MslxLauncher.GetPanelUriAsync();
            origin = uri.GetLeftPart(UriPartial.Authority);
            var core = browser.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.WebResourceResponseReceived += (_, args) =>
            {
                if (args.Request.Method is not ("GET" or "HEAD" or "OPTIONS")) lastWrite = Environment.TickCount64;
            };
            core.NavigationStarting += (_, args) => args.Cancel = !IsPanel(args.Uri);
            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                if (IsPanel(args.Uri)) core.Navigate(args.Uri);
                else if (args.IsUserInitiated && Uri.TryCreate(args.Uri, UriKind.Absolute, out var link)
                         && link.Scheme is "http" or "https")
                    ModBase.OpenWebsite(link.AbsoluteUri);
            };
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            core.WebMessageReceived += (_, args) =>
            {
                if (!IsPanel(args.Source)) return;
                switch (args.WebMessageAsJson)
                {
                    case "\"ready\"":
                        SyncTheme();
                        SyncWindow();
                        ready.TrySetResult();
                        break;
                    case "\"detach\"":
                    case "\"attach\"":
                        var value = args.WebMessageAsJson == "\"detach\"";
                        Dispatcher.InvokeAsync(() =>
                        {
                            SetDetached(value);
                            MCTierWindowPreference.Save(SettingsPath, detached != null);
                        });
                        break;
                }
            };
            core.NavigationCompleted += (_, args) =>
            {
                if (args.IsSuccess || args.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
                if (!ready.TrySetException(new IOException(args.WebErrorStatus.ToString()))) ShowError();
            };
            core.ProcessFailed += (_, args) =>
            {
                if (args.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited
                    or CoreWebView2ProcessFailedKind.RenderProcessExited) ShowError();
            };
            var language = JsonSerializer.Serialize(LocalizationService.CurrentLanguage.Code);
            await core.AddScriptToExecuteOnDocumentCreatedAsync($"window.bcclLanguage = {language};");
            core.Navigate(uri.AbsoluteUri);
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
            browser.Visibility = Visibility.Visible;
            Overlay.Visibility = Visibility.Collapsed;
            RestoreWindow();
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[MSLX] 内嵌面板连接失败", ModBase.LogLevel.Debug);
            ShowError();
        }
        finally { connecting = false; }
    }

    private bool IsPanel(string url) => origin != null && url.StartsWith(origin + "/", StringComparison.Ordinal);

    private static void RefreshLanguage(PageToolsServerLauncher page) => page.SyncTheme();

    private void SyncTheme()
    {
        if (browser?.CoreWebView2 is not { } core || !IsPanel(core.Source)) return;
        var color = ((SolidColorBrush)ThemeManager.AppResources["ColorBrush3"]).Color;
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            type = "appearance", language = LocalizationService.CurrentLanguage.Code,
            mode = ThemeManager.IsDarkMode ? "dark" : "light",
            accent = $"#{color.R:X2}{color.G:X2}{color.B:X2}",
            glass = LiquidGlassTheme.WebAppearance()
        }));
    }

    private void ShowError()
    {
        if (browser != null) browser.Visibility = Visibility.Hidden;
        Overlay.Visibility = Visibility.Visible;
        Status.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "Tools.Server.Error");
        Retry.Visibility = Visibility.Visible;
    }
}
