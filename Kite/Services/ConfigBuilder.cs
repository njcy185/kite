using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kite.Models;
using YamlDotNet.RepresentationModel;
using static Kite.Services.NodeParsers;

namespace Kite.Services;

/// <summary>
/// 把订阅节点、导入的 Clash 配置、规则集、手动规则、应用分流、站点/IP 分流合并成一份 mihomo 可直接使用的 config.yaml。
/// 规则优先级：手动规则 &gt; 应用分流 &gt; 站点/IP 分流 &gt; 远程规则集 &gt; 导入配置自带规则 &gt; 基础分流 &gt; MATCH
/// 策略可以写成 @app:进程名 或 @site:站点 这样的引用，生成配置时展开成被引用条目当前的策略。
/// </summary>
public class ConfigBuilder
{
    private readonly Store _store;

    public ConfigBuilder(Store store) => _store = store;

    public string BuildYaml(bool? tunOverride = null)
    {
        var root = Build(tunOverride);
        var stream = new YamlStream(new YamlDocument(root));
        using var writer = new StringWriter();
        stream.Save(writer, false);
        return writer.ToString();
    }

    public void WriteConfig(bool? tunOverride = null)
    {
        Directory.CreateDirectory(Paths.WorkDir);
        File.WriteAllText(Paths.ConfigFile, BuildYaml(tunOverride));
    }

    public YamlMappingNode Build(bool? tunOverride = null)
    {
        var s = _store.Settings;
        var rules = _store.Rules;

        var root = new YamlMappingNode();
        root.Add("mixed-port", N(s.MixedPort));
        if (s.HttpPort > 0) root.Add("port", N(s.HttpPort));
        if (s.SocksPort > 0) root.Add("socks-port", N(s.SocksPort));
        root.Add("allow-lan", B(s.AllowLan));
        root.Add("bind-address", S("*"));
        root.Add("mode", S(s.Mode));
        root.Add("log-level", S(s.LogLevel));
        root.Add("ipv6", B(s.EnableIpv6));
        root.Add("external-controller", S(s.ExternalController));
        if (!string.IsNullOrWhiteSpace(s.Secret)) root.Add("secret", S(s.Secret));
        root.Add("unified-delay", B(true));
        root.Add("tcp-concurrent", B(true));
        root.Add("find-process-mode", S("strict"));

        var profileNode = new YamlMappingNode();
        profileNode.Add("store-selected", B(true));
        profileNode.Add("store-fake-ip", B(true));
        root.Add("profile", profileNode);

        if (s.EnableDns) root.Add("dns", BuildDns());

        // 暂停期间不启用 TUN，除非显式指定
        var tunEnabled = tunOverride ?? (s.EnableTun && !s.IsPaused);
        if (tunEnabled) root.Add("tun", BuildTun());

        // ---------- 节点 ----------
        var nodes = CollectNodes();
        var nodeNames = nodes.Select(NameOf).Where(n => !string.IsNullOrEmpty(n)).ToList();

        // ---------- 导入的 Clash 配置 ----------
        YamlMappingNode? imported = LoadActiveProfile();

        YamlSequenceNode proxiesSeq;
        YamlSequenceNode groupsSeq;
        YamlSequenceNode? importedRules = null;
        YamlMappingNode? importedProviders = null;

        if (imported != null)
        {
            proxiesSeq = imported.Children.TryGetValue("proxies", out var pv) && pv is YamlSequenceNode ps
                ? ps
                : new YamlSequenceNode();

            foreach (var n in nodes)
            {
                var name = NameOf(n);
                if (!ContainsName(proxiesSeq, name)) proxiesSeq.Add(n);
            }

            groupsSeq = imported.Children.TryGetValue("proxy-groups", out var gv) && gv is YamlSequenceNode gs
                ? gs
                : new YamlSequenceNode();

            // 把订阅节点注入到导入配置已有的选择类分组里
            foreach (var g in groupsSeq.OfType<YamlMappingNode>())
            {
                var type = GetScalar(g, "type");
                if (type is not ("select" or "url-test" or "fallback" or "load-balance")) continue;
                if (!g.Children.TryGetValue("proxies", out var pl) || pl is not YamlSequenceNode list) continue;
                foreach (var nm in nodeNames)
                {
                    if (!list.Children.Any(c => ScalarValue(c) == nm)) list.Add(S(nm));
                }
            }

            if (imported.Children.TryGetValue("rules", out var rv) && rv is YamlSequenceNode rs) importedRules = rs;
            if (imported.Children.TryGetValue("rule-providers", out var prv) && prv is YamlMappingNode pm) importedProviders = pm;
        }
        else
        {
            proxiesSeq = new YamlSequenceNode();
            foreach (var n in nodes) proxiesSeq.Add(n);
            groupsSeq = new YamlSequenceNode();
        }

        // 确保主分组存在
        if (!groupsSeq.OfType<YamlMappingNode>().Any(g => GetScalar(g, "name") == s.ProxyGroupName))
        {
            var main = new YamlMappingNode();
            main.Add("name", S(s.ProxyGroupName));
            main.Add("type", S("select"));
            var list = new YamlSequenceNode();
            if (nodeNames.Count > 0) list.Add(S("AUTO"));
            foreach (var nm in nodeNames) list.Add(S(nm));
            list.Add(S("DIRECT"));
            main.Add("proxies", list);
            groupsSeq.Add(main);
        }

        // 自动测速分组（只在有节点且不与已有分组重名时添加）
        if (nodeNames.Count > 0 && !groupsSeq.OfType<YamlMappingNode>().Any(g => GetScalar(g, "name") == "AUTO"))
        {
            var auto = new YamlMappingNode();
            auto.Add("name", S("AUTO"));
            auto.Add("type", S("url-test"));
            auto.Add("url", S(PrimaryTestUrl()));
            auto.Add("interval", N(300));
            auto.Add("tolerance", N(50));
            var list = new YamlSequenceNode();
            foreach (var nm in nodeNames) list.Add(S(nm));
            auto.Add("proxies", list);
            groupsSeq.Add(auto);
        }

        root.Add("proxies", proxiesSeq);
        root.Add("proxy-groups", groupsSeq);

        // ---------- 规则集 ----------
        var providers = new YamlMappingNode();
        if (importedProviders != null)
        {
            foreach (var kv in importedProviders.Children) providers.Add(kv.Key, kv.Value);
        }

        var enabledProviders = rules.Providers
            .Where(p => p.Enabled && !string.IsNullOrWhiteSpace(p.Name) && !string.IsNullOrWhiteSpace(p.Url))
            .ToList();

        foreach (var p in enabledProviders)
        {
            if (providers.Children.ContainsKey(new YamlScalarNode(p.Name))) continue;
            var m = new YamlMappingNode();
            m.Add("type", S("http"));
            m.Add("behavior", S(p.Behavior));
            m.Add("format", S(p.Format));
            m.Add("url", S(p.Url));
            m.Add("path", S($"./ruleset/{SafeFileName(p.Name)}.{ExtensionOf(p.Format)}"));
            m.Add("interval", N(p.Interval <= 0 ? 86400 : p.Interval));
            providers.Add(p.Name, m);
        }

        if (providers.Children.Count > 0) root.Add("rule-providers", providers);

        // ---------- 规则 ----------
        var outRules = new YamlSequenceNode();

        foreach (var r in rules.CustomRules.Where(x => x.Enabled && !string.IsNullOrWhiteSpace(x.Value) && !string.IsNullOrWhiteSpace(x.Type)))
        {
            var type = r.Type.Trim();
            var value = NormalizeRuleValue(r.Value, type);
            if (value.Length == 0) continue;
            var line = $"{type},{value},{ResolvePolicy(r.Policy)}";
            if (r.NoResolve) line += ",no-resolve";
            outRules.Add(S(line));
        }

        // 应用级分流：紧随手动规则，优先级高于站点/IP 与远程规则集
        foreach (var a in rules.AppRules.Where(x => x.Enabled && !string.IsNullOrWhiteSpace(x.ProcessName)))
        {
            var byPath = a.MatchBy == "path" && !string.IsNullOrWhiteSpace(a.ProcessPath);
            var value = byPath ? a.ProcessPath.Trim() : a.ProcessName.Trim();
            outRules.Add(S($"{(byPath ? "PROCESS-PATH" : "PROCESS-NAME")},{value},{ResolvePolicy(a.Policy)}"));
        }

        // 站点 / IP 分流
        foreach (var site in rules.SiteRules.Where(x => x.Enabled && !string.IsNullOrWhiteSpace(x.Value)))
        {
            var type = string.IsNullOrWhiteSpace(site.MatchType)
                ? (LooksLikeIp(site.Value) ? "IP-CIDR" : "DOMAIN-SUFFIX")
                : site.MatchType.Trim();
            var value = NormalizeRuleValue(site.Value, type);
            if (value.Length == 0) continue;
            var line = $"{type},{value},{ResolvePolicy(site.Policy)}";
            if (site.NoResolve && type.StartsWith("IP-CIDR", StringComparison.OrdinalIgnoreCase)) line += ",no-resolve";
            outRules.Add(S(line));
        }

        foreach (var p in enabledProviders)
        {
            var line = $"RULE-SET,{p.Name},{ResolvePolicy(p.Policy)}";
            if (p.NoResolve && p.Behavior == "ipcidr") line += ",no-resolve";
            outRules.Add(S(line));
        }

        if (importedRules != null)
        {
            foreach (var r in importedRules)
            {
                // 导入配置自带的 MATCH 由我们统一收尾，避免提前截断
                if (ScalarValue(r).StartsWith("MATCH", StringComparison.OrdinalIgnoreCase)) continue;
                outRules.Add(r);
            }
        }

        if (s.EnableBasicRules)
        {
            foreach (var cidr in new[]
                     {
                         "127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "100.64.0.0/10"
                     })
            {
                outRules.Add(S($"IP-CIDR,{cidr},DIRECT,no-resolve"));
            }
            outRules.Add(S("IP-CIDR6,::1/128,DIRECT,no-resolve"));
            outRules.Add(S("IP-CIDR6,fc00::/7,DIRECT,no-resolve"));
            outRules.Add(S("IP-CIDR6,fe80::/10,DIRECT,no-resolve"));

            if (s.BlockAds) outRules.Add(S("GEOSITE,category-ads-all,REJECT"));
            outRules.Add(S("GEOSITE,cn,DIRECT"));
            outRules.Add(S("GEOIP,CN,DIRECT"));
        }

        outRules.Add(S($"MATCH,{s.ProxyGroupName}"));
        root.Add("rules", outRules);

        return root;
    }

    // ---------- 内部 ----------

    /// <summary>自动测速分组用的地址：优先用排在最前的启用测试点，没有就回退到设置里的测速地址</summary>
    private string PrimaryTestUrl()
    {
        var s = _store.Settings;
        var site = s.TestSites?.FirstOrDefault(x => x.Enabled && !string.IsNullOrWhiteSpace(x.Url));
        var url = site?.Url?.Trim();
        return string.IsNullOrWhiteSpace(url) ? s.DelayTestUrl : url;
    }

    /// <summary>把 @app:xxx / @site:xxx 形式的引用展开成被引用条目当前的策略；引用失效或成环时回退到主分组</summary>
    public string ResolvePolicy(string? raw)
    {
        var s = _store.Settings;
        var current = (raw ?? string.Empty).Trim();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        while (current.StartsWith("@", StringComparison.Ordinal))
        {
            if (!visited.Add(current)) return s.ProxyGroupName;

            var sep = current.IndexOf(':');
            if (sep <= 1) return s.ProxyGroupName;

            var kind = current.Substring(1, sep - 1);
            var key = current.Substring(sep + 1).Trim();
            if (key.Length == 0) return s.ProxyGroupName;

            string? next = null;

            if (kind.Equals("app", StringComparison.OrdinalIgnoreCase))
            {
                var app = _store.Rules.AppRules.FirstOrDefault(x =>
                    string.Equals(x.RefKey, key, StringComparison.OrdinalIgnoreCase));
                next = app?.Policy;
            }
            else if (kind.Equals("site", StringComparison.OrdinalIgnoreCase))
            {
                var site = _store.Rules.SiteRules.FirstOrDefault(x =>
                    string.Equals(x.Value.Trim(), key, StringComparison.OrdinalIgnoreCase));
                next = site?.Policy;
            }

            if (string.IsNullOrWhiteSpace(next)) return s.ProxyGroupName;
            current = next.Trim();
        }

        return current.Length == 0 ? s.ProxyGroupName : current;
    }

    private static bool LooksLikeIp(string value)
    {
        var v = value.Trim();
        if (v.Contains(':')) return true;
        var first = v.Split('.')[0];
        return first.Length > 0 && char.IsDigit(first[0]);
    }

    /// <summary>
    /// 把用户输入的网址 / 带端口 / 带通配符的值规整成 mihomo 规则可用的值。
    /// 例如 https://www.example.com/a?b=1 → example.com（DOMAIN-SUFFIX 会自动去 www），
    /// 1.2.3.4 → 1.2.3.4/32，C:\Apps\a.exe（PROCESS-NAME）→ a.exe。
    /// </summary>
    public static string NormalizeRuleValue(string? raw, string? type)
    {
        var value = (raw ?? string.Empty).Trim();
        if (value.Length == 0) return value;

        var kind = (type ?? string.Empty).Trim().ToUpperInvariant();
        if (kind.Length == 0) return value;
        if (kind is "GEOIP" or "GEOSITE") return value;

        if (kind == "PROCESS-NAME")
        {
            var slash = value.LastIndexOfAny(new[] { '\\', '/' });
            return slash >= 0 && slash + 1 < value.Length ? value[(slash + 1)..].Trim() : value;
        }

        if (kind is not ("DOMAIN" or "DOMAIN-SUFFIX" or "DOMAIN-KEYWORD" or "IP-CIDR" or "IP-CIDR6"))
            return value;

        // 去掉协议、路径、查询串
        var scheme = value.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0) value = value[(scheme + 3)..];

        var stop = value.IndexOfAny(new[] { '/', '?', '#' });
        if (stop >= 0) value = value[..stop];

        // 去掉 user:pass@ 部分
        var at = value.LastIndexOf('@');
        if (at >= 0 && at + 1 < value.Length) value = value[(at + 1)..];

        if (kind is "IP-CIDR" or "IP-CIDR6")
        {
            value = value.Trim('[', ']', ' ');
            if (!value.Contains('/'))
            {
                var isV6 = kind == "IP-CIDR6" || value.Contains(':');
                value += isV6 ? "/128" : "/32";
            }
            return value;
        }

        // 去掉端口
        var colon = value.IndexOf(':');
        if (colon > 0) value = value[..colon];

        value = value.Trim('*', '.', ' ');

        // DOMAIN-SUFFIX,example.com 本身就覆盖 www.example.com，贴网址时统一归到主域
        if (kind == "DOMAIN-SUFFIX" && value.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
            value = value[4..];

        return value;
    }

    /// <summary>当前导入配置里的代理分组名，供策略下拉框直接选用</summary>
    public List<string> GetImportedGroupNames()
    {
        var names = new List<string>();
        var imported = LoadActiveProfile();
        if (imported == null) return names;

        if (imported.Children.TryGetValue("proxy-groups", out var gv) && gv is YamlSequenceNode gs)
        {
            foreach (var g in gs.OfType<YamlMappingNode>())
            {
                var name = GetScalar(g, "name");
                if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name)) names.Add(name);
            }
        }

        return names;
    }

    private List<YamlMappingNode> CollectNodes()
    {
        var result = new List<YamlMappingNode>();
        var names = new HashSet<string>(StringComparer.Ordinal);

        foreach (var sub in _store.Subscriptions.Where(x => x.Enabled))
        {
            foreach (var node in SubscriptionService.LoadCache(sub.Id))
            {
                var name = NameOf(node);
                if (string.IsNullOrEmpty(name)) continue;

                var unique = name;
                var i = 2;
                while (names.Contains(unique)) unique = $"{name} {i++}";

                if (unique != name)
                {
                    var key = node.Children.Keys.FirstOrDefault(k => ScalarValue(k) == "name");
                    if (key != null) node.Children[key] = S(unique);
                }

                names.Add(unique);
                result.Add(node);
            }
        }

        return result;
    }

    private YamlMappingNode? LoadActiveProfile()
    {
        var s = _store.Settings;
        if (string.IsNullOrWhiteSpace(s.ActiveProfileId)) return null;

        var profile = _store.Rules.Profiles.FirstOrDefault(p => p.Id == s.ActiveProfileId);
        if (profile == null) return null;

        var path = Paths.ProfileFile(profile.FileName);
        if (!File.Exists(path)) return null;

        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(File.ReadAllText(path)));
            if (stream.Documents.Count == 0) return null;
            return stream.Documents[0].RootNode as YamlMappingNode;
        }
        catch
        {
            return null;
        }
    }

    private static bool ContainsName(YamlSequenceNode seq, string name) =>
        seq.Children.Any(c => c is YamlMappingNode m && NameOf(m) == name);

    private static string GetScalar(YamlMappingNode m, string key) =>
        m.Children.TryGetValue(new YamlScalarNode(key), out var v) ? ScalarValue(v) : string.Empty;

    private static string ScalarValue(YamlNode node) =>
        node is YamlScalarNode s ? s.Value ?? string.Empty : node.ToString();

    private static string ExtensionOf(string format) => format switch
    {
        "mrs" => "mrs",
        "text" => "txt",
        _ => "yaml"
    };

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        return new string(chars);
    }

    private static YamlMappingNode BuildDns()
    {
        var dns = new YamlMappingNode();
        dns.Add("enable", B(true));
        dns.Add("ipv6", B(false));
        dns.Add("enhanced-mode", S("fake-ip"));
        dns.Add("fake-ip-range", S("198.18.0.1/16"));

        var filter = new YamlSequenceNode();
        foreach (var f in new[]
                 {
                     "*.lan", "*.local", "+.msftconnecttest.com", "+.msftncsi.com",
                     "localhost.ptlogin2.qq.com", "+.qq.com", "+.baidu.com", "+.bilibili.com",
                     "+.wechat.com", "+.jd.com", "+.taobao.com", "+.tmall.com", "+.alipay.com"
                 })
        {
            filter.Add(S(f));
        }
        dns.Add("fake-ip-filter", filter);

        var defaultNs = new YamlSequenceNode();
        defaultNs.Add(S("223.5.5.5"));
        defaultNs.Add(S("119.29.29.29"));
        dns.Add("default-nameserver", defaultNs);

        var ns = new YamlSequenceNode();
        ns.Add(S("223.5.5.5"));
        ns.Add(S("119.29.29.29"));
        dns.Add("nameserver", ns);

        var fallback = new YamlSequenceNode();
        fallback.Add(S("8.8.8.8"));
        fallback.Add(S("1.1.1.1"));
        dns.Add("fallback", fallback);

        var fallbackFilter = new YamlMappingNode();
        fallbackFilter.Add("geoip", B(true));
        var ipcidr = new YamlSequenceNode();
        ipcidr.Add(S("240.0.0.0/4"));
        fallbackFilter.Add("ipcidr", ipcidr);
        dns.Add("fallback-filter", fallbackFilter);

        return dns;
    }

    private static YamlMappingNode BuildTun()
    {
        var tun = new YamlMappingNode();
        tun.Add("enable", B(true));
        tun.Add("stack", S("gvisor"));
        tun.Add("device", S("Mihomo"));
        tun.Add("auto-route", B(true));
        tun.Add("auto-detect-interface", B(true));
        var hijack = new YamlSequenceNode();
        hijack.Add(S("any:53"));
        hijack.Add(S("tcp://any:53"));
        tun.Add("dns-hijack", hijack);
        tun.Add("strict-route", B(false));
        return tun;
    }
}
