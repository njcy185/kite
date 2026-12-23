using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Kite.Services;

/// <summary>查询 GitHub Releases 上的最新版本</summary>
public static class UpdateChecker
{
    /// <summary>没有 release 详情时退回到的发布页</summary>
    public const string ReleasesPage = "https://github.com/njcy185/kite/releases/latest";

    private const string LatestApi = "https://api.github.com/repos/njcy185/kite/releases/latest";

    /// <summary>当前程序版本，例如 1.1.2（取程序集版本，与 csproj 里的号一致）</summary>
    public static string CurrentVersion { get; } = ReadCurrentVersion();

    public sealed class ReleaseInfo
    {
        public string Version { get; init; } = "";
        public string Url { get; init; } = "";

        /// <summary>比当前运行版本新</summary>
        public bool Newer { get; init; }

        /// <summary>仓库还没有发布任何 release</summary>
        public bool NoRelease { get; init; }
    }

    /// <summary>取最新 release；网络或接口异常时返回 null（调用方只提示检查失败）</summary>
    public static async Task<ReleaseInfo?> CheckAsync(CancellationToken ct = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestApi);
            req.Headers.TryAddWithoutValidation("User-Agent", "Kite/" + CurrentVersion);
            req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");

            using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                return new ReleaseInfo { Url = ReleasesPage, NoRelease = true };
            if (!resp.IsSuccessStatusCode) return null;

            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            var url = root.TryGetProperty("html_url", out var u) ? u.GetString() ?? "" : "";
            var version = Normalize(tag);
            if (version.Length == 0) return null;

            return new ReleaseInfo
            {
                Version = version,
                Url = string.IsNullOrWhiteSpace(url) ? ReleasesPage : url,
                Newer = IsNewer(version, CurrentVersion)
            };
        }
        catch
        {
            return null;
        }
    }

    private static string Normalize(string tag) => tag.Trim().TrimStart('v', 'V');

    private static bool IsNewer(string candidate, string current) =>
        Version.TryParse(candidate, out var a) && Version.TryParse(current, out var b) && a > b;

    private static string ReadCurrentVersion()
    {
        var v = typeof(UpdateChecker).Assembly.GetName().Version;
        if (v == null) return "1.1.2";
        return v.Build > 0 ? $"{v.Major}.{v.Minor}.{v.Build}" : $"{v.Major}.{v.Minor}";
    }
}
