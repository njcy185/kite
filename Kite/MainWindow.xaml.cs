using System;
using System.ComponentModel;
using System.Windows;
using Kite.ViewModels;

namespace Kite;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        StateChanged += MainWindow_StateChanged;
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        var app = App.Instance;
        if (app == null || app.IsExiting) return;

        if (Vm != null && Vm.Settings.MinimizeToTray)
        {
            // 关闭窗口只是收进托盘，内核继续运行
            e.Cancel = true;
            app.HideToTray();
        }
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        // 最小化也收进托盘：任务栏不留按钮，右下角留图标
        if (WindowState != WindowState.Minimized) return;

        var app = App.Instance;
        if (app == null || app.IsExiting) return;
        if (Vm == null || !Vm.Settings.MinimizeToTray) return;

        WindowState = WindowState.Normal;
        app.HideToTray();
    }
}
