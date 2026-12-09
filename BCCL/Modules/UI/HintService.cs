using System.Windows;
using BCCL.Core.UI;

namespace BCCL;

public static class HintService
{
    internal sealed record ToastAction(string Key, Action Run);

    private struct HintMessage
    {
        public string Text;
        public HintType Type;
        public bool Log;
        public ToastAction[]? Actions;
    }

    private static ModBase.SafeList<HintMessage> HintWaiting
    {
        get => field ??= new ModBase.SafeList<HintMessage>();
        set;
    }

    public static void Hint(string? text, HintType type = HintType.Info, bool log = true)
    {
        var normalized = (text ?? "").Replace("\r\n", " ").Replace("\r", " ").Replace("\n", " ");
        if (HintWaiting.Any(h => h.Text == normalized && h.Type == type)) return;
        HintWaiting.Add(new HintMessage { Text = normalized, Type = type, Log = log });
    }

    internal static void HintWithActions(string text, HintType type, params ToastAction[] actions) =>
        HintWaiting.Add(new HintMessage { Text = text, Type = type, Log = true, Actions = actions });

    public static void HintWrapper_OnShow(string message, HintTheme messageTheme)
    {
        var hintType = messageTheme switch
        {
            HintTheme.Success => HintType.Success,
            HintTheme.Error => HintType.Error,
            HintTheme.Warning => HintType.Warning,
            _ => HintType.Info
        };
        Hint(message, hintType);
    }

    internal static void Tick()
    {
        try
        {
            var form = ModMain.frmMain!;
            var panel = form.PanHint;
            var waiting = HintWaiting.Count != 0;
            if (!waiting && panel.Children.Count == 0)
                return;

            panel.Margin = new Thickness(0, 0, 0, form.PanExtraButtons.ActualHeight + 20);

            if (!waiting)
                return;

            var currentHint = HintWaiting[0];

            var duplicate = currentHint.Actions is not null ? null : panel.Children.OfType<MyToast>()
                .FirstOrDefault(t => !t.IsDismissing && t.Context == currentHint.Text && t.ToastType == currentHint.Type);
            if (duplicate != null)
            {
                duplicate.Emphasize();
                HintWaiting.RemoveAt(0);
                return;
            }

            var activeCount = panel.Children.OfType<MyToast>().Count(t => !t.IsDismissing);
            if (activeCount >= 5)
            {
                var oldest = panel.Children.OfType<MyToast>().FirstOrDefault(t => !t.IsDismissing);
                oldest?.Dismiss();
                return;
            }

            var toast = new MyToast
            {
                Context = currentHint.Text,
                ToastType = currentHint.Type,
                Icon = currentHint.Type switch
                {
                    HintType.Success => "lucide/circle-check",
                    HintType.Error => "lucide/circle-minus",
                    HintType.Warning => "lucide/triangle-alert",
                    _ => "lucide/info"
                },
                DisplayDuration = (800d + ModBase.MathClamp(currentHint.Text.Length, 5d, 23d) * 180d) * ModAnimation.aniSpeed
            };

            if (currentHint.Actions is { } actions) toast.SetActions(actions);

            panel.Children.Add(toast);
            toast.Show();

            if (currentHint.Log)
                ModBase.Log("[UI] 弹出提示：" + currentHint.Text);
            HintWaiting.RemoveAt(0);
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "显示弹出提示失败", ModBase.LogLevel.Normal);
        }
    }

    public static void HideAll()
    {
        foreach (MyToast toast in ModMain.frmMain!.PanHint.Children.OfType<MyToast>().ToList())
            toast.Dismiss();
    }
}
