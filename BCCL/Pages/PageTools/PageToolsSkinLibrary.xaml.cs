using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BCCL.Core.App;
using BCCL.Core.App.Localization;
using BCCL.Core.UI;

namespace BCCL;

public partial class PageToolsSkinLibrary
{
    private const string LittleSkin = "https://littleskin.cn";
    private const double CardWidth = 148;
    private const double RowHeight = 162;

    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
        MaxResponseContentBufferSize = 4 * 1024 * 1024
    };

    private static readonly SemaphoreSlim PreviewSlots = new(6);
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    private readonly List<Skin> skins = [];
    private readonly HashSet<int> seen = [];
    private readonly ObservableCollection<SkinRow> rows = [];
    private int columns;
    private int nextPage = 1;
    private int skinLimit;
    private bool hasMore = true;
    private bool loading;
    private bool failed;
    private bool saving;

    private bool CanLoadMore => hasMore && skins.Count < skinLimit;

    public PageToolsSkinLibrary()
    {
        InitializeComponent();
        SkinRows.ItemsSource = rows;
        disabledPageAnimControls.Add(Status);
    }

    private void OpenWebsite(object sender, RoutedEventArgs e) =>
        ModBase.OpenWebsite("https://bccl.dpdns.org/Tools/skins/");

    private async void SaveSkinClick(object sender, RoutedEventArgs e)
    {
        if (saving || sender is not Button { DataContext: Skin skin })
            return;

        saving = true;
        try
        {
            var name = string.Join("_", skin.Name.Split(Path.GetInvalidFileNameChars())).Trim().TrimEnd('.');
            if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                name = name[..^4].TrimEnd(' ', '.');
            var defaultName = name.Length is > 0 and <= 100
                ? $"LittleSkin-{skin.Id}-{name}.png"
                : $"LittleSkin-{skin.Id}.png";
            var path = SystemDialogs.SelectSaveFile(Lang.Text("Launch.Skin.SaveDialog.Title"), defaultName,
                Lang.Text("Launch.Skin.SaveDialog.Filter"));
            if (path.Length == 0)
                return;

            HintService.Hint(Lang.Text("Launch.Skin.Fetching"));
            await SaveOriginalAsync(skin.Id, path);
            HintService.Hint(Lang.Text("Launch.Skin.SaveSuccess"), HintType.Success);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or
                                   OperationCanceledException or ArgumentException or FileFormatException)
        {
            ModBase.Log(ex, $"[LittleSkin] 无法保存原始皮肤 {skin.Id}", ModBase.LogLevel.Debug);
            HintService.Hint(Lang.Text("Launch.Skin.Save.Error"), HintType.Error);
        }
        finally
        {
            saving = false;
        }
    }

    private static async Task SaveOriginalAsync(int id, string path)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var response = await Client.GetAsync($"{LittleSkin}/raw/{id}", HttpCompletionOption.ResponseHeadersRead,
            timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var signature = new byte[PngSignature.Length];
        await source.ReadExactlyAsync(signature, timeout.Token).ConfigureAwait(false);
        if (!signature.AsSpan().SequenceEqual(PngSignature))
            throw new FileFormatException("LittleSkin did not return a PNG.");

        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".bccl-{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            await using (var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             bufferSize: 8192, useAsync: true))
            {
                created = true;
                await target.WriteAsync(signature, timeout.Token).ConfigureAwait(false);
                await source.CopyToAsync(target, timeout.Token).ConfigureAwait(false);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (created)
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    ModBase.Log(ex, "[LittleSkin] 无法清理皮肤下载临时文件", ModBase.LogLevel.Debug);
                }
            }
        }
    }

    private void ScrollLoaded(object sender, RoutedEventArgs e)
    {
        PanScroll = (MyScrollViewer)sender;
        UpdateViewport(PanScroll);
    }

    private void ViewportChanged(object sender, ScrollChangedEventArgs e) =>
        UpdateViewport((MyScrollViewer)sender);

    private void UpdateViewport(MyScrollViewer scroll)
    {
        var width = scroll.ActualWidth - scroll.Padding.Left - scroll.Padding.Right;
        if (!IsLoaded || width <= 0 || scroll.ViewportHeight <= 0)
            return;

        var limit = Math.Clamp(Config.Tool.SkinLibraryLimit, Config.MinimumSkinLibraryLimit, Config.MaximumSkinLibraryLimit);
        var limitChanged = limit != skinLimit;
        if (limitChanged)
        {
            skinLimit = limit;
            failed = false;
            RefreshListStatus();
        }
        var newColumns = Math.Max(1, (int)(width / CardWidth));
        if (columns != newColumns || limitChanged)
        {
            columns = newColumns;
            rows.Clear();
            AppendRows(0);
        }

        // A wheel notch covers about a third of the current viewport.
        scroll.DeltaMult = Math.Max(RowHeight / 2, scroll.ViewportHeight / 3) / 120;
        if (!loading && !failed && CanLoadMore &&
            scroll.ScrollableHeight - scroll.VerticalOffset <= scroll.ViewportHeight / 2)
            _ = LoadNextPageAsync(scroll);
    }

    private void AppendRows(int firstSkin)
    {
        var count = Math.Min(skins.Count, skinLimit);
        for (var i = firstSkin; i < count; i++)
        {
            if (i % columns == 0)
            {
                rows.Add(new SkinRow(columns) { Skins = { skins[i] } });
                continue;
            }
            rows[^1].Skins.Add(skins[i]);
        }
    }

    private async void RetryClick(object sender, RoutedEventArgs e)
    {
        if (!loading && CanLoadMore)
            await LoadNextPageAsync(PanScroll);
    }

    private async Task LoadNextPageAsync(MyScrollViewer scroll)
    {
        loading = true;
        failed = false;
        RefreshListStatus();

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{LittleSkin}/skinlib/list?filter=skin&sort=likes&page={nextPage}");
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await Client.SendAsync(request);
            response.EnsureSuccessStatusCode();
            using var content = await response.Content.ReadAsStreamAsync();
            var page = await JsonSerializer.DeserializeAsync<SkinPage>(content);
            if (page?.Data is null || page.PageNumber != nextPage)
                throw new JsonException("Invalid LittleSkin page.");

            var firstSkin = skins.Count;
            foreach (var item in page.Data)
            {
                if (item is { Id: > 0, Public: true, Type: "steve" or "alex" } && seen.Add(item.Id))
                    skins.Add(new Skin(item.Id, item.Name ?? "", item.Type == "alex" ? "Alex" : "Steve"));
            }
            AppendRows(firstSkin);
            nextPage++;
            hasMore = !string.IsNullOrEmpty(page.NextPage);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or JsonException)
        {
            failed = true;
            ModBase.Log(ex, "[LittleSkin] 皮肤列表加载失败", ModBase.LogLevel.Debug);
        }
        finally
        {
            loading = false;
            RefreshListStatus();
        }

        // Also continue if the server page was too short to change the viewport extent.
        if (CanLoadMore && !failed)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () => UpdateViewport(scroll));
    }

    private void RefreshListStatus()
    {
        Retry.Visibility = CanLoadMore && failed ? Visibility.Visible : Visibility.Collapsed;
        string? resource = null;
        if (CanLoadMore)
            resource = loading ? "Tools.Skins.Loading" : failed ? "Tools.Skins.LoadFailed" : null;
        else if (!hasMore && skins.Count <= skinLimit)
            resource = skins.Count == 0 ? "Tools.Skins.Empty" : "Tools.Skins.End";
        SetStatus(resource);
    }

    private void SetStatus(string? resource)
    {
        Status.Visibility = resource is null ? Visibility.Collapsed : Visibility.Visible;
        if (resource is not null)
            Status.SetResourceReference(TextBlock.TextProperty, resource);
    }

    private async void PreviewLoaded(object sender, RoutedEventArgs e)
    {
        var image = (Image)sender;
        if (image.DataContext is not Skin skin)
            return;

        if (skin.Preview?.TryGetTarget(out var cached) == true)
        {
            image.Source = cached;
            return;
        }

        using var load = new CancellationTokenSource();
        image.Tag = load;
        try
        {
            var bitmap = await FetchPreviewAsync(skin.Id, load.Token);
            if (!load.IsCancellationRequested)
            {
                skin.Preview = new WeakReference<BitmapSource>(bitmap);
                image.Source = bitmap;
            }
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or
                                   FileFormatException or NotSupportedException or InvalidOperationException)
        {
            ModBase.Log(ex, $"[LittleSkin] 无法显示皮肤缩略图 {skin.Id}", ModBase.LogLevel.Debug);
        }
        finally
        {
            if (ReferenceEquals(image.Tag, load))
                image.Tag = null;
        }
    }

    private void PreviewUnloaded(object sender, RoutedEventArgs e)
    {
        var image = (Image)sender;
        (image.Tag as CancellationTokenSource)?.Cancel();
        image.Source = null;
    }

    private static async Task<BitmapSource> FetchPreviewAsync(int id, CancellationToken cancellationToken)
    {
        await PreviewSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var preview = await Client.GetByteArrayAsync($"{LittleSkin}/preview/{id}", cancellationToken).ConfigureAwait(false);
            using var stream = new MemoryStream(preview);
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.StreamSource = stream;
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelHeight = 192;
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception ex) when (ex is NotSupportedException or FileFormatException)
            {
                // Older Windows installations can lack a WebP decoder.
                var png = await Client.GetByteArrayAsync($"{LittleSkin}/raw/{id}", cancellationToken).ConfigureAwait(false);
                using var texture = new MemoryStream(png);
                var skin = BitmapFrame.Create(texture, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                var scale = skin.PixelWidth / 64;
                if (scale < 1 || skin.PixelWidth % 64 != 0 || (skin.PixelHeight != 32 * scale && skin.PixelHeight != 64 * scale))
                    throw new FileFormatException("Invalid LittleSkin texture dimensions.");
                var face = new CroppedBitmap(skin, new Int32Rect(8 * scale, 8 * scale, 8 * scale, 8 * scale));
                face.Freeze();
                return face;
            }
        }
        finally
        {
            PreviewSlots.Release();
        }
    }

    private sealed record Skin(int Id, string Name, string Model)
    {
        public WeakReference<BitmapSource>? Preview { get; set; }
    }

    private sealed record SkinRow(int Columns)
    {
        public ObservableCollection<Skin> Skins { get; } = [];
    }

    private sealed record SkinPage(
        [property: JsonPropertyName("current_page")] int PageNumber,
        [property: JsonPropertyName("next_page_url")] string? NextPage,
        [property: JsonPropertyName("data")] ListedSkin?[]? Data);

    private sealed record ListedSkin(
        [property: JsonPropertyName("tid")] int Id,
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("type")] string? Type,
        [property: JsonPropertyName("public")] bool Public);
}
