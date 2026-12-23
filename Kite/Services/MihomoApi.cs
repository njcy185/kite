using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Kite.Services;

// ---------- API 数据模型 ----------

public class ProxyInfo
{
    [JsonPropertyName("type")] public string Type { get; set; } = "";
    [JsonPropertyName("now")] public string Now { get; set; } = "";
    [JsonPropertyName("all")] public List<string>? All { get; set; }
    [JsonPropertyName("udp")] public bool Udp { get; set; }
    [JsonPropertyName("history")] public List<DelayHistory>? History { get; set; }

    public int LastDelay => History is { Count: > 0 } ? History[^1].Delay : 0;
}

public class DelayHistory
{
    [JsonPropertyName("time")] public string Time { get; set; } = "";
    [JsonPropertyName("delay")] public int Delay { get; set; }
}

public class ProxiesResponse
{
    [JsonPropertyName("proxies")] public Dictionary<string, ProxyInfo> Proxies { get; set; } = new();
}

public class RuleInfo
{
    [JsonPropertyName("type")] public string Type { get; set; } = "";
    [JsonPropertyName("payload")] public string Payload { get; set; } = "";
    [JsonPropertyName("proxy")] public string Proxy { get; set; } = "";
}

public class RulesResponse
{
    [JsonPropertyName("rules")] public List<RuleInfo> Rules { get; set; } = new();
}

public class ConnectionMeta
{
    [JsonPropertyName("host")] public string Host { get; set; } = "";
    [JsonPropertyName("network")] public string Network { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "";
    [JsonPropertyName("sourceIP")] public string SourceIp { get; set; } = "";
    [JsonPropertyName("destinationIP")] public string DestinationIp { get; set; } = "";
    [JsonPropertyName("destinationPort")] public string DestinationPort { get; set; } = "";
    [JsonPropertyName("process")] public string Process { get; set; } = "";
    [JsonPropertyName("processPath")] public string ProcessPath { get; set; } = "";
}

public class ConnectionInfo
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("metadata")] public ConnectionMeta? Metadata { get; set; }
    [JsonPropertyName("rule")] public string Rule { get; set; } = "";
    [JsonPropertyName("rulePayload")] public string RulePayload { get; set; } = "";
    [JsonPropertyName("chains")] public List<string>? Chains { get; set; }
    [JsonPropertyName("download")] public long Download { get; set; }
    [JsonPropertyName("upload")] public long Upload { get; set; }
}

public class ConnectionsResponse
{
    [JsonPropertyName("downloadTotal")] public long DownloadTotal { get; set; }
    [JsonPropertyName("uploadTotal")] public long UploadTotal { get; set; }
    [JsonPropertyName("memory")] public long Memory { get; set; }
    [JsonPropertyName("connections")] public List<ConnectionInfo> Connections { get; set; } = new();
}

public class VersionResponse
{
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("meta")] public bool Meta { get; set; }
}

public class DelayResponse
{
    [JsonPropertyName("delay")] public int Delay { get; set; }
}

public class ModeResponse
{
    [JsonPropertyName("mode")] public string Mode { get; set; } = "";
}

// ---------- API 客户端 ----------

/// <summary>mihomo 的 external-controller RESTful 接口</summary>
public class MihomoApi
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private string _base = "http://127.0.0.1:9090";
    private string _secret = string.Empty;

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public string BaseUrl => _base;
    public string WebSocketBase => _base.Replace("http://", "ws://").Replace("https://", "wss://");

    public void Configure(string controller, string secret)
    {
        var host = string.IsNullOrWhiteSpace(controller) ? "127.0.0.1:9090" : controller.Trim();
        if (host.StartsWith("0.0.0.0")) host = "127.0.0.1" + host.Substring(7);
        _base = host.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? host : "http://" + host;
        _secret = secret ?? string.Empty;
    }

    public string? Secret => _secret;

    private HttpRequestMessage Req(HttpMethod method, string path, string? jsonBody = null)
    {
        var req = new HttpRequestMessage(method, _base + path);
        if (!string.IsNullOrEmpty(_secret))
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _secret);
        if (jsonBody != null)
            req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        return req;
    }

    private async Task<T?> GetJsonAsync<T>(string path) where T : class
    {
        try
        {
            using var req = Req(HttpMethod.Get, path);
            using var resp = await _http.SendAsync(req).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            return JsonSerializer.Deserialize<T>(text, Json);
        }
        catch
        {
            return null;
        }
    }

    public async Task<bool> PingAsync()
    {
        try
        {
            using var req = Req(HttpMethod.Get, "/version");
            using var resp = await _http.SendAsync(req).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public Task<VersionResponse?> GetVersionAsync() => GetJsonAsync<VersionResponse>("/version");

    public Task<ProxiesResponse?> GetProxiesAsync() => GetJsonAsync<ProxiesResponse>("/proxies");

    public Task<RulesResponse?> GetRulesAsync() => GetJsonAsync<RulesResponse>("/rules");

    public Task<ConnectionsResponse?> GetConnectionsAsync() => GetJsonAsync<ConnectionsResponse>("/connections");

    public async Task<string> GetModeAsync()
    {
        var cfg = await GetJsonAsync<ModeResponse>("/configs").ConfigureAwait(false);
        return cfg?.Mode ?? "";
    }

    public async Task<bool> SetModeAsync(string mode)
    {
        try
        {
            using var req = Req(HttpMethod.Patch, "/configs", JsonSerializer.Serialize(new { mode }));
            using var resp = await _http.SendAsync(req).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> SelectProxyAsync(string group, string name)
    {
        try
        {
            using var req = Req(HttpMethod.Put, "/proxies/" + Uri.EscapeDataString(group),
                JsonSerializer.Serialize(new { name }));
            using var resp = await _http.SendAsync(req).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>读 GLOBAL selector 的当前出口（全局模式下真正生效的出口）</summary>
    public async Task<string> GetGlobalNowAsync()
    {
        var info = await GetJsonAsync<ProxyInfo>("/proxies/GLOBAL").ConfigureAwait(false);
        return info?.Now ?? "";
    }

    /// <summary>
    /// 把 GLOBAL selector 固定到指定目标。mihomo 的 global 模式只认 GLOBAL，
    /// 不设置的话它默认取候选列表第一项（通常是 DIRECT），会出现“选了全局却在直连”。
    /// 目标不存在时退回到第一个真正的代理节点，避免落到 DIRECT/REJECT 与订阅信息节点上。
    /// </summary>
    public async Task<bool> PinGlobalAsync(string target)
    {
        try
        {
            var all = await GetProxiesAsync().ConfigureAwait(false);
            if (all == null || !all.Proxies.TryGetValue("GLOBAL", out var g) || g.All == null) return false;
            if (string.Equals(g.Now, target, StringComparison.Ordinal)) return true;

            var pick = g.All.Contains(target) ? target : g.All.FirstOrDefault(n => IsRealProxy(n, all.Proxies));
            if (string.IsNullOrEmpty(pick)) return false;
            return await SelectProxyAsync("GLOBAL", pick).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>筛掉内置出口（DIRECT/REJECT/PASS…）与订阅里的“剩余流量”类信息节点</summary>
    private static bool IsRealProxy(string name, Dictionary<string, ProxyInfo> all)
    {
        if (!all.TryGetValue(name, out var info)) return false;
        var skip = new[] { "direct", "reject", "rejectdrop", "pass", "dns", "compatible", "information", "rematch" };
        if (skip.Contains(info.Type, StringComparer.OrdinalIgnoreCase)) return false;
        // 订阅附带的流量/到期信息节点常被解析成 Compatible，名字里带中文冒号
        return !name.Contains('：');
    }

    public async Task<int> TestDelayAsync(string name, string url, int timeoutMs = 5000)
    {
        try
        {
            var path = $"/proxies/{Uri.EscapeDataString(name)}/delay?timeout={timeoutMs}&url={Uri.EscapeDataString(url)}";
            using var req = Req(HttpMethod.Get, path);
            using var resp = await _http.SendAsync(req).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return 0;
            var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            var delay = JsonSerializer.Deserialize<DelayResponse>(text, Json);
            return delay?.Delay ?? 0;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>让内核重新加载指定路径的配置文件</summary>
    public async Task<bool> ReloadConfigAsync(string configPath)
    {
        try
        {
            using var req = Req(HttpMethod.Put, "/configs?force=true",
                JsonSerializer.Serialize(new { path = configPath }));
            using var resp = await _http.SendAsync(req).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> CloseConnectionAsync(string id)
    {
        try
        {
            using var req = Req(HttpMethod.Delete, "/connections/" + id);
            using var resp = await _http.SendAsync(req).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>手动触发内核重新拉取某个规则集</summary>
    public async Task<bool> UpdateRuleProviderAsync(string name)
    {
        try
        {
            using var req = Req(HttpMethod.Put, "/providers/rules/" + Uri.EscapeDataString(name));
            using var resp = await _http.SendAsync(req).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> CloseAllConnectionsAsync()
    {
        try
        {
            using var req = Req(HttpMethod.Delete, "/connections");
            using var resp = await _http.SendAsync(req).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>订阅内核的 WebSocket 数据流（/traffic、/logs）</summary>
public sealed class MihomoStream : IDisposable
{
    private ClientWebSocket? _ws;
    private CancellationTokenSource? _cts;

    public void Start(string url, string? secret, Action<string> onMessage)
    {
        Stop();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _ = Task.Run(() => RunAsync(url, secret, onMessage, token), token);
    }

    private static async Task RunAsync(string url, string? secret, Action<string> onMessage, CancellationToken ct)
    {
        var buffer = new byte[8192];
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var ws = new ClientWebSocket();
                if (!string.IsNullOrEmpty(secret))
                    ws.Options.SetRequestHeader("Authorization", "Bearer " + secret);

                await ws.ConnectAsync(new Uri(url), ct).ConfigureAwait(false);

                while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    var sb = new StringBuilder();
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, string.Empty, CancellationToken.None)
                                .ConfigureAwait(false);
                            break;
                        }
                        sb.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                    } while (!result.EndOfMessage);

                    if (sb.Length > 0)
                    {
                        try { onMessage(sb.ToString()); } catch { /* 回调异常不影响流 */ }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // 连接失败或断开，稍后重试
            }

            try { await Task.Delay(2000, ct).ConfigureAwait(false); }
            catch { break; }
        }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _ws?.Abort(); } catch { }
        _ws = null;
        _cts = null;
    }

    public void Dispose() => Stop();
}
