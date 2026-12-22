using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using BCCL.Core.IO.Net;
using HtmlAgilityPack;

namespace BCCL;

internal sealed record ArticlePart(string Text, string? Href = null);
internal sealed record ArticleBlock(string Tag, List<ArticlePart> Parts);

internal static class NewsArticle
{
    internal static async Task<List<ArticleBlock>> LoadAsync(string url, CancellationToken token)
    {
        using var client = NetworkService.GetClient();
        var html = await client.GetStringAsync(url, token).ConfigureAwait(false);
        return Parse(html);
    }

    internal static List<ArticleBlock> Parse(string html)
    {
        var document = new HtmlDocument();
        document.LoadHtml(html);
        var blocks = new List<ArticleBlock>();
        foreach (var section in document.DocumentNode.Descendants("div")
                     .Where(node => node.HasClass("article-text") || node.HasClass("article-media")))
        {
            foreach (var node in section.Descendants())
            {
                if (node.Name == "img")
                {
                    var path = WebUtility.HtmlDecode(node.GetAttributeValue("src", ""));
                    if (Uri.TryCreate(new Uri("https://www.minecraft.net"), path, out var image) &&
                        image.Scheme == "https" && image.Host == "www.minecraft.net" &&
                        image.AbsolutePath.StartsWith("/content/dam/", StringComparison.Ordinal))
                        blocks.Add(new("img", [new(image.AbsoluteUri)]));
                    continue;
                }
                if (node.Name is not ("p" or "li" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "pre" or "figcaption"))
                    continue;
                if (node.Name == "p" && node.Ancestors("li").Any()) continue;
                var parts = node.Descendants().Where(child => child.Name is "#text" or "br" &&
                    !child.Ancestors().TakeWhile(parent => parent != node)
                        .Any(parent => parent.Name is "ul" or "ol" or "script" or "style"));
                var content = ReadParts(parts);
                if (content.Count > 0) blocks.Add(new(node.Name, content));
            }
        }
        if (!blocks.Any(block => block.Tag != "img")) throw new InvalidDataException("未找到 Minecraft 文章正文。");
        return blocks;
    }

    private static List<ArticlePart> ReadParts(IEnumerable<HtmlNode> nodes)
    {
        // Keep inline formatting inside a link together, without losing adjoining punctuation.
        var parts = new List<ArticlePart>();
        foreach (var child in nodes)
        {
            var href = WebUtility.HtmlDecode(child.Ancestors("a").FirstOrDefault()?.GetAttributeValue("href", ""))?.Trim();
            var text = child.Name == "br" ? " " : WebUtility.HtmlDecode(child.InnerText);
            if (parts.Count > 0 && parts[^1].Href == href)
                parts[^1] = new(parts[^1].Text + text, href);
            else parts.Add(new(text, href));
        }

        var result = new List<ArticlePart>();
        foreach (var part in parts)
        {
            var text = Regex.Replace(part.Text, @"\s+", " ");
            if (result.Count == 0) text = text.TrimStart();
            if (text.Length == 0) continue;
            if (!string.IsNullOrEmpty(part.Href))
            {
                result.Add(new(text, part.Href));
                continue;
            }
            var start = 0;
            foreach (Match match in Regex.Matches(text, @"\b(?:https?://|www\.)[^\s<>""，。！？；、（）]+", RegexOptions.IgnoreCase))
            {
                var url = match.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '\'', '”', '’');
                if (match.Index > start) result.Add(new(text[start..match.Index]));
                result.Add(new(url, url.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + url : url));
                start = match.Index + url.Length;
            }
            if (start < text.Length) result.Add(new(text[start..]));
        }
        return result;
    }
}
