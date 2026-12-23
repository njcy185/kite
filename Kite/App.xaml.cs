using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using Kite.Services;
using Kite.ViewModels;

namespace Kite;

public partial class App : System.Windows.Application
{
    private static Mutex? _mutex;

    private System.Windows.Forms.NotifyIcon? _tray;
    private MainViewModel? _vm;
    private MainWindow? _window;

    public static App? Instance { get; private set; }

    /// <summary>正在退出时不再拦截窗口关闭</summary>
    public bool IsExiting { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Any(a => a == "--selftest"))
        {
            var temp = Path.Combine(Path.GetTempPath(), "kite-selftest");
            Directory.CreateDirectory(temp);
            Environment.SetEnvironmentVariable("KITE_HOME", temp);
            var report = SelfTest.Run();
            File.WriteAllText(Path.Combine(temp, "report.txt"), report);
            Shutdown();
            return;
        }

        _mutex = new Mutex(true, "Kite.SingleInstance", out var created);
        if (!created)
        {
            // 已经在托盘里运行：叫醒它把窗口显示出来，然后自己退出
            try
            {
                EventWaitHandle.OpenExisting("Kite.ShowWindow").Set();
            }
            catch
            {
                System.Windows.MessageBox.Show("Kite 已经在运行了，请查看系统托盘。", "Kite",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            Shutdown();
            return;
        }

        base.OnStartup(e);
        Instance = this;

        _vm = new MainViewModel();
        _window = new MainWindow { DataContext = _vm };
        _window.Show();

        InitTray();
        StartShowSignal();
        EnsureFirstRunShortcut();

        _ = _vm.InitializeAsync();
    }

    /// <summary>第一次启动时在桌面放一个快捷方式，之后不再打扰</summary>
    private void EnsureFirstRunShortcut()
    {
        try
        {
            var vm = _vm;
            if (vm == null || vm.Settings.DesktopShortcutCreated) return;
            var settings = vm.Settings;

            // 桌面上已经有了（比如用户自己建的）就只记标记，不覆盖
            if (!Shortcuts.Exists)
            {
#if DEBUG
                // 调试运行不往桌面丢快捷方式，避免开发机被塞一堆
                return;
#else
                Shortcuts.CreateDesktopShortcut(out _);
#endif
            }

            settings.DesktopShortcutCreated = true;
            vm.Store.SaveSettings();
        }
        catch
        {
            // 快捷方式创建失败不影响启动
        }
    }

    private EventWaitHandle? _showSignal;
    private Thread? _signalThread;

    /// <summary>第二个实例启动时用它把托盘里的窗口叫出来</summary>
    private void StartShowSignal()
    {
        try
        {
            _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "Kite.ShowWindow");
        }
        catch
        {
            return;
        }

        _signalThread = new Thread(() =>
        {
            while (true)
            {
                if (_showSignal == null) return;
                _showSignal.WaitOne();
                Dispatcher.Invoke(() => ShowMainWindow());
            }
        })
        { IsBackground = true };
        _signalThread.Start();
    }

    private void InitTray()
    {
        _tray = new System.Windows.Forms.NotifyIcon
        {
            Text = "Kite · 代理客户端",
            Visible = true,
            Icon = LoadTrayIcon()
        };

        _tray.DoubleClick += (_, _) => ShowMainWindow();
        _tray.BalloonTipClicked += (_, _) => ShowMainWindow();

        var menu = new System.Windows.Forms.ContextMenuStrip();
        var statusItem = new System.Windows.Forms.ToolStripMenuItem("Kite") { Enabled = false };
        menu.Items.Add(statusItem);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("显示主窗口", null, (_, _) => ShowMainWindow());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

        var ruleMode = new System.Windows.Forms.ToolStripMenuItem("规则");
        var globalMode = new System.Windows.Forms.ToolStripMenuItem("全局");
        var directMode = new System.Windows.Forms.ToolStripMenuItem("直连");
        ruleMode.Click += (_, _) => { if (_vm != null) _vm.IsRuleMode = true; };
        globalMode.Click += (_, _) => { if (_vm != null) _vm.IsGlobalMode = true; };
        directMode.Click += (_, _) => { if (_vm != null) _vm.IsDirectMode = true; };

        var modeMenu = new System.Windows.Forms.ToolStripMenuItem("代理模式");
        modeMenu.DropDownItems.Add(ruleMode);
        modeMenu.DropDownItems.Add(globalMode);
        modeMenu.DropDownItems.Add(directMode);
        menu.Items.Add(modeMenu);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

        menu.Opening += (_, _) =>
        {
            var vm = _vm;
            if (vm == null) return;

            statusItem.Text = $"{vm.StatusText} · 出口 {vm.CurrentNodeText}";
            var mode = vm.Settings.Mode;
            ruleMode.Checked = mode == "rule";
            globalMode.Checked = mode == "global";
            directMode.Checked = mode == "direct";
        };

        menu.Items.Add("启动内核", null, async (_, _) => { if (_vm != null) await _vm.StartCoreAsync(); });
        menu.Items.Add("暂停代理", null, async (_, _) => { if (_vm != null && !_vm.IsPaused) await _vm.PauseAsync(); });
        menu.Items.Add("停止内核", null, async (_, _) => { if (_vm != null) await _vm.StopCoreAsync(); });
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => ExitApp());
        _tray.ContextMenuStrip = menu;
    }

    /// <summary>托盘图标用程序自己的图标，取不到时退回系统图标</summary>
    private static System.Drawing.Icon LoadTrayIcon()
    {
        try
        {
            var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/assets/kite.ico"));
            if (res?.Stream != null)
            {
                using var s = res.Stream;
                return new System.Drawing.Icon(s, System.Windows.Forms.SystemInformation.SmallIconSize);
            }
        }
        catch
        {
            // 资源异常不影响托盘
        }
        return System.Drawing.SystemIcons.Application;
    }

    /// <summary>收进托盘时提示一次，避免用户以为程序消失了</summary>
    private bool _trayTipShown;

    public void HideToTray()
    {
        if (_window == null) return;
        _window.Hide();

        if (_trayTipShown || _vm != null && _vm.Settings.TrayTipShown) return;
        _trayTipShown = true;

        if (_vm != null)
        {
            _vm.Settings.TrayTipShown = true;
            _vm.Store.SaveSettings();
        }

        if (_tray == null) return;
        _tray.ShowBalloonTip(5000, "Kite 已收进托盘",
            "图标在任务栏右下角。如果只看到一个 ^，点它就能找到；把图标拖到任务栏上就会一直显示。双击图标可恢复窗口。",
            System.Windows.Forms.ToolTipIcon.Info);
    }

    public void ShowMainWindow()
    {
        if (_window == null) return;

        _window.ShowInTaskbar = true;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;

        // 从托盘唤起时窗口常在后面，用一次置顶切换把它带到前面
        _window.Topmost = true;
        _window.Activate();
        _window.Topmost = false;
        _window.Focus();
    }

    public bool TrayTipShown
    {
        get => _trayTipShown;
        set => _trayTipShown = value;
    }

    public void ExitApp()
    {
        IsExiting = true;
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            if (_vm != null && _vm.SystemProxyOn) SystemProxy.Set(false, _vm.Settings.MixedPort);
        }
        catch
        {
            // 退出时清理失败不影响关闭
        }

        try { _tray?.Dispose(); } catch { }
        try { _vm?.Core.Dispose(); } catch { }

        try { _showSignal?.Dispose(); } catch { }
        try { _mutex?.ReleaseMutex(); } catch { }

        base.OnExit(e);
    }
}
