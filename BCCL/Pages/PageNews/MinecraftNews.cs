using System.IO;
using System.Net;
using System.Text.Json;
using BCCL.Core.IO.Net;
using BCCL.Core.Model.Tools.News;

namespace BCCL;

internal sealed record MinecraftNews(string Title, string Summary, DateOnly Date, string Link, string Cover)
{
    internal bool TitleTranslated { get; init; }

    internal static async Task<MinecraftNews[]> LoadAsync(string language, CancellationToken token)
    {
        // Non-Chinese editions may mix English and localized articles. Use a consistent translation source.
        var locale = language is "zh-CN" or "zh-TW" ? language.ToLowerInvariant() : "en-us";
        var url = $"https://net-secondary.web.minecraft-services.net/api/v1.0/{locale}/search" +
                  "?pageSize=24&sortType=Recent&category=News&newsOnly=true&page=1";
        using var client = NetworkService.GetClient();
        var json = await client.GetStringAsync(url, token).ConfigureAwait(false);
        return Parse(json);
    }

    internal static MinecraftNews[] Parse(string json)
    {
        var feed = JsonSerializer.Deserialize<ApiResponse>(json);
        var articles = new List<MinecraftNews>();
        foreach (var entry in (feed?.Result?.Results ?? []).OfType<NewsItem>().OrderByDescending(item => item.Time))
        {
            var link = OfficialUrl(entry.Url);
            if (string.IsNullOrWhiteSpace(entry.Title) || entry.Time is <= 0 or > 253402300799 ||
                link is null || !link.AbsolutePath.Contains("/article/"))
                continue;

            articles.Add(new MinecraftNews(WebUtility.HtmlDecode(entry.Title.Trim()),
                WebUtility.HtmlDecode(entry.Description?.Trim() ?? ""), DateOnly.FromDateTime(entry.PublishDate),
                link.AbsoluteUri, OfficialUrl(entry.Image)?.AbsoluteUri ?? ""));
        }

        if (articles.Count == 0) throw new InvalidDataException("Minecraft 新闻源未返回有效文章。");
        return articles.DistinctBy(item => item.Link).Take(13).ToArray();
    }

    private static Uri? OfficialUrl(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme == "https" && uri.Host is "www.minecraft.net" or "minecraft.net" &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 ? uri : null;
}
