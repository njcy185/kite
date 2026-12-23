using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Kite.Services;

/// <summary>负责准备 mihomo 内核与 Geo 数据：优先用随包文件，其次复用本机已有安装，最后联网下载</summary>
public static class CoreProvisioner
{
    private static readonly string[] KnownCorePaths =
    {
        @"C:\Program Files\Clash Verge\verge-mihomo.exe",
        @"C:\Program Files\Clash Verge\verge-mihomo-alpha.exe",
        @"C:\Program Files (x86)\Clash Verge\verge-mihomo.exe"
    };

    private static readonly string[] KnownResourceDirs =
    {
        @"C:\Program Files\Clash Verge\resources",
        @"C:\Program Files (x86)\Clash Verge\resources"
    };

    private static readonly string[] GeoFiles = { "Country.mmdb", "geoip.dat", "geosite.dat" };

    /// <summary>返回一个可用的内核路径，找不到返回 null</summary>
    public static string? EnsureCore()
    {
        var bundled = Path.Combine(Paths.BundledCoreDir, "mihomo.exe");
        if (File.Exists(bundled)) return bundled;

        var local = Path.Combine(Paths.CoreDir, "mihomo.exe");
        if (File.Exists(local)) return local;

        foreach (var candidate in KnownCorePaths)
        {
            if (!File.Exists(candidate)) continue;
            try
            {
                Directory.CreateDirectory(Paths.CoreDir);
                File.Copy(candidate, local, true);
                return local;
            }
            catch
            {
                // 复制失败就继续找下一个
            }
        }

        return null;
    }

    /// <summary>把 Geo 数据放到内核工作目录，缺失时内核会自己去下载</summary>
    public static void EnsureGeoFiles()
    {
        foreach (var name in GeoFiles)
        {
            var target = Path.Combine(Paths.WorkDir, name);
            if (File.Exists(target)) continue;

            var sources = new List<string> { Path.Combine(Paths.BundledCoreDir, name) };
            foreach (var dir in KnownResourceDirs) sources.Add(Path.Combine(dir, name));

            foreach (var src in sources)
            {
                if (!File.Exists(src)) continue;
                try
                {
                    File.Copy(src, target, false);
                    break;
                }
                catch
                {
                    // 忽略，换下一个来源
                }
            }
        }
    }

    public static bool HasGeoFiles()
    {
        foreach (var name in GeoFiles)
        {
            if (!File.Exists(Path.Combine(Paths.WorkDir, name))) return false;
        }
        return true;
    }

    /// <summary>联网下载内核与 Geo 数据（下载到 %APPDATA%\Kite\core 与 work 目录）</summary>
    public static async Task<(bool Ok, string Message)> DownloadAsync(
        IProgress<string>? log = null,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Kite/1.0");

        try
        {
            var coreTarget = Path.Combine(Paths.CoreDir, "mihomo.exe");
            var coreUrl = await ResolveCoreUrlAsync(http, ct).ConfigureAwait(false);
            if (coreUrl == null)
                return (false, "无法获取内核下载地址，请手动把 mihomo.exe 放到程序目录的 core 文件夹");

            log?.Report("正在下载内核：" + coreUrl);
            if (!await DownloadFileAsync(http, coreUrl, coreTarget, progress, ct).ConfigureAwait(false))
                return (false, "内核下载失败");

            var geoUrls = new Dictionary<string, string>
            {
                ["Country.mmdb"] = "https://github.com/MetaCubeX/meta-rules-dat/releases/download/latest/country.mmdb",
                ["geoip.dat"] = "https://github.com/MetaCubeX/meta-rules-dat/releases/download/latest/geoip.dat",
                ["geosite.dat"] = "https://github.com/MetaCubeX/meta-rules-dat/releases/download/latest/geosite.dat"
            };

            foreach (var kv in geoUrls)
            {
                var target = Path.Combine(Paths.WorkDir, kv.Key);
                if (File.Exists(target)) continue;
                log?.Report("正在下载 " + kv.Key);
                await DownloadFileAsync(http, kv.Value, target, null, ct).ConfigureAwait(false);
            }

            return (true, "内核与数据下载完成");
        }
        catch (Exception ex)
        {
            return (false, "下载失败：" + ex.Message);
        }
    }

    private static async Task<string?> ResolveCoreUrlAsync(HttpClient http, CancellationToken ct)
    {
        // 优先通过 GitHub API 找最新版本的 windows amd64 资产
        try
        {
            using var resp = await http.GetAsync("https://api.github.com/repos/MetaCubeX/mihomo/releases/latest", ct)
                .ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.TryGetProperty("assets", out var assets))
                {
                    foreach (var asset in assets.EnumerateArray())
                    {
                        var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                        if (name == null) continue;
                        if (!name.Contains("windows-amd64", StringComparison.OrdinalIgnoreCase)) continue;
                        if (name.Contains("compatible", StringComparison.OrdinalIgnoreCase)) continue;
                        if (name.Contains("v3", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                        if (asset.TryGetProperty("browser_download_url", out var u) && u.GetString() is { } url)
                            return url;
                    }
                }
            }
        }
        catch
        {
            // API 不可用时退回固定版本地址
        }

        return "https://github.com/MetaCubeX/mihomo/releases/download/v1.19.35/mihomo-windows-amd64-v1.19.35.exe";
    }

    private static async Task<bool> DownloadFileAsync(HttpClient http, string url, string target,
        IProgress<int>? progress, CancellationToken ct)
    {
        try
        {
            var dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return false;

            var total = resp.Content.Headers.ContentLength ?? -1L;
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var fs = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);

            var buffer = new byte[81920];
            long read = 0;
            int n;
            while ((n = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await fs.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                read += n;
                if (total > 0) progress?.Report((int)(read * 100 / total));
            }

            return true;
        }
        catch
        {
            return false;
        }
    }
}
