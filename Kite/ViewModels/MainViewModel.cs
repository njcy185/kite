using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Kite.Models;
using Kite.Services;
using Microsoft.Win32;
using YamlDotNet.RepresentationModel;

namespace Kite.ViewModels;

public class BaseVm : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

public class NodeVm : BaseVm
{
    private static readonly System.Windows.Media.Brush GoodBrush = Freeze("#0E9F6E");
    private static readonly System.Windows.Media.Brush WarnBrush = Freeze("#D97706");
    private static readonly System.Windows.Media.Brush BadBrush = Freeze("#DC2626");
    private static readonly System.Windows.Media.Brush IdleBrush = Freeze("#94A3B8");

    private string _delayText = "—";
    private string _delayDetail = "";
    private bool _isCurrent;
    private int _delayMs;

    public string Name { get; set; } = "";
    public string Type { get; set; } = "";

    /// <summary>节点服务器地址，仅订阅缓存预览时有值，用于未开启代理时估算延迟</summary>
    public string Server { get; set; } = "";
    public int Port { get; set; }

    public int DelayMs
    {
        get => _delayMs;
        set
        {
            if (!Set(ref _delayMs, value)) return;
            OnPropertyChanged(nameof(DelayBrush));
        }
    }

    /// <summary>延迟数值的配色：未测 / 良好 / 一般 / 差</summary>
    public System.Windows.Media.Brush DelayBrush => DelayMs <= 0 ? IdleBrush
        : DelayMs < 200 ? GoodBrush
        : DelayMs < 500 ? WarnBrush
        : BadBrush;

    private static System.Windows.Media.Brush Freeze(string hex)
    {
        var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public string DelayText
    {
        get => _delayText;
        set => Set(ref _delayText, value);
    }

    /// <summary>各测试点的测速明细，例如 "Google 120ms · GitHub 180ms · TikTok 超时"</summary>
    public string DelayDetail
    {
        get => _delayDetail;
        set => Set(ref _delayDetail, value);
    }

    public bool IsCurrent
    {
        get => _isCurrent;
        set => Set(ref _isCurrent, value);
    }

    /// <summary>下拉框选中项直接显示节点名（自定义模板不走 DisplayMemberPath）</summary>
    public override string ToString() => Name;
}

public class GroupVm : BaseVm
{
    private string _now = "";

    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public ObservableCollection<NodeVm> Nodes { get; } = new();

    public string Now
    {
        get => _now;
        set => Set(ref _now, value);
    }
}

/// <summary>流量曲线的一个采样点（每秒一个）</summary>
public class TrafficSample
{
    public long Up { get; }
    public long Down { get; }
    public DateTime Time { get; }

    public TrafficSample(long up, long down, DateTime time)
    {
        Up = up;
        Down = down;
        Time = time;
    }
}

public class ConnectionVm
{
    public string Id { get; set; } = "";
    public string Host { get; set; } = "";
    public string Network { get; set; } = "";
    public string Rule { get; set; } = "";
    public string Chains { get; set; } = "";
    public string Process { get; set; } = "";
    public long Upload { get; set; }
    public long Download { get; set; }
    public long Total => Upload + Download;

    /// <summary>本程序第一次看到这条连接的时间（内核接口不提供连接开始时间）</summary>
    public DateTime FirstSeen { get; set; }

    public string Traffic => FormatBytes(Total);
    public string UploadText => FormatBytes(Upload);
    public string DownloadText => FormatBytes(Download);
    public string DownText => "↓ " + DownloadText;
    public string UpText => "↑ " + UploadText;
    public string TrafficTooltip => $"总流量 {Traffic}（下行 {DownloadText} · 上行 {UploadText}）";
    public string ProcessText => string.IsNullOrWhiteSpace(Process) ? "—" : Process;
    public string SeenText => FirstSeen == default ? "—" : FirstSeen.ToString("HH:mm:ss");

    private static string FormatBytes(long bytes)
    {
        double v = bytes;
        if (v < 1024) return $"{v:F0} B";
        v /= 1024;
        if (v < 1024) return $"{v:F1} KB";
        v /= 1024;
        if (v < 1024) return $"{v:F2} MB";
        v /= 1024;
        return $"{v:F2} GB";
    }
}

/// <summary>日志列表的一行：原文、级别与配色，Highlight 是生成时生效的搜索词</summary>
public class LogEntryVm
{
    private static readonly System.Windows.Media.Brush InfoBrush = Freeze("#5B6B82");
    private static readonly System.Windows.Media.Brush DebugBrush = Freeze("#94A3B8");
    private static readonly System.Windows.Media.Brush WarnBrush = Freeze("#D97706");
    private static readonly System.Windows.Media.Brush ErrorBrush = Freeze("#DC2626");

    public string Text { get; }
    public string Level { get; }
    public string Highlight { get; }
    public System.Windows.Media.Brush LevelBrush { get; }

    public LogEntryVm(string text, string level, string highlight)
    {
        Text = text;
        Level = level;
        Highlight = highlight;
        LevelBrush = level switch
        {
            "error" => ErrorBrush,
            "warning" => WarnBrush,
            "debug" => DebugBrush,
            _ => InfoBrush
        };
    }

    private static System.Windows.Media.Brush Freeze(string hex)
    {
        var brush = new System.Windows.Media.SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}

public class ProcessVm
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string Title { get; set; } = "";

    public string Display => string.IsNullOrWhiteSpace(Title) ? Name : $"{Name}  —  {Title}";
}

/// <summary>策略下拉框的一项：Value 是落盘和生成配置用的值，Display 是给人看的</summary>
public class PolicyOption : NotifyBase
{
    public string Value { get; set; } = "";

    private string _display = "";
    public string Display { get => _display; set => Set(ref _display, value); }

    public override string ToString() => Display;
}

/// <summary>站点连通性测试的一行结果</summary>
public class SiteTestResultVm : BaseVm
{
    private static readonly System.Windows.Media.Brush OkBrush = Freeze("#30A46C");
    private static readonly System.Windows.Media.Brush WarnBrush = Freeze("#E08B00");
    private static readonly System.Windows.Media.Brush BadBrush = Freeze("#E5484D");
    private static readonly System.Windows.Media.Brush IdleBrush = Freeze("#6B7280");

    private string _directText = "—";
    private string _proxyText = "—";
    private string _verdict = "待测试";
    private System.Windows.Media.Brush _verdictBrush = IdleBrush;
    private bool _hasResult;
    private bool _directOk;
    private bool _proxyOk;
    private int _directMs = -1;
    private int _proxyMs = -1;

    public string Name { get; set; } = "";
    public string Url { get; set; } = "";

    public string DirectText { get => _directText; set => Set(ref _directText, value); }
    public string ProxyText { get => _proxyText; set => Set(ref _proxyText, value); }
    public string Verdict { get => _verdict; set => Set(ref _verdict, value); }
    public System.Windows.Media.Brush VerdictBrush { get => _verdictBrush; set => Set(ref _verdictBrush, value); }

    public System.Windows.Media.Brush DirectBrush => LevelBrush(_hasResult, _directOk, _directMs);
    public System.Windows.Media.Brush ProxyBrush => LevelBrush(_hasResult, _proxyOk, _proxyMs);

    private static System.Windows.Media.Brush LevelBrush(bool hasResult, bool ok, int ms)
    {
        if (!hasResult) return IdleBrush;
        if (!ok) return BadBrush;
        if (ms < 0) return IdleBrush;
        return ms < 300 ? OkBrush : ms < 800 ? WarnBrush : BadBrush;
    }

    public void SetProbe(bool direct, bool ok, int ms)
    {
        if (direct) { _directOk = ok; _directMs = ms; }
        else { _proxyOk = ok; _proxyMs = ms; }

        OnPropertyChanged(nameof(DirectBrush));
        OnPropertyChanged(nameof(ProxyBrush));
    }

    public void MarkTested()
    {
        _hasResult = true;
        OnPropertyChanged(nameof(DirectBrush));
        OnPropertyChanged(nameof(ProxyBrush));
    }

    public void SetVerdict(bool directOk, bool proxyOk)
    {
        if (directOk && proxyOk)
        {
            Verdict = "直连与代理均可用";
            VerdictBrush = OkBrush;
        }
        else if (proxyOk)
        {
            Verdict = "仅代理可用（直连被拦截）";
            VerdictBrush = WarnBrush;
        }
        else if (directOk)
        {
            Verdict = "仅直连可用（代理异常）";
            VerdictBrush = BadBrush;
        }
        else
        {
            Verdict = "均不可达";
            VerdictBrush = BadBrush;
        }
    }

    private static System.Windows.Media.Brush Freeze(string hex)
    {
        var brush = new System.Windows.Media.SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}

public class MainViewModel : BaseVm
{
    private readonly Store _store = new();
    private readonly ConfigBuilder _builder;
    private readonly CoreManager _core;

    private bool _systemProxyOn;
    private string _coreVersion = "—";
    private string _upSpeedText = "0 B/s";
    private string _downSpeedText = "0 B/s";
    private string _toast = "";
    private GroupVm? _selectedGroup;
    /// <summary>全局模式下 GLOBAL selector 的当前出口（应用会把它固定在主分组上）</summary>
    private string _globalExit = "";

    private ProcessVm? _selectedProcess;
    private bool _matchByPath;
    private string _newAppPolicy = "PROXY";

    private string _addMode = "app";
    private string _proxySection = "nodes";
    private string _monitorSection = "conns";
    private string _ruleSection = "rules";
    private string _newSiteValue = "";
    private string _newSiteMatchType = "DOMAIN-SUFFIX";
    private string _newSitePolicy = "PROXY";
    private bool _newSiteNoResolve;
    private string _newTestSiteName = "";
    private string _newTestSiteUrl = "";
    private bool _isTestingSites;

    // 新增表单
    private string _newSubName = "";
    private string _newSubUrl = "";
    private string _newRuleType = "DOMAIN-SUFFIX";
    private string _newRuleValue = "";
    private string _newRulePolicy = "DIRECT";
    private bool _newRuleNoResolve;
    private string _newProviderName = "";
    private string _newProviderUrl = "";
    private string _newProviderBehavior = "domain";
    private string _newProviderFormat = "text";
    private string _newProviderPolicy = "PROXY";
    private bool _newProviderNoResolve;

    public Store Store => _store;
    public AppSettings Settings => _store.Settings;
    public CoreManager Core => _core;
    public MihomoApi Api => _core.Api;

    public ObservableCollection<Subscription> Subscriptions { get; } = new();
    public ObservableCollection<RuleProvider> Providers { get; } = new();
    public ObservableCollection<CustomRule> CustomRules { get; } = new();
    public ObservableCollection<AppRule> AppRules { get; } = new();
    public ObservableCollection<SiteRule> SiteRules { get; } = new();
    public ObservableCollection<TestSite> TestSites { get; } = new();
    public ObservableCollection<ProcessVm> RunningProcesses { get; } = new();
    public ObservableCollection<ImportedProfile> Profiles { get; } = new();
    public ObservableCollection<GroupVm> Groups { get; } = new();
    public ObservableCollection<RuleInfo> ActiveRules { get; } = new();
    public ObservableCollection<ConnectionVm> Connections { get; } = new();

    /// <summary>按搜索词过滤后的活动连接</summary>
    public ObservableCollection<ConnectionVm> ConnectionsView { get; } = new();

    /// <summary>连接 id → 第一次看到它的时间，用于“最新连接”排序</summary>
    private readonly Dictionary<string, DateTime> _connectionFirstSeen = new();

    private string _connectionSearch = "";

    public string ConnectionSearch
    {
        get => _connectionSearch;
        set
        {
            if (Set(ref _connectionSearch, value)) ApplyConnectionFilter();
        }
    }

    private void ApplyConnectionFilter()
    {
        if (_suppressConnectionFilter) return;

        ConnectionsView.Clear();

        var key = ConnectionSearch.Trim();
        IEnumerable<ConnectionVm> rows = Connections;
        if (key.Length > 0)
        {
            rows = rows.Where(c => c.Host.Contains(key, StringComparison.OrdinalIgnoreCase)
                                   || c.Rule.Contains(key, StringComparison.OrdinalIgnoreCase)
                                   || c.Chains.Contains(key, StringComparison.OrdinalIgnoreCase)
                                   || c.Process.Contains(key, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.Equals(ConnectionProcessFilter, AllConnectionProcesses, StringComparison.Ordinal))
            rows = rows.Where(c => string.Equals(c.Process, ConnectionProcessFilter, StringComparison.OrdinalIgnoreCase));

        if (!string.Equals(ConnectionRuleFilter, AllConnectionRules, StringComparison.Ordinal))
            rows = rows.Where(c => string.Equals(RuleKind(c.Rule), ConnectionRuleFilter, StringComparison.OrdinalIgnoreCase));

        rows = ConnectionSort switch
        {
            "总流量从大到小" => rows.OrderByDescending(c => c.Total),
            "下载从大到小" => rows.OrderByDescending(c => c.Download),
            "上传从大到小" => rows.OrderByDescending(c => c.Upload),
            "最新连接" => rows.OrderByDescending(c => c.FirstSeen),
            "最早连接" => rows.OrderBy(c => c.FirstSeen),
            _ => rows
        };

        foreach (var row in rows.ToList()) ConnectionsView.Add(row);
    }

    /// <summary>只取规则类型（例如 “DOMAIN-SUFFIX openai.com” → “DOMAIN-SUFFIX”）用于筛选</summary>
    private static string RuleKind(string rule)
    {
        if (string.IsNullOrWhiteSpace(rule)) return "";
        var idx = rule.IndexOfAny(new[] { ' ', ',', '(' });
        return idx > 0 ? rule[..idx] : rule;
    }

    private const string AllConnectionProcesses = "全部进程";
    private const string AllConnectionRules = "全部规则";
    private bool _suppressConnectionFilter;

    public ObservableCollection<string> ConnectionProcessOptions { get; } = new() { AllConnectionProcesses };
    public ObservableCollection<string> ConnectionRuleOptions { get; } = new() { AllConnectionRules };

    public ObservableCollection<string> ConnectionSortOptions { get; } = new()
    {
        "默认顺序", "总流量从大到小", "下载从大到小", "上传从大到小", "最新连接", "最早连接"
    };

    private string _connectionProcessFilter = AllConnectionProcesses;
    private string _connectionRuleFilter = AllConnectionRules;
    private string _connectionSort = "默认顺序";

    public string ConnectionProcessFilter
    {
        get => _connectionProcessFilter;
        set
        {
            if (Set(ref _connectionProcessFilter, value)) ApplyConnectionFilter();
        }
    }

    public string ConnectionRuleFilter
    {
        get => _connectionRuleFilter;
        set
        {
            if (Set(ref _connectionRuleFilter, value)) ApplyConnectionFilter();
        }
    }

    public string ConnectionSort
    {
        get => _connectionSort;
        set
        {
            if (Set(ref _connectionSort, value)) ApplyConnectionFilter();
        }
    }

    /// <summary>按当前连接重建进程 / 规则筛选项，筛选项失效时回到“全部”</summary>
    private void RefreshConnectionFilterOptions()
    {
        // 重建列表会让下拉框先写回 null，这里先记住用户当前选择，重建后再恢复
        var keepProcess = _connectionProcessFilter;
        var keepRule = _connectionRuleFilter;

        _suppressConnectionFilter = true;
        try
        {
            SyncConnectionOptions(ConnectionProcessOptions, AllConnectionProcesses,
                Connections.Select(c => c.Process)
                           .Where(p => !string.IsNullOrWhiteSpace(p))
                           .Distinct(StringComparer.OrdinalIgnoreCase)
                           .OrderBy(p => p, StringComparer.CurrentCultureIgnoreCase));

            SyncConnectionOptions(ConnectionRuleOptions, AllConnectionRules,
                Connections.Select(c => RuleKind(c.Rule))
                           .Where(r => r.Length > 0)
                           .Distinct(StringComparer.OrdinalIgnoreCase)
                           .OrderBy(r => r, StringComparer.CurrentCultureIgnoreCase));

            _connectionProcessFilter = keepProcess != null && ConnectionProcessOptions.Contains(keepProcess)
                ? keepProcess
                : AllConnectionProcesses;
            OnPropertyChanged(nameof(ConnectionProcessFilter));

            _connectionRuleFilter = keepRule != null && ConnectionRuleOptions.Contains(keepRule)
                ? keepRule
                : AllConnectionRules;
            OnPropertyChanged(nameof(ConnectionRuleFilter));
        }
        finally
        {
            _suppressConnectionFilter = false;
        }
    }

    private static void SyncConnectionOptions(ObservableCollection<string> target, string allLabel, IEnumerable<string> values)
    {
        var list = new List<string> { allLabel };
        list.AddRange(values);
        if (target.SequenceEqual(list, StringComparer.Ordinal)) return;

        target.Clear();
        foreach (var item in list) target.Add(item);
    }

    public ObservableCollection<SiteTestResultVm> SiteTestResults { get; } = new();
    public ObservableCollection<string> Logs { get; } = new();

    /// <summary>按搜索词与级别过滤后的日志（界面绑定这一份）</summary>
    public ObservableCollection<LogEntryVm> LogView { get; } = new();

    public ObservableCollection<string> LogFilterLevels { get; } = new() { "全部", "debug", "info", "warning", "error" };

    private string _logSearch = "";
    private string _logLevelFilter = "全部";
    private bool _autoScrollLogs = true;

    public string LogSearch
    {
        get => _logSearch;
        set
        {
            if (Set(ref _logSearch, value)) ApplyLogFilter();
        }
    }

    public string LogLevelFilter
    {
        get => _logLevelFilter;
        set
        {
            if (Set(ref _logLevelFilter, value)) ApplyLogFilter();
        }
    }

    public bool AutoScrollLogs
    {
        get => _autoScrollLogs;
        set => Set(ref _autoScrollLogs, value);
    }

    private static string LogLevelOf(string line)
    {
        var idx = line.IndexOf("level=", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return "";
        var rest = line[(idx + 6)..];
        var end = rest.IndexOfAny(new[] { ' ', '\t', ']', ',' });
        return (end >= 0 ? rest[..end] : rest).Trim().ToLowerInvariant();
    }

    private bool MatchesLogFilter(string line)
    {
        var key = LogSearch.Trim();
        if (key.Length > 0 && !line.Contains(key, StringComparison.OrdinalIgnoreCase)) return false;

        var level = LogLevelFilter;
        if (level == "全部") return true;
        return LogLevelOf(line) == level;
    }

    private void ApplyLogFilter()
    {
        var key = LogSearch.Trim();
        LogView.Clear();
        foreach (var line in Logs.Where(MatchesLogFilter).TakeLast(800))
            LogView.Add(new LogEntryVm(line, LogLevelOf(line), key));
    }

    private void AddLog(string line)
    {
        Logs.Add(line);
        while (Logs.Count > 800) Logs.RemoveAt(0);

        if (!MatchesLogFilter(line)) return;
        LogView.Add(new LogEntryVm(line, LogLevelOf(line), LogSearch.Trim()));
        while (LogView.Count > 800) LogView.RemoveAt(0);
    }

    public ObservableCollection<string> RuleTypes { get; } = new()
    {
        "DOMAIN-SUFFIX", "DOMAIN", "DOMAIN-KEYWORD", "IP-CIDR", "IP-CIDR6",
        "GEOIP", "GEOSITE", "PROCESS-NAME", "DST-PORT", "SRC-PORT"
    };

    /// <summary>策略下拉项：具体策略、导入配置的分组，以及“跟随某个应用/站点条目”的引用</summary>
    public ObservableCollection<PolicyOption> PolicyOptions { get; } = new();

    public ObservableCollection<string> SiteMatchTypes { get; } = new()
    {
        "DOMAIN-SUFFIX", "DOMAIN", "DOMAIN-KEYWORD", "IP-CIDR", "IP-CIDR6"
    };

    public ObservableCollection<string> Behaviors { get; } = new() { "domain", "ipcidr", "classical" };
    public ObservableCollection<string> Formats { get; } = new() { "text", "yaml", "mrs" };
    public ObservableCollection<string> LogLevels { get; } = new() { "debug", "info", "warning", "error", "silent" };

    // ---------- 状态 ----------

    public bool IsRunning => _core.IsRunning;

    /// <summary>代理已开启（内核在跑）</summary>
    public bool IsRunningNormal => _core.IsRunning;

    /// <summary>代理未开启（内核没在跑）</summary>
    public bool IsStopped => !_core.IsRunning;

    public string StatusText => _core.IsRunning ? "代理已开启" : "代理未开启";

    public string CoreVersion
    {
        get => _coreVersion;
        private set => Set(ref _coreVersion, value);
    }

    public bool SystemProxyOn
    {
        get => _systemProxyOn;
        set
        {
            if (value == _systemProxyOn) return;
            if (value && !_core.IsRunning)
            {
                Toast = "请先开启代理，再打开系统代理";
                OnPropertyChanged();
                return;
            }
            SystemProxy.Set(value, Settings.MixedPort);
            _systemProxyOn = SystemProxy.IsEnabled();
            OnPropertyChanged();
            Toast = _systemProxyOn ? $"系统代理已开启（127.0.0.1:{Settings.MixedPort}）" : "系统代理已关闭";
        }
    }

    public bool IsRuleMode
    {
        get => Settings.Mode == "rule";
        set { if (value) _ = SetModeAsync("rule"); }
    }

    public bool IsGlobalMode
    {
        get => Settings.Mode == "global";
        set { if (value) _ = SetModeAsync("global"); }
    }

    public bool IsDirectMode
    {
        get => Settings.Mode == "direct";
        set { if (value) _ = SetModeAsync("direct"); }
    }

    /// <summary>顶栏与概览上显示的模式名</summary>
    public string ModeText => Settings.Mode switch
    {
        "rule" => "规则",
        "global" => "全局",
        "direct" => "直连",
        _ => Settings.Mode
    };

    public string UpSpeedText
    {
        get => _upSpeedText;
        private set => Set(ref _upSpeedText, value);
    }

    public string DownSpeedText
    {
        get => _downSpeedText;
        private set => Set(ref _downSpeedText, value);
    }

    // ---------- 实时流量曲线 ----------

    private const int TrafficSampleLimit = 60;
    private readonly List<TrafficSample> _trafficSamples = new();
    private string _trafficPeakText = "最近 60 秒 · 峰值 —";
    private bool _hasTrafficData;

    /// <summary>每次收到流量采样（或清空）时触发，供概览页重绘曲线</summary>
    public event Action? TrafficSampled;

    public IReadOnlyList<TrafficSample> TrafficSamples => _trafficSamples;

    public string TrafficPeakText
    {
        get => _trafficPeakText;
        private set => Set(ref _trafficPeakText, value);
    }

    public bool HasTrafficData
    {
        get => _hasTrafficData;
        private set => Set(ref _hasTrafficData, value);
    }

    private void AddTrafficSample(long up, long down)
    {
        _trafficSamples.Add(new TrafficSample(up, down, DateTime.Now));
        while (_trafficSamples.Count > TrafficSampleLimit) _trafficSamples.RemoveAt(0);

        long peakUp = 0, peakDown = 0;
        foreach (var s in _trafficSamples)
        {
            if (s.Up > peakUp) peakUp = s.Up;
            if (s.Down > peakDown) peakDown = s.Down;
        }

        TrafficPeakText = $"最近 60 秒 · 峰值  下行 {FormatSpeed(peakDown)} · 上行 {FormatSpeed(peakUp)}";
        HasTrafficData = _trafficSamples.Count >= 2;
        TrafficSampled?.Invoke();
    }

    private void ClearTrafficSamples()
    {
        _trafficSamples.Clear();
        TrafficPeakText = "最近 60 秒 · 峰值 —";
        HasTrafficData = false;
        TrafficSampled?.Invoke();
    }

    // ---------- 概览快速切换出口 ----------

    public ObservableCollection<NodeVm> HeroNodes { get; } = new();

    private string _heroNodeName = "";
    private bool _suppressHeroSelect;

    /// <summary>概览 hero 下拉框选中的节点，选中即切换，不跳页面</summary>
    public string HeroNodeName
    {
        get => _heroNodeName;
        set
        {
            if (!Set(ref _heroNodeName, value)) return;
            if (_suppressHeroSelect) return;

            var node = HeroNodes.FirstOrDefault(n => n.Name == value);
            if (node != null) _ = SelectNodeInGroupAsync(PrimaryGroup, node);
        }
    }

    /// <summary>主分组：概览下拉列出的就是这一组节点</summary>
    public GroupVm? PrimaryGroup =>
        Groups.FirstOrDefault(g => g.Name == Settings.ProxyGroupName) ?? Groups.FirstOrDefault();

    private void RebuildHeroNodes()
    {
        HeroNodes.Clear();
        var group = PrimaryGroup;
        if (group == null)
        {
            SetHeroNodeName("");
            return;
        }

        foreach (var node in group.Nodes) HeroNodes.Add(node);
        SetHeroNodeName(group.Now);
    }

    private void SetHeroNodeName(string name)
    {
        _suppressHeroSelect = true;
        try { HeroNodeName = name; }
        finally { _suppressHeroSelect = false; }
    }

    public string Toast
    {
        get => _toast;
        set => Set(ref _toast, value);
    }

    // ---------- 版本检查 ----------

    private string _updateText = "点「检查更新」查询 GitHub 上的最新版本";
    private bool _updateAvailable;
    private bool _checkingUpdate;
    private bool _installingUpdate;
    private string _updateUrl = UpdateChecker.ReleasesPage;
    private UpdateChecker.ReleaseInfo? _updateRelease;

    /// <summary>当前版本号，取自程序集</summary>
    public string AppVersionText => "v" + UpdateChecker.CurrentVersion;

    /// <summary>安装版与绿色版的更新方式不同，界面上说明一下</summary>
    public string UpdateModeText => UpdateInstaller.IsInstalled
        ? "安装版：下载安装包后自动安装（会弹一次授权）"
        : "绿色版：下载后自动替换程序文件并重启";

    public bool CanInstallUpdate => _updateAvailable && !_installingUpdate;

    /// <summary>设置页显示的配置目录，便携模式下会带上标记</summary>
    public string DataDirText => (Paths.IsPortable ? "便携模式：" : "") + Paths.Root;

    public string UpdateText
    {
        get => _updateText;
        private set => Set(ref _updateText, value);
    }

    public bool UpdateAvailable
    {
        get => _updateAvailable;
        private set
        {
            if (Set(ref _updateAvailable, value)) OnPropertyChanged(nameof(CanInstallUpdate));
        }
    }

    private bool _hasPendingChanges;
    private bool _suppressRuleDirty;

    /// <summary>规则 / 订阅 / 导入配置有改动但还没应用</summary>
    public bool HasPendingChanges
    {
        get => _hasPendingChanges;
        private set => Set(ref _hasPendingChanges, value);
    }

    private void MarkConfigDirty() => HasPendingChanges = true;

    /// <summary>保存规则并标记为待应用</summary>
    private void SaveConfigRules()
    {
        _store.SaveRules();
        MarkConfigDirty();
    }

    private string _nodeSearch = "";
    private bool _sortNodesByDelay;

    public GroupVm? SelectedGroup
    {
        get => _selectedGroup;
        set
        {
            if (Set(ref _selectedGroup, value)) ApplyNodeFilter();
        }
    }

    /// <summary>节点表实际显示的行（按搜索词过滤、可按延迟排序）</summary>
    public ObservableCollection<NodeVm> NodeList { get; } = new();

    /// <summary>内核未运行时的预览节点（来自订阅缓存）</summary>
    private readonly List<NodeVm> _offlineNodes = new();

    public string NodeSearch
    {
        get => _nodeSearch;
        set
        {
            if (Set(ref _nodeSearch, value)) ApplyNodeFilter();
        }
    }

    public bool SortNodesByDelay
    {
        get => _sortNodesByDelay;
        set
        {
            if (Set(ref _sortNodesByDelay, value)) ApplyNodeFilter();
        }
    }

    private void ApplyNodeFilter()
    {
        NodeList.Clear();

        // 内核没跑时用订阅缓存的节点做预览（可测速，双击会自动开启代理）
        IEnumerable<NodeVm>? nodes = SelectedGroup?.Nodes;
        if (nodes == null)
        {
            if (_core.IsRunning) return;
            nodes = _offlineNodes;
        }

        var key = NodeSearch.Trim();
        if (key.Length > 0)
        {
            nodes = nodes.Where(n => n.Name.Contains(key, StringComparison.OrdinalIgnoreCase)
                                     || n.Type.Contains(key, StringComparison.OrdinalIgnoreCase));
        }

        if (SortNodesByDelay)
        {
            nodes = nodes.OrderBy(n => n.DelayMs <= 0 ? int.MaxValue : n.DelayMs)
                         .ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase);
        }

        foreach (var node in nodes) NodeList.Add(node);
    }

    /// <summary>内核未运行时，把订阅缓存里的节点名读出来做预览</summary>
    private void LoadOfflineNodes()
    {
        _offlineNodes.Clear();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var sub in Subscriptions)
        {
            foreach (var node in SubscriptionService.LoadCache(sub.Id))
            {
                if (!node.Children.TryGetValue("name", out var raw) || raw is not YamlScalarNode scalar
                    || string.IsNullOrWhiteSpace(scalar.Value)) continue;
                if (!seen.Add(scalar.Value)) continue;

                var type = "";
                if (node.Children.TryGetValue("type", out var t) && t is YamlScalarNode ts) type = ts.Value ?? "";

                var server = "";
                if (node.Children.TryGetValue("server", out var s) && s is YamlScalarNode ss) server = ss.Value ?? "";

                var port = 0;
                if (node.Children.TryGetValue("port", out var p) && p is YamlScalarNode ps
                    && int.TryParse(ps.Value, out var parsedPort)) port = parsedPort;

                _offlineNodes.Add(new NodeVm
                {
                    Name = scalar.Value,
                    Type = type,
                    Server = server,
                    Port = port,
                    DelayText = "—"
                });
            }
        }

        ApplyNodeFilter();
    }

    public string CurrentNodeText
    {
        get
        {
            // 全局模式下真正生效的出口是 GLOBAL 这一层，它指向主分组，主分组再指向具体节点
            if (Settings.Mode == "global")
            {
                if (!string.IsNullOrEmpty(_globalExit))
                {
                    var inner = Groups.FirstOrDefault(x => x.Name == _globalExit);
                    if (inner != null && !string.IsNullOrEmpty(inner.Now)) return inner.Now;
                    return _globalExit;
                }
                return "全局（未选出口）";
            }

            var g = Groups.FirstOrDefault(x => x.Name == Settings.ProxyGroupName);
            if (g == null || string.IsNullOrEmpty(g.Now)) return "—";
            return g.Now;
        }
    }

    // ---------- 表单 ----------

    public string NewSubName { get => _newSubName; set => Set(ref _newSubName, value); }
    public string NewSubUrl { get => _newSubUrl; set => Set(ref _newSubUrl, value); }

    private string _editingSubscriptionId = "";
    private string _newSubUserAgent = "clash-verge/v1.7.0";

    public string NewSubUserAgent { get => _newSubUserAgent; set => Set(ref _newSubUserAgent, value); }
    public bool IsEditingSubscription => _editingSubscriptionId.Length > 0;
    public string SubscriptionSubmitText => IsEditingSubscription ? "保存修改" : "添加订阅";
    public string NewRuleType { get => _newRuleType; set => Set(ref _newRuleType, value); }
    public string NewRuleValue { get => _newRuleValue; set => Set(ref _newRuleValue, value); }
    public string NewRulePolicy { get => _newRulePolicy; set => Set(ref _newRulePolicy, value); }
    public bool NewRuleNoResolve { get => _newRuleNoResolve; set => Set(ref _newRuleNoResolve, value); }
    public string NewProviderName { get => _newProviderName; set => Set(ref _newProviderName, value); }
    public string NewProviderUrl { get => _newProviderUrl; set => Set(ref _newProviderUrl, value); }
    public string NewProviderBehavior { get => _newProviderBehavior; set => Set(ref _newProviderBehavior, value); }
    public string NewProviderFormat { get => _newProviderFormat; set => Set(ref _newProviderFormat, value); }
    public string NewProviderPolicy { get => _newProviderPolicy; set => Set(ref _newProviderPolicy, value); }
    public bool NewProviderNoResolve { get => _newProviderNoResolve; set => Set(ref _newProviderNoResolve, value); }

    public ProcessVm? SelectedProcess { get => _selectedProcess; set => Set(ref _selectedProcess, value); }

    public string NewAppPolicy { get => _newAppPolicy; set => Set(ref _newAppPolicy, value); }

    public bool MatchByPath
    {
        get => _matchByPath;
        set
        {
            if (_matchByPath == value) return;
            _matchByPath = value;
            OnPropertyChanged(nameof(MatchByPath));
            OnPropertyChanged(nameof(MatchByName));
        }
    }

    public bool MatchByName
    {
        get => !_matchByPath;
        set => MatchByPath = !value;
    }

    /// <summary>规则页“添加规则”区域当前显示哪一类表单：app / site / manual</summary>
    public string AddMode
    {
        get => _addMode;
        set
        {
            if (!Set(ref _addMode, value)) return;
            OnPropertyChanged(nameof(IsAddModeApp));
            OnPropertyChanged(nameof(IsAddModeSite));
            OnPropertyChanged(nameof(IsAddModeManual));
        }
    }

    public bool IsAddModeApp
    {
        get => _addMode == "app";
        set { if (value) AddMode = "app"; }
    }

    public bool IsAddModeSite
    {
        get => _addMode == "site";
        set { if (value) AddMode = "site"; }
    }

    public bool IsAddModeManual
    {
        get => _addMode == "manual";
        set { if (value) AddMode = "manual"; }
    }

    public string NewSiteValue { get => _newSiteValue; set => Set(ref _newSiteValue, value); }
    public string NewSiteMatchType { get => _newSiteMatchType; set => Set(ref _newSiteMatchType, value); }
    public string NewSitePolicy { get => _newSitePolicy; set => Set(ref _newSitePolicy, value); }
    public bool NewSiteNoResolve { get => _newSiteNoResolve; set => Set(ref _newSiteNoResolve, value); }

    /// <summary>「代理」页当前子页：nodes（分组与节点） / subs（订阅）</summary>
    public string ProxySection
    {
        get => _proxySection;
        set
        {
            if (!Set(ref _proxySection, value)) return;
            OnPropertyChanged(nameof(IsProxyNodes));
            OnPropertyChanged(nameof(IsProxySubs));
        }
    }

    public bool IsProxyNodes
    {
        get => _proxySection == "nodes";
        set { if (value) ProxySection = "nodes"; }
    }

    public bool IsProxySubs
    {
        get => _proxySection == "subs";
        set { if (value) ProxySection = "subs"; }
    }

    /// <summary>「连接与日志」页当前子页：conns / logs</summary>
    public string MonitorSection
    {
        get => _monitorSection;
        set
        {
            if (!Set(ref _monitorSection, value)) return;
            OnPropertyChanged(nameof(IsMonitorConns));
            OnPropertyChanged(nameof(IsMonitorLogs));
        }
    }

    public bool IsMonitorConns
    {
        get => _monitorSection == "conns";
        set { if (value) MonitorSection = "conns"; }
    }

    public bool IsMonitorLogs
    {
        get => _monitorSection == "logs";
        set { if (value) MonitorSection = "logs"; }
    }

    /// <summary>「分流规则」页当前子页：rules（应用/站点/手动） / sets（规则集） / sources（基础分流与导入）</summary>
    public string RuleSection
    {
        get => _ruleSection;
        set
        {
            if (!Set(ref _ruleSection, value)) return;
            OnPropertyChanged(nameof(IsRuleSectionRules));
            OnPropertyChanged(nameof(IsRuleSectionSets));
            OnPropertyChanged(nameof(IsRuleSectionSources));
        }
    }

    public bool IsRuleSectionRules
    {
        get => _ruleSection == "rules";
        set { if (value) RuleSection = "rules"; }
    }

    public bool IsRuleSectionSets
    {
        get => _ruleSection == "sets";
        set { if (value) RuleSection = "sets"; }
    }

    public bool IsRuleSectionSources
    {
        get => _ruleSection == "sources";
        set { if (value) RuleSection = "sources"; }
    }

    public string NewTestSiteName { get => _newTestSiteName; set => Set(ref _newTestSiteName, value); }
    public string NewTestSiteUrl { get => _newTestSiteUrl; set => Set(ref _newTestSiteUrl, value); }
    public bool IsTestingSites { get => _isTestingSites; set => Set(ref _isTestingSites, value); }

    // ---------- 命令 ----------

    public RelayCommand StartCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand ApplyCommand { get; }
    public RelayCommand RefreshProxiesCommand { get; }
    public RelayCommand TestDelayCommand { get; }
    public RelayCommand TestAllDelaysCommand { get; }
    public RelayCommand SelectNodeCommand { get; }

    public RelayCommand AddAppFromFileCommand { get; }
    public RelayCommand AddAppFromProcessCommand { get; }
    public RelayCommand DeleteAppRuleCommand { get; }
    public RelayCommand RefreshProcessesCommand { get; }

    public RelayCommand AddSubscriptionCommand { get; }
    public RelayCommand UpdateSubscriptionCommand { get; }
    public RelayCommand UpdateAllSubscriptionsCommand { get; }
    public RelayCommand DeleteSubscriptionCommand { get; }
    public RelayCommand EditSubscriptionCommand { get; }
    public RelayCommand CancelSubscriptionEditCommand { get; }

    public RelayCommand AddRuleCommand { get; }
    public RelayCommand DeleteRuleCommand { get; }
    public RelayCommand AddSiteRuleCommand { get; }
    public RelayCommand DeleteSiteRuleCommand { get; }
    public RelayCommand AddProviderCommand { get; }
    public RelayCommand DeleteProviderCommand { get; }
    public RelayCommand UpdateProviderCommand { get; }
    public RelayCommand UpdateAllProvidersCommand { get; }

    public RelayCommand AddTestSiteCommand { get; }
    public RelayCommand DeleteTestSiteCommand { get; }
    public RelayCommand MoveTestSiteUpCommand { get; }
    public RelayCommand MoveTestSiteDownCommand { get; }
    public RelayCommand RunSiteTestCommand { get; }

    public RelayCommand ImportProfileCommand { get; }
    public RelayCommand UseProfileCommand { get; }
    public RelayCommand ClearProfileCommand { get; }
    public RelayCommand DeleteProfileCommand { get; }

    public RelayCommand SaveSettingsCommand { get; }
    public RelayCommand DownloadCoreCommand { get; }
    public RelayCommand OpenConfigDirCommand { get; }
    public RelayCommand OpenLogDirCommand { get; }
    public RelayCommand CreateShortcutCommand { get; }
    public RelayCommand ClearLogsCommand { get; }
    public RelayCommand SaveLogsCommand { get; }
    public RelayCommand RefreshRulesCommand { get; }
    public RelayCommand RefreshConnectionsCommand { get; }
    public RelayCommand CloseAllConnectionsCommand { get; }
    public RelayCommand CloseConnectionCommand { get; }
    public RelayCommand CheckUpdateCommand { get; }
    public RelayCommand OpenReleasesCommand { get; }
    public RelayCommand InstallUpdateCommand { get; }

    public MainViewModel()
    {
        _store.Load();
        _builder = new ConfigBuilder(_store);
        NormalizeStoredRules();
        _core = new CoreManager(_store, _builder);

        _core.LogReceived += line => OnUi(() => AddLog(line));

        _core.RunningChanged += _ => OnUi(() =>
        {
            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(IsRunningNormal));
            OnPropertyChanged(nameof(IsStopped));
            OnPropertyChanged(nameof(StatusText));
            if (!_core.IsRunning)
            {
                Groups.Clear();
                ActiveRules.Clear();
                Connections.Clear();
                ConnectionsView.Clear();
                _connectionFirstSeen.Clear();
                RefreshConnectionFilterOptions();
                SelectedGroup = null;
                UpSpeedText = "0 B/s";
                DownSpeedText = "0 B/s";
                ClearTrafficSamples();
                RebuildHeroNodes();
                LoadOfflineNodes();
            }
        });

        _core.TrafficUpdated += (up, down) => OnUi(() =>
        {
            UpSpeedText = FormatSpeed(up);
            DownSpeedText = FormatSpeed(down);
            AddTrafficSample(up, down);
        });

        StartCommand = new RelayCommand(async _ => await EnableProxyAsync());
        StopCommand = new RelayCommand(async _ => await DisableProxyAsync());
        ApplyCommand = new RelayCommand(async _ => await ApplyConfigAsync());
        RefreshProxiesCommand = new RelayCommand(async _ => await RefreshProxiesAsync());

        TestDelayCommand = new RelayCommand(async p => await TestDelayAsync(p as NodeVm));
        TestAllDelaysCommand = new RelayCommand(async _ => await TestAllDelaysAsync());
        SelectNodeCommand = new RelayCommand(async p => await SelectNodeAsync(p as NodeVm));

        AddAppFromFileCommand = new RelayCommand(_ => AddAppFromFile());
        AddAppFromProcessCommand = new RelayCommand(_ => AddAppFromProcess());
        DeleteAppRuleCommand = new RelayCommand(p => DeleteAppRule(p as AppRule));
        RefreshProcessesCommand = new RelayCommand(_ => RefreshProcesses());

        AddSubscriptionCommand = new RelayCommand(async _ => await AddSubscriptionAsync());
        UpdateSubscriptionCommand = new RelayCommand(async p => await UpdateSubscriptionAsync(p as Subscription));
        UpdateAllSubscriptionsCommand = new RelayCommand(async _ => await UpdateAllSubscriptionsAsync());
        DeleteSubscriptionCommand = new RelayCommand(p => DeleteSubscription(p as Subscription));
        EditSubscriptionCommand = new RelayCommand(p =>
        {
            if (p is Subscription s) BeginSubscriptionEdit(s);
        });
        CancelSubscriptionEditCommand = new RelayCommand(_ => EndSubscriptionEdit());

        AddRuleCommand = new RelayCommand(_ => AddCustomRule());
        DeleteRuleCommand = new RelayCommand(p => DeleteCustomRule(p as CustomRule));
        AddSiteRuleCommand = new RelayCommand(_ => AddSiteRule());
        DeleteSiteRuleCommand = new RelayCommand(p => DeleteSiteRule(p as SiteRule));
        AddProviderCommand = new RelayCommand(_ => AddProvider());
        DeleteProviderCommand = new RelayCommand(p => DeleteProvider(p as RuleProvider));
        UpdateProviderCommand = new RelayCommand(async p => await UpdateProviderAsync(p as RuleProvider));
        UpdateAllProvidersCommand = new RelayCommand(async _ => await UpdateAllProvidersAsync());

        AddTestSiteCommand = new RelayCommand(_ => AddTestSite());
        DeleteTestSiteCommand = new RelayCommand(p => DeleteTestSite(p as TestSite));
        MoveTestSiteUpCommand = new RelayCommand(p => MoveTestSite(p as TestSite, -1));
        MoveTestSiteDownCommand = new RelayCommand(p => MoveTestSite(p as TestSite, 1));
        RunSiteTestCommand = new RelayCommand(async _ => await RunSiteTestAsync());

        ImportProfileCommand = new RelayCommand(_ => ImportProfile());
        UseProfileCommand = new RelayCommand(p => UseProfile(p as ImportedProfile));
        ClearProfileCommand = new RelayCommand(_ => ClearProfile());
        DeleteProfileCommand = new RelayCommand(p => DeleteProfile(p as ImportedProfile));

        SaveSettingsCommand = new RelayCommand(async _ => await SaveSettingsAsync());
        DownloadCoreCommand = new RelayCommand(async _ => await DownloadCoreAsync());
        OpenConfigDirCommand = new RelayCommand(_ => OpenFolder(Paths.Root));
        OpenLogDirCommand = new RelayCommand(_ => OpenFolder(Paths.LogsDir));
        CreateShortcutCommand = new RelayCommand(_ =>
        {
            Shortcuts.CreateDesktopShortcut(out var msg);
            if (Shortcuts.Exists && !Settings.DesktopShortcutCreated)
            {
                Settings.DesktopShortcutCreated = true;
                _store.SaveSettings();
            }
            Toast = msg;
        });
        ClearLogsCommand = new RelayCommand(_ =>
        {
            Logs.Clear();
            LogView.Clear();
        });
        SaveLogsCommand = new RelayCommand(_ => SaveLogs());
        RefreshRulesCommand = new RelayCommand(async _ => await RefreshRulesAsync());
        RefreshConnectionsCommand = new RelayCommand(async _ => await RefreshConnectionsAsync());
        CloseAllConnectionsCommand = new RelayCommand(async _ => await CloseAllConnectionsAsync());
        CloseConnectionCommand = new RelayCommand(async p => await CloseConnectionAsync(p as ConnectionVm));
        CheckUpdateCommand = new RelayCommand(async _ => await CheckUpdateAsync(silent: false));
        OpenReleasesCommand = new RelayCommand(_ => OpenReleases());
        InstallUpdateCommand = new RelayCommand(async _ => await InstallUpdateAsync(), _ => CanInstallUpdate);

        ReloadCollections();
        RefreshSubscriptionStatus();
        _systemProxyOn = SystemProxy.IsEnabled();
        RefreshProcesses();
    }

    // ---------- 初始化 ----------

    public async Task InitializeAsync()
    {
        StartStatusTimer();

        if (Settings.AutoEnableProxyOnStart) await EnableProxyAsync();
        else LoadOfflineNodes(); // 不自动开代理时也先把订阅里的节点列出来

        _ = Task.Run(AutoUpdateLoopAsync);
        _ = CheckUpdateAsync(silent: true);
    }

    private DispatcherTimer? _statusTimer;

    /// <summary>每分钟刷新订阅“下次更新”提示</summary>
    private void StartStatusTimer()
    {
        if (_statusTimer != null) return;

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _statusTimer.Tick += (_, _) => RefreshSubscriptionStatus();
        _statusTimer.Start();
    }

    /// <summary>按上次更新时间与自动更新间隔计算订阅的下次更新时间</summary>
    public void RefreshSubscriptionStatus()
    {
        var hours = Settings.SubscriptionUpdateHours;

        foreach (var sub in Subscriptions)
        {
            if (!sub.Enabled)
            {
                sub.NextUpdateText = "未启用";
                continue;
            }

            if (hours <= 0)
            {
                sub.NextUpdateText = "自动更新已关闭";
                continue;
            }

            if (sub.LastUpdate == null)
            {
                sub.NextUpdateText = "等待首次更新";
                continue;
            }

            var next = sub.LastUpdate.Value.AddHours(hours);
            sub.NextUpdateText = next <= DateTime.Now
                ? "已到期，等待自动更新"
                : $"约 {next:MM-dd HH:mm}";
        }
    }

    private void ReloadCollections()
    {
        Subscriptions.Clear();
        foreach (var s in _store.Subscriptions)
        {
            HookSubscription(s);
            Subscriptions.Add(s);
        }

        Providers.Clear();
        foreach (var p in _store.Rules.Providers)
        {
            HookRuleItem(p);
            Providers.Add(p);
        }

        CustomRules.Clear();
        foreach (var r in _store.Rules.CustomRules)
        {
            HookRuleItem(r);
            CustomRules.Add(r);
        }

        AppRules.Clear();
        foreach (var a in _store.Rules.AppRules)
        {
            HookRuleItem(a);
            AppRules.Add(a);
        }

        SiteRules.Clear();
        foreach (var s in _store.Rules.SiteRules)
        {
            HookRuleItem(s);
            SiteRules.Add(s);
        }

        TestSites.Clear();
        foreach (var t in _store.Settings.TestSites ?? new List<TestSite>())
        {
            HookTestSite(t);
            TestSites.Add(t);
        }

        Profiles.Clear();
        foreach (var p in _store.Rules.Profiles) Profiles.Add(p);

        RebuildPolicyOptions();
    }

    // ---------- 内核 ----------

    public async Task StartCoreAsync()
    {
        try
        {
            Toast = "正在启动内核…";
            var (ok, message) = await _core.StartAsync();

            if (!ok)
            {
                Toast = Settings.EnableTun && !IsAdministrator()
                    ? message + "（TUN 模式需要管理员权限：请右键以管理员身份运行 Kite，或在设置里关闭 TUN 后重试）"
                    : message;
                return;
            }

            Toast = message;

            HasPendingChanges = false;

            var version = await Api.GetVersionAsync();
            CoreVersion = version != null ? "mihomo " + version.Version : "";

            await RefreshProxiesAsync();
            await RefreshRulesAsync();
            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(IsRunningNormal));
            OnPropertyChanged(nameof(IsStopped));
            OnPropertyChanged(nameof(StatusText));
        }
        catch (Exception ex)
        {
            Toast = Settings.EnableTun && !IsAdministrator()
                ? "启动失败：" + ex.Message + "（TUN 模式需要管理员权限，可右键以管理员身份运行 Kite）"
                : "启动失败：" + ex.Message;
        }
    }

    public async Task StopCoreAsync()
    {
        try
        {
            // 停止前先清理全部代理链路
            try { await _core.CloseAllConnectionsAsync(); } catch { }

            if (_systemProxyOn)
            {
                SystemProxy.Set(false, Settings.MixedPort);
                _systemProxyOn = SystemProxy.IsEnabled();
                OnPropertyChanged(nameof(SystemProxyOn));
            }

            await _core.StopAsync();

            Toast = "内核已停止，代理链路已全部清理";
            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(IsRunningNormal));
            OnPropertyChanged(nameof(IsStopped));
            OnPropertyChanged(nameof(StatusText));
        }
        catch (Exception ex)
        {
            Toast = "停止失败：" + ex.Message;
        }
    }

    public async Task ApplyConfigAsync()
    {
        try
        {
            _store.SaveAll();
            ApplyRunAtStartup();
            Toast = "正在应用配置…";
            var (ok, message) = await _core.ReloadAsync();
            Toast = message;
            if (ok)
            {
                HasPendingChanges = false;
            }
            if (ok && _core.IsRunning)
            {
                await RefreshProxiesAsync();
                await RefreshRulesAsync();
            }
        }
        catch (Exception ex)
        {
            Toast = "应用配置失败：" + ex.Message;
        }
    }

    private async Task SetModeAsync(string mode)
    {
        var previous = Settings.Mode;
        Settings.Mode = mode;
        _store.SaveSettings();
        NotifyMode();

        if (!_core.IsRunning)
        {
            Toast = $"已切换为{ModeText}（内核未运行，启动后按此模式生效）";
            return;
        }

        if (!await Api.SetModeAsync(mode))
        {
            // 切换失败时读回内核真实模式，避免界面显示与内核不一致
            var actual = await Api.GetModeAsync();
            Settings.Mode = string.IsNullOrWhiteSpace(actual) ? previous : actual;
            _store.SaveSettings();
            NotifyMode();
            Toast = "切换代理模式失败：内核没有响应，请点「应用配置」重试";
            return;
        }

        if (mode == "global")
        {
            // 切到全局时立刻把 GLOBAL 出口指到主分组，否则内核会停在 DIRECT 上
            _globalExit = "";
            await EnsureGlobalRouteAsync();
            Toast = "已切换到全局代理，出口：" + CurrentNodeText;
        }
        else
        {
            Toast = mode switch
            {
                "rule" => "已切换到规则模式，按分流规则表匹配",
                _ => "已切换到直连模式"
            };
        }
    }

    private void NotifyMode()
    {
        OnPropertyChanged(nameof(IsRuleMode));
        OnPropertyChanged(nameof(IsGlobalMode));
        OnPropertyChanged(nameof(IsDirectMode));
        OnPropertyChanged(nameof(ModeText));
    }

    // ---------- 开启 / 关闭代理 ----------

    /// <summary>开启代理：启动内核，再把系统代理指向本地端口</summary>
    public async Task EnableProxyAsync()
    {
        if (!_core.IsRunning) await StartCoreAsync();
        if (!_core.IsRunning) return;

        SystemProxyOn = true;
        Toast = _systemProxyOn
            ? $"代理已开启（127.0.0.1:{Settings.MixedPort}）"
            : "内核已启动，但系统代理未设置成功，可在概览页手动打开";
    }

    /// <summary>关闭代理：先还原系统代理，再停止内核并清理全部代理链路</summary>
    public async Task DisableProxyAsync()
    {
        if (_systemProxyOn) SystemProxyOn = false;
        if (_core.IsRunning) await StopCoreAsync();

        if (!_core.IsRunning) Toast = "代理已关闭";
    }

    // ---------- 应用分流 ----------

    public void RefreshProcesses()
    {
        try
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<ProcessVm>();

            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    var name = p.ProcessName + ".exe";
                    if (!seen.Add(name)) continue;

                    var path = "";
                    try { path = p.MainModule?.FileName ?? ""; } catch { }

                    list.Add(new ProcessVm { Name = name, Path = path, Title = p.MainWindowTitle ?? "" });
                }
                catch
                {
                    // 个别系统进程读不到信息，跳过
                }
                finally
                {
                    p.Dispose();
                }
            }

            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

            RunningProcesses.Clear();
            foreach (var p in list) RunningProcesses.Add(p);
        }
        catch (Exception ex)
        {
            Toast = "读取进程列表失败：" + ex.Message;
        }
    }

    private void AddAppFromFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "程序|*.exe|所有文件|*.*",
            Title = "选择要单独分流的程序",
            Multiselect = false
        };

        if (dialog.ShowDialog() != true) return;
        AddAppRule(Path.GetFileName(dialog.FileName), dialog.FileName);
    }

    private void AddAppFromProcess()
    {
        if (SelectedProcess == null)
        {
            Toast = "请先在列表里选一个正在运行的程序";
            return;
        }

        AddAppRule(SelectedProcess.Name, SelectedProcess.Path);
    }

    private void AddAppRule(string name, string path)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            Toast = "没有识别到进程名";
            return;
        }

        var matchBy = MatchByPath && !string.IsNullOrWhiteSpace(path) ? "path" : "name";
        var key = matchBy == "path" ? path : name;

        var exists = AppRules.Any(a =>
            a.Policy == NewAppPolicy &&
            string.Equals(a.MatchBy == "path" ? a.ProcessPath : a.ProcessName, key, StringComparison.OrdinalIgnoreCase));

        if (exists)
        {
            Toast = $"“{name}”已经在列表里了";
            return;
        }

        var rule = new AppRule
        {
            ProcessName = name,
            ProcessPath = path ?? "",
            MatchBy = matchBy,
            Policy = NewAppPolicy,
            Enabled = true
        };

        _store.Rules.AppRules.Add(rule);
        HookRuleItem(rule);
        AppRules.Add(rule);
        SaveConfigRules();
        RebuildPolicyOptions();
        Toast = $"已添加 {name}（{rule.MatchDisplay}），点“应用配置”后生效";
    }

    private void DeleteAppRule(AppRule? rule)
    {
        if (rule == null) return;
        UnhookRuleItem(rule);
        _store.Rules.AppRules.Remove(rule);
        AppRules.Remove(rule);
        SaveConfigRules();
        RebuildPolicyOptions();
        Toast = "已删除，点“应用配置”后生效";
    }

    /// <summary>应用规则的启用状态、策略在表格里直接改，改完立刻落盘（生效仍需点“应用配置”）</summary>
    private void HookRuleItem(INotifyPropertyChanged item)
    {
        item.PropertyChanged -= OnRuleItemChanged;
        item.PropertyChanged += OnRuleItemChanged;
    }

    private void UnhookRuleItem(INotifyPropertyChanged item) => item.PropertyChanged -= OnRuleItemChanged;

    private void OnRuleItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        // RebuildPolicyOptions 里为了刷新下拉显示会主动 Refresh(Policy)，不是真实改动
        if (_suppressRuleDirty) return;
        SaveConfigRules();
    }

    private void HookSubscription(Subscription sub)
    {
        sub.PropertyChanged -= OnSubscriptionChanged;
        sub.PropertyChanged += OnSubscriptionChanged;
    }

    private void UnhookSubscription(Subscription sub) => sub.PropertyChanged -= OnSubscriptionChanged;

    private void OnSubscriptionChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 更新过程中刷新的这些字段不代表用户改了配置
        if (e.PropertyName is nameof(Subscription.Error) or nameof(Subscription.NodeCount) or nameof(Subscription.LastUpdate))
            return;

        _store.SaveSubscriptions();
        MarkConfigDirty();
    }

    private void HookTestSite(TestSite site)
    {
        site.PropertyChanged -= OnTestSiteChanged;
        site.PropertyChanged += OnTestSiteChanged;
    }

    private void UnhookTestSite(TestSite site) => site.PropertyChanged -= OnTestSiteChanged;

    private void OnTestSiteChanged(object? sender, PropertyChangedEventArgs e) => _store.SaveSettings();

    /// <summary>重建策略下拉项：具体策略 + 导入配置的分组 + “跟随某个应用/站点条目”的引用</summary>
    public void RebuildPolicyOptions()
    {
        var list = new List<PolicyOption>();

        void Add(string value, string display)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            if (list.Any(x => string.Equals(x.Value, value, StringComparison.OrdinalIgnoreCase))) return;
            list.Add(new PolicyOption { Value = value, Display = display });
        }

        Add(Settings.ProxyGroupName, $"{Settings.ProxyGroupName}（主分组，走代理）");
        Add("DIRECT", "DIRECT（直连）");
        Add("REJECT", "REJECT（拦截）");
        Add("AUTO", "AUTO（自动选最快节点）");

        foreach (var g in _builder.GetImportedGroupNames()) Add(g, $"{g}（导入配置的分组）");

        foreach (var a in _store.Rules.AppRules)
        {
            var key = a.RefKey;
            if (string.IsNullOrWhiteSpace(key)) continue;
            var suffix = a.MatchBy == "path" ? "（按路径）" : "";
            Add($"@app:{key}", $"跟随应用：{a.ProcessName}{suffix}");
        }

        foreach (var s in _store.Rules.SiteRules)
        {
            var key = s.Value.Trim();
            if (key.Length == 0) continue;
            Add($"@site:{key}", $"跟随{s.KindDisplay}：{key}");
        }

        // 已经在用但不在上面列表里的值（历史遗留的分组名，或指向已删除条目的失效引用）
        foreach (var used in UsedPolicies())
        {
            if (list.Any(x => string.Equals(x.Value, used, StringComparison.OrdinalIgnoreCase))) continue;
            Add(used, used.StartsWith("@", StringComparison.Ordinal) ? $"⚠ 失效引用 {used}" : used);
        }

        // 原地增删改，不能整表清空：清空会让已经打开的下拉框丢选中项，还会把空值写回规则
        for (var i = PolicyOptions.Count - 1; i >= 0; i--)
        {
            if (!list.Any(x => string.Equals(x.Value, PolicyOptions[i].Value, StringComparison.OrdinalIgnoreCase)))
                PolicyOptions.RemoveAt(i);
        }

        for (var i = 0; i < list.Count; i++)
        {
            var want = list[i];
            var exist = PolicyOptions.FirstOrDefault(x =>
                string.Equals(x.Value, want.Value, StringComparison.OrdinalIgnoreCase));
            if (exist == null) PolicyOptions.Insert(Math.Min(i, PolicyOptions.Count), want);
            else exist.Display = want.Display;
        }

        // 保险：让界面重新取一次当前值
        OnPropertyChanged(nameof(NewAppPolicy));
        OnPropertyChanged(nameof(NewSitePolicy));
        OnPropertyChanged(nameof(NewRulePolicy));
        OnPropertyChanged(nameof(NewProviderPolicy));

        _suppressRuleDirty = true;
        try
        {
            foreach (var r in _store.Rules.CustomRules) r.Refresh(nameof(r.Policy));
            foreach (var a in _store.Rules.AppRules) a.Refresh(nameof(a.Policy));
            foreach (var s in _store.Rules.SiteRules) s.Refresh(nameof(s.Policy));
            foreach (var p in _store.Rules.Providers) p.Refresh(nameof(p.Policy));
        }
        finally
        {
            _suppressRuleDirty = false;
        }
    }

    private IEnumerable<string> UsedPolicies()
    {
        foreach (var r in _store.Rules.CustomRules) yield return r.Policy;
        foreach (var a in _store.Rules.AppRules) yield return a.Policy;
        foreach (var s in _store.Rules.SiteRules) yield return s.Policy;
        foreach (var p in _store.Rules.Providers) yield return p.Policy;
    }

    // ---------- 节点 ----------

    public async Task RefreshProxiesAsync()
    {
        try
        {
            if (!_core.IsRunning)
            {
                Groups.Clear();
                SelectedGroup = null;
                RebuildHeroNodes();
                LoadOfflineNodes();
                return;
            }

            var resp = await Api.GetProxiesAsync();
            if (resp == null) return;

            // GLOBAL 是全局模式的总出口，由应用统一固定在主分组上，不作为普通分组给用户选
            resp.Proxies.TryGetValue("GLOBAL", out var globe);
            _globalExit = globe?.Now ?? "";

            var groupTypes = new[] { "Selector", "URLTest", "Fallback", "LoadBalance" };
            var list = new List<GroupVm>();

            foreach (var kv in resp.Proxies)
            {
                var info = kv.Value;
                if (kv.Key == "GLOBAL") continue;
                if (!groupTypes.Contains(info.Type, StringComparer.OrdinalIgnoreCase)) continue;
                if (info.All == null || info.All.Count == 0) continue;

                var g = new GroupVm { Name = kv.Key, Type = info.Type, Now = info.Now };
                foreach (var name in info.All)
                {
                    if (resp.Proxies.TryGetValue(name, out var child))
                    {
                        g.Nodes.Add(new NodeVm
                        {
                            Name = name,
                            Type = child.Type,
                            DelayMs = child.LastDelay,
                            DelayText = child.LastDelay > 0 ? child.LastDelay + " ms" : "—",
                            IsCurrent = name == info.Now
                        });
                    }
                    else
                    {
                        g.Nodes.Add(new NodeVm { Name = name, Type = "", DelayText = "—" });
                    }
                }
                list.Add(g);
            }

            // 主分组排最前
            list.Sort((a, b) =>
            {
                var am = a.Name == Settings.ProxyGroupName ? 0 : 1;
                var bm = b.Name == Settings.ProxyGroupName ? 0 : 1;
                return am != bm ? am.CompareTo(bm) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            var previous = SelectedGroup?.Name;
            Groups.Clear();
            foreach (var g in list) Groups.Add(g);

            SelectedGroup = Groups.FirstOrDefault(g => g.Name == previous) ?? Groups.FirstOrDefault();
            RebuildHeroNodes();

            // 每次刷新顺手校正全局出口，防止被外部客户端或手工切换改回 DIRECT
            await EnsureGlobalRouteAsync();
            OnPropertyChanged(nameof(CurrentNodeText));
        }
        catch (Exception ex)
        {
            Toast = "读取节点失败：" + ex.Message;
        }
    }

    /// <summary>
    /// 全局模式下把 GLOBAL 出口固定到主分组。mihomo 的 global 模式只看 GLOBAL 这一层，
    /// 不显式设置时它会停在候选列表第一项（DIRECT），表现就是“选了全局却还是本机 IP”。
    /// </summary>
    private async Task EnsureGlobalRouteAsync()
    {
        if (Settings.Mode != "global" || !_core.IsRunning) return;

        var target = string.IsNullOrWhiteSpace(Settings.ProxyGroupName) ? "PROXY" : Settings.ProxyGroupName;
        if (string.Equals(_globalExit, target, StringComparison.Ordinal)) return;

        if (await Api.PinGlobalAsync(target))
        {
            _globalExit = await Api.GetGlobalNowAsync();
            OnPropertyChanged(nameof(CurrentNodeText));
        }
    }

    /// <summary>节点测速：优先用已添加并启用的测试点逐个测，没有测试点才回退到设置里的测速地址</summary>
    public async Task TestDelayAsync(NodeVm? node)
    {
        if (node == null) return;

        if (!_core.IsRunning)
        {
            await TestDelayByTcpAsync(node);
            return;
        }

        node.DelayText = "测速中";
        node.DelayDetail = "";

        var sites = EnabledTestSites();
        if (sites.Count == 0)
        {
            var ms = await Api.TestDelayAsync(node.Name, Settings.DelayTestUrl);
            node.DelayMs = ms;
            node.DelayText = ms > 0 ? ms + " ms" : "超时";
            node.DelayDetail = "没有启用的测试点，用的是设置里的备用测速地址";
            if (SortNodesByDelay) ApplyNodeFilter();
            return;
        }

        var delays = await Task.WhenAll(sites.Select(s => Api.TestDelayAsync(node.Name, s.Url)));

        var parts = new List<string>();
        for (var i = 0; i < sites.Count; i++)
        {
            parts.Add($"{sites[i].Name} {(delays[i] > 0 ? delays[i] + "ms" : "超时")}");
        }

        node.DelayMs = delays[0];
        node.DelayText = delays[0] > 0 ? delays[0] + " ms" : "超时";
        node.DelayDetail = string.Join(" · ", parts);
        if (SortNodesByDelay) ApplyNodeFilter();
    }

    public async Task TestAllDelaysAsync()
    {
        var nodes = NodeList.ToList();
        if (nodes.Count == 0)
        {
            Toast = "没有可测速的节点";
            return;
        }

        var offline = !_core.IsRunning;
        Toast = offline ? "代理未开启：正在用 TCP 握手估算延迟…" : "正在测速…";

        await Task.WhenAll(nodes.Select(TestDelayAsync));

        Toast = offline ? "测速完成（未开启代理时按 TCP 握手估算）" : "测速完成";
    }

    /// <summary>未开启代理时直接连节点服务器端口，用 TCP 握手耗时估一个延迟（UDP 类节点测不了）</summary>
    private async Task TestDelayByTcpAsync(NodeVm node)
    {
        node.DelayText = "测速中";
        node.DelayDetail = "";

        var udpOnly = node.Type.ToLowerInvariant() is "hysteria" or "hysteria2" or "hy2" or "tuic" or "wireguard";
        if (udpOnly || string.IsNullOrWhiteSpace(node.Server) || node.Port <= 0)
        {
            node.DelayMs = 0;
            node.DelayText = "—";
            node.DelayDetail = udpOnly
                ? $"{node.Type} 走 UDP，未开启代理时无法估算延迟，开启代理后再测"
                : "订阅缓存里没有服务器地址，开启代理后再测";
            if (SortNodesByDelay) ApplyNodeFilter();
            return;
        }

        var sw = Stopwatch.StartNew();
        var ok = false;
        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            await client.ConnectAsync(node.Server, node.Port, cts.Token).ConfigureAwait(false);
            ok = client.Connected;
        }
        catch
        {
            // 连不上就是超时/不可达，直接体现在延迟列
        }

        sw.Stop();

        node.DelayMs = ok ? (int)sw.ElapsedMilliseconds : 0;
        node.DelayText = ok ? node.DelayMs + " ms" : "超时";
        node.DelayDetail = ok
            ? $"未开启代理，TCP 连接 {node.Server}:{node.Port} 的握手耗时"
            : $"未开启代理，TCP 连接 {node.Server}:{node.Port} 失败";
        if (SortNodesByDelay) ApplyNodeFilter();
    }

    private List<TestSite> EnabledTestSites() =>
        TestSites.Where(s => s.Enabled && !string.IsNullOrWhiteSpace(s.Url)).ToList();

    // ---------- 测试站点与连通性测试 ----------

    private void AddTestSite()
    {
        var name = NewTestSiteName.Trim();
        var url = NewTestSiteUrl.Trim();

        if (url.Length == 0)
        {
            Toast = "请填写测试站点地址，例如 https://github.com";
            return;
        }

        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = "https://" + url;
        }

        if (TestSites.Any(s => string.Equals(s.Url, url, StringComparison.OrdinalIgnoreCase)))
        {
            Toast = "这个测试点已经在列表里了";
            return;
        }

        if (name.Length == 0) name = GuessSiteName(url);

        var site = new TestSite { Name = name, Url = url, Enabled = true };

        _store.Settings.TestSites ??= new List<TestSite>();
        _store.Settings.TestSites.Add(site);
        HookTestSite(site);
        TestSites.Add(site);
        _store.SaveSettings();

        NewTestSiteName = "";
        NewTestSiteUrl = "";
        Toast = $"已添加测试点 {name}，节点测速会优先用它";
    }

    private static string GuessSiteName(string url)
    {
        try
        {
            var host = new Uri(url).Host;
            if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) host = host.Substring(4);
            var dot = host.IndexOf('.');
            if (dot > 0) host = host.Substring(0, dot);
            return host.Length == 0 ? url : char.ToUpperInvariant(host[0]) + host.Substring(1);
        }
        catch
        {
            return url;
        }
    }

    private void DeleteTestSite(TestSite? site)
    {
        if (site == null) return;
        UnhookTestSite(site);
        _store.Settings.TestSites?.Remove(site);
        TestSites.Remove(site);
        _store.SaveSettings();
        Toast = "测试点已删除";
    }

    private void MoveTestSite(TestSite? site, int offset)
    {
        if (site == null) return;

        var i = TestSites.IndexOf(site);
        var j = i + offset;
        if (i < 0 || j < 0 || j >= TestSites.Count) return;

        TestSites.Move(i, j);

        var stored = _store.Settings.TestSites;
        if (stored != null && stored.Count == TestSites.Count)
        {
            stored.RemoveAt(i);
            stored.Insert(j, site);
        }

        _store.SaveSettings();
        Toast = $"已调整顺序：{site.Name} 现在是第 {j + 1} 个测试点（延迟取最靠前的启用项）";
    }

    /// <summary>逐个测试站点能不能访问：直连一次、经本地代理一次，两边对比</summary>
    /// <summary>逐个测试站点能不能访问：直连一次、经本地代理一次，两边对比</summary>
    public async Task RunSiteTestAsync()
    {
        if (IsTestingSites) return;

        var sites = EnabledTestSites();
        if (sites.Count == 0)
        {
            Toast = "没有启用的测试站点";
            return;
        }

        IsTestingSites = true;

        SiteTestResults.Clear();
        var rows = new List<SiteTestResultVm>();
        foreach (var s in sites)
        {
            var row = new SiteTestResultVm
            {
                Name = s.Name,
                Url = s.Url,
                DirectText = "测试中…",
                ProxyText = "测试中…"
            };
            rows.Add(row);
            SiteTestResults.Add(row);
        }

        var proxyUrl = _core.IsRunning ? $"http://127.0.0.1:{Settings.MixedPort}" : null;

        try
        {
            await Task.WhenAll(sites.Select(async (s, i) =>
            {
                var row = rows[i];
                var direct = await ProbeAsync(s.Url, null);

                (bool Ok, int Status, long Ms, string Error) viaProxy;
                if (proxyUrl == null) viaProxy = (false, 0, 0L, "内核未运行");
                else viaProxy = await ProbeAsync(s.Url, proxyUrl);

                OnUi(() =>
                {
                    row.DirectText = FormatProbe(direct);
                    row.ProxyText = proxyUrl == null ? "内核未运行" : FormatProbe(viaProxy);
                    row.SetVerdict(direct.Ok, viaProxy.Ok);
                    row.SetProbe(true, direct.Ok, direct.Ok ? (int)direct.Ms : -1);
                    row.SetProbe(false, viaProxy.Ok, viaProxy.Ok ? (int)viaProxy.Ms : -1);
                    row.MarkTested();
                });
            }));

            Toast = "站点测试完成";
        }
        catch (Exception ex)
        {
            Toast = "站点测试出错：" + ex.Message;
        }
        finally
        {
            IsTestingSites = false;
        }
    }

    private static string FormatProbe((bool Ok, int Status, long Ms, string Error) r) =>
        r.Ok ? $"{r.Status} · {r.Ms} ms" : (r.Error == "timeout" ? "超时" : "失败");

    private static async Task<(bool Ok, int Status, long Ms, string Error)> ProbeAsync(string url, string? proxy, int timeoutMs = 8000)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var handler = new HttpClientHandler { AllowAutoRedirect = true };
            if (proxy == null)
            {
                handler.UseProxy = false;
            }
            else
            {
                handler.Proxy = new WebProxy(proxy);
                handler.UseProxy = true;
            }

            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(timeoutMs) };
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Kite/1.1");

            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            sw.Stop();
            return (true, (int)resp.StatusCode, sw.ElapsedMilliseconds, "");
        }
        catch (TaskCanceledException)
        {
            sw.Stop();
            return (false, 0, sw.ElapsedMilliseconds, "timeout");
        }
        catch
        {
            sw.Stop();
            return (false, 0, sw.ElapsedMilliseconds, "error");
        }
    }

    public async Task SelectNodeAsync(NodeVm? node)
    {
        if (node == null) return;

        // 未开启代理时列表里是订阅缓存预览，双击/「使用」直接顺手把代理打开，不再让用户多按一次
        if (!_core.IsRunning)
        {
            Toast = $"正在开启代理并切换到 {node.Name}…";
            await EnableProxyAsync();
            if (!_core.IsRunning) return;
        }

        // 优先在正在查看的分组里切换，其次找包含该节点的分组
        var group = SelectedGroup != null && SelectedGroup.Nodes.Any(n => n.Name == node.Name)
            ? SelectedGroup
            : Groups.FirstOrDefault(g => g.Nodes.Any(n => n.Name == node.Name));

        if (group == null)
        {
            Toast = $"配置里没有找到节点 {node.Name}，试试「刷新列表」";
            return;
        }

        if (!ReferenceEquals(group, SelectedGroup)) SelectedGroup = group;

        var target = group.Nodes.FirstOrDefault(n => n.Name == node.Name) ?? node;
        await SelectNodeInGroupAsync(group, target);
    }

    /// <summary>在指定分组里切换节点：代理页双击和概览下拉共用</summary>
    private async Task SelectNodeInGroupAsync(GroupVm? group, NodeVm? node)
    {
        if (node == null || group == null || !_core.IsRunning) return;

        if (await Api.SelectProxyAsync(group.Name, node.Name))
        {
            foreach (var n in group.Nodes) n.IsCurrent = n == node;
            group.Now = node.Name;

            // 全局模式下换节点也要确认 GLOBAL 仍指向主分组，否则换了不生效
            await EnsureGlobalRouteAsync();

            if (ReferenceEquals(group, PrimaryGroup)) SetHeroNodeName(node.Name);

            OnPropertyChanged(nameof(CurrentNodeText));
            Toast = $"已切换到 {node.Name}";
        }
        else
        {
            Toast = "切换失败";
        }
    }

    // ---------- 订阅 ----------

    private async Task AddSubscriptionAsync()
    {
        var url = NewSubUrl.Trim();
        if (url.Length == 0)
        {
            Toast = "请先填写订阅链接";
            return;
        }

        var userAgent = string.IsNullOrWhiteSpace(NewSubUserAgent) ? "clash-verge/v1.7.0" : NewSubUserAgent.Trim();

        // 编辑已有订阅：只保存字段，是否重新拉取由用户点「更新」决定
        if (IsEditingSubscription)
        {
            var editing = Subscriptions.FirstOrDefault(s => s.Id == _editingSubscriptionId);
            if (editing != null)
            {
                var urlChanged = !string.Equals(editing.Url, url, StringComparison.Ordinal);
                editing.Name = string.IsNullOrWhiteSpace(NewSubName) ? editing.Name : NewSubName.Trim();
                editing.Url = url;
                editing.UserAgent = userAgent;
                _store.SaveSubscriptions();
                RefreshView(Subscriptions);
                EndSubscriptionEdit();
                Toast = urlChanged ? "订阅已保存，点「更新」重新拉取节点" : "订阅已保存";
                return;
            }
            EndSubscriptionEdit();
        }

        var sub = new Subscription
        {
            Name = string.IsNullOrWhiteSpace(NewSubName) ? $"订阅 {Subscriptions.Count + 1}" : NewSubName.Trim(),
            Url = url,
            UserAgent = userAgent
        };

        _store.Subscriptions.Add(sub);
        HookSubscription(sub);
        Subscriptions.Add(sub);
        _store.SaveSubscriptions();
        MarkConfigDirty();

        EndSubscriptionEdit();

        await UpdateSubscriptionAsync(sub);
    }

    private void BeginSubscriptionEdit(Subscription sub)
    {
        _editingSubscriptionId = sub.Id;
        NewSubName = sub.Name;
        NewSubUrl = sub.Url;
        NewSubUserAgent = string.IsNullOrWhiteSpace(sub.UserAgent) ? "clash-verge/v1.7.0" : sub.UserAgent;
        OnPropertyChanged(nameof(IsEditingSubscription));
        OnPropertyChanged(nameof(SubscriptionSubmitText));
        Toast = $"正在编辑：{sub.Name}";
    }

    private void EndSubscriptionEdit()
    {
        _editingSubscriptionId = "";
        NewSubName = "";
        NewSubUrl = "";
        NewSubUserAgent = "clash-verge/v1.7.0";
        OnPropertyChanged(nameof(IsEditingSubscription));
        OnPropertyChanged(nameof(SubscriptionSubmitText));
    }

    public async Task UpdateSubscriptionAsync(Subscription? sub)
    {
        if (sub == null) return;

        sub.Error = "更新中…";
        RefreshView(Subscriptions);

        var (nodes, error, info) = await SubscriptionService.FetchAsync(sub);
        if (nodes.Count > 0)
        {
            SubscriptionService.SaveCache(sub.Id, nodes);
            sub.NodeCount = nodes.Count;
            sub.LastUpdate = DateTime.Now;
            sub.Error = "";
            sub.ApplyUserInfo(info);
            Toast = $"{sub.Name} 更新完成，共 {nodes.Count} 个节点";
        }
        else
        {
            sub.Error = error;
            Toast = $"{sub.Name} 更新失败：{error}";
        }

        _store.SaveSubscriptions();
        RefreshSubscriptionStatus();
        RefreshView(Subscriptions);

        if (_core.IsRunning) await ApplyConfigAsync();
        else LoadOfflineNodes();
    }

    private async Task UpdateAllSubscriptionsAsync()
    {
        foreach (var sub in Subscriptions.Where(s => s.Enabled).ToList())
        {
            await UpdateSubscriptionAsync(sub);
        }
    }

    private void DeleteSubscription(Subscription? sub)
    {
        if (sub == null) return;

        if (sub.Id == _editingSubscriptionId) EndSubscriptionEdit();

        UnhookSubscription(sub);
        _store.Subscriptions.Remove(sub);
        Subscriptions.Remove(sub);
        SubscriptionService.DeleteCache(sub.Id);
        _store.SaveSubscriptions();
        MarkConfigDirty();
        RefreshSubscriptionStatus();
        Toast = $"已删除订阅 {sub.Name}";

        if (_core.IsRunning) _ = ApplyConfigAsync();
        else LoadOfflineNodes();
    }

    private async Task AutoUpdateLoopAsync()
    {
        while (true)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(10));
                var hours = Settings.SubscriptionUpdateHours;
                if (hours <= 0) continue;

                var due = Subscriptions
                    .Where(s => s.Enabled && (s.LastUpdate == null || (DateTime.Now - s.LastUpdate.Value).TotalHours >= hours))
                    .ToList();

                foreach (var sub in due) await UpdateSubscriptionAsync(sub);
            }
            catch
            {
                // 后台循环出错不影响主流程
            }
        }
    }

    // ---------- 规则 ----------

    private void AddCustomRule()
    {
        if (string.IsNullOrWhiteSpace(NewRuleValue))
        {
            Toast = "请填写规则内容，例如 example.com 或 1.2.3.0/24";
            return;
        }

        var rule = new CustomRule
        {
            Type = NewRuleType,
            Value = NewRuleValue.Trim(),
            Policy = string.IsNullOrWhiteSpace(NewRulePolicy) ? "PROXY" : NewRulePolicy.Trim(),
            NoResolve = NewRuleNoResolve
        };

        _store.Rules.CustomRules.Add(rule);
        HookRuleItem(rule);
        CustomRules.Add(rule);
        SaveConfigRules();
        RebuildPolicyOptions();

        NewRuleValue = "";
        NewRuleNoResolve = false;
        Toast = "规则已添加，点击“应用配置”后生效";
    }

    private void DeleteCustomRule(CustomRule? rule)
    {
        if (rule == null) return;
        UnhookRuleItem(rule);
        _store.Rules.CustomRules.Remove(rule);
        CustomRules.Remove(rule);
        SaveConfigRules();
        RebuildPolicyOptions();
        Toast = "规则已删除，点击“应用配置”后生效";
    }

    // ---------- 站点 / IP 分流 ----------

    private void AddSiteRule()
    {
        var matchType = string.IsNullOrWhiteSpace(NewSiteMatchType) ? "DOMAIN-SUFFIX" : NewSiteMatchType.Trim();
        var value = ConfigBuilder.NormalizeRuleValue(NewSiteValue, matchType);
        if (value.Length == 0)
        {
            Toast = "请填写站点域名或 IP 段，例如 github.com 或 1.2.3.0/24";
            return;
        }

        if (SiteRules.Any(s => string.Equals(s.Value, value, StringComparison.OrdinalIgnoreCase)
                               && s.MatchType == matchType))
        {
            Toast = $"“{value}”已经在列表里了";
            return;
        }

        var rule = new SiteRule
        {
            Value = value,
            MatchType = matchType,
            Policy = string.IsNullOrWhiteSpace(NewSitePolicy) ? "PROXY" : NewSitePolicy,
            NoResolve = NewSiteNoResolve,
            Enabled = true
        };

        _store.Rules.SiteRules.Add(rule);
        HookRuleItem(rule);
        SiteRules.Add(rule);
        SaveConfigRules();
        RebuildPolicyOptions();

        NewSiteValue = "";
        NewSiteNoResolve = false;
        Toast = Settings.Mode == "rule"
            ? $"已添加{rule.KindDisplay} {value}，点击“应用配置”后生效"
            : $"已添加{rule.KindDisplay} {value}；当前是{ModeText}，切到“规则”模式后生效";
    }

    private void DeleteSiteRule(SiteRule? rule)
    {
        if (rule == null) return;
        UnhookRuleItem(rule);
        _store.Rules.SiteRules.Remove(rule);
        SiteRules.Remove(rule);
        SaveConfigRules();
        RebuildPolicyOptions();
        Toast = "已删除，点击“应用配置”后生效";
    }

    /// <summary>把历史遗留的网址形式规则迁移成域名 / IP 形式，避免生成永远匹配不到的规则</summary>
    private void NormalizeStoredRules()
    {
        var changed = false;

        foreach (var site in _store.Rules.SiteRules)
        {
            if (string.IsNullOrWhiteSpace(site.MatchType)) continue;
            var value = ConfigBuilder.NormalizeRuleValue(site.Value, site.MatchType);
            if (!string.Equals(value, site.Value, StringComparison.Ordinal))
            {
                site.Value = value;
                changed = true;
            }
        }

        foreach (var rule in _store.Rules.CustomRules)
        {
            if (string.IsNullOrWhiteSpace(rule.Type)) continue;
            var value = ConfigBuilder.NormalizeRuleValue(rule.Value, rule.Type);
            if (!string.Equals(value, rule.Value, StringComparison.Ordinal))
            {
                rule.Value = value;
                changed = true;
            }
        }

        if (changed) _store.SaveRules();
    }

    private void AddProvider()
    {
        if (string.IsNullOrWhiteSpace(NewProviderName) || string.IsNullOrWhiteSpace(NewProviderUrl))
        {
            Toast = "规则集名称和地址都要填";
            return;
        }

        var p = new RuleProvider
        {
            Name = NewProviderName.Trim(),
            Url = NewProviderUrl.Trim(),
            Behavior = NewProviderBehavior,
            Format = NewProviderFormat,
            Policy = string.IsNullOrWhiteSpace(NewProviderPolicy) ? "PROXY" : NewProviderPolicy.Trim(),
            NoResolve = NewProviderNoResolve
        };

        _store.Rules.Providers.Add(p);
        HookRuleItem(p);
        Providers.Add(p);
        SaveConfigRules();
        RebuildPolicyOptions();

        NewProviderName = "";
        NewProviderUrl = "";
        NewProviderNoResolve = false;
        Toast = "规则集已添加，点击“应用配置”后生效";
    }

    private void DeleteProvider(RuleProvider? p)
    {
        if (p == null) return;
        UnhookRuleItem(p);
        _store.Rules.Providers.Remove(p);
        Providers.Remove(p);
        SaveConfigRules();
        RebuildPolicyOptions();
        Toast = "规则集已删除，点击“应用配置”后生效";
    }

    private async Task UpdateProviderAsync(RuleProvider? p)
    {
        if (p == null) return;
        if (!_core.IsRunning)
        {
            Toast = "内核未运行，无法更新规则集";
            return;
        }

        var ok = await Api.UpdateRuleProviderAsync(p.Name);
        RecordProviderResult(p, ok);
        Toast = ok ? $"规则集「{p.Name}」已更新" : $"规则集「{p.Name}」更新失败，请检查地址或日志";
    }

    private async Task UpdateAllProvidersAsync()
    {
        if (!_core.IsRunning)
        {
            Toast = "内核未运行，无法更新规则集";
            return;
        }

        var list = Providers.Where(p => p.Enabled).ToList();
        if (list.Count == 0)
        {
            Toast = "没有启用的规则集";
            return;
        }

        var failed = 0;
        foreach (var p in list)
        {
            var ok = await Api.UpdateRuleProviderAsync(p.Name);
            RecordProviderResult(p, ok);
            if (!ok) failed++;
        }

        Toast = failed == 0
            ? $"已更新 {list.Count} 个规则集"
            : $"已更新 {list.Count - failed} 个规则集，{failed} 个失败";
    }

    /// <summary>记录规则集最近一次更新结果，只刷新状态，不算配置改动</summary>
    private void RecordProviderResult(RuleProvider provider, bool ok)
    {
        provider.LastUpdate = DateTime.Now;
        provider.LastError = ok ? "" : "更新失败";
        _store.SaveRules();
    }

    // ---------- 导入 Clash 配置 ----------

    private void ImportProfile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Clash 配置|*.yaml;*.yml|所有文件|*.*",
            Multiselect = false,
            Title = "选择要导入的 Clash 配置文件"
        };

        if (dialog.ShowDialog() != true) return;

        try
        {
            var text = File.ReadAllText(dialog.FileName);
            var stream = new YamlStream();
            stream.Load(new StringReader(text));

            if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode root)
            {
                Toast = "这个文件不是有效的 Clash 配置";
                return;
            }

            var proxies = root.Children.TryGetValue("proxies", out var pv) && pv is YamlSequenceNode ps ? ps.Children.Count : 0;
            var rules = root.Children.TryGetValue("rules", out var rv) && rv is YamlSequenceNode rs ? rs.Children.Count : 0;

            var fileName = Guid.NewGuid().ToString("N") + ".yaml";
            File.WriteAllText(Paths.ProfileFile(fileName), text);

            var profile = new ImportedProfile
            {
                Name = Path.GetFileNameWithoutExtension(dialog.FileName),
                FileName = fileName,
                ProxyCount = proxies,
                RuleCount = rules
            };

            _store.Rules.Profiles.Add(profile);
            Profiles.Add(profile);
            Settings.ActiveProfileId = profile.Id;
            _store.SaveAll();
            MarkConfigDirty();
            RefreshView(Profiles);
            RebuildPolicyOptions();

            Toast = $"已导入“{profile.Name}”（{proxies} 个节点，{rules} 条规则）并设为当前配置";
        }
        catch (Exception ex)
        {
            Toast = "导入失败：" + ex.Message;
        }
    }

    private void UseProfile(ImportedProfile? profile)
    {
        if (profile == null) return;
        Settings.ActiveProfileId = profile.Id;
        _store.SaveSettings();
        MarkConfigDirty();
        RefreshView(Profiles);
        RebuildPolicyOptions();
        Toast = $"已切换到配置“{profile.Name}”，点击“应用配置”后生效";
    }

    private void ClearProfile()
    {
        Settings.ActiveProfileId = "";
        _store.SaveSettings();
        MarkConfigDirty();
        RefreshView(Profiles);
        RebuildPolicyOptions();
        Toast = "已取消使用导入的配置，现在只使用订阅节点和本程序的规则";
    }

    private void DeleteProfile(ImportedProfile? profile)
    {
        if (profile == null) return;

        _store.Rules.Profiles.Remove(profile);
        Profiles.Remove(profile);

        try
        {
            var path = Paths.ProfileFile(profile.FileName);
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 文件删不掉不影响使用
        }

        if (Settings.ActiveProfileId == profile.Id) Settings.ActiveProfileId = "";
        _store.SaveAll();
        MarkConfigDirty();
        RefreshView(Profiles);
        RebuildPolicyOptions();
        Toast = $"已删除配置“{profile.Name}”";
    }

    // ---------- 设置 ----------

    private async Task SaveSettingsAsync()
    {
        // TUN 需要管理员权限，非管理员保存时回滚，避免内核直接启动失败
        var tunBlocked = Settings.EnableTun && !IsAdministrator();
        if (tunBlocked)
        {
            Settings.EnableTun = false;
            OnPropertyChanged(nameof(Settings));
        }

        _store.SaveSettings();
        ApplyRunAtStartup();
        RefreshSubscriptionStatus();
        Toast = "设置已保存";
        await ApplyConfigAsync();

        if (tunBlocked)
            Toast = "TUN 需要管理员权限：请右键以管理员身份运行 Kite 后再开启，本次已自动关闭 TUN";
    }

    /// <summary>当前进程是否以管理员身份运行（TUN 依赖）</summary>
    private static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private void ApplyRunAtStartup()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
            if (key == null) return;

            if (Settings.RunAtStartup)
            {
                var exe = Process.GetCurrentProcess().MainModule?.FileName;
                if (!string.IsNullOrEmpty(exe)) key.SetValue("Kite", $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue("Kite", false);
            }
        }
        catch
        {
            // 写注册表失败不影响使用
        }
    }

    private async Task DownloadCoreAsync()
    {
        Toast = "正在下载内核与数据，请稍候…";
        var progress = new Progress<int>(p => Toast = $"正在下载内核 {p}%");
        var (ok, message) = await CoreProvisioner.DownloadAsync(null, progress);
        Toast = message;
        if (ok) await StartCoreAsync();
    }

    // ---------- 规则与连接 ----------

    public async Task RefreshRulesAsync()
    {
        if (!_core.IsRunning) return;
        var resp = await Api.GetRulesAsync();
        if (resp == null) return;

        ActiveRules.Clear();
        foreach (var r in resp.Rules) ActiveRules.Add(r);
    }

    public async Task RefreshConnectionsAsync()
    {
        if (!_core.IsRunning) return;
        var resp = await Api.GetConnectionsAsync();
        if (resp == null) return;

        Connections.Clear();
        var alive = new HashSet<string>(StringComparer.Ordinal);

        foreach (var c in resp.Connections)
        {
            var id = c.Id ?? "";
            alive.Add(id);

            if (!_connectionFirstSeen.TryGetValue(id, out var firstSeen))
            {
                firstSeen = DateTime.Now;
                _connectionFirstSeen[id] = firstSeen;
            }

            var process = c.Metadata?.Process ?? "";
            if (process.Length > 0)
            {
                var slash = process.LastIndexOfAny(new[] { '\\', '/' });
                if (slash >= 0 && slash < process.Length - 1) process = process[(slash + 1)..];
            }

            Connections.Add(new ConnectionVm
            {
                Id = id,
                Host = c.Metadata?.Host is { Length: > 0 } h ? h : c.Metadata?.DestinationIp ?? "",
                Network = c.Metadata?.Network ?? "",
                Rule = string.IsNullOrEmpty(c.RulePayload) ? c.Rule : $"{c.Rule} {c.RulePayload}",
                Chains = c.Chains == null ? "" : string.Join(" → ", c.Chains),
                Process = process,
                Upload = c.Upload,
                Download = c.Download,
                FirstSeen = firstSeen
            });
        }

        foreach (var stale in _connectionFirstSeen.Keys.Where(k => !alive.Contains(k)).ToList())
            _connectionFirstSeen.Remove(stale);

        RefreshConnectionFilterOptions();
        ApplyConnectionFilter();
    }

    private async Task CloseAllConnectionsAsync()
    {
        if (!_core.IsRunning) return;
        await Api.CloseAllConnectionsAsync();
        await RefreshConnectionsAsync();
        Toast = "已关闭全部连接";
    }

    private void SaveLogs()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "日志文件|*.log|文本文件|*.txt|所有文件|*.*",
            FileName = $"kite-{DateTime.Now:yyyyMMdd-HHmm}.log",
            Title = "保存内核日志"
        };

        if (dialog.ShowDialog() != true) return;

        try
        {
            File.WriteAllLines(dialog.FileName, LogView.Select(e => e.Text));
            Toast = $"已导出 {LogView.Count} 行日志：{dialog.FileName}";
        }
        catch (Exception ex)
        {
            Toast = "保存日志失败：" + ex.Message;
        }
    }

    private async Task CheckUpdateAsync(bool silent)
    {
        if (_checkingUpdate) return;
        _checkingUpdate = true;
        if (!silent) UpdateText = "正在检查更新…";

        try
        {
            var release = await UpdateChecker.CheckAsync();
            if (release == null)
            {
                if (!silent) UpdateText = "检查更新失败，请稍后再试";
                return;
            }

            _updateUrl = release.Url;
            _updateRelease = release;

            if (release.NoRelease)
            {
                UpdateAvailable = false;
                UpdateText = $"发布页上还没有版本（当前 {UpdateChecker.CurrentVersion}）";
                return;
            }

            UpdateAvailable = release.Newer;
            UpdateText = release.Newer
                ? $"发现新版本 {release.Version}（当前 {UpdateChecker.CurrentVersion}），可点「立即更新」"
                : $"已是最新版本（{UpdateChecker.CurrentVersion}）";

            if (release.Newer && silent)
                Toast = $"Kite 有新版本 {release.Version}，可在「设置 → 维护」点「立即更新」";
        }
        finally
        {
            _checkingUpdate = false;
        }
    }

    /// <summary>下载并应用更新：绿色版自替换重启，安装版静默跑安装包</summary>
    private async Task InstallUpdateAsync()
    {
        if (_installingUpdate || _updateRelease is not { Newer: true } release) return;

        var asset = UpdateInstaller.PickAsset(release);
        if (asset == null)
        {
            UpdateText = "这个版本没有可用的更新包，请到发布页手动下载";
            return;
        }

        _installingUpdate = true;
        OnPropertyChanged(nameof(CanInstallUpdate));

        try
        {
            UpdateText = $"正在下载 {asset.Name}…";
            if (!_core.IsRunning && !asset.Name.StartsWith("Kite-Patch-", StringComparison.OrdinalIgnoreCase))
                Toast = "未开启代理：完整包直连 GitHub 通常只有几 KB/s，下载停滞的话先开启代理再点「立即更新」";

            var progress = new Progress<string>(p => UpdateText = p);
            var file = await UpdateInstaller.DownloadAsync(asset, release.Version, progress,
                _core.IsRunning ? Settings.MixedPort : null, System.Threading.CancellationToken.None);

            if (UpdateInstaller.IsInstalled)
            {
                UpdateText = "下载完成，正在启动安装程序…";
                UpdateInstaller.InstallSetup(file);
            }
            else
            {
                UpdateText = "下载完成，正在替换程序文件…";
                UpdateInstaller.InstallPortable(file, release.Version);
            }

            Toast = UpdateInstaller.IsInstalled
                ? "已启动安装程序，Kite 即将退出"
                : "程序即将退出并自动替换文件，完成后会自动重启";

            await Task.Delay(800);
            (System.Windows.Application.Current as App)?.ExitApp();
        }
        catch (Exception ex)
        {
            UpdateText = "更新失败：" + ex.Message;
            Toast = UpdateText;
        }
        finally
        {
            _installingUpdate = false;
            OnPropertyChanged(nameof(CanInstallUpdate));
        }
    }

    private void OpenReleases()
    {
        try
        {
            Process.Start(new ProcessStartInfo(_updateUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Toast = "打开发布页失败：" + ex.Message;
        }
    }

    private async Task CloseConnectionAsync(ConnectionVm? connection)
    {
        if (connection == null) return;

        if (!_core.IsRunning)
        {
            Toast = "内核未运行";
            return;
        }

        var ok = await Api.CloseConnectionAsync(connection.Id);
        if (ok)
        {
            await RefreshConnectionsAsync();
            Toast = "已断开该连接";
        }
        else
        {
            Toast = "断开失败：内核没有响应";
        }
    }

    // ---------- 工具 ----------

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true });
        }
        catch
        {
            // ignore
        }
    }

    private static void RefreshView(object collection)
    {
        try { CollectionViewSource.GetDefaultView(collection)?.Refresh(); }
        catch { /* ignore */ }
    }

    private static void OnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null) return;
        if (dispatcher.CheckAccess()) action();
        else dispatcher.Invoke(action);
    }

    private static string FormatSpeed(long bytesPerSecond)
    {
        double v = bytesPerSecond;
        if (v < 1024) return $"{v:F0} B/s";
        v /= 1024;
        if (v < 1024) return $"{v:F1} KB/s";
        v /= 1024;
        return $"{v:F2} MB/s";
    }
}

