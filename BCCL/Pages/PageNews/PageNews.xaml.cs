using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using BCCL.Core.App.Localization;

namespace BCCL;

public partial class PageNews
{
    private CancellationTokenSource? request;
    private DateTime lastUpdate;
    private string? language;

    public PageNews()
    {
        InitializeComponent();
        PanScroll = PanBack;
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e) => await ShowNewsAsync();

    private async Task ShowNewsAsync()
    {
        SelectWiki(false);
        if (language != LocalizationService.CurrentLanguage.Code)
        {
            Headline.Visibility = Visibility.Collapsed;
            Headline.Content = null;
            Articles.ItemsSource = null;
            PanBack.ScrollToTop();
            lastUpdate = default;
        }
        if (DateTime.UtcNow - lastUpdate > TimeSpan.FromMinutes(10)) await RefreshAsync();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        CloseWiki();
        CancelNews();
    }

    private void CancelNews()
    {
        if (request is null) return;
        request.Cancel();
        request = null;
        Refresh.IsEnabled = true;
        Status.Text = "";
    }

    private async void Refresh_Click(object sender, MouseButtonEventArgs e)
    {
        if (WikiPanel.Visibility == Visibility.Visible) await OpenWikiAsync();
        else await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (request is not null) return;
        using var current = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        request = current;
        Refresh.IsEnabled = false;
        Status.SetResourceReference(TextBlock.TextProperty, "News.Loading");
        var locale = LocalizationService.CurrentLanguage.Code;
        try
        {
            var articles = await MinecraftNews.LoadAsync(locale, current.Token);
            if (request != current) return;
            Headline.Content = articles[0];
            Headline.Visibility = Visibility.Visible;
            var cards = new ObservableCollection<MinecraftNews>(articles.Skip(1));
            Articles.ItemsSource = cards;
            Status.Text = "";
            language = locale;
            lastUpdate = default;
            if (NewsTranslator.Required(locale))
            {
                Status.SetResourceReference(TextBlock.TextProperty, "News.Translating");
                current.CancelAfter(TimeSpan.FromSeconds(35));
                using var translator = new NewsTranslator(locale);
                var texts = articles.Select(a => a.Title).Concat(articles.Select(a => a.Summary));
                await translator.TranslateAsync(texts, (text, translated) =>
                {
                    if (request != current || text == translated) return;
                    for (var i = 0; i < articles.Length; i++)
                    {
                        var source = articles[i];
                        if (source.Title != text && source.Summary != text) continue;
                        var result = i == 0 ? (MinecraftNews)Headline.Content : cards[i - 1];
                        if (source.Title == text) result = result with { Title = translated, TitleTranslated = true };
                        if (source.Summary == text) result = result with { Summary = translated };
                        if (i == 0) Headline.Content = result;
                        else cards[i - 1] = result;
                    }
                }, current.Token);
                if (request != current) return;
                if (translator.HasFailures) Status.SetResourceReference(TextBlock.TextProperty, "News.Partial");
                else Status.Text = "";
            }
            lastUpdate = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            if (request != current) return;
            ModBase.Log(ex, "[News] 获取 Minecraft 新闻失败", ModBase.LogLevel.Debug);
            Status.SetResourceReference(TextBlock.TextProperty, Headline.Content is null ? "News.Error" : "News.Stale");
        }
        finally
        {
            if (request == current)
            {
                request = null;
                Refresh.IsEnabled = true;
            }
        }
    }

    private void Grid_SizeChanged(object sender, SizeChangedEventArgs e) =>
        ((UniformGrid)sender).Columns = e.NewSize.Width < 820 ? 2 : 3;

    private void Read_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MinecraftNews article })
            ModMain.frmMain?.PageChange(new FormMain.PageStackData { page = FormMain.PageType.NewsArticle, article = article });
    }
}
