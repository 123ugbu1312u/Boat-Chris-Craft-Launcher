using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using BCCL.Core.App;
using BCCL.Core.App.Localization;
using BCCL.Core.UI;

namespace BCCL;

public partial class PageLogLeft
{
    public ModWatcher.Watcher currentLog;
    public int currentUuid;
    public Dictionary<int, FlowDocument> flowDocuments = new();
    public int isLoading;
    public List<KeyValuePair<int, ModWatcher.Watcher>> shownLogs = new();

    public PageLogLeft()
    {
        InitializeComponent();
        Loaded += PageLogLeft_Loaded;
        Unloaded += PageLogLeft_Unloaded;
    }

    private void PageLogLeft_Loaded(object sender, RoutedEventArgs e)
    {
        Reload();
        ModMain.frmMain.BtnExtraLog.ShowRefresh();
    }

    private void PageLogLeft_Unloaded(object sender, RoutedEventArgs e)
    {
        ModMain.frmMain.BtnExtraLog.ShowRefresh();
    }

    private void Reload()
    {
        try
        {
            if (shownLogs.Count == 0)
            {
                ModMain.frmMain.PageChange((FormMain.PageType)ModMain.frmMain.PageCurrentSub);
                return;
            }

            isLoading += 1;

            // 创建 UI
            ModMain.frmLogLeft.PanList.Children.Clear();

            // 测试实例列表
            ModMain.frmLogLeft.PanList.Children.Add(new TextBlock
                { Text = Lang.Text("LogPage.Left.InstancesTitle"), Margin = new Thickness(13d, 18d, 5d, 4d), Opacity = 0.6d, FontSize = 12d });
            foreach (var item in shownLogs)
            {
                // 添加控件
                var uuid = item.Key;
                var version = item.Value.version;
                var proc = item.Value.gameProcess;
                var newItem = new MyListItem
                {
                    IsScaleAnimationEnabled = false, Type = MyListItem.CheckType.RadioBox, MinPaddingRight = 30,
                    Title = version.Name, Info = $"{version.Info} - {Lang.Date(proc.StartTime, "T")}", Height = 40d, Tag = uuid
                };
                newItem.Changed += ModMain.frmLogLeft.Version_Change;
                // Dim KillButton As New MyIconButton With {.Logo = Logo.IconButtonCross, .LogoScale = 0.85}
                var removeButton = new MyIconButton { SvgIcon = "lucide/trash-2", LogoScale = 1.1d };
                // AddHandler KillButton.Click, AddressOf FrmLogLeft.Kill_Click
                removeButton.Click += (a, b) => ModMain.frmLogLeft.Remove_Click(a, (RoutedEventArgs)b);
                newItem.Buttons = new[] { removeButton };
                if (uuid == currentUuid)
                    newItem.Checked = true;
                ModMain.frmLogLeft.PanList.Children.Add(newItem);
            }

            // 通知日志保留设置
            if (!States.Hint.MaxGameLog)
            {
                States.Hint.MaxGameLog = true;
                HintService.Hint(Lang.Text("LogPage.MaxLines.Hint", 500));
            }

            isLoading -= 1;
        }
        catch (Exception ex)
        {
            ModBase.Log(
                ex,
                "构建游戏实时日志 UI 出错",
                ModBase.LogLevel.ErrorDialog,
                userSummary: Lang.Text("LogPage.Error.OperationFailed"));
        }
    }

    private readonly Queue<(ModWatcher.Watcher Sender, ModWatcher.LogOutputEventArgs Line)> pending = new();
    private bool flushScheduled;

    private void OnLogOutput(ModWatcher.Watcher sender, ModWatcher.LogOutputEventArgs e)
    {
        lock (pending)
        {
            pending.Enqueue((sender, e));
            if (flushScheduled) return;
            flushScheduled = true;
        }
        Dispatcher.InvokeAsync(FlushLogs, DispatcherPriority.Background);
    }

    private void FlushLogs()
    {
        var setting = Math.Max(0, Config.System.MaxGameLog);
        var maxLines = setting switch
        {
            <= 5 => setting * 10 + 50,
            <= 13 => setting * 50 - 150,
            <= 28 => setting * 100 - 800,
            _ => int.MaxValue
        };
        var refresh = false;
        // 限制单次 UI 工作量，给输入和渲染留出时间。
        for (var i = 0; i < 64; i++)
        {
            (ModWatcher.Watcher Sender, ModWatcher.LogOutputEventArgs Line) item;
            lock (pending)
                if (!pending.TryDequeue(out item)) break;

            foreach (var (id, watcher) in shownLogs)
            {
                if (watcher != item.Sender) continue;
                var blocks = flowDocuments[id].Blocks;
                blocks.Add(new Paragraph(new Run(item.Line.logText))
                {
                    Foreground = item.Line.color,
                    Margin = watcher.gameProcess.HasExited ? new Thickness(0, 12, 0, 0) : new Thickness(0)
                });
                while (blocks.Count > maxLines) blocks.Remove(blocks.FirstBlock);
                refresh |= watcher == currentLog;
                break;
            }
        }

        bool more;
        lock (pending) more = flushScheduled = pending.Count > 0;
        if (more) Dispatcher.InvokeAsync(FlushLogs, DispatcherPriority.Background);
        if (refresh) ModMain.frmLogRight?.RefreshOutput();
    }

    public void Add(ModWatcher.Watcher watcher)
    {
        ModBase.RunInUiWait(() =>
        {
            var uuid = ModBase.GetUuid();
            shownLogs.Add(new KeyValuePair<int, ModWatcher.Watcher>(uuid, watcher));
            flowDocuments.Add(uuid, new FlowDocument());
            watcher.LogOutput += OnLogOutput;
            SelectionChange(uuid);
            ModMain.frmMain.BtnExtraLog.ShowRefresh();
        });
    }

    public void SelectionChange(int uuid)
    {
        if (isLoading > 0)
            return;
        // If CurrentUuid > 0 Then FlowDocuments(CurrentUuid) = FrmLogRight.PanLog.Document
        if (uuid <= 0)
        {
            currentUuid = -1;
            currentLog = null;
        }
        else
        {
            foreach (var item in shownLogs)
                if (item.Key == uuid)
                {
                    currentUuid = uuid;
                    currentLog = item.Value;
                    break;
                }
        }

        ModBase.RunInUi(() =>
        {
            ModMain.frmLogRight.Reload();
            Reload();
        });
    }

    public void RemoveItem(int uuid)
    {
        for (int i = 0, loopTo = shownLogs.Count - 1; i <= loopTo; i++)
        {
            var item = shownLogs[i];
            if (item.Key != uuid)
                continue;
            item.Value.LogOutput -= OnLogOutput;
            item.Value.StopRealTimeLog();
            flowDocuments.Remove(uuid);
            shownLogs.RemoveAt(i);
            if (currentUuid == item.Key)
            {
                if (shownLogs.Count == 0)
                    // 没有可以显示的了
                    SelectionChange(-1);
                else
                    SelectionChange(shownLogs[new[] { new[] { i, shownLogs.Count - 1 }.Min(), 0 }.Max()].Key);
            }
            else
            {
                ModBase.RunInUi(() =>
                {
                    ModMain.frmLogRight.Reload();
                    Reload();
                });
            }

            break;
        }

        ModMain.frmMain.BtnExtraLog.ShowRefresh();
    }

    public void Remove_Click(object sender, RoutedEventArgs e)
    {
        RemoveItem((int)((MyListItem)((MyIconButton)sender).Parent).Tag);
    }

    // 点击选项
    public void Version_Change(object sender, ModBase.RouteEventArgs e)
    {
        SelectionChange((int)((MyListItem)sender).Tag);
    }
}
