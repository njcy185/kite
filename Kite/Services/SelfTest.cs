using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Kite.Models;
using YamlDotNet.RepresentationModel;

namespace Kite.Services;

/// <summary>
/// 自测模式（Kite.exe --selftest）：不打开界面，直接验证链接解析、配置生成，并让内核用 -t 校验配置。
/// 结果写到 %KITE_HOME%\report.txt。
/// </summary>
public static class SelfTest
{
    public static string Run()
    {
        var sb = new StringBuilder();

        try
        {
            sb.AppendLine("== 1. 解析 Clash YAML 订阅 ==");
            var yaml =
                "proxies:\n" +
                "  - {name: \"香港 01\", type: ss, server: 1.2.3.4, port: 8388, cipher: aes-256-gcm, password: \"123456\", udp: true}\n" +
                "  - {name: \"日本 02\", type: vmess, server: 5.6.7.8, port: 443, uuid: 11111111-2222-3333-4444-555555555555, alterId: 0, cipher: auto, tls: true, network: ws, ws-opts: {path: /ws}}\n";

            var yamlNodes = SubscriptionService.ParseNodes(yaml);
            sb.AppendLine($"节点数: {yamlNodes.Count}（期望 2）");
            foreach (var n in yamlNodes) sb.AppendLine("  " + Describe(n));

            sb.AppendLine();
            sb.AppendLine("== 2. 解析 base64 分享链接 ==");
            var ssUser = Convert.ToBase64String(Encoding.UTF8.GetBytes("aes-256-gcm:123456"));
            var vmessJson =
                "{\"v\":\"2\",\"ps\":\"VMess测试\",\"add\":\"9.9.9.9\",\"port\":\"443\"," +
                "\"id\":\"11111111-2222-3333-4444-555555555555\",\"aid\":\"0\",\"scy\":\"auto\"," +
                "\"net\":\"ws\",\"type\":\"none\",\"host\":\"h.example.com\",\"path\":\"/path\",\"tls\":\"tls\"}";
            var vmess = Convert.ToBase64String(Encoding.UTF8.GetBytes(vmessJson));

            var links = new List<string>
            {
                $"ss://{ssUser}@1.2.3.4:8388#SS测试",
                $"vmess://{vmess}",
                "vless://11111111-2222-3333-4444-555555555555@v.example.com:443?encryption=none&security=tls&sni=v.example.com&fp=chrome&type=ws&path=%2Fws#VLESS测试",
                "trojan://p%40ss@t.example.com:443?sni=t.example.com&allowInsecure=1#Trojan测试",
                "hysteria2://hy2pass@h.example.com:443?sni=h.example.com&insecure=1#HY2测试",
                "tuic://11111111-2222-3333-4444-555555555555:tuicpass@u.example.com:443?sni=u.example.com&congestion_control=bbr#TUIC测试"
            };

            var body = string.Join("\n", links);
            var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(body));
            var linkNodes = SubscriptionService.ParseNodes(encoded);
            sb.AppendLine($"节点数: {linkNodes.Count}（期望 6）");
            foreach (var n in linkNodes) sb.AppendLine("  " + Describe(n));

            sb.AppendLine();
            sb.AppendLine("== 3. 生成配置并用内核校验 ==");
            var store = new Store();
            store.Load();

            var sub = new Subscription { Name = "自测订阅", Url = "http://example.invalid/sub", Enabled = true };
            var all = new List<YamlMappingNode>();
            all.AddRange(yamlNodes);
            all.AddRange(linkNodes);
            SubscriptionService.SaveCache(sub.Id, all);
            store.Subscriptions.Add(sub);

            store.Rules.CustomRules.Add(new CustomRule { Type = "DOMAIN-SUFFIX", Value = "example.com", Policy = "DIRECT" });
            store.Rules.CustomRules.Add(new CustomRule { Type = "PROCESS-NAME", Value = "notepad.exe", Policy = "DIRECT" });
            store.Rules.AppRules.Add(new AppRule
            {
                ProcessName = "chrome.exe",
                ProcessPath = @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                MatchBy = "name",
                Policy = "PROXY"
            });
            store.Rules.AppRules.Add(new AppRule
            {
                ProcessName = "notepad.exe",
                ProcessPath = @"C:\Windows\System32\notepad.exe",
                MatchBy = "path",
                Policy = "DIRECT"
            });
            store.Rules.Providers.Add(new RuleProvider
            {
                Name = "广告拦截",
                Url = "https://raw.githubusercontent.com/Loyalsoldier/clash-rules/release/reject.txt",
                Behavior = "domain",
                Format = "text",
                Policy = "REJECT"
            });

            // 站点 / IP 分流
            store.Rules.SiteRules.Add(new SiteRule
            {
                Value = "github.com",
                MatchType = "DOMAIN-SUFFIX",
                Policy = "PROXY",
                Enabled = true
            });
            store.Rules.SiteRules.Add(new SiteRule
            {
                Value = "1.2.3.0/24",
                MatchType = "IP-CIDR",
                Policy = "DIRECT",
                Enabled = true,
                NoResolve = true
            });

            // 引用其他条目的策略（@app: / @site:）
            store.Rules.CustomRules.Add(new CustomRule { Type = "DOMAIN-SUFFIX", Value = "ref-app.example.com", Policy = "@app:chrome.exe" });
            store.Rules.CustomRules.Add(new CustomRule { Type = "DOMAIN-SUFFIX", Value = "ref-site.example.com", Policy = "@site:github.com" });
            store.Rules.CustomRules.Add(new CustomRule { Type = "DOMAIN-SUFFIX", Value = "ref-missing.example.com", Policy = "@app:no-such-app.exe" });

            var builder = new ConfigBuilder(store);
            var configYaml = builder.BuildYaml();

            var configPath = Path.Combine(Paths.WorkDir, "selftest.yaml");
            File.WriteAllText(configPath, configYaml);
            sb.AppendLine($"配置已写入: {configPath}（{configYaml.Length} 字符）");

            var stream = new YamlStream();
            stream.Load(new StringReader(configYaml));
            if (stream.Documents[0].RootNode is YamlMappingNode root)
            {
                sb.AppendLine("顶层字段: " + string.Join(", ", root.Children.Keys.Select(k => ((YamlScalarNode)k).Value)));
                if (root.Children.TryGetValue("rules", out var rules) && rules is YamlSequenceNode rs)
                {
                    sb.AppendLine($"规则条数: {rs.Children.Count}");
                    foreach (var r in rs.Children)
                    {
                        var text = r is YamlScalarNode s2 ? s2.Value ?? "" : r.ToString();
                        if (text.StartsWith("PROCESS-", StringComparison.OrdinalIgnoreCase)) sb.AppendLine("  应用分流规则: " + text);
                        if (text.Contains("ref-") || text.Contains("github.com") || text.Contains("1.2.3.0/24"))
                            sb.AppendLine("  站点/引用规则: " + text);
                    }
                }
                if (root.Children.TryGetValue("proxies", out var proxies) && proxies is YamlSequenceNode ps)
                    sb.AppendLine($"节点条数: {ps.Children.Count}");
            }

            sb.AppendLine();
            sb.AppendLine("== 3.1 引用解析 ==");
            sb.AppendLine($"  @app:chrome.exe      -> {builder.ResolvePolicy("@app:chrome.exe")}（期望 PROXY）");
            sb.AppendLine($"  @site:github.com     -> {builder.ResolvePolicy("@site:github.com")}（期望 PROXY）");
            sb.AppendLine($"  @app:no-such-app.exe -> {builder.ResolvePolicy("@app:no-such-app.exe")}（期望回退 {store.Settings.ProxyGroupName}）");

            sb.AppendLine();
            sb.AppendLine("== 3.2 测试点 ==");
            var sites = store.Settings.TestSites ?? new List<TestSite>();
            sb.AppendLine($"  当前配置里的测试点: {sites.Count} 个（程序不预置，新建配置为 0）");
            foreach (var s in sites) sb.AppendLine($"  {s.Name}  {s.Url}  启用={s.Enabled}");

            var core = CoreProvisioner.EnsureCore();
            if (core == null)
            {
                sb.AppendLine("未找到内核，跳过 -t 校验");
            }
            else
            {
                CoreProvisioner.EnsureGeoFiles();
                var psi = new ProcessStartInfo(core)
                {
                    Arguments = $"-t -d \"{Paths.WorkDir}\" -f \"{configPath}\"",
                    WorkingDirectory = Paths.WorkDir,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using var p = Process.Start(psi)!;
                var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit(30000);
                sb.AppendLine($"内核校验退出码: {p.ExitCode}");
                sb.AppendLine(output.Trim());
            }

            sb.AppendLine();
            sb.AppendLine("== 4. 暂停状态下的配置 ==");
            store.Settings.IsPaused = true;
            store.Settings.Mode = "direct";
            store.Settings.EnableTun = true;

            var pausedYaml = builder.BuildYaml();
            var pausedStream = new YamlStream();
            pausedStream.Load(new StringReader(pausedYaml));
            if (pausedStream.Documents[0].RootNode is YamlMappingNode pausedRoot)
            {
                var hasTun = pausedRoot.Children.ContainsKey(new YamlScalarNode("tun"));
                var mode = pausedRoot.Children.TryGetValue(new YamlScalarNode("mode"), out var mv) && mv is YamlScalarNode ms
                    ? ms.Value
                    : "";
                sb.AppendLine($"暂停时包含 tun: {hasTun}（期望 False）  mode={mode}（期望 direct）");
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine("异常: " + ex);
        }

        return sb.ToString();
    }

    private static string Describe(YamlMappingNode node)
    {
        string Get(string key) =>
            node.Children.TryGetValue(new YamlScalarNode(key), out var v) && v is YamlScalarNode s ? s.Value ?? "" : "";

        var parts = new List<string> { $"name={Get("name")}", $"type={Get("type")}", $"server={Get("server")}:{Get("port")}" };
        foreach (var key in new[] { "password", "uuid", "cipher", "network", "tls", "servername", "sni", "plugin" })
        {
            var v = Get(key);
            if (!string.IsNullOrEmpty(v)) parts.Add($"{key}={v}");
        }

        if (node.Children.TryGetValue(new YamlScalarNode("ws-opts"), out var ws) && ws is YamlMappingNode wsMap)
        {
            if (wsMap.Children.TryGetValue(new YamlScalarNode("path"), out var path) && path is YamlScalarNode ps)
                parts.Add($"ws-path={ps.Value}");
        }

        return string.Join(" ", parts);
    }
}
