using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BCCL.Network;
using BCCL.Core.App.Localization;

namespace BCCL;

public partial class PageDownloadClient
{
    public PageDownloadClient()
    {
        Initialized += (_, _) => LoaderInit();
        Loaded += (_, _) => Init();
        InitializeComponent();
        WeakLanguageChanged.Add(this, RefreshLanguage);
    }

    private static void RefreshLanguage(PageDownloadClient page)
    {
        if (page.PanMain.Children.Count > 0) page.Load_OnFinish();
    }

    private void LoaderInit()
    {
        PageLoaderInit(Load, PanLoad, PanBack, null, ModDownload.dlClientListLoader, _ => Load_OnFinish());
    }

    private void Init()
    {
        PanBack.ScrollToHome();
    }

    private void Load_OnFinish()
    {
        // 结果数据化
        try
        {
            var categoryOrder = new[]
            {
                McVersionCategory.Release,
                McVersionCategory.Snapshot,
                McVersionCategory.BeforeRelease,
                McVersionCategory.AprilFools
            };

            var dict = categoryOrder.ToDictionary(
                category => category,
                _ => new List<JsonObject>()
            );

            var versions = (JsonArray)ModDownload.dlClientListLoader.output.Value["versions"];
            foreach (JsonObject Version in versions)
            {
                var cat = McVersionClassifier.ClassifyVersion(Version);
                dict[cat].Add(Version);
            }

            foreach (var category in categoryOrder)
                dict[category] = dict[category]
                    .OrderByDescending(McVersionClassifier.GetReleaseTime)
                    .ToList();

            PanMain.Children.Clear();

            var cardInfo = new MyCard { Title = Lang.Text("Download.Version.Latest.Title"), Margin = new Thickness(0d, 0d, 0d, 15d) };
            var topestVersions = new List<JsonObject>();
            var release = (JsonObject)dict[McVersionCategory.Release][0].DeepClone();
            release["lore"] = Lang.Text("Download.Version.Latest.Release", Lang.Date(McVersionClassifier.GetReleaseTime(release), "g"));
            topestVersions.Add(release);
            if (McVersionClassifier.GetReleaseTime(dict[McVersionCategory.Release][0]) < McVersionClassifier.GetReleaseTime(dict[McVersionCategory.Snapshot][0]))
            {
                var snapshot = (JsonObject)dict[McVersionCategory.Snapshot][0].DeepClone();
                snapshot["lore"] = Lang.Text("Download.Version.Latest.Development",
                                   Lang.Date(McVersionClassifier.GetReleaseTime(snapshot), "g"));
                topestVersions.Add(snapshot);
            }

            var panInfo = new StackPanel
            {
                Margin = new Thickness(20d, MyCard.SwapedHeight, 18d, 0d), VerticalAlignment = VerticalAlignment.Top,
                RenderTransform = new TranslateTransform(0d, 0d), Tag = topestVersions
            };

            void PutMethod(StackPanel stack)
            {
                foreach (var item in (IEnumerable)stack.Tag)
                    stack.Children.Add(ModDownloadLib.McDownloadListItem((JsonObject)item,
                        ModDownloadLib.McDownloadMenuSave, true));
            }

            ;
            MyCard.StackInstall(ref panInfo, PutMethod);
            cardInfo.Children.Add(panInfo);
            PanMain.Children.Add(cardInfo);

            foreach (var (category, categoryVersions) in dict)
            {
                if (categoryVersions.Count == 0)
                    continue;

                PanMain.Children.Add(ModDownloadLib.McDownloadCategoryCard(category, categoryVersions, PanBack,
                    ModDownloadLib.McDownloadMenuSave, saveOnly: true));
            }
        }
        catch (Exception ex)
        {
            ModBase.Log(
                ex,
                "可视化 MC 版本列表出错",
                ModBase.LogLevel.ErrorDialog,
                userSummary: Lang.Text("Download.Error.OperationFailed"));
        }
    }
}
