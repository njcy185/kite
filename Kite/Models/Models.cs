using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Kite.Models;

/// <summary>可通知基类：表格里直接改启用、策略时，界面和落盘都能跟上</summary>
public abstract class NotifyBase : INotifyPropertyChanged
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

    /// <summary>外部主动让界面重新取某个属性的值（例如下拉项整体重建后恢复选中项）</summary>
    public void Refresh(string name) => OnPropertyChanged(name);
}

/// <summary>全局设置，持久化在 settings.json</summary>
public class AppSettings
{
    public int MixedPort { get; set; } = 7897;
    public int HttpPort { get; set; } = 0;
    public int SocksPort { get; set; } = 0;
    public string ExternalController { get; set; } = "127.0.0.1:9090";
    public string Secret { get; set; } = "";
    public bool AllowLan { get; set; } = false;
    public string Mode { get; set; } = "rule";
    public string LogLevel { get; set; } = "info";
    public bool EnableIpv6 { get; set; } = false;
    public bool EnableTun { get; set; } = false;
    public bool EnableDns { get; set; } = true;
    public bool EnableBasicRules { get; set; } = true;
    public bool BlockAds { get; set; } = false;
    public bool SystemProxyOnStart { get; set; } = false;
    public bool AutoStartCore { get; set; } = true;
    public bool RunAtStartup { get; set; } = false;
    public int SubscriptionUpdateHours { get; set; } = 12;
    public string ActiveSubscriptionId { get; set; } = "";
    public string ActiveProfileId { get; set; } = "";
    public string DelayTestUrl { get; set; } = "https://www.gstatic.com/generate_204";
    public bool MinimizeToTray { get; set; } = true;

    /// <summary>是否已经提示过“收进托盘”的说明，只提示一次</summary>
    public bool TrayTipShown { get; set; } = false;

    /// <summary>是否已经尝试过在桌面创建快捷方式（只在第一次启动时做）</summary>
    public bool DesktopShortcutCreated { get; set; } = false;

    public string ProxyGroupName { get; set; } = "PROXY";

    /// <summary>代理已暂停：内核继续运行，但不分流任何流量（直连），且关闭系统代理与 TUN</summary>
    public bool IsPaused { get; set; } = false;

    /// <summary>测试站点；为 null 表示首次运行，会写入默认的国外主流站点</summary>
    public List<TestSite>? TestSites { get; set; }
}

/// <summary>订阅源在 subscription-userinfo 响应头里给出的流量与到期信息</summary>
public class SubscriptionUserInfo
{
    public bool HasInfo { get; set; }
    public long Upload { get; set; }
    public long Download { get; set; }
    public long Total { get; set; }
    public DateTime? ExpireAt { get; set; }
}

/// <summary>订阅（机场链接）</summary>
public class Subscription : NotifyBase
{
    private string _name = "";
    private string _url = "";
    private bool _enabled = true;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get => _name; set => Set(ref _name, value); }
    public string Url { get => _url; set => Set(ref _url, value); }
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }

    public DateTime? LastUpdate { get; set; }
    public int NodeCount { get; set; }
    public string Error { get; set; } = "";
    public string UserAgent { get; set; } = "clash-verge/v1.7.0";

    // 订阅流量与到期（来自响应头，更新成功时刷新）
    public long Upload { get; set; }
    public long Download { get; set; }
    public long Total { get; set; }
    public DateTime? ExpireAt { get; set; }
    public bool HasUserInfo { get; set; }

    [JsonIgnore]
    public long Used => Upload + Download;

    [JsonIgnore]
    public bool HasTrafficInfo => HasUserInfo;

    [JsonIgnore]
    public double TrafficPercent => Total > 0 ? Math.Min(100, Used * 100.0 / Total) : 0;

    [JsonIgnore]
    public bool TrafficHigh => Total > 0 && TrafficPercent >= 90;

    [JsonIgnore]
    public string TrafficText => !HasUserInfo
        ? "未提供"
        : Total > 0
            ? $"{FormatBytes(Used)} / {FormatBytes(Total)}"
            : $"已用 {FormatBytes(Used)} · 不限总量";

    [JsonIgnore]
    public string TrafficTooltip => HasUserInfo
        ? $"上传 {FormatBytes(Upload)} · 下载 {FormatBytes(Download)}"
        : "订阅源没有返回流量信息";

    [JsonIgnore]
    public string ExpireText
    {
        get
        {
            if (!HasUserInfo) return "未提供";
            if (ExpireAt == null || ExpireAt.Value.Year >= 2099) return "长期有效";

            var days = (ExpireAt.Value.Date - DateTime.Today).Days;
            if (days < 0) return $"{ExpireAt:yyyy-MM-dd} 已过期";
            if (days == 0) return $"{ExpireAt:yyyy-MM-dd} 今天到期";
            return $"{ExpireAt:yyyy-MM-dd} · 剩 {days} 天";
        }
    }

    /// <summary>7 天内到期（含已过期）时用红色提示</summary>
    [JsonIgnore]
    public bool ExpireSoon => HasUserInfo && ExpireAt != null && ExpireAt.Value.Date <= DateTime.Today.AddDays(7);

    /// <summary>更新成功后写入响应头里的套餐信息；没有该头时保留上一次的值</summary>
    public void ApplyUserInfo(SubscriptionUserInfo info)
    {
        if (!info.HasInfo) return;

        HasUserInfo = true;
        Upload = info.Upload;
        Download = info.Download;
        Total = info.Total;
        ExpireAt = info.ExpireAt;
        NotifyPlanChanged();
    }

    private void NotifyPlanChanged()
    {
        OnPropertyChanged(nameof(HasUserInfo));
        OnPropertyChanged(nameof(HasTrafficInfo));
        OnPropertyChanged(nameof(Used));
        OnPropertyChanged(nameof(TrafficPercent));
        OnPropertyChanged(nameof(TrafficHigh));
        OnPropertyChanged(nameof(TrafficText));
        OnPropertyChanged(nameof(TrafficTooltip));
        OnPropertyChanged(nameof(ExpireText));
        OnPropertyChanged(nameof(ExpireSoon));
    }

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

    /// <summary>“下次更新”提示文本，由界面定时刷新，不落盘</summary>
    [JsonIgnore]
    public string NextUpdateText
    {
        get => _nextUpdateText;
        set
        {
            if (_nextUpdateText == value) return;
            _nextUpdateText = value;
            OnPropertyChanged();
        }
    }

    [JsonIgnore]
    private string _nextUpdateText = "";
}

/// <summary>远程规则集（rule-providers）</summary>
public class RuleProvider : NotifyBase
{
    private string _name = "";
    private string _url = "";
    private string _behavior = "domain";
    private string _format = "yaml";
    private string _policy = "PROXY";
    private bool _enabled = true;
    private bool _noResolve;

    public string Name { get => _name; set => Set(ref _name, value); }
    public string Url { get => _url; set => Set(ref _url, value); }

    /// <summary>domain | ipcidr | classical</summary>
    public string Behavior { get => _behavior; set => Set(ref _behavior, value); }

    /// <summary>yaml | mrs | text</summary>
    public string Format { get => _format; set => Set(ref _format, value); }

    /// <summary>具体策略，或 @app:xxx / @site:xxx 形式的引用</summary>
    public string Policy { get => _policy; set => Set(ref _policy, value); }

    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
    public int Interval { get; set; } = 86400;
    public bool NoResolve { get => _noResolve; set => Set(ref _noResolve, value); }

    /// <summary>本程序里最后一次手动更新成功的时间</summary>
    public DateTime? LastUpdate { get; set; }

    /// <summary>最后一次更新失败的原因，成功时清空</summary>
    public string LastError { get; set; } = "";
}

/// <summary>手动添加的规则</summary>
public class CustomRule : NotifyBase
{
    private string _type = "DOMAIN-SUFFIX";
    private string _value = "";
    private string _policy = "DIRECT";
    private bool _enabled = true;
    private bool _noResolve;

    /// <summary>DOMAIN / DOMAIN-SUFFIX / DOMAIN-KEYWORD / IP-CIDR / IP-CIDR6 / GEOIP / GEOSITE / PROCESS-NAME / DST-PORT / SRC-PORT</summary>
    public string Type { get => _type; set => Set(ref _type, value); }

    public string Value { get => _value; set => Set(ref _value, value); }

    /// <summary>具体策略，或 @app:xxx / @site:xxx 形式的引用</summary>
    public string Policy { get => _policy; set => Set(ref _policy, value); }

    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
    public bool NoResolve { get => _noResolve; set => Set(ref _noResolve, value); }
}

/// <summary>应用级分流：让指定程序单独走代理或直连</summary>
public class AppRule : NotifyBase
{
    private string _processName = "";
    private string _processPath = "";
    private string _matchBy = "name";
    private string _policy = "PROXY";
    private bool _enabled = true;

    /// <summary>进程名，例如 chrome.exe</summary>
    public string ProcessName { get => _processName; set => Set(ref _processName, value); }

    /// <summary>完整路径，按路径匹配时使用</summary>
    public string ProcessPath { get => _processPath; set => Set(ref _processPath, value); }

    /// <summary>name | path</summary>
    public string MatchBy
    {
        get => _matchBy;
        set
        {
            if (Set(ref _matchBy, value)) OnPropertyChanged(nameof(MatchDisplay));
        }
    }

    public string Policy { get => _policy; set => Set(ref _policy, value); }
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }

    public string MatchDisplay => MatchBy == "path" ? "完整路径" : "进程名";

    /// <summary>引用这条规则时使用的键：按路径匹配用路径，否则用进程名</summary>
    public string RefKey => MatchBy == "path" && !string.IsNullOrWhiteSpace(ProcessPath)
        ? ProcessPath.Trim()
        : ProcessName.Trim();
}

/// <summary>站点 / IP 分流：一条记录对应一个站点（域名）或一段 IP</summary>
public class SiteRule : NotifyBase
{
    private string _value = "";
    private string _matchType = "DOMAIN-SUFFIX";
    private string _policy = "PROXY";
    private bool _enabled = true;
    private bool _noResolve;

    /// <summary>站点域名或 IP / CIDR</summary>
    public string Value { get => _value; set => Set(ref _value, value); }

    /// <summary>DOMAIN-SUFFIX / DOMAIN / DOMAIN-KEYWORD / IP-CIDR / IP-CIDR6</summary>
    public string MatchType
    {
        get => _matchType;
        set
        {
            if (Set(ref _matchType, value))
            {
                OnPropertyChanged(nameof(IsIp));
                OnPropertyChanged(nameof(KindDisplay));
            }
        }
    }

    public string Policy { get => _policy; set => Set(ref _policy, value); }
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
    public bool NoResolve { get => _noResolve; set => Set(ref _noResolve, value); }

    public bool IsIp => MatchType.StartsWith("IP-CIDR", StringComparison.OrdinalIgnoreCase);

    public string KindDisplay => IsIp ? "IP 段" : "站点";

    public string MatchDisplay => MatchType switch
    {
        "DOMAIN" => "整站（DOMAIN）",
        "DOMAIN-SUFFIX" => "含子域（DOMAIN-SUFFIX）",
        "DOMAIN-KEYWORD" => "关键词（DOMAIN-KEYWORD）",
        "IP-CIDR" => "IPv4 段",
        "IP-CIDR6" => "IPv6 段",
        _ => MatchType
    };
}

/// <summary>测试站点：节点测速与连通性测试都用它</summary>
public class TestSite : NotifyBase
{
    private string _name = "";
    private string _url = "";
    private bool _enabled = true;

    public string Name { get => _name; set => Set(ref _name, value); }
    public string Url { get => _url; set => Set(ref _url, value); }
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
}

/// <summary>默认测试站点：国外主流服务</summary>
public static class TestSiteDefaults
{
    public static List<TestSite> Create() => new()
    {
        new TestSite { Name = "Google", Url = "https://www.google.com/generate_204" },
        new TestSite { Name = "GitHub", Url = "https://github.com" },
        new TestSite { Name = "TikTok", Url = "https://www.tiktok.com" },
        new TestSite { Name = "YouTube", Url = "https://www.youtube.com" },
        new TestSite { Name = "X", Url = "https://x.com" },
        new TestSite { Name = "Instagram", Url = "https://www.instagram.com" },
        new TestSite { Name = "Telegram", Url = "https://core.telegram.org" },
        new TestSite { Name = "Netflix", Url = "https://www.netflix.com" },
        new TestSite { Name = "Wikipedia", Url = "https://www.wikipedia.org" },
        new TestSite { Name = "Cloudflare", Url = "https://www.cloudflare.com/cdn-cgi/trace" }
    };
}

/// <summary>导入的现成 Clash 配置文件</summary>
public class ImportedProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string FileName { get; set; } = "";
    public DateTime ImportedAt { get; set; } = DateTime.Now;
    public int ProxyCount { get; set; }
    public int RuleCount { get; set; }
}

/// <summary>规则相关状态，持久化在 rules.json</summary>
public class RulesState
{
    public List<RuleProvider> Providers { get; set; } = new();
    public List<CustomRule> CustomRules { get; set; } = new();
    public List<AppRule> AppRules { get; set; } = new();
    public List<SiteRule> SiteRules { get; set; } = new();
    public List<ImportedProfile> Profiles { get; set; } = new();
}
