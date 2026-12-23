using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Kite.ViewModels;

namespace Kite.Views;

public partial class ProxiesTab : System.Windows.Controls.UserControl
{
    public ProxiesTab() => InitializeComponent();

    /// <summary>双击节点行：与“使用”按钮一致，切换当前出口（双击行内按钮不触发）</summary>
    private void Nodes_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        if (sender is not DataGrid grid) return;
        if (FindAncestor<System.Windows.Controls.Button>(e.OriginalSource as DependencyObject) != null) return;
        if (ItemsControl.ContainerFromElement(grid, e.OriginalSource as DependencyObject) is not DataGridRow row) return;
        if (row.Item is not NodeVm node) return;

        if (vm.SelectNodeCommand.CanExecute(node))
        {
            vm.SelectNodeCommand.Execute(node);
            e.Handled = true;
        }
    }

    private static T? FindAncestor<T>(DependencyObject? element) where T : DependencyObject
    {
        while (element != null)
        {
            if (element is T match) return match;
            element = VisualTreeHelper.GetParent(element);
        }
        return null;
    }
}
