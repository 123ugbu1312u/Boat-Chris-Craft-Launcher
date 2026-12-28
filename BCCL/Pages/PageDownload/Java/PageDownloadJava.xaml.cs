using System.IO;
using System.Windows;
using Microsoft.Win32;
using BCCL.JavaDownloads;

using BCCL.Core.App.Localization;

namespace BCCL;

public partial class PageDownloadJava
{
    private CancellationTokenSource? operation;
    private bool initialized;

    public PageDownloadJava()
    {
        InitializeComponent();
        Loaded += (_, _) => { if (!initialized) RefreshCatalog(); };
    }

    private void Refresh_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => RefreshCatalog();
    private void Cancel_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => operation?.Cancel();

    public async void RefreshCatalog()
    {
        if (operation is not null) return;
        initialized = true;
        using var cancellation = new CancellationTokenSource();
        operation = cancellation;
        RefreshButton.IsEnabled = false;
        Status.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "Download.Jdk.Refreshing");
        try
        {
            var versions = await JavaDownloadService.GetVersionsAsync(cancellation.Token);
            Versions.Children.Clear();
            foreach (var version in versions)
            {
                var item = new MyListItem { Title = $"Java {version}", Height = 42, Type = MyListItem.CheckType.Clickable, SvgIcon = "lucide/coffee" };
                item.Click += (_, _) => Install(version);
                Versions.Children.Add(item);
            }
            Status.Text = "";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { operation = null; RefreshButton.IsEnabled = true; }
    }

    private async void Install(int version)
    {
        if (operation is not null) return;
        var folder = new OpenFolderDialog { Title = Lang.Text("Download.Jdk.Location", version), Multiselect = false };
        if (folder.ShowDialog() != true) return;
        var destination = Path.Combine(folder.FolderName, $"Java{version}");
        if (Directory.Exists(destination) || File.Exists(destination))
        {
            ModMain.MyMsgBox(Lang.Text("Download.Jdk.Exists", destination), Lang.Text("Download.Jdk.Unable"));
            return;
        }
        var choice = ModMain.MyMsgBox(Lang.Text("Download.Jdk.Provider", version, destination), Lang.Text("Download.Jdk.Confirm"), Lang.Text("Download.Jdk.Default"), "OpenJDK", Lang.Text("Common.Action.Cancel"));
        if (choice is not (1 or 2)) return;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(60));
        operation = cancellation;
        RefreshButton.IsEnabled = false;
        Versions.IsEnabled = false;
        CancelButton.Visibility = Visibility.Visible;
        try
        {
            JavaPackage package;
            Status.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "Download.Jdk.Fetching");
            try { package = await JavaDownloadService.ResolveAsync(version, choice == 1 ? JavaVendor.Oracle : JavaVendor.OpenJdk, cancellation.Token); }
            catch (OracleDownloadUnavailableException ex)
            {
                var fallback = ModMain.MyMsgBox(ex.Message, Lang.Text("Download.Jdk.Oracle"), Lang.Text("Download.Jdk.Fallback"), Lang.Text("Download.Jdk.Website"), Lang.Text("Common.Action.Cancel"));
                if (fallback == 2) { ModBase.OpenWebsite(JavaDownloadService.OraclePage); Status.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "Download.Jdk.Opened"); return; }
                if (fallback != 1) { Status.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "Download.Jdk.Cancelled"); return; }
                package = await JavaDownloadService.ResolveAsync(version, JavaVendor.OpenJdk, cancellation.Token);
            }
            await JavaDownloadService.InstallAsync(package, destination, new Progress<string>(message => Status.Text = message), cancellation.Token);
            try
            {
                await Task.Run(() =>
                {
                    if (ModJava.Javas.AddOrGet(Path.Combine(destination, "bin", "java.exe")) is null)
                        throw new InvalidOperationException(Lang.Text("Download.Jdk.Undetected"));
                    ModJava.Javas.SaveConfig();
                });
                Status.Text = Lang.Text("Download.Jdk.Installed", version, destination);
            }
            catch (Exception ex) { Status.Text = Lang.Text("Download.Jdk.Manual", destination, ex.Message); }
        }
        catch (OperationCanceledException) { Status.Text = Lang.Text("Download.Jdk.Timeout"); }
        catch (Exception ex) { Status.Text = Lang.Text("Download.Jdk.Failed") + ex.Message; ModBase.Log(ex, "Java 下载失败"); }
        finally { operation = null; RefreshButton.IsEnabled = true; Versions.IsEnabled = true; CancelButton.Visibility = Visibility.Collapsed; }
    }
}
