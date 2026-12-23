using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Kite.Services;

/// <summary>
/// 把各种分享链接（ss / vmess / vless / trojan / hysteria2 / tuic）转换成 Clash/mihomo 的 proxies 条目。
/// 统一用 YamlDotNet 的节点模型，方便与订阅里原样保留的 YAML 节点合并。
/// </summary>
public static class NodeParsers
{
    // ---------- 标量构造：字符串一律加引号，避免纯数字密码被解析成整数 ----------

    public static YamlScalarNode S(string v) => new(v ?? string.Empty) { Style = ScalarStyle.DoubleQuoted };
    public static YamlScalarNode N(int v) => new(v.ToString(CultureInfo.InvariantCulture)) { Style = ScalarStyle.Plain };
    public static YamlScalarNode B(bool v) => new(v ? "true" : "false") { Style = ScalarStyle.Plain };

    public static string NameOf(YamlMappingNode m)
    {
        if (m.Children.TryGetValue("name", out var v) && v is YamlScalarNode s) return s.Value ?? string.Empty;
        return string.Empty;
    }

    // ---------- 通用工具 ----------

    public static string B64(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        // 去掉所有空白字符，再把 URL-safe 字符还原
        var s = new string(input.Where(c => !char.IsWhiteSpace(c)).ToArray());
        s = s.Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
        }
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(s)); }
        catch { return string.Empty; }
    }

    public static Dictionary<string, string> ParseQuery(string query)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(query)) return dict;
        foreach (var kv in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var i = kv.IndexOf('=');
            try
            {
                if (i < 0) dict[Uri.UnescapeDataString(kv)] = string.Empty;
                else dict[Uri.UnescapeDataString(kv.Substring(0, i))] = Uri.UnescapeDataString(kv.Substring(i + 1));
            }
            catch
            {
                // 非法转义序列直接跳过
            }
        }
        return dict;
    }

    private static bool IsTrue(string? v) =>
        !string.IsNullOrEmpty(v) && (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("yes", StringComparison.OrdinalIgnoreCase));

    private static bool TryHostPort(string hostport, out string host, out int port)
    {
        host = string.Empty;
        port = 0;
        if (string.IsNullOrWhiteSpace(hostport)) return false;
        hostport = hostport.Trim().TrimEnd('/');

        if (hostport.StartsWith("["))
        {
            var end = hostport.IndexOf(']');
            if (end < 0) return false;
            host = hostport.Substring(1, end - 1);
            var rest = hostport.Substring(end + 1);
            if (rest.StartsWith(":")) int.TryParse(rest.Substring(1), out port);
            return port > 0;
        }

        var idx = hostport.LastIndexOf(':');
        if (idx < 0) return false;
        host = hostport.Substring(0, idx);
        return int.TryParse(hostport.Substring(idx + 1), out port) && port > 0;
    }

    private static bool SplitUrl(string url, string scheme, out string userinfo, out string host, out int port, out string query, out string name)
    {
        userinfo = string.Empty;
        host = string.Empty;
        port = 0;
        query = string.Empty;
        name = string.Empty;

        var rest = url.Substring(scheme.Length + 3);

        var hash = rest.IndexOf('#');
        if (hash >= 0)
        {
            try { name = Uri.UnescapeDataString(rest.Substring(hash + 1)); } catch { name = rest.Substring(hash + 1); }
            rest = rest.Substring(0, hash);
        }

        var q = rest.IndexOf('?');
        if (q >= 0)
        {
            query = rest.Substring(q + 1);
            rest = rest.Substring(0, q);
        }

        var at = rest.LastIndexOf('@');
        if (at >= 0)
        {
            userinfo = rest.Substring(0, at);
            rest = rest.Substring(at + 1);
        }

        return TryHostPort(rest, out host, out port);
    }

    // ---------- 入口 ----------

    public static bool TryParseLink(string line, out YamlMappingNode node)
    {
        node = new YamlMappingNode();
        if (string.IsNullOrWhiteSpace(line)) return false;
        line = line.Trim();

        if (line.StartsWith("ss://", StringComparison.OrdinalIgnoreCase)) return TrySs(line, out node);
        if (line.StartsWith("vmess://", StringComparison.OrdinalIgnoreCase)) return TryVmess(line, out node);
        if (line.StartsWith("vless://", StringComparison.OrdinalIgnoreCase)) return TryVless(line, out node);
        if (line.StartsWith("trojan://", StringComparison.OrdinalIgnoreCase)) return TryTrojan(line, out node);
        if (line.StartsWith("hysteria2://", StringComparison.OrdinalIgnoreCase) || line.StartsWith("hy2://", StringComparison.OrdinalIgnoreCase)) return TryHysteria2(line, out node);
        if (line.StartsWith("tuic://", StringComparison.OrdinalIgnoreCase)) return TryTuic(line, out node);
        return false;
    }

    // ---------- shadowsocks ----------

    private static bool TrySs(string url, out YamlMappingNode node)
    {
        node = new YamlMappingNode();
        var rest = url.Substring(5);

        var name = string.Empty;
        var hash = rest.IndexOf('#');
        if (hash >= 0)
        {
            try { name = Uri.UnescapeDataString(rest.Substring(hash + 1)); } catch { name = rest.Substring(hash + 1); }
            rest = rest.Substring(0, hash);
        }

        var query = string.Empty;
        var q = rest.IndexOf('?');
        if (q >= 0)
        {
            query = rest.Substring(q + 1);
            rest = rest.Substring(0, q);
        }

        string userinfo;
        string hostport;
        var at = rest.LastIndexOf('@');
        if (at >= 0)
        {
            userinfo = rest.Substring(0, at);
            hostport = rest.Substring(at + 1);
            if (!userinfo.Contains(':'))
            {
                var dec = B64(userinfo);
                if (dec.Contains(':')) userinfo = dec;
            }
        }
        else
        {
            var dec = B64(rest);
            if (string.IsNullOrEmpty(dec)) return false;
            var at2 = dec.LastIndexOf('@');
            if (at2 < 0) return false;
            userinfo = dec.Substring(0, at2);
            hostport = dec.Substring(at2 + 1);
        }

        var ci = userinfo.IndexOf(':');
        if (ci < 0) return false;
        var method = userinfo.Substring(0, ci);
        var password = userinfo.Substring(ci + 1);
        if (!TryHostPort(hostport, out var host, out var port)) return false;

        var m = new YamlMappingNode();
        m.Add("name", S(string.IsNullOrEmpty(name) ? $"{host}:{port}" : name));
        m.Add("type", S("ss"));
        m.Add("server", S(host));
        m.Add("port", N(port));
        m.Add("cipher", S(method));
        m.Add("password", S(password));
        m.Add("udp", B(true));

        if (!string.IsNullOrEmpty(query))
        {
            var qd = ParseQuery(query);
            if (qd.TryGetValue("plugin", out var plugin) && !string.IsNullOrEmpty(plugin))
                ApplySsPlugin(m, plugin);
        }

        node = m;
        return true;
    }

    private static void ApplySsPlugin(YamlMappingNode m, string pluginStr)
    {
        var parts = pluginStr.Split(';', StringSplitOptions.RemoveEmptyEntries);
        var name = parts[0].Trim();
        var opts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < parts.Length; i++)
        {
            var kv = parts[i];
            var eq = kv.IndexOf('=');
            if (eq > 0) opts[kv.Substring(0, eq)] = kv.Substring(eq + 1);
            else opts[kv] = "true";
        }

        if (name is "obfs" or "simple-obfs" or "obfs-local")
        {
            m.Add("plugin", S("obfs"));
            var po = new YamlMappingNode();
            if (opts.TryGetValue("obfs", out var mode)) po.Add("mode", S(mode));
            if (opts.TryGetValue("obfs-host", out var h)) po.Add("host", S(h));
            m.Add("plugin-opts", po);
        }
        else if (name == "v2ray-plugin")
        {
            m.Add("plugin", S("v2ray-plugin"));
            var po = new YamlMappingNode();
            po.Add("mode", S("websocket"));
            if (opts.TryGetValue("host", out var h)) po.Add("host", S(h));
            if (opts.TryGetValue("path", out var p)) po.Add("path", S(p));
            if (opts.ContainsKey("tls")) po.Add("tls", B(true));
            m.Add("plugin-opts", po);
        }
        else if (name == "shadow-tls")
        {
            m.Add("plugin", S("shadow-tls"));
            var po = new YamlMappingNode();
            if (opts.TryGetValue("host", out var h)) po.Add("host", S(h));
            if (opts.TryGetValue("password", out var p)) po.Add("password", S(p));
            if (opts.TryGetValue("version", out var v) && int.TryParse(v, out var ver)) po.Add("version", N(ver));
            m.Add("plugin-opts", po);
        }
    }

    // ---------- vmess ----------

    private static bool TryVmess(string url, out YamlMappingNode node)
    {
        node = new YamlMappingNode();
        var json = B64(url.Substring(8));
        if (string.IsNullOrEmpty(json)) return false;

        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch { return false; }

        using (doc)
        {
            var r = doc.RootElement;
            string Get(string key, string def = "")
            {
                if (r.ValueKind != JsonValueKind.Object) return def;
                if (!r.TryGetProperty(key, out var v)) return def;
                return v.ValueKind == JsonValueKind.Null ? def : v.ToString();
            }

            var server = Get("add");
            if (string.IsNullOrEmpty(server)) return false;
            if (!int.TryParse(Get("port", "443"), out var port)) port = 443;

            var m = new YamlMappingNode();
            var ps = Get("ps");
            m.Add("name", S(string.IsNullOrEmpty(ps) ? $"{server}:{port}" : ps));
            m.Add("type", S("vmess"));
            m.Add("server", S(server));
            m.Add("port", N(port));
            m.Add("uuid", S(Get("id")));
            m.Add("alterId", N(int.TryParse(Get("aid", "0"), out var aid) ? aid : 0));
            m.Add("cipher", S(Get("scy", "auto")));
            m.Add("udp", B(true));

            var net = Get("net", "tcp").ToLowerInvariant();
            if (string.IsNullOrEmpty(net)) net = "tcp";

            var host = Get("host");
            var path = Get("path");
            var tls = Get("tls");
            var sni = Get("sni");

            if (tls == "tls")
            {
                m.Add("tls", B(true));
                var servername = !string.IsNullOrEmpty(sni) ? sni : host;
                if (!string.IsNullOrEmpty(servername)) m.Add("servername", S(servername));
                var fp = Get("fp");
                if (!string.IsNullOrEmpty(fp)) m.Add("client-fingerprint", S(fp));
                var alpn = Get("alpn");
                if (!string.IsNullOrEmpty(alpn))
                {
                    var seq = new YamlSequenceNode();
                    foreach (var a in alpn.Split(',', StringSplitOptions.RemoveEmptyEntries)) seq.Add(S(a.Trim()));
                    m.Add("alpn", seq);
                }
            }

            if (net == "ws")
            {
                m.Add("network", S("ws"));
                var ws = new YamlMappingNode();
                if (!string.IsNullOrEmpty(path)) ws.Add("path", S(path));
                if (!string.IsNullOrEmpty(host))
                {
                    var headers = new YamlMappingNode();
                    headers.Add("Host", S(host));
                    ws.Add("headers", headers);
                }
                m.Add("ws-opts", ws);
            }
            else if (net == "grpc")
            {
                m.Add("network", S("grpc"));
                var g = new YamlMappingNode();
                if (!string.IsNullOrEmpty(path)) g.Add("grpc-service-name", S(path));
                m.Add("grpc-opts", g);
            }
            else if (net is "h2" or "http")
            {
                m.Add("network", S(net));
                var h2 = new YamlMappingNode();
                if (!string.IsNullOrEmpty(host))
                {
                    var hosts = new YamlSequenceNode();
                    foreach (var h in host.Split(',', StringSplitOptions.RemoveEmptyEntries)) hosts.Add(S(h.Trim()));
                    h2.Add("host", hosts);
                }
                if (net == "h2")
                {
                    if (!string.IsNullOrEmpty(path)) h2.Add("path", S(path));
                    m.Add("h2-opts", h2);
                }
                else
                {
                    h2.Add("method", S("GET"));
                    if (!string.IsNullOrEmpty(path))
                    {
                        var paths = new YamlSequenceNode();
                        paths.Add(S(path));
                        h2.Add("path", paths);
                    }
                    m.Add("http-opts", h2);
                }
            }

            node = m;
            return true;
        }
    }

    // ---------- vless ----------

    private static bool TryVless(string url, out YamlMappingNode node)
    {
        node = new YamlMappingNode();
        if (!SplitUrl(url, "vless", out var userinfo, out var host, out var port, out var query, out var name)) return false;
        if (string.IsNullOrEmpty(userinfo)) return false;
        var q = ParseQuery(query);

        var m = new YamlMappingNode();
        m.Add("name", S(string.IsNullOrEmpty(name) ? $"{host}:{port}" : name));
        m.Add("type", S("vless"));
        m.Add("server", S(host));
        m.Add("port", N(port));
        m.Add("uuid", S(userinfo));
        m.Add("udp", B(true));

        var flow = q.GetValueOrDefault("flow", string.Empty);
        if (!string.IsNullOrEmpty(flow)) m.Add("flow", S(flow));

        ApplyTls(m, q, false);
        ApplyTransport(m, q);

        node = m;
        return true;
    }

    // ---------- trojan ----------

    private static bool TryTrojan(string url, out YamlMappingNode node)
    {
        node = new YamlMappingNode();
        if (!SplitUrl(url, "trojan", out var userinfo, out var host, out var port, out var query, out var name)) return false;
        if (string.IsNullOrEmpty(userinfo)) return false;
        var q = ParseQuery(query);

        var m = new YamlMappingNode();
        m.Add("name", S(string.IsNullOrEmpty(name) ? $"{host}:{port}" : name));
        m.Add("type", S("trojan"));
        m.Add("server", S(host));
        m.Add("port", N(port));
        try { m.Add("password", S(Uri.UnescapeDataString(userinfo))); } catch { m.Add("password", S(userinfo)); }

        var sni = q.GetValueOrDefault("sni", q.GetValueOrDefault("peer", string.Empty));
        if (!string.IsNullOrEmpty(sni)) m.Add("sni", S(sni));
        m.Add("skip-cert-verify", B(IsTrue(q.GetValueOrDefault("allowInsecure", q.GetValueOrDefault("insecure", string.Empty)))));
        m.Add("udp", B(true));

        var alpn = q.GetValueOrDefault("alpn", string.Empty);
        if (!string.IsNullOrEmpty(alpn))
        {
            var seq = new YamlSequenceNode();
            foreach (var a in alpn.Split(',', StringSplitOptions.RemoveEmptyEntries)) seq.Add(S(a.Trim()));
            m.Add("alpn", seq);
        }

        ApplyTransport(m, q);

        node = m;
        return true;
    }

    // ---------- hysteria2 ----------

    private static bool TryHysteria2(string url, out YamlMappingNode node)
    {
        node = new YamlMappingNode();
        var scheme = url.StartsWith("hy2://", StringComparison.OrdinalIgnoreCase) ? "hy2" : "hysteria2";
        if (!SplitUrl(url, scheme, out var userinfo, out var host, out var port, out var query, out var name)) return false;
        var q = ParseQuery(query);

        var m = new YamlMappingNode();
        m.Add("name", S(string.IsNullOrEmpty(name) ? $"{host}:{port}" : name));
        m.Add("type", S("hysteria2"));
        m.Add("server", S(host));
        m.Add("port", N(port));
        if (!string.IsNullOrEmpty(userinfo))
        {
            try { m.Add("password", S(Uri.UnescapeDataString(userinfo))); } catch { m.Add("password", S(userinfo)); }
        }

        var sni = q.GetValueOrDefault("sni", string.Empty);
        if (!string.IsNullOrEmpty(sni)) m.Add("sni", S(sni));
        m.Add("skip-cert-verify", B(IsTrue(q.GetValueOrDefault("insecure", string.Empty))));

        var obfs = q.GetValueOrDefault("obfs", string.Empty);
        if (!string.IsNullOrEmpty(obfs))
        {
            m.Add("obfs", S(obfs));
            var obfsPwd = q.GetValueOrDefault("obfs-password", string.Empty);
            if (!string.IsNullOrEmpty(obfsPwd)) m.Add("obfs-password", S(obfsPwd));
        }

        var up = q.GetValueOrDefault("up", string.Empty);
        if (!string.IsNullOrEmpty(up)) m.Add("up", S(up));
        var down = q.GetValueOrDefault("down", string.Empty);
        if (!string.IsNullOrEmpty(down)) m.Add("down", S(down));

        var ports = q.GetValueOrDefault("mport", string.Empty);
        if (!string.IsNullOrEmpty(ports)) m.Add("ports", S(ports));

        node = m;
        return true;
    }

    // ---------- tuic ----------

    private static bool TryTuic(string url, out YamlMappingNode node)
    {
        node = new YamlMappingNode();
        if (!SplitUrl(url, "tuic", out var userinfo, out var host, out var port, out var query, out var name)) return false;
        if (string.IsNullOrEmpty(userinfo)) return false;
        var q = ParseQuery(query);

        var ci = userinfo.IndexOf(':');
        var uuid = ci >= 0 ? userinfo.Substring(0, ci) : userinfo;
        var password = ci >= 0 ? userinfo.Substring(ci + 1) : string.Empty;

        var m = new YamlMappingNode();
        m.Add("name", S(string.IsNullOrEmpty(name) ? $"{host}:{port}" : name));
        m.Add("type", S("tuic"));
        m.Add("server", S(host));
        m.Add("port", N(port));
        m.Add("uuid", S(uuid));
        if (!string.IsNullOrEmpty(password)) m.Add("password", S(password));

        var sni = q.GetValueOrDefault("sni", string.Empty);
        if (!string.IsNullOrEmpty(sni)) m.Add("sni", S(sni));
        m.Add("skip-cert-verify", B(IsTrue(q.GetValueOrDefault("allow_insecure", q.GetValueOrDefault("insecure", string.Empty)))));

        var alpn = q.GetValueOrDefault("alpn", string.Empty);
        if (!string.IsNullOrEmpty(alpn))
        {
            var seq = new YamlSequenceNode();
            foreach (var a in alpn.Split(',', StringSplitOptions.RemoveEmptyEntries)) seq.Add(S(a.Trim()));
            m.Add("alpn", seq);
        }

        m.Add("congestion-controller", S(q.GetValueOrDefault("congestion_control", "bbr")));
        m.Add("udp-relay-mode", S(q.GetValueOrDefault("udp_relay_mode", "native")));

        node = m;
        return true;
    }

    // ---------- TLS 与传输层 ----------

    private static void ApplyTls(YamlMappingNode m, Dictionary<string, string> q, bool tlsByDefault)
    {
        var security = q.GetValueOrDefault("security", tlsByDefault ? "tls" : string.Empty);
        var tls = security is "tls" or "reality" or "xtls";
        if (!tls) return;

        m.Add("tls", B(true));

        var sni = q.GetValueOrDefault("sni", q.GetValueOrDefault("peer", string.Empty));
        if (!string.IsNullOrEmpty(sni)) m.Add("servername", S(sni));

        var fp = q.GetValueOrDefault("fp", string.Empty);
        if (!string.IsNullOrEmpty(fp)) m.Add("client-fingerprint", S(fp));

        var alpn = q.GetValueOrDefault("alpn", string.Empty);
        if (!string.IsNullOrEmpty(alpn))
        {
            var seq = new YamlSequenceNode();
            foreach (var a in alpn.Split(',', StringSplitOptions.RemoveEmptyEntries)) seq.Add(S(a.Trim()));
            m.Add("alpn", seq);
        }

        if (IsTrue(q.GetValueOrDefault("allowInsecure", q.GetValueOrDefault("insecure", string.Empty))))
            m.Add("skip-cert-verify", B(true));

        if (security == "reality")
        {
            var pbk = q.GetValueOrDefault("pbk", string.Empty);
            var sid = q.GetValueOrDefault("sid", string.Empty);
            var ro = new YamlMappingNode();
            if (!string.IsNullOrEmpty(pbk)) ro.Add("public-key", S(pbk));
            if (!string.IsNullOrEmpty(sid)) ro.Add("short-id", S(sid));
            m.Add("reality-opts", ro);
        }
    }

    private static void ApplyTransport(YamlMappingNode m, Dictionary<string, string> q)
    {
        var net = q.GetValueOrDefault("type", "tcp").ToLowerInvariant();
        if (string.IsNullOrEmpty(net) || net == "tcp" || net == "none") return;

        var host = q.GetValueOrDefault("host", string.Empty);
        var path = q.GetValueOrDefault("path", string.Empty);

        switch (net)
        {
            case "ws":
                m.Add("network", S("ws"));
                var ws = new YamlMappingNode();
                if (!string.IsNullOrEmpty(path)) ws.Add("path", S(path));
                if (!string.IsNullOrEmpty(host))
                {
                    var headers = new YamlMappingNode();
                    headers.Add("Host", S(host));
                    ws.Add("headers", headers);
                }
                m.Add("ws-opts", ws);
                break;

            case "grpc":
                m.Add("network", S("grpc"));
                var g = new YamlMappingNode();
                var serviceName = q.GetValueOrDefault("serviceName", path);
                if (!string.IsNullOrEmpty(serviceName)) g.Add("grpc-service-name", S(serviceName));
                m.Add("grpc-opts", g);
                break;

            case "h2":
                m.Add("network", S("h2"));
                var h2 = new YamlMappingNode();
                if (!string.IsNullOrEmpty(host))
                {
                    var hosts = new YamlSequenceNode();
                    foreach (var h in host.Split(',', StringSplitOptions.RemoveEmptyEntries)) hosts.Add(S(h.Trim()));
                    h2.Add("host", hosts);
                }
                if (!string.IsNullOrEmpty(path)) h2.Add("path", S(path));
                m.Add("h2-opts", h2);
                break;

            case "http":
                m.Add("network", S("http"));
                var http = new YamlMappingNode();
                http.Add("method", S("GET"));
                if (!string.IsNullOrEmpty(path))
                {
                    var paths = new YamlSequenceNode();
                    paths.Add(S(path));
                    http.Add("path", paths);
                }
                if (!string.IsNullOrEmpty(host))
                {
                    var headers = new YamlMappingNode();
                    var hosts = new YamlSequenceNode();
                    hosts.Add(S(host));
                    headers.Add("Host", hosts);
                    http.Add("headers", headers);
                }
                m.Add("http-opts", http);
                break;
        }
    }
}
