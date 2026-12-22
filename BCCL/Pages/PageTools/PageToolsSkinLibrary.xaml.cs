using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net;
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

    private const int PrefetchCount = 20;
    private const int PreviewNetworkSlots = 6;
    private const int AheadViewports = 3;
    private const int KeptViewports = 4;
    private static readonly TimeSpan ListFreshness = TimeSpan.FromHours(6);
    private static readonly TimeSpan ListMaxAge = TimeSpan.FromDays(7);
    private static readonly TimeSpan PreviewMaxAge = TimeSpan.FromDays(30);
    private static readonly string CacheFolder = Path.Combine(ModBase.pathTemp, "Cache", "LittleSkin");

    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2)
    })
    {
        Timeout = TimeSpan.FromSeconds(15),
        MaxResponseContentBufferSize = 4 * 1024 * 1024
    };

    private static readonly SemaphoreSlim PreviewSlots = new(6);
    private static readonly ConcurrentDictionary<int, Task<SkinPage>> PageRequests = new();
    private static readonly ConcurrentDictionary<int, Task<byte[]?>> Prefetches = new();
    private static int prefetchStarted;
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
    private readonly HashSet<Skin> shown = [];
    private int downloads;
    private double lastOffset;
    private int scrollDirection = 1;

    private bool CanLoadMore => hasMore && skins.Count < skinLimit;

    public PageToolsSkinLibrary()
    {
        Prefetch();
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
        // Stay a few screens ahead so fast scrolling rarely reaches the end of the loaded list.
        if (!loading && !failed && CanLoadMore &&
            scroll.ScrollableHeight - scroll.VerticalOffset <= scroll.ViewportHeight * AheadViewports)
            _ = LoadNextPageAsync(scroll);
        SchedulePreviews();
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
            var page = await GetPageAsync(nextPage);
            var firstSkin = skins.Count;
            foreach (var item in page.Data!)
            {
                if (IsListed(item) && seen.Add(item!.Id))
                    skins.Add(new Skin(skins.Count, item.Id, item.Name ?? "", item.Type == "alex" ? "Alex" : "Steve"));
            }
            AppendRows(firstSkin);
            SchedulePreviews();
            nextPage++;
            hasMore = !string.IsNullOrEmpty(page.NextPage);
            if (CanLoadMore)
                _ = PrefetchPageAsync(nextPage);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or JsonException or
                                   UnauthorizedAccessException)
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

    /// <summary>
    ///     按滚动位置调度缩略图：可见项优先，其次是滚动方向前方的若干屏，划走的排队项直接放弃。
    ///     已开始的下载不会取消，以便写入磁盘缓存并复用连接。
    /// </summary>
    private void SchedulePreviews()
    {
        var count = Math.Min(skins.Count, skinLimit);
        if (PanScroll is null || columns == 0 || count == 0)
            return;

        var offset = PanScroll.VerticalOffset;
        if (offset != lastOffset)
        {
            scrollDirection = offset > lastOffset ? 1 : -1;
            lastOffset = offset;
        }
        var viewportRows = Math.Max(1, (int)Math.Ceiling(PanScroll.ViewportHeight / RowHeight));
        var span = viewportRows * columns;
        var first = Math.Min((int)(offset / RowHeight) * columns, count - 1);
        var last = Math.Min(first + span + columns, count) - 1;

        var keepFrom = first - KeptViewports * span;
        var keepTo = last + KeptViewports * span;
        shown.RemoveWhere(skin =>
        {
            if (skin.Index >= keepFrom && skin.Index <= keepTo)
                return false;
            skin.Preview = null;
            return true;
        });

        foreach (var index in PreviewOrder(first, last, span, count))
        {
            var skin = skins[index];
            if (skin.Preview is not null)
                continue;
            if (skin.Cached?.TryGetTarget(out var bitmap) == true)
            {
                Show(skin, bitmap);
                continue;
            }
            switch (skin.State)
            {
                case PreviewState.Unknown or PreviewState.Ready:
                    _ = LoadCachedAsync(skin);
                    break;
                case PreviewState.Missing:
                case PreviewState.Failed when DateTime.UtcNow >= skin.RetryAt:
                    if (downloads < PreviewNetworkSlots)
                        _ = DownloadAsync(skin);
                    break;
            }
        }
    }

    private IEnumerable<int> PreviewOrder(int first, int last, int span, int count)
    {
        for (var i = first; i <= last; i++)
            yield return i;
        int aheadFrom, aheadTo, behindFrom, behindTo;
        if (scrollDirection > 0)
            (aheadFrom, aheadTo, behindFrom, behindTo) = (last + 1, last + AheadViewports * span, first - 1, first - span);
        else
            (aheadFrom, aheadTo, behindFrom, behindTo) = (first - 1, first - AheadViewports * span, last + 1, last + span);
        foreach (var range in new[] { (aheadFrom, aheadTo), (behindFrom, behindTo) })
        {
            var step = range.Item2 >= range.Item1 ? 1 : -1;
            for (var i = range.Item1; i != range.Item2 + step; i += step)
            {
                if (i < 0 || i >= count)
                    break;
                yield return i;
            }
        }
    }

    private void Show(Skin skin, BitmapSource bitmap)
    {
        skin.State = PreviewState.Ready;
        skin.Cached = new WeakReference<BitmapSource>(bitmap);
        skin.Preview = bitmap;
        shown.Add(skin);
    }

    private async Task LoadCachedAsync(Skin skin)
    {
        skin.State = PreviewState.Checking;
        var bitmap = await Task.Run(() => LoadCachedPreviewAsync(skin.Id));
        if (bitmap is null)
            skin.State = PreviewState.Missing;
        else
            Show(skin, bitmap);
        SchedulePreviews();
    }

    private async Task DownloadAsync(Skin skin)
    {
        skin.State = PreviewState.Downloading;
        downloads++;
        try
        {
            Show(skin, await Task.Run(() => DownloadPreviewBitmapAsync(skin.Id)));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or
                                   FileFormatException or NotSupportedException or InvalidOperationException or
                                   UnauthorizedAccessException)
        {
            skin.State = PreviewState.Failed;
            skin.RetryAt = DateTime.UtcNow.AddSeconds(10);
            ModBase.Log(ex, $"[LittleSkin] 无法显示皮肤缩略图 {skin.Id}", ModBase.LogLevel.Debug);
        }
        finally
        {
            downloads--;
            SchedulePreviews();
        }
    }

    private static async Task<BitmapSource?> LoadCachedPreviewAsync(int id)
    {
        var cachePath = PreviewCachePath(id);
        if (await ReadCacheAsync(cachePath, PreviewMaxAge, CancellationToken.None).ConfigureAwait(false) is not { } cached)
            return null;
        try
        {
            return DecodePreview(cached.Content);
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException)
        {
            DeleteCache(cachePath);
            return null;
        }
    }

    private static async Task<BitmapSource> DownloadPreviewBitmapAsync(int id)
    {
        var cachePath = PreviewCachePath(id);
        var cancellationToken = CancellationToken.None;
        var preview = await AwaitPrefetchAsync(id, cancellationToken).ConfigureAwait(false);
        var downloaded = preview is null;
        preview ??= await DownloadPreviewAsync(id, cancellationToken).ConfigureAwait(false);
        try
        {
            var image = DecodePreview(preview);
            if (downloaded)
                await WriteCacheAsync(cachePath, preview).ConfigureAwait(false);
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException)
        {
            // Older Windows installations can lack a WebP decoder.
            DeleteCache(cachePath);
            await PreviewSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
            byte[] png;
            try
            {
                png = await GetBytesAsync($"{LittleSkin}/raw/{id}", null, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                PreviewSlots.Release();
            }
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

    private static BitmapSource DecodePreview(byte[] preview)
    {
        using var stream = new MemoryStream(preview);
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = stream;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        image.DecodePixelHeight = 192;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static async Task<byte[]> DownloadPreviewAsync(int id, CancellationToken cancellationToken)
    {
        await PreviewSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await GetBytesAsync($"{LittleSkin}/preview/{id}", null, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            PreviewSlots.Release();
        }
    }

    private static async Task<byte[]> GetBytesAsync(string url, string? accept, CancellationToken cancellationToken)
    {
        // LittleSkin answers bursts with 429; a short wait inside the slot also slows the remaining queue.
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (accept is not null)
                request.Headers.Accept.ParseAdd(accept);
            using var response = await Client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < 2)
            {
                var delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(1 << attempt);
                await Task.Delay(delay < TimeSpan.FromSeconds(5) ? delay : TimeSpan.FromSeconds(5), cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool IsListed(ListedSkin? item) => item is { Id: > 0, Public: true, Type: "steve" or "alex" };

    private static Task<SkinPage> GetPageAsync(int number)
    {
        var task = PageRequests.GetOrAdd(number, key => Task.Run(() => LoadPageAsync(key)));
        // Later calls read the disk cache; a failed request must not stick.
        _ = task.ContinueWith(t => PageRequests.TryRemove(new KeyValuePair<int, Task<SkinPage>>(number, t)),
            TaskScheduler.Default);
        return task;
    }

    private static async Task<SkinPage> LoadPageAsync(int number)
    {
        var path = PageCachePath(number);
        if (await ReadCacheAsync(path, ListMaxAge, CancellationToken.None).ConfigureAwait(false) is { } cached &&
            ParsePage(cached.Content, number) is { } page)
        {
            if (cached.Age > ListFreshness)
                _ = RefreshPageAsync(number);
            return page;
        }
        return await DownloadPageAsync(number).ConfigureAwait(false);
    }

    private static async Task<SkinPage> DownloadPageAsync(int number)
    {
        var content = await GetBytesAsync($"{LittleSkin}/skinlib/list?filter=skin&sort=likes&page={number}",
            "application/json", CancellationToken.None).ConfigureAwait(false);
        var page = ParsePage(content, number) ?? throw new JsonException("Invalid LittleSkin page.");
        await WriteCacheAsync(PageCachePath(number), content).ConfigureAwait(false);
        return page;
    }

    private static async Task PrefetchPageAsync(int number)
    {
        try
        {
            await GetPageAsync(number).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or JsonException or
                                   UnauthorizedAccessException)
        {
            ModBase.Log(ex, $"[LittleSkin] 无法预取皮肤列表 {number}", ModBase.LogLevel.Debug);
        }
    }

    private static async Task RefreshPageAsync(int number)
    {
        try
        {
            await DownloadPageAsync(number).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or JsonException)
        {
            ModBase.Log(ex, $"[LittleSkin] 无法刷新皮肤列表缓存 {number}", ModBase.LogLevel.Debug);
        }
    }

    private static SkinPage? ParsePage(byte[] content, int number)
    {
        try
        {
            var page = JsonSerializer.Deserialize<SkinPage>(content);
            return page?.Data is not null && page.PageNumber == number ? page : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    ///     在用户进入工具页时预取首页列表和前几张缩略图，使打开皮肤库时无需等待网络。
    /// </summary>
    internal static void Prefetch()
    {
        if (Interlocked.Exchange(ref prefetchStarted, 1) == 1)
            return;
        _ = Task.Run(async () =>
        {
            try
            {
                var page = await GetPageAsync(1).ConfigureAwait(false);
                string? warmUp = null;
                foreach (var item in page.Data!.Where(IsListed).Take(PrefetchCount))
                {
                    var id = item!.Id;
                    if (IsCacheFresh(PreviewCachePath(id), PreviewMaxAge))
                    {
                        warmUp ??= PreviewCachePath(id);
                        continue;
                    }
                    var task = Prefetches.GetOrAdd(id, PrefetchPreviewAsync);
                    _ = task.ContinueWith(t => Prefetches.TryRemove(new KeyValuePair<int, Task<byte[]?>>(id, t)),
                        TaskScheduler.Default);
                }
                // The first WebP decode loads the WIC codec; do it before the page needs it.
                var sample = warmUp is null
                    ? await (Prefetches.Values.FirstOrDefault() ?? Task.FromResult<byte[]?>(null)).ConfigureAwait(false)
                    : await File.ReadAllBytesAsync(warmUp).ConfigureAwait(false);
                if (sample is not null)
                    DecodePreview(sample);
            }
            catch (Exception ex) when (ex is NotSupportedException or FileFormatException)
            {
                ModBase.Log(ex, "[LittleSkin] 无法预热皮肤缩略图解码器", ModBase.LogLevel.Debug);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or
                                       JsonException or UnauthorizedAccessException)
            {
                Volatile.Write(ref prefetchStarted, 0);
                ModBase.Log(ex, "[LittleSkin] 皮肤库预取失败", ModBase.LogLevel.Debug);
            }
        });
    }

    private static async Task<byte[]?> PrefetchPreviewAsync(int id)
    {
        try
        {
            var preview = await DownloadPreviewAsync(id, CancellationToken.None).ConfigureAwait(false);
            await WriteCacheAsync(PreviewCachePath(id), preview).ConfigureAwait(false);
            return preview;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            ModBase.Log(ex, $"[LittleSkin] 无法预取皮肤缩略图 {id}", ModBase.LogLevel.Debug);
            return null;
        }
    }

    private static async Task<byte[]?> AwaitPrefetchAsync(int id, CancellationToken cancellationToken) =>
        Prefetches.TryGetValue(id, out var prefetch)
            ? await prefetch.WaitAsync(cancellationToken).ConfigureAwait(false)
            : null;

    private static string PreviewCachePath(int id) => Path.Combine(CacheFolder, $"preview-{id}.webp");

    private static string PageCachePath(int number) => Path.Combine(CacheFolder, $"list-likes-{number}.json");

    private static bool IsCacheFresh(string path, TimeSpan maxAge)
    {
        var file = new FileInfo(path);
        return file.Exists && DateTime.UtcNow - file.LastWriteTimeUtc <= maxAge;
    }

    private static async Task<(byte[] Content, TimeSpan Age)?> ReadCacheAsync(string path, TimeSpan maxAge,
        CancellationToken cancellationToken)
    {
        try
        {
            var file = new FileInfo(path);
            var age = DateTime.UtcNow - file.LastWriteTimeUtc;
            if (!file.Exists || age > maxAge || file.Length == 0)
                return null;
            return (await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false), age);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task WriteCacheAsync(string path, byte[] content)
    {
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(CacheFolder);
            await File.WriteAllBytesAsync(temporary, content).ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ModBase.Log(ex, "[LittleSkin] 无法写入皮肤库缓存", ModBase.LogLevel.Debug);
            DeleteCache(temporary);
        }
    }

    private static void DeleteCache(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ModBase.Log(ex, "[LittleSkin] 无法删除皮肤库缓存", ModBase.LogLevel.Debug);
        }
    }

    private enum PreviewState { Unknown, Checking, Missing, Downloading, Ready, Failed }

    private sealed class Skin(int index, int id, string name, string model) : INotifyPropertyChanged
    {
        private static readonly PropertyChangedEventArgs PreviewChanged = new(nameof(Preview));

        public int Index { get; } = index;
        public int Id { get; } = id;
        public string Name { get; } = name;
        public string Model { get; } = model;
        public PreviewState State { get; set; }
        public DateTime RetryAt { get; set; }
        public WeakReference<BitmapSource>? Cached { get; set; }

        public BitmapSource? Preview
        {
            get;
            set
            {
                if (ReferenceEquals(field, value))
                    return;
                field = value;
                PropertyChanged?.Invoke(this, PreviewChanged);
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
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
