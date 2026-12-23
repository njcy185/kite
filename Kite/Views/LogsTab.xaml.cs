using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Kite.ViewModels;

namespace Kite.Views;

public partial class LogsTab : System.Windows.Controls.UserControl
{
    private INotifyCollectionChanged? _hooked;
    private ScrollViewer? _scroll;

    public LogsTab()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Hook();
        Loaded += (_, _) =>
        {
            Hook();
            HookScroll();
        };
    }

    private void Hook()
    {
        if (_hooked != null)
        {
            _hooked.CollectionChanged -= OnLogsChanged;
            _hooked = null;
        }

        if (DataContext is MainViewModel vm)
        {
            _hooked = vm.LogView;
            _hooked.CollectionChanged += OnLogsChanged;
        }
    }

    private void HookScroll()
    {
        if (_scroll != null) return;
        _scroll = FindScrollViewer(LogList);
        if (_scroll != null) _scroll.ScrollChanged += OnScrollChanged;
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer) return viewer;

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found != null) return found;
        }

        return null;
    }

    /// <summary>用户往上翻时先关掉自动滚动，免得新日志把视图拽回底部</summary>
    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange != 0) return;
        if (e.VerticalChange >= 0) return;
        if (DataContext is MainViewModel vm) vm.AutoScrollLogs = false;
    }

    private void OnLogsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || !vm.AutoScrollLogs) return;
        if (e.Action != NotifyCollectionChangedAction.Add && e.Action != NotifyCollectionChangedAction.Reset) return;
        if (LogList.Items.Count == 0) return;

        LogList.ScrollIntoView(LogList.Items[LogList.Items.Count - 1]);
    }

    private void JumpToLatest_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.AutoScrollLogs = true;
        _scroll?.ScrollToEnd();
    }
}
