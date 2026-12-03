using System.Windows;
using System.Windows.Documents;
using BCCL.Core.App;

namespace BCCL;

public partial class PageSetupSkinLibrary
{
    public PageSetupSkinLibrary()
    {
        InitializeComponent();
        const int minimum = Config.MinimumSkinLibraryLimit;
        var count = Math.Clamp(Config.Tool.SkinLibraryLimit, minimum, Config.MaximumSkinLibraryLimit);
        SkinLimit.MaxValue = Config.MaximumSkinLibraryLimit - minimum;
        SkinLimit.Value = count - minimum;
        SkinLimitValue.Text = count.ToString();
        SkinLimit.getHintText = (Func<int, string>)(value => (value + minimum).ToString());
        SkinLimit.Change += (_, _) =>
        {
            var selected = SkinLimit.Value + minimum;
            SkinLimitValue.Text = selected.ToString();
            Config.Tool.SkinLibraryLimit = selected;
        };
    }

    private void OpenWebsite(object sender, RoutedEventArgs e) =>
        ModBase.OpenWebsite(((Hyperlink)sender).NavigateUri.AbsoluteUri);
}
