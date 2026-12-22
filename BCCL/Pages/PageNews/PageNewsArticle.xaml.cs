using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using BCCL.Core.App.Localization;

namespace BCCL;

public partial class PageNewsArticle
{
    private readonly MinecraftNews article;
    private CancellationTokenSource? request;

    internal PageNewsArticle(MinecraftNews article)
    {
        this.article = article;
        DataContext = article;
        InitializeComponent();
    }

    private async void Article_Loaded(object sender, RoutedEventArgs e) => await LoadArticleAsync();
    private async void Retry_Click(object sender, MouseButtonEventArgs e) => await LoadArticleAsync();
    private void Article_Unloaded(object sender, RoutedEventArgs e) => request?.Cancel();

    private async Task LoadArticleAsync()
    {
        if (request != null) return;
        using var current = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        request = current;
        Retry.Visibility = Visibility.Collapsed;
        Status.SetResourceReference(TextBlock.TextProperty, "News.Loading");
        try
        {
            var blocks = await NewsArticle.LoadAsync(article.Link, current.Token);
            current.Token.ThrowIfCancellationRequested();
            Body.Children.Clear();
            var runs = new List<Run>();
            if (!article.TitleTranslated)
            {
                Heading.Inlines.Clear();
                var title = new Run(article.Title);
                Heading.Inlines.Add(title);
                runs.Add(title);
            }
            foreach (var block in blocks)
            {
                if (block.Tag == "img")
                {
                    Body.Children.Add(new MyImage
                    {
                        Source = block.Parts[0].Text, LoadingSource = "", Stretch = Stretch.Uniform,
                        CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 8, 0, 18)
                    });
                    continue;
                }
                var heading = block.Tag.StartsWith('h');
                var bullet = block.Tag == "li";
                var paragraph = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap, FontSize = heading ? 20 : 15,
                    FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal,
                    LineHeight = heading ? 32 : 27, Margin = new Thickness(bullet ? 14 : 0, heading ? 12 : 0, 0, bullet ? 6 : 14)
                };
                paragraph.SetResourceReference(TextBlock.ForegroundProperty, heading ? "ColorBrush2" : "ColorBrushGray1");
                if (bullet) paragraph.Inlines.Add("•  ");
                foreach (var part in block.Parts)
                    AddPart(paragraph, part, block.Tag != "pre", runs);
                Body.Children.Add(paragraph);
            }
            Status.Text = "";
            var locale = LocalizationService.CurrentLanguage.Code;
            if (!NewsTranslator.Required(locale)) return;
            current.CancelAfter(TimeSpan.FromMinutes(2));
            Status.SetResourceReference(TextBlock.TextProperty, "News.Translating");
            using var translator = new NewsTranslator(locale);
            var byText = runs.ToLookup(run => run.Text);
            await translator.TranslateAsync(byText.Select(group => group.Key), (text, translated) =>
            {
                foreach (var run in byText[text]) run.Text = translated;
            }, current.Token);
            if (translator.HasFailures || current.IsCancellationRequested)
            {
                Status.SetResourceReference(TextBlock.TextProperty, "News.Partial");
                Retry.Visibility = Visibility.Visible;
            }
            else Status.Text = "";
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[News] 加载新闻正文失败", ModBase.LogLevel.Debug);
            Status.SetResourceReference(TextBlock.TextProperty, "News.Error");
            Retry.Visibility = Visibility.Visible;
        }
        finally { request = null; }
    }

    private void AddPart(TextBlock paragraph, ArticlePart part, bool translate, List<Run> runs)
    {
        var text = part.Text.Trim();
        if (part.Text.StartsWith(' ')) paragraph.Inlines.Add(" ");
        if (text.Length == 0) return;
        var run = new Run(text);
        if (!string.IsNullOrEmpty(part.Href) && Uri.TryCreate(new Uri(article.Link), part.Href, out var url) &&
            url.Scheme is "https" or "http" && url.Host.Length > 0 && url.UserInfo.Length == 0)
        {
            var link = new Hyperlink(run)
            {
                NavigateUri = url, Cursor = Cursors.Hand,
                ToolTip = new ToolTip { Content = url.AbsoluteUri, Template = (ControlTemplate)Resources["NewsLinkTip"] },
                TextDecorations = TextDecorations.Underline
            };
            link.SetResourceReference(TextElement.ForegroundProperty, "NewsLinkBrush");
            link.RequestNavigate += (_, e) =>
            {
                e.Handled = true;
                ModBase.OpenWebsite(url.AbsoluteUri);
            };
            paragraph.Inlines.Add(link);
            if (Regex.IsMatch(text, @"^(https?://|www\.|[\w.-]+\.[a-z]{2,}(/|$)|MC-\d+$)", RegexOptions.IgnoreCase))
                translate = false;
        }
        else paragraph.Inlines.Add(run);
        if (translate) runs.Add(run);
        if (part.Text.EndsWith(' ')) paragraph.Inlines.Add(" ");
    }
}
