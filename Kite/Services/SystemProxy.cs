using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Kite.Services;

/// <summary>Windows 系统代理（WinINET）开关</summary>
public static class SystemProxy
{
    private const string RegPath = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

    private const int INTERNET_OPTION_SETTINGS_CHANGED = 39;
    private const int INTERNET_OPTION_REFRESH = 37;

    [DllImport("wininet.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

    public const string DefaultBypass =
        "localhost;127.*;10.*;172.16.*;172.17.*;172.18.*;172.19.*;172.20.*;172.21.*;172.22.*;172.23.*;172.24.*;172.25.*;172.26.*;172.27.*;172.28.*;172.29.*;172.30.*;172.31.*;192.168.*;<local>";

    public static void Set(bool enable, int port)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegPath, true);
            if (key == null) return;

            if (enable)
            {
                key.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
                key.SetValue("ProxyServer", $"127.0.0.1:{port}");
                key.SetValue("ProxyOverride", DefaultBypass);
            }
            else
            {
                key.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
            }

            Refresh();
        }
        catch
        {
            // 写注册表失败时静默处理，界面会通过 Get 复核
        }
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegPath, false);
            if (key == null) return false;
            var v = key.GetValue("ProxyEnable");
            return v is int i && i == 1;
        }
        catch
        {
            return false;
        }
    }

    public static string GetServer()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegPath, false);
            return key?.GetValue("ProxyServer")?.ToString() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static void Refresh()
    {
        InternetSetOption(IntPtr.Zero, INTERNET_OPTION_SETTINGS_CHANGED, IntPtr.Zero, 0);
        InternetSetOption(IntPtr.Zero, INTERNET_OPTION_REFRESH, IntPtr.Zero, 0);
    }
}
