using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace BCCL;

internal sealed class McDownloadVersionList : Panel
{
    private readonly IReadOnlyList<JsonObject> _versions;
    private readonly MyScrollViewer _scrollViewer;
    private readonly MyListItem.ClickEventHandler _onClick;
    private readonly bool _saveOnly;
    private ScrollContentPresenter? _viewport;
    private int _firstRow;
    private int _targetFirst;
    private int _targetEnd;
    private DispatcherOperation? _pendingRows;

    internal McDownloadVersionList(IReadOnlyList<JsonObject> versions, MyScrollViewer scrollViewer,
        MyListItem.ClickEventHandler onClick, bool saveOnly)
    {
        _versions = versions;
        _scrollViewer = scrollViewer;
        _onClick = onClick;
        _saveOnly = saveOnly;
        Height = versions.Count * ModDownloadLib.McDownloadRowHeight;
        Margin = new Thickness(20, MyCard.SwapedHeight, 18, 18);
        VerticalAlignment = VerticalAlignment.Top;
        Visibility = Visibility.Collapsed;
        Loaded += (_, _) => LayoutUpdated += UpdateRows;
        Unloaded += (_, _) =>
        {
            LayoutUpdated -= UpdateRows;
            _viewport = null;
            SetVisibleRows(0, 0);
        };
    }

    private void UpdateRows(object? sender, EventArgs e)
    {
        if (!IsVisible)
        {
            SetVisibleRows(0, 0);
            return;
        }

        if (_viewport?.IsAncestorOf(this) != true)
            _viewport = _scrollViewer.Template?.FindName("PART_ScrollContentPresenter", _scrollViewer) as ScrollContentPresenter;
        if (_viewport is null || !_viewport.IsAncestorOf(this))
            return;

        // Use the outer page's viewport so all cards still share one scrollbar.
        var top = _viewport.TranslatePoint(new Point(), this).Y;
        var bottom = top + _viewport.ActualHeight;
        if (bottom <= 0 || top >= Height)
        {
            SetVisibleRows(0, 0);
            return;
        }

        var first = Math.Max(0, (int)Math.Floor(top / ModDownloadLib.McDownloadRowHeight) - 1);
        var end = Math.Min(_versions.Count, (int)Math.Ceiling(bottom / ModDownloadLib.McDownloadRowHeight) + 1);
        SetVisibleRows(first, end);
    }

    private void SetVisibleRows(int first, int end)
    {
        if (first == _targetFirst && end == _targetEnd)
            return;

        _pendingRows?.Abort();
        _pendingRows = null;
        _targetFirst = first;
        _targetEnd = end;

        var previousEnd = _firstRow + Children.Count;
        var keepFrom = Math.Max(first, _firstRow);
        var keepUntil = Math.Min(end, previousEnd);
        if (keepFrom >= keepUntil)
        {
            Children.Clear();
            keepFrom = first;
        }
        else
        {
            if (keepUntil < previousEnd)
                Children.RemoveRange(keepUntil - _firstRow, previousEnd - keepUntil);
            if (keepFrom > _firstRow)
                Children.RemoveRange(0, keepFrom - _firstRow);
        }

        _firstRow = keepFrom;
        if (Children.Count > 0)
            FillVisibleRows();
        else if (first < end)
            QueueRows();
    }

    private void QueueRows() =>
        _pendingRows = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(FillVisibleRows));

    private void FillVisibleRows()
    {
        _pendingRows = null;
        // Let WPF process input and rendering between batches on a cold expand or a large scroll jump.
        for (var created = 0; created < 4; created++)
        {
            if (_firstRow > _targetFirst)
            {
                _firstRow--;
                Children.Insert(0, CreateRow(_firstRow));
                continue;
            }

            var next = _firstRow + Children.Count;
            if (next >= _targetEnd)
                return;
            Children.Add(CreateRow(next));
        }

        if (_firstRow > _targetFirst || _firstRow + Children.Count < _targetEnd)
            QueueRows();
    }

    private FrameworkElement CreateRow(int index)
    {
        try
        {
            return ModDownloadLib.McDownloadListItem(_versions[index], _onClick, _saveOnly);
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Download] MC 版本列表项创建失败");
            return new FrameworkElement();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (UIElement child in Children)
            child.Measure(new Size(availableSize.Width, ModDownloadLib.McDownloadRowHeight));
        return new Size(0, Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (var index = 0; index < Children.Count; index++)
            Children[index].Arrange(new Rect(0, (_firstRow + index) * ModDownloadLib.McDownloadRowHeight,
                finalSize.Width, ModDownloadLib.McDownloadRowHeight));
        return finalSize;
    }
}
