using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using BCCL.Core.App.Localization;

namespace BCCL;

public partial class PageNews
{
    private sealed record WikiLocation(string? Title = null, string Query = "", int Offset = 0, string Anchor = "");
    private readonly List<WikiLocation> history = [new()];
    private int position;
    private CancellationTokenSource? wikiRequest;

    private void SelectWiki(bool selected)
    {
        PanScroll = selected ? WikiScroll : PanBack;
        NewsTab.ColorType = selected ? MyButton.ColorState.Normal : MyButton.ColorState.Highlight;
        WikiTab.ColorType = selected ? MyButton.ColorState.Highlight : MyButton.ColorState.Normal;
        WikiPanel.Visibility = WikiTools.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        PanBack.Visibility = selected ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void News_Click(object sender, MouseButtonEventArgs e)
    {
        if (PanBack.Visibility == Visibility.Visible) return;
        CloseWiki();
        await ShowNewsAsync();
    }

    private async void Wiki_Click(object sender, MouseButtonEventArgs e)
    {
        if (WikiPanel.Visibility == Visibility.Visible) return;
        CancelNews();
        SelectWiki(true);
        await OpenWikiAsync();
    }

    private async Task OpenWikiAsync()
    {
        wikiRequest?.Cancel();
        using var current = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        wikiRequest = current;
        var location = history[position];
        WikiBack.IsEnabled = position > 0;
        WikiForward.IsEnabled = position + 1 < history.Count;
        WikiQuery.Text = location.Query;
        WikiHost.Children.Clear();
        WikiScroll.ScrollToTop();
        WikiMessage.Visibility = Visibility.Visible;
        WikiMessage.SetResourceReference(TextBlock.TextProperty, "News.WikiLoading");
        var wiki = new MinecraftWiki(LocalizationService.CurrentLanguage.Code);
        try
        {
            var result = await wiki.LoadAsync(location.Title, location.Query, location.Offset, current.Token);
            if (wikiRequest != current) return;
            WikiMessage.Visibility = Visibility.Collapsed;
            if (result.Article != null)
            {
                var body = WikiCard();
                body.Children.Add(WikiText(result.Title!, 25));
                var reader = new WikiReader(body, wiki.Address(location.Title!), (title, anchor) =>
                    NavigateWiki(new(title, location.Query, Anchor: anchor)));
                await reader.RenderAsync(result.Article, location.Anchor, current.Token);
            }
            else ShowWikiList(result, location);
        }
        catch (Exception ex)
        {
            if (wikiRequest != current) return;
            ModBase.Log(ex, "[News] Minecraft Wiki 加载失败", ModBase.LogLevel.Debug);
            WikiMessage.Visibility = Visibility.Visible;
            WikiMessage.SetResourceReference(TextBlock.TextProperty, "News.WikiError");
        }
        finally
        {
            if (wikiRequest == current) wikiRequest = null;
        }
    }

    private StackPanel WikiCard()
    {
        var panel = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        var card = new MyCard { UseAnimation = false, HasMouseAnimation = false };
        card.Children.Add(panel);
        WikiHost.Children.Add(card);
        return panel;
    }

    private static TextBlock WikiText(string text, double size, string color = "ColorBrushGray1")
    {
        var label = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap,
            FontWeight = size >= 15 ? FontWeights.SemiBold : FontWeights.Normal };
        label.SetResourceReference(TextBlock.ForegroundProperty, color);
        return label;
    }

    private void ShowWikiList(MinecraftWiki.Result result, WikiLocation location)
    {
        if (result.Featured != null)
        {
            var header = WikiText("", 18);
            header.SetResourceReference(TextBlock.TextProperty, "News.WikiFeatured");
            WikiHost.Children.Add(header);
            var topics = new UniformGrid { Columns = 3, Margin = new Thickness(-5, 6, -5, 14) };
            WikiHost.Children.Add(topics);
            foreach (var entry in result.Featured)
            {
                var button = new MyButton { Height = 64, Margin = new Thickness(5), Padding = new Thickness(4,0,4,0) };
                if (entry.Image != null)
                    button.Inlines.Add(new InlineUIContainer(new MyImage { Width = 38, Height = 42,
                        Source = entry.Image, LoadingSource = "", Margin = new Thickness(0,0,10,0) }) { BaselineAlignment = BaselineAlignment.Center });
                button.Inlines.Add(new Run(MinecraftWiki.Display(entry.Title)) { FontSize = 14, FontWeight = FontWeights.SemiBold });
                button.Click += (_, _) => NavigateWiki(new(entry.Title));
                topics.Children.Add(button);
            }
        }

        var list = WikiCard();
        var heading = WikiText("", 18);
        heading.Margin = new Thickness(0,0,0,8);
        heading.SetResourceReference(TextBlock.TextProperty, result.Featured != null ? "News.WikiNew" : "News.WikiResults");
        list.Children.Add(heading);
        if (result.Entries.Length == 0)
        {
            var empty = WikiText("", 14);
            empty.SetResourceReference(TextBlock.TextProperty, "News.WikiEmpty");
            list.Children.Add(empty);
        }
        foreach (var entry in result.Entries)
        {
            var row = new DockPanel { Margin = new Thickness(2,10,2,10) };
            var detail = WikiText(MinecraftWiki.Display(entry.Detail), 13, "ColorBrushGray2");
            var search = result.Featured == null;
            DockPanel.SetDock(detail, search ? Dock.Bottom : Dock.Right);
            detail.VerticalAlignment = VerticalAlignment.Center;
            detail.Margin = search ? new Thickness(0,5,0,0) : new Thickness(12,0,0,0);
            row.Children.Add(detail);
            row.Children.Add(WikiText(MinecraftWiki.Display(entry.Title), search ? 16 : 14, "ColorBrush2"));
            var item = new Border { Child = row, BorderThickness = new Thickness(0,1,0,0),
                Background = System.Windows.Media.Brushes.Transparent, Cursor = Cursors.Hand };
            item.SetResourceReference(Border.BorderBrushProperty, "WorkbenchDivider");
            item.MouseEnter += (_, _) => item.SetResourceReference(Border.BackgroundProperty, "WorkbenchAccentFill");
            item.MouseLeave += (_, _) => item.Background = System.Windows.Media.Brushes.Transparent;
            item.MouseLeftButtonUp += (_, _) => NavigateWiki(new(entry.Title, location.Query));
            list.Children.Add(item);
        }
        if (result.Next is int next)
        {
            var more = new MyButton { Height = 34, HorizontalAlignment = HorizontalAlignment.Center };
            more.SetResourceReference(MyButton.TextProperty, "News.WikiNext");
            more.Click += (_, _) => NavigateWiki(location with { Offset = next });
            list.Children.Add(more);
        }
    }

    private void CloseWiki()
    {
        var current = wikiRequest;
        wikiRequest = null;
        current?.Cancel();
        WikiHost.Children.Clear();
        history.Clear();
        history.Add(new());
        position = 0;
    }

    private async void NavigateWiki(WikiLocation target)
    {
        if (history[position] != target)
        {
            history.RemoveRange(position + 1, history.Count - position - 1);
            history.Add(target);
            position++;
        }
        await OpenWikiAsync();
    }

    private void WikiSearch_Click(object sender, MouseButtonEventArgs e) => NavigateWiki(new(Query: WikiQuery.Text.Trim()));
    private void WikiQuery_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        NavigateWiki(new(Query: WikiQuery.Text.Trim()));
    }

    private async void WikiBack_Click(object sender, EventArgs e)
    {
        if (position > 0) { position--; await OpenWikiAsync(); }
    }

    private async void WikiForward_Click(object sender, EventArgs e)
    {
        if (position + 1 < history.Count) { position++; await OpenWikiAsync(); }
    }

    private void WikiHome_Click(object sender, MouseButtonEventArgs e) => NavigateWiki(new());
}

