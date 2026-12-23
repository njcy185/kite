using System;
using System.IO;
using System.Reflection;

namespace Kite.Services;

/// <summary>桌面快捷方式（.lnk）创建，用 WScript.Shell 的 COM 接口，不额外引依赖</summary>
public static class Shortcuts
{
    public const string ShortcutName = "Kite";

    /// <summary>当前用户桌面上的快捷方式路径（OneDrive 重定向过的桌面也能拿到）</summary>
    public static string DesktopLnkPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), ShortcutName + ".lnk");

    public static bool Exists => File.Exists(DesktopLnkPath);

    /// <summary>在当前用户桌面创建快捷方式；已存在则不覆盖。返回是否真的创建了</summary>
    public static bool CreateDesktopShortcut(out string message)
    {
        message = "";

        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe) || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            message = "拿不到程序自身路径，跳过创建快捷方式";
            return false;
        }

        var lnk = DesktopLnkPath;
        if (File.Exists(lnk))
        {
            message = "桌面上已经有 Kite 快捷方式了";
            return false;
        }

        try
        {
            var dir = Path.GetDirectoryName(lnk);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null)
            {
                message = "当前系统不支持创建快捷方式";
                return false;
            }

            var shell = Activator.CreateInstance(shellType);
            if (shell == null)
            {
                message = "创建快捷方式失败：无法启动 WScript.Shell";
                return false;
            }

            var shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell,
                new object[] { lnk });
            if (shortcut == null)
            {
                message = "创建快捷方式失败：CreateShortcut 没有返回对象";
                return false;
            }

            var st = shortcut.GetType();

            void SetProp(string name, string value) =>
                st.InvokeMember(name, BindingFlags.SetProperty, null, shortcut, new object[] { value });

            SetProp("TargetPath", exe);
            SetProp("WorkingDirectory", Path.GetDirectoryName(exe) ?? "");
            SetProp("IconLocation", exe + ",0");
            SetProp("Description", "Kite 代理客户端");

            st.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);

            message = "已在桌面创建 Kite 快捷方式";
            return true;
        }
        catch (Exception ex)
        {
            message = "创建快捷方式失败：" + ex.Message;
            return false;
        }
    }
}
