using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Kite.Models;
using YamlDotNet.RepresentationModel;

namespace Kite.Services;

/// <summary>订阅拉取、解析与节点缓存</summary>
public static class SubscriptionService
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = true };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(40) };
    }

    /// <summary>拉取订阅并解析出节点列表，同时读取流量/到期响应头</summary>
    public static async Task<(List<YamlMappingNode> Nodes, string Error, SubscriptionUserInfo Info)> FetchAsync(
        Subscription sub, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, sub.Url);
            var ua = string.IsNullOrWhiteSpace(sub.UserAgent) ? "clash-verge/v1.7.0" : sub.UserAgent;
            req.Headers.TryAddWithoutValidation("User-Agent", ua);

            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return (new List<YamlMappingNode>(), $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}", new SubscriptionUserInfo());

            var info = ParseUserInfo(resp);
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var nodes = ParseNodes(body);
            if (nodes.Count == 0)
                return (nodes, "没有解析到任何节点（既不是 Clash YAML，也不是 base64 分享链接）", info);

            return (nodes, string.Empty, info);
        }
        catch (OperationCanceledException)
        {
            return (new List<YamlMappingNode>(), "请求已取消", new SubscriptionUserInfo());
        }
        catch (Exception ex)
        {
            return (new List<YamlMappingNode>(), ex.Message, new SubscriptionUserInfo());
        }
    }

    /// <summary>解析 subscription-userinfo 响应头：upload/download/total 为字节，expire 为 Unix 秒</summary>
    private static SubscriptionUserInfo ParseUserInfo(HttpResponseMessage resp)
    {
        var info = new SubscriptionUserInfo();
        if (!resp.Headers.TryGetValues("subscription-userinfo", out var values)) return info;

        var raw = string.Join(";", values);
        foreach (var part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2) continue;
            if (!long.TryParse(pair[1].Trim(), out var value)) continue;

            info.HasInfo = true;
            switch (pair[0].Trim().ToLowerInvariant())
            {
                case "upload":
                    info.Upload = value;
                    break;
                case "download":
                    info.Download = value;
                    break;
                case "total":
                    info.Total = value;
                    break;
                case "expire":
                    if (value <= 0) break;
                    // 个别面板给的是毫秒
                    var seconds = value > 4102444800L ? value / 1000 : value;
                    if (seconds > 0) info.ExpireAt = DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime;
                    break;
            }
        }

        return info;
    }

    /// <summary>支持三种形态：Clash YAML、base64 分享链接合集、纯文本分享链接列表</summary>
    public static List<YamlMappingNode> ParseNodes(string body)
    {
        var nodes = new List<YamlMappingNode>();
        if (string.IsNullOrWhiteSpace(body)) return nodes;

        var text = body.Trim().TrimStart('\uFEFF');

        if (text.Contains("proxies:"))
        {
            nodes = ExtractProxies(text);
            if (nodes.Count > 0) return nodes;
        }

        var decoded = NodeParsers.B64(text);
        if (!string.IsNullOrEmpty(decoded))
        {
            if (decoded.Contains("proxies:"))
            {
                nodes = ExtractProxies(decoded);
                if (nodes.Count > 0) return nodes;
            }

            foreach (var line in decoded.Split('\n'))
            {
                if (NodeParsers.TryParseLink(line.Trim(), out var n)) nodes.Add(n);
            }
            if (nodes.Count > 0) return nodes;
        }

        foreach (var line in text.Split('\n'))
        {
            if (NodeParsers.TryParseLink(line.Trim(), out var n)) nodes.Add(n);
        }

        return nodes;
    }

    private static List<YamlMappingNode> ExtractProxies(string yaml)
    {
        var nodes = new List<YamlMappingNode>();
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(yaml));
            if (stream.Documents.Count == 0) return nodes;
            if (stream.Documents[0].RootNode is not YamlMappingNode root) return nodes;
            if (!root.Children.TryGetValue("proxies", out var proxies)) return nodes;
            if (proxies is not YamlSequenceNode seq) return nodes;
            foreach (var item in seq)
            {
                if (item is YamlMappingNode m) nodes.Add(m);
            }
        }
        catch
        {
            // YAML 解析失败时返回空，交给上层尝试其它格式
        }
        return nodes;
    }

    // ---------- 节点缓存 ----------

    public static void SaveCache(string subscriptionId, List<YamlMappingNode> nodes)
    {
        try
        {
            var root = new YamlMappingNode();
            var seq = new YamlSequenceNode();
            foreach (var n in nodes) seq.Add(n);
            root.Add("proxies", seq);

            var stream = new YamlStream(new YamlDocument(root));
            using var writer = new StreamWriter(Paths.NodeCacheFile(subscriptionId), false);
            stream.Save(writer, false);
        }
        catch
        {
            // 缓存写失败不影响本次使用
        }
    }

    public static List<YamlMappingNode> LoadCache(string subscriptionId)
    {
        var path = Paths.NodeCacheFile(subscriptionId);
        try
        {
            if (!File.Exists(path)) return new List<YamlMappingNode>();
            return ExtractProxies(File.ReadAllText(path));
        }
        catch
        {
            return new List<YamlMappingNode>();
        }
    }

    public static void DeleteCache(string subscriptionId)
    {
        try
        {
            var path = Paths.NodeCacheFile(subscriptionId);
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // ignore
        }
    }
}
