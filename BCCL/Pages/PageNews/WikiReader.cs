using System.Net;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using HtmlAgilityPack;

namespace BCCL;

internal sealed class WikiReader(StackPanel body, Uri address, Action<string, string> navigate)
{
    private readonly Dictionary<string, FrameworkElement> anchors = new();
    private TextBlock? paragraph;

    internal async Task RenderAsync(HtmlNode root, string anchor, CancellationToken token)
    {
        var source = NewText(12);
        source.Inlines.Add(Link("Minecraft Wiki ↗", address, true));
        source.Inlines.Add("    ·    ");
        source.Inlines.Add(Link("CC BY-NC-SA 3.0", new Uri("https://creativecommons.org/licenses/by-nc-sa/3.0/"), true));
        body.Children.Add(source);
        foreach (var node in root.SelectNodes("//style|//script|//noscript") ?? Enumerable.Empty<HtmlNode>())
            node.Remove();
        var batch = 0;
        foreach (var node in root.ChildNodes)
        {
            token.ThrowIfCancellationRequested();
            Render(node);
            if (++batch % 20 == 0 || node.Name == "table")
                await Dispatcher.Yield(DispatcherPriority.Background);
        }
        if (!token.IsCancellationRequested && anchors.TryGetValue(anchor, out var target)) target.BringIntoView();
    }

    private static TextBlock NewText(double size = 14)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = size,
            LineHeight = size * 1.65, Margin = new Thickness(0,4,0,4) };
        text.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushGray1");
        return text;
    }

    private static bool Skip(HtmlNode n) => n.NodeType == HtmlNodeType.Comment || n.Id == "toc" ||
        n.HasClass("mw-editsection") || n.HasClass("mw-empty-elt") || n.HasClass("mobileonly") ||
        n.HasClass("quote-mark") || n.HasClass("quote-image") ||
        n.GetAttributeValue("style", "").Replace(" ", "").Contains("display:none");

    private void Render(HtmlNode node, int indent = 0)
    {
        if (Skip(node)) return;
        if (node.HasClass("infobox") && node.SelectSingleNode("./div[contains(@class,'infobox-imagearea')]") is { } area
            && area.Descendants("img").Count() <= 2 && string.IsNullOrWhiteSpace(area.InnerText.Replace("[[|]]", ""))
            && node.SelectSingleNode("./table") is { } attributes)
        {
            var row = new DockPanel { Margin = new Thickness(0,10,0,10) };
            var picture = NewText();
            picture.Width = 180;
            picture.TextAlignment = TextAlignment.Center;
            picture.VerticalAlignment = VerticalAlignment.Center;
            if (area.SelectSingleNode(".//img") is { } image) InlineContent(image, picture.Inlines);
            row.Children.Add(picture);
            row.Children.Add(Table(attributes));
            body.Children.Add(row);
            paragraph = null;
            foreach (var child in node.ChildNodes)
                if (child != area && child != attributes && !child.HasClass("infobox-title")) Render(child);
            return;
        }
        if (node.Name == "table")
        {
            paragraph = null;
            if (node.HasClass("navbox") || node.HasClass("mw-collapsible") && node.Descendants("img").Take(100).Count() == 100)
            {
                var box = new Expander { Margin = new Thickness(0,6,0,6),
                    Header = WebUtility.HtmlDecode(node.GetAttributeValue("data-description", node.SelectSingleNode(".//th")?.InnerText.Trim() ?? "Minecraft Wiki")) };
                box.SetResourceReference(Control.ForegroundProperty, "ColorBrushGray1");
                box.Expanded += (_, _) => box.Content ??= Table(node);
                body.Children.Add(box);
            }
            else body.Children.Add(Table(node));
            return;
        }
        var heading = node.Name is "h1" or "h2" or "h3" or "h4" or "h5" or "h6";
        var block = heading || node.Name is "p" or "div" or "section" or "ul" or "ol" or "li" or "dl" or "dt" or "dd"
            or "pre" or "figure" or "figcaption" or "blockquote" or "center";
        if (block) paragraph = null;
        if (node.Name is "ul" or "ol" or "dd") indent++;
        if (heading || node.Name == "li" || !block)
        {
            if (paragraph == null)
            {
                if (string.IsNullOrWhiteSpace(node.OuterHtml)) return;
                paragraph = NewText(heading ? node.Name == "h2" ? 21 : 17 : 14);
                paragraph.Margin = new Thickness(indent * 14, heading ? 18 : 4, 0, 4);
                body.Children.Add(paragraph);
            }
            if (heading) paragraph.FontWeight = FontWeights.Bold;
            if (node.Name == "li")
                paragraph.Inlines.Add(node.ParentNode?.Name == "ol" ? $"{node.ParentNode.Elements("li").TakeWhile(x => x != node).Count()+1}.  " : "•  ");
            if (node.Id is { Length: > 0 } id) anchors[WebUtility.HtmlDecode(id)] = paragraph;
        }
        if (block)
        {
            foreach (var child in node.ChildNodes) Render(child, indent);
            paragraph = null;
        }
        else InlineContent(node, paragraph!.Inlines);
    }

    private void InlineContent(HtmlNode node, InlineCollection lines)
    {
        if (Skip(node)) return;
        if (node.NodeType == HtmlNodeType.Text)
        {
            var value = WebUtility.HtmlDecode(node.InnerText);
            if (!node.Ancestors("pre").Any()) value = Regex.Replace(value, @"\s+", " ");
            if (value != " " || lines.Count > 0) lines.Add(value);
            return;
        }
        if (node.Name == "br") { lines.Add(new LineBreak()); return; }
        if (node.HasClass("mcui-input") && node.Elements("span").Any(x => x.HasClass("mcui-row")))
        {
            var recipe = new StackPanel();
            foreach (var row in node.Elements("span").Where(x => x.HasClass("mcui-row")))
            {
                var strip = new StackPanel { Orientation = Orientation.Horizontal };
                foreach (var slot in row.Elements("span").Where(x => x.HasClass("invslot")))
                {
                    var item = new TextBlock { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
                    InlineContent(slot, item.Inlines);
                    var tile = new Border { Child = item, MinWidth = 36, MinHeight = 36, Margin = new Thickness(1), CornerRadius = new CornerRadius(4) };
                    tile.SetResourceReference(Border.BackgroundProperty, "WorkbenchAccentFill");
                    strip.Children.Add(tile);
                }
                recipe.Children.Add(strip);
            }
            lines.Add(new InlineUIContainer(recipe) { BaselineAlignment = BaselineAlignment.Center });
            return;
        }
        if (node.HasClass("mcui-arrow")) { lines.Add("  →  "); return; }
        if (node.Name == "img")
        {
            if (Uri.TryCreate(address, WebUtility.HtmlDecode(node.GetAttributeValue("src", "")), out var src)
                && src.Scheme == "https" && (src.Host == "minecraft.wiki" || src.Host.EndsWith(".minecraft.wiki"))
                && src.AbsolutePath.StartsWith("/images/") && !src.AbsolutePath.EndsWith(".svg"))
            {
                var width = Math.Clamp(node.GetAttributeValue("width", 32), 1, 420);
                var height = Math.Clamp(node.GetAttributeValue("height", 32), 1, 320);
                var image = new MyImage { Width = width, Height = height, Source = src.AbsoluteUri, LoadingSource = "" };
                lines.Add(new InlineUIContainer(image) { BaselineAlignment = BaselineAlignment.Center });
            }
            else lines.Add(WebUtility.HtmlDecode(node.GetAttributeValue("alt", "")));
            return;
        }
        if (node.Name == "a" && node.Attributes["href"] is { } href &&
            Uri.TryCreate(address, WebUtility.HtmlDecode(href.Value), out var uri)
            && uri.Scheme is "https" or "http" && uri.UserInfo.Length == 0 && uri.Host.Length > 0)
        {
            var link = Link("", uri);
            lines.Add(link);
            lines = link.Inlines;
        }
        else if (node.Name is "b" or "strong" or "i" or "em" or "code")
        {
            Span span = node.Name is "i" or "em" ? new Italic() :
                node.Name == "code" ? new Span { FontFamily = new System.Windows.Media.FontFamily("Consolas") } : new Bold();
            lines.Add(span);
            lines = span.Inlines;
        }
        if (node.Name is "li" or "p" or "tr" or "div" && lines.Count > 0) lines.Add(new LineBreak());
        if (node.Name is "td" or "th") lines.Add("  ");
        foreach (var child in node.ChildNodes) InlineContent(child, lines);
    }

    private Hyperlink Link(string label, Uri uri, bool external = false)
    {
        var link = new Hyperlink(new Run(label)) { Cursor = Cursors.Hand, TextDecorations = TextDecorations.Underline };
        link.SetResourceReference(TextElement.ForegroundProperty, "NewsLinkBrush");
        link.Click += (_, e) =>
        {
            e.Handled = true;
            if (!external && uri.Host == address.Host && uri.AbsolutePath.StartsWith("/w/") && uri.AbsolutePath.Length > 3)
            {
                var anchor = Uri.UnescapeDataString(uri.Fragment.TrimStart('#'));
                if (uri.AbsolutePath == address.AbsolutePath && anchors.TryGetValue(anchor, out var target)) target.BringIntoView();
                else navigate(Uri.UnescapeDataString(uri.AbsolutePath[3..]).Replace('_', ' '), anchor);
            }
            else ModBase.OpenWebsite(uri.AbsoluteUri);
        };
        return link;
    }

    private FrameworkElement Table(HtmlNode table)
    {
        var grid = new Grid();
        var occupied = new Dictionary<int,int>();
        foreach (var row in table.SelectNodes("./tr|./thead/tr|./tbody/tr|./tfoot/tr") ?? Enumerable.Empty<HtmlNode>())
        {
            var r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var c = 0;
            foreach (var cell in row.ChildNodes.Where(n => n.Name is "td" or "th"))
            {
                while (occupied.GetValueOrDefault(c) > r) c++;
                var cols = Math.Clamp(cell.GetAttributeValue("colspan",1), 1, 64);
                var rows = Math.Clamp(cell.GetAttributeValue("rowspan",1), 1, 1000);
                while (grid.ColumnDefinitions.Count < c + cols)
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var value = NewText(13);
                value.MaxWidth = 360;
                foreach (var child in cell.ChildNodes) InlineContent(child, value.Inlines);
                var box = new Border { Child = value, Padding = new Thickness(9,2,9,2), BorderThickness = new Thickness(.5) };
                box.SetResourceReference(Border.BorderBrushProperty, "WorkbenchDivider");
                if (cell.Name == "th")
                {
                    box.SetResourceReference(Border.BackgroundProperty, "WorkbenchAccentFill");
                    value.FontWeight = FontWeights.SemiBold;
                }
                Grid.SetRow(box,r);
                Grid.SetColumn(box,c);
                Grid.SetColumnSpan(box,cols);
                Grid.SetRowSpan(box,rows);
                grid.Children.Add(box);
                for (var i = 0; i < cols; i++) occupied[c++] = r + rows;
            }
        }
        return new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0,6,0,8) };
    }
}
