using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using BCCL.Core.App.Localization;

namespace BCCL;

internal static class CapturePicker
{
    public static CaptureTarget? Select(Window owner, CaptureMode mode, bool fromHotkey, nint excludedWindow = 0) => mode switch
    {
        CaptureMode.Screen => new CaptureTarget(GetMonitor(owner, fromHotkey)),
        CaptureMode.Window => SelectWindow(owner, fromHotkey, excludedWindow),
        _ => SelectRegion(owner, mode == CaptureMode.Polygon, fromHotkey)
    };

    private static Int32Rect GetMonitor(Window owner, bool fromHotkey) => fromHotkey ? DesktopCapture.MonitorAtCursor()
        : DesktopCapture.MonitorBounds(owner.PointToScreen(new Point(owner.ActualWidth / 2, owner.ActualHeight / 2)));

    private static CaptureTarget? SelectWindow(Window owner, bool fromHotkey, nint excludedWindow)
    {
        var windows = DesktopCapture.ListWindows().Where(window => window.Handle != excludedWindow).ToList();
        var panel = new StackPanel { Margin = new Thickness(18) };
        var dialog = CreateDialog(owner, panel, Lang.Text("Tools.Capture.SelectWindow"));
        if (fromHotkey)
        {
            dialog.Owner = null;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.Topmost = true;
        }
        var list = new ListBox
        {
            ItemsSource = windows.Select(window => window.Title), SelectedIndex = 0,
            MinHeight = 80, MaxHeight = 280, Padding = new Thickness(4)
        };
        list.SetResourceReference(Control.BackgroundProperty, "ColorBrushWhite");
        list.SetResourceReference(Control.ForegroundProperty, "ColorBrush1");
        list.SetResourceReference(Control.BorderBrushProperty, "ColorBrushGray5");
        list.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "CaptureWindowListItem");
        list.Resources[typeof(ScrollViewer)] = dialog.FindResource("ScrollViewerFullMargin");
        System.Windows.Automation.AutomationProperties.SetName(list, dialog.Title);
        panel.Children.Add(list);
        CaptureTarget? target = null;

        string? Confirm()
        {
            if (list.SelectedIndex < 0) return Lang.Text("Tools.Capture.NoWindow");
            var handle = windows[list.SelectedIndex].Handle;
            if (!DesktopCapture.TryGetWindowBounds(handle, out var bounds)) return Lang.Text("Tools.Capture.TargetUnavailable");
            DesktopCapture.RestoreIfMinimized(handle);
            target = new CaptureTarget(bounds, handle);
            return null;
        }
        AddDialogButtons(dialog, panel, Confirm);
        list.MouseDoubleClick += (_, _) => { if (Confirm() is null) dialog.DialogResult = true; };
        list.Loaded += (_, _) => list.Focus();
        return dialog.ShowDialog() == true ? target : null;
    }

    private static CaptureTarget? SelectRegion(Window owner, bool polygon, bool fromHotkey)
    {
        var bounds = DesktopCapture.VirtualDesktop;
        var canvas = new Canvas { Background = new SolidColorBrush(Color.FromArgb(86, 0, 0, 0)), Cursor = Cursors.Cross };
        var overlay = new Window
        {
            Owner = fromHotkey ? null : owner, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true,
            ShowInTaskbar = false, Content = canvas
        };
        var preview = new Path { Stroke = Brushes.White, StrokeThickness = 2, Fill = Brushes.Transparent, IsHitTestVisible = false };
        canvas.Children.Add(preview);
        var hint = new TextBlock
        {
            Text = Lang.Text(polygon ? "Tools.Capture.PickPolygon" : "Tools.Capture.PickRectangle"),
            Background = Brushes.Black, Foreground = Brushes.White, Padding = new Thickness(12, 7, 12, 7),
            FontSize = 15, IsHitTestVisible = false, TextWrapping = TextWrapping.Wrap, MaxWidth = 540
        };
        canvas.Children.Add(hint);
        overlay.Loaded += (_, _) =>
        {
            DesktopCapture.PlaceOverlay(overlay, bounds);
            var monitor = GetMonitor(owner, fromHotkey);
            var start = canvas.PointFromScreen(new Point(monitor.X, monitor.Y));
            Canvas.SetLeft(hint, start.X + 16);
            Canvas.SetTop(hint, start.Y + 16);
            overlay.Activate();
        };

        var vertices = new List<Point>();
        Point? anchor = null;
        CaptureTarget? target = null;

        void Confirm(Point[] points)
        {
            var physical = points.Select(canvas.PointToScreen).ToArray();
            var left = (int)Math.Floor(physical.Min(p => p.X));
            var top = (int)Math.Floor(physical.Min(p => p.Y));
            var right = (int)Math.Ceiling(physical.Max(p => p.X));
            var bottom = (int)Math.Ceiling(physical.Max(p => p.Y));
            if (right - left < 2 || bottom - top < 2) return;
            if (polygon)
            {
                var vector = physical[1] - physical[0];
                if (!physical.Skip(2).Any(p => Math.Abs(Vector.CrossProduct(vector, p - physical[0])) >= 1)) return;
            }
            target = new CaptureTarget(new Int32Rect(left, top, right - left, bottom - top), Polygon: polygon ? physical : null);
            overlay.DialogResult = true;
        }

        void Draw(Point current)
        {
            if (polygon && vertices.Count > 0)
            {
                var geometry = new StreamGeometry();
                using (var context = geometry.Open())
                {
                    context.BeginFigure(vertices[0], false, false);
                    context.PolyLineTo(vertices.Skip(1).Append(current).ToArray(), true, false);
                }
                preview.Data = geometry;
            }
            else preview.Data = anchor is { } start ? new RectangleGeometry(new Rect(start, current)) : null;
        }

        canvas.MouseLeftButtonDown += (_, e) =>
        {
            var point = e.GetPosition(canvas);
            if (polygon)
            {
                if (e.ClickCount == 2 && vertices.Count >= 3) Confirm(vertices.ToArray());
                else if (vertices.Count == 0 || vertices[^1] != point) vertices.Add(point);
                Draw(point);
            }
            else
            {
                anchor = point;
                canvas.CaptureMouse();
            }
        };
        canvas.MouseMove += (_, e) => Draw(e.GetPosition(canvas));
        canvas.MouseLeftButtonUp += (_, e) =>
        {
            if (polygon || anchor is not { } start) return;
            var point = e.GetPosition(canvas);
            anchor = null;
            canvas.ReleaseMouseCapture();
            Confirm([start, point]);
            if (target is null) Draw(point);
        };
        canvas.MouseRightButtonDown += (_, e) =>
        {
            if (vertices.Count > 0) vertices.RemoveAt(vertices.Count - 1);
            Draw(e.GetPosition(canvas));
        };
        overlay.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) overlay.DialogResult = false;
            else if (e.Key == Key.Enter && polygon && vertices.Count >= 3) Confirm(vertices.ToArray());
        };

        return overlay.ShowDialog() == true ? target : null;
    }

    internal static Window CreateDialog(Window owner, FrameworkElement content, string title)
    {
        var dialog = new Window
        {
            Owner = owner, Title = title, Content = content, SizeToContent = SizeToContent.Height,
            Width = 390, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = owner.Topmost,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        dialog.SetResourceReference(Control.BackgroundProperty, "ColorBrushBackground");
        dialog.SetResourceReference(Control.ForegroundProperty, "ColorBrush1");
        dialog.SourceInitialized += (_, _) =>
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || SystemParameters.HighContrast) return;
            var handle = new WindowInteropHelper(dialog).Handle;
            if (dialog.Background is SolidColorBrush background) SetCaptionColor(handle, DwmaCaptionColor, background.Color);
            if (dialog.Foreground is SolidColorBrush foreground) SetCaptionColor(handle, DwmaTextColor, foreground.Color);
        };
        return dialog;
    }

    private const int DwmaCaptionColor = 35;
    private const int DwmaTextColor = 36;

    private static void SetCaptionColor(nint handle, int attribute, Color color)
    {
        var colorRef = color.R | (color.G << 8) | (color.B << 16);
        DwmSetWindowAttribute(handle, attribute, in colorRef, sizeof(int));
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(nint handle, int attribute, in int value, int size);

    internal static void AddDialogButtons(Window dialog, Panel panel, Func<string?> confirm)
    {
        var warning = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        warning.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushRedLight");
        panel.Children.Add(warning);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var ok = new Button { Content = Lang.Text("Common.Action.Confirm"), IsDefault = true, MinWidth = 76, Padding = new Thickness(12, 4, 12, 4) };
        var cancel = new Button { Content = Lang.Text("Common.Action.Cancel"), IsCancel = true, MinWidth = 76,
            Padding = ok.Padding, Margin = new Thickness(8, 0, 0, 0) };
        ok.SetResourceReference(FrameworkElement.StyleProperty, "LauncherActionButton");
        cancel.SetResourceReference(FrameworkElement.StyleProperty, "LauncherActionButton");
        ok.Click += (_, _) =>
        {
            var message = confirm();
            if (message is null) dialog.DialogResult = true;
            else
            {
                warning.Text = message;
                warning.Visibility = Visibility.Visible;
            }
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
    }
}
