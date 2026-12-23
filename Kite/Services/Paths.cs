using System;
using System.IO;

namespace Kite.Services;

/// <summary>程序用到的全部目录与文件路径</summary>
public static class Paths
{
    /// <summary>配置根目录，默认 %APPDATA%\Kite，可用环境变量 KITE_HOME 覆盖（便携模式）</summary>
    public static string Root { get; }

    /// <summary>内核工作目录，mihomo 的 -d 参数，config.yaml 与 Geo 数据都在这里</summary>
    public static string WorkDir { get; }

    /// <summary>内核可执行文件目录</summary>
    public static string CoreDir { get; }

    /// <summary>订阅节点缓存</summary>
    public static string NodesDir { get; }

    /// <summary>导入的 Clash 配置</summary>
    public static string ProfilesDir { get; }

    /// <summary>规则集缓存目录（mihomo 自动下载到这里）</summary>
    public static string RulesetDir { get; }

    public static string LogsDir { get; }

    public static string SettingsFile => Path.Combine(Root, "settings.json");
    public static string SubscriptionsFile => Path.Combine(Root, "subscriptions.json");
    public static string RulesFile => Path.Combine(Root, "rules.json");
    public static string ConfigFile => Path.Combine(WorkDir, "config.yaml");
    public static string CoreLogFile => Path.Combine(LogsDir, "core.log");

    /// <summary>程序所在目录</summary>
    public static string AppDir => AppContext.BaseDirectory;

    /// <summary>随程序分发的内核目录</summary>
    public static string BundledCoreDir => Path.Combine(AppDir, "core");

    /// <summary>当前是否跑在便携模式（配置跟在程序目录里的 data\ 下）</summary>
    public static bool IsPortable { get; }

    static Paths()
    {
        var env = Environment.GetEnvironmentVariable("KITE_HOME");
        if (!string.IsNullOrWhiteSpace(env))
        {
            Root = env;
        }
        else
        {
            var (root, portable) = ResolveRoot();
            Root = root;
            IsPortable = portable;
        }

        WorkDir = Path.Combine(Root, "work");
        CoreDir = Path.Combine(Root, "core");
        NodesDir = Path.Combine(Root, "nodes");
        ProfilesDir = Path.Combine(Root, "profiles");
        RulesetDir = Path.Combine(WorkDir, "ruleset");
        LogsDir = Path.Combine(Root, "logs");

        foreach (var dir in new[] { Root, WorkDir, CoreDir, NodesDir, ProfilesDir, RulesetDir, LogsDir })
        {
            try { Directory.CreateDirectory(dir); } catch { /* 首次运行失败时由调用方处理 */ }
        }
    }

    /// <summary>
    /// 决定配置根目录：程序目录里有 data\ 或 portable.txt 时走便携模式，
    /// 但程序目录不可写（例如装在 Program Files）时仍退回 %APPDATA%\Kite。
    /// </summary>
    private static (string Root, bool Portable) ResolveRoot()
    {
        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Kite");
        var portableDir = Path.Combine(AppDir, "data");

        if (!Directory.Exists(portableDir) && !File.Exists(Path.Combine(AppDir, "portable.txt")))
            return (appData, false);

        try
        {
            Directory.CreateDirectory(portableDir);
            var probe = Path.Combine(portableDir, ".write-probe");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return (portableDir, true);
        }
        catch
        {
            return (appData, false);
        }
    }

    public static string NodeCacheFile(string subscriptionId) => Path.Combine(NodesDir, subscriptionId + ".yaml");

    public static string ProfileFile(string fileName) => Path.Combine(ProfilesDir, fileName);
}
