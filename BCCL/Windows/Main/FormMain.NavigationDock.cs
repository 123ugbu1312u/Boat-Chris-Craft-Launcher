using System.Windows;
using System.Windows.Input;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using BCCL.Core.App;

namespace BCCL;

public partial class FormMain
{
    private const double NavigationEdgeWidth = 76;
    private bool navigationExpanded;
    private MyPageLeft? multiplayerLeft;
    private PageMultiplayerOriginal? multiplayerPage;

    internal void UpdateWorkspaceViewport()
    {
        // Keep only the embedded server and multiplayer panels at their collapsed-rail size.
        var overlay = PanMainRight.Child is PageToolsServerLauncher or PageMultiplayerOriginal;
        Grid.SetColumn(WorkspaceViewport, overlay ? 0 : 1);
        Grid.SetColumnSpan(WorkspaceViewport, overlay ? 2 : 1);
        WorkspaceViewport.Margin = new Thickness(overlay ? NavigationEdgeWidth : 0, 0, 0, 0);
        UpdateMultiplayerClip();
    }

    internal void UpdateMultiplayerClip()
    {
        // A child HWND paints above WPF regardless of ZIndex. Exclude only the overlapping strip.
        if (PanMainRight.Child is not PageMultiplayerOriginal ||
            MultiplayerSurface.Child is not HwndHost host || host.Handle == 0) return;
        var dpi = VisualTreeHelper.GetDpi(host);
        var left = (int)Math.Ceiling((NavigationDock.ActualWidth - NavigationEdgeWidth) * dpi.DpiScaleX);
        if (left <= 0)
        {
            SetWindowRgn(host.Handle, 0, true);
            return;
        }
        var region = CreateRoundRectRgn(left, 0, (int)Math.Ceiling(host.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(host.ActualHeight * dpi.DpiScaleY), 0, 0);
        if (region != 0 && SetWindowRgn(host.Handle, region, true) == 0) DeleteObject(region);
    }

    public void ShowMultiplayerExtras(bool extras)
    {
        if (pageCurrent.page != PageType.Multiplayer || multiplayerLeft is null) return;
        MyPageRight target = InitializeMultiplayerWorkspace();
        if (ReferenceEquals(PanMainRight.Child, target)) return;
        PageChangeAnim(multiplayerLeft, target);
    }

    private void InitializeNavigationDock()
    {
        NavigationDock.SizeChanged += (_, _) => UpdateMultiplayerClip();
        foreach (var item in PanTitleSelect.Children.OfType<MyRadioButton>())
            item.LabText.Opacity = 0d;
        Loaded += (_, _) => UpdateNavigationDockSize();
        DpiChanged += (_, _) => UpdateNavigationDockSize();
        BCCL.Core.App.Localization.LocalizationService.LanguageChanged += NavigationLanguageChanged;
        Closed += (_, _) => BCCL.Core.App.Localization.LocalizationService.LanguageChanged -= NavigationLanguageChanged;
        AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(NavigationDock_PreviewMouseDown), true);
        Deactivated += (_, _) => SetNavigationExpanded(false);
    }

    private void NavigationLanguageChanged() => Dispatcher.BeginInvoke(new Action(UpdateNavigationDockSize));

    private double GetNavigationExpandedWidth()
    {
        var textWidth = PanTitleSelect.Children.OfType<MyRadioButton>().Max(item =>
        {
            var icon = item.LogoHost;
            var label = item.LabText;
            return icon.Width + icon.Margin.Left + icon.Margin.Right +
                   MeasureNavigationText(label, FontWeights.SemiBold) + label.Margin.Left + label.Margin.Right;
        });
        var brandWidth = MeasureNavigationText(LabNavigationBrand, LabNavigationBrand.FontWeight) +
                         LabNavigationBrand.Margin.Left + LabNavigationBrand.Margin.Right;
        return Math.Ceiling(Math.Max(NavigationEdgeWidth,
            Math.Max(brandWidth, textWidth + PanTitleSelect.Margin.Left + PanTitleSelect.Margin.Right)));
    }

    private static double MeasureNavigationText(TextBlock label, FontWeight weight) =>
        new FormattedText(label.Text ?? string.Empty, CultureInfo.CurrentUICulture, label.FlowDirection,
            new Typeface(label.FontFamily, label.FontStyle, weight, label.FontStretch), label.FontSize,
            Brushes.Black, VisualTreeHelper.GetDpi(label).PixelsPerDip).WidthIncludingTrailingWhitespace;

    private void NavigationDock_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!navigationExpanded || !BCCL.Core.App.Config.Preference.NavigationClickAway ||
            e.ChangedButton is not (MouseButton.Left or MouseButton.Right or MouseButton.Middle) ||
            e.OriginalSource is not DependencyObject source ||
            ReferenceEquals(source, NavigationDock) || NavigationDock.IsAncestorOf(source))
            return;

        SetNavigationExpanded(false);
        // Do not mark the event handled: the clicked page control still receives it.
    }

    private void UpdateNavigationDockSize()
    {
        if (NavigationSlide is null || NavigationDock is null || PanTitle is null ||
            PanTitleSelect is null || LabNavigationBrand is null || WorkspaceViewport is null) return;
        PanTitle.Width = GetNavigationExpandedWidth();
        NavigationDock.Width = navigationExpanded ? PanTitle.Width : NavigationEdgeWidth;
        NavigationSlide.BeginAnimation(TranslateTransform.XProperty, null);
        NavigationSlide.X = 0;
        NavigationDock.BeginAnimation(WidthProperty, null);
    }

    private void NavigationDock_MouseEnter(object sender, MouseEventArgs e)
    {
        SetNavigationExpanded(true);
    }
    private void NavigationDock_MouseLeave(object sender, MouseEventArgs e) => SetNavigationExpanded(false);
    private void NavigationDock_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        SetNavigationExpanded(true);
    }
    private void NavigationDock_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!NavigationDock.IsMouseOver && !NavigationDock.IsKeyboardFocusWithin)
            SetNavigationExpanded(false);
    }

    private void SetNavigationExpanded(bool expanded)
    {
        if (!IsHitTestVisible || navigationExpanded == expanded) return;
        navigationExpanded = expanded;
        var target = expanded ? PanTitle.Width : NavigationEdgeWidth;
        var current = NavigationDock.Width;
        var edgeOpacity = expanded ? 0d : 1d;
        var frameRate = Math.Clamp(Config.System.AnimationFpsLimit, 0, 59) + 1;
        // Apply width changes on WPF's animation clock, before layout. Changing Width
        // from Rendering invalidates the layout WPF has already prepared for that frame.
        NavigationDock.Width = target;
        NavigationDock.BeginAnimation(WidthProperty,
            CreateNavigationWidthAnimation(current, target, PanTitle.Width, expanded, frameRate));
        foreach (var item in PanTitleSelect.Children.OfType<MyRadioButton>())
        {
            // Keep text hidden behind the collapsed rail despite the tighter gap.
            ToolTipService.SetIsEnabled(item, !expanded);
            var label = item.LabText;
            var previous = label.Opacity;
            label.BeginAnimation(OpacityProperty, null);
            label.Opacity = expanded ? 1d : 0d;
            label.BeginAnimation(OpacityProperty, new DoubleAnimation(previous, label.Opacity,
                TimeSpan.FromMilliseconds(expanded ? 140 : 80)) { FillBehavior = FillBehavior.Stop });
        }
        var previousOpacity = NavigationEdge.Opacity;
        NavigationEdge.BeginAnimation(OpacityProperty, null);
        NavigationEdge.Opacity = edgeOpacity;
        NavigationEdge.BeginAnimation(OpacityProperty, new DoubleAnimation(previousOpacity, edgeOpacity,
            TimeSpan.FromMilliseconds(220)) { FillBehavior = FillBehavior.Stop });
    }

    private void FreezeNavigationWidth()
    {
        if (NavigationDock is null) return;
        var width = NavigationDock.Width;
        NavigationDock.BeginAnimation(WidthProperty, null);
        NavigationDock.Width = width;
    }

    internal static DoubleAnimation CreateNavigationWidthAnimation(double from, double to, double expandedWidth,
        bool expanding, int frameRate)
    {
        var duration = Math.Max(100, (expanding ? 280 : 220) * Math.Abs(to - from) /
            Math.Max(1, expandedWidth - NavigationEdgeWidth));
        var animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(duration))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
            FillBehavior = FillBehavior.Stop
        };
        // At the default setting let the clock follow WPF's render cadence without
        // quantizing its ticks. Honor lower frame-rate limits chosen by the user.
        if (frameRate < 60) Timeline.SetDesiredFrameRate(animation, frameRate);
        return animation;
    }
}
