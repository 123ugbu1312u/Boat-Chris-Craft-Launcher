using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using BCCL.Core.IO.Net;
using HtmlAgilityPack;
using System.Runtime.InteropServices;

namespace BCCL;

internal sealed class MinecraftWiki(string locale)
{
    internal record Entry(string Title, string Detail = "", string? Image = null);
    internal record Result(Entry[] Entries, Entry[]? Featured = null, int? Next = null,
        HtmlNode? Article = null, string? Title = null);

    private readonly string topics = locale switch
    {
        "zh-CN" or "zh-TW" => "钻石|苦力怕|末影龙|附魔|村民|下界",
        "ja-JP" => "ダイヤモンド|クリーパー|エンダードラゴン|エンチャント|村人|ネザー",
        "es-ES" => "Diamante|Creeper|Enderdragón|Encantamiento|Aldeano|Nether",
        "fr-FR" => "Diamant|Creeper|Ender Dragon|Enchantement|Villageois|Nether",
        _ => "Diamond|Creeper|Ender Dragon|Enchanting|Villager|Nether"
    };

    private readonly string site = locale switch
    {
        "zh-CN" or "zh-TW" => "https://zh.minecraft.wiki",
        "ja-JP" => "https://ja.minecraft.wiki",
        "fr-FR" => "https://fr.minecraft.wiki",
        "es-ES" => "https://es.minecraft.wiki",
        _ => "https://minecraft.wiki"
    };

    private string Options => locale.StartsWith("zh") ? $"&variant={locale.ToLowerInvariant()}&uselang={locale.ToLowerInvariant()}" : "";
    internal Uri Address(string title) => new($"{site}/w/{Uri.EscapeDataString(title.Replace(' ', '_')).Replace("%2F", "/")}{(Options.Length == 0 ? "" : "?" + Options[1..])}");

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int LCMapStringW(int locale, uint flags, string source, int length, [Out] char[] target, int capacity);

    internal static string Display(string value)
    {
        if (BCCL.Core.App.Localization.LocalizationService.CurrentLanguage.Code != "zh-TW" || value.Length == 0) return value;
        // MediaWiki returns canonical simplified titles in lists even with variant=zh-tw.
        const uint traditional = 0x04000000;
        var buffer = new char[value.Length];
        var count = LCMapStringW(0x0804, traditional, value, value.Length, buffer, buffer.Length);
        return count > 0 ? new string(buffer, 0, count).Replace("鉆石", "鑽石") : value;
    }

    internal async Task<Result> LoadAsync(string? title, string query, int offset, CancellationToken token)
    {
        var action = title != null ? $"parse&redirects=1&prop=text%7Cdisplaytitle&page={Uri.EscapeDataString(title)}"
            : query.Length > 0 ? $"query&list=search&srnamespace=0&srlimit=15&sroffset={offset}&srsearch={Uri.EscapeDataString(query)}"
            : "query&list=recentchanges&rctype=new&rcnamespace=0&rcshow=!redirect&rcprop=title%7Ctimestamp&rclimit=15" +
              $"&prop=pageimages&piprop=thumbnail&pithumbsize=96&pilimit=6&redirects=1&titles={Uri.EscapeDataString(topics)}";
        using var client = NetworkService.GetClient();
        var json = await client.GetStringAsync($"{site}/api.php?format=json&formatversion=2{Options}&action={action}", token).ConfigureAwait(false);
        using var data = JsonDocument.Parse(json);
        var root = data.RootElement;
        if (title != null)
        {
            var page = root.GetProperty("parse");
            var document = new HtmlDocument();
            document.LoadHtml(page.GetProperty("text").GetString()!);
            return new Result([], Article: document.DocumentNode.SelectSingleNode("//div"), Title: Plain(page.GetProperty("displaytitle")));
        }

        var results = root.GetProperty("query");
        if (query.Length > 0)
        {
            var matches = results.GetProperty("search").EnumerateArray().Select(p =>
                new Entry(p.GetProperty("title").GetString()!, Plain(p.GetProperty("snippet")))).ToArray();
            return new Result(matches, Next: root.TryGetProperty("continue", out var more) ? more.GetProperty("sroffset").GetInt32() : null);
        }
        var featured = results.GetProperty("pages").EnumerateArray().Where(p => !p.TryGetProperty("missing", out _))
            .Select(p => new Entry(p.GetProperty("title").GetString()!, Image: p.TryGetProperty("thumbnail", out var thumb)
                ? thumb.GetProperty("source").GetString() : null)).ToArray();
        var latest = results.GetProperty("recentchanges").EnumerateArray().Select(p => new Entry(
            p.GetProperty("title").GetString()!, p.GetProperty("timestamp").GetDateTime().ToLocalTime().ToString("yyyy.MM.dd"))).ToArray();
        return new Result(latest, featured);
    }

    private static string Plain(JsonElement value) => WebUtility.HtmlDecode(Regex.Replace(value.GetString()!, "<[^>]+>", "")).Replace("[[|]]", "").Trim();
}

