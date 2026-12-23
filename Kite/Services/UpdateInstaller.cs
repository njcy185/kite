using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Kite.Services;

/// <summary>
/// 应用内更新：下载附件 → 校验 sha256 → 绿色版自替换并重启 / 安装版静默跑安装包。
/// </summary>
public static class UpdateInstaller
{
    /// <summary>当前是不是装在 Program Files 下的安装版</summary>
    public static bool IsInstalled
    {
        get
        {
            var dir = Paths.AppDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (var pf in new[]
                     {
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
                     })
            {
                if (string.IsNullOrWhiteSpace(pf)) continue;
                if (dir.StartsWith(pf + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }
    }

    /// <summary>安装版取 Setup，绿色版优先取当前版本对应的增量包，没有再取完整 zip</summary>
    public static UpdateChecker.AssetInfo? PickAsset(UpdateChecker.ReleaseInfo release)
    {
        if (IsInstalled)
        {
            return release.Assets.FirstOrDefault(a =>
                a.Name.StartsWith("Kite-Setup-", StringComparison.OrdinalIgnoreCase) &&
                a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        }

        // 增量包只含变化的几个文件（几百 KB），直连 GitHub 也能很快下完
        var patch = release.Assets.FirstOrDefault(a =>
            a.Name.StartsWith("Kite-Patch-", StringComparison.OrdinalIgnoreCase) &&
            a.Name.EndsWith($"-{UpdateChecker.CurrentVersion}-to-{release.Version}.zip", StringComparison.OrdinalIgnoreCase));
        if (patch != null) return patch;

        return release.Assets.FirstOrDefault(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 下载更新包到临时目录，并按 GitHub 给出的 sha256 校验。
    /// 先走 api.github.com 的附件地址（部分网络下 github.com 不通），失败再退回 browser 地址；
    /// 传了 proxyPort 时经本地内核端口下载。
    /// </summary>
    public static async Task<string> DownloadAsync(UpdateChecker.AssetInfo asset, string version,
        IProgress<string>? progress, int? proxyPort = null, CancellationToken ct = default)
    {
        var urls = new[] { asset.ApiUrl, asset.Url }.Where(u => !string.IsNullOrWhiteSpace(u)).ToArray();
        Exception? last = null;

        progress?.Report($"正在连接 GitHub 下载 {asset.Name}…");

        foreach (var url in urls)
        {
            try
            {
                return await DownloadOnceAsync(url, asset, version, progress, proxyPort, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not InvalidDataException)
            {
                last = ex;
                progress?.Report("这个地址下载失败，正在换一个…");
            }
        }

        throw last ?? new IOException("没有可用的下载地址");
    }

    private static async Task<string> DownloadOnceAsync(string url, UpdateChecker.AssetInfo asset, string version,
        IProgress<string>? progress, int? proxyPort, CancellationToken ct)
    {
        var dir = PackageDir(version);
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, asset.Name);

        // 明确指定代理：内核没开时一律直连，避免继承到已经失效的系统代理（那时会一直“0 速度”）
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            UseProxy = proxyPort is > 0
        };
        if (proxyPort is > 0)
            handler.Proxy = new System.Net.WebProxy($"http://127.0.0.1:{proxyPort}");

        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Kite/" + UpdateChecker.CurrentVersion);

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        // 只有 api.github.com 的附件地址需要显式要二进制，普通下载地址加了反而可能被拒
        if (url.Contains("/releases/assets/", StringComparison.OrdinalIgnoreCase))
            req.Headers.TryAddWithoutValidation("Accept", "application/octet-stream");

        using var connect = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connect.CancelAfter(TimeSpan.FromSeconds(60));

        HttpResponseMessage resp;
        try
        {
            resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, connect.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException("连接 GitHub 超时（60 秒没有响应）。建议先开启代理，再点「立即更新」。");
        }

        using var _resp = resp;
        resp.EnsureSuccessStatusCode();

        var total = resp.Content.Headers.ContentLength ?? 0;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await using (var input = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var output = File.Create(file))
        {
            var buffer = new byte[81920];
            long done = 0;
            var started = Stopwatch.StartNew();
            var lastReport = TimeSpan.Zero;

            while (true)
            {
                // 45 秒收不到任何数据就当作卡死，别让界面一直停在 0%
                stall.CancelAfter(TimeSpan.FromSeconds(45));
                int read;
                try
                {
                    read = await input.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new IOException("下载长时间没有数据（GitHub 直连通常只有几 KB/s）。建议先开启代理，再点「立即更新」。");
                }

                if (read <= 0) break;

                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                sha.AppendData(buffer, 0, read);
                done += read;

                var elapsed = started.Elapsed;
                if (elapsed - lastReport >= TimeSpan.FromMilliseconds(200) || (total > 0 && done >= total))
                {
                    lastReport = elapsed;
                    progress?.Report(DescribeProgress(done, total, elapsed));
                }
            }
        }

        var actual = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        if (asset.Sha256.Length > 0 && !string.Equals(asset.Sha256, actual, StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(file);
            throw new InvalidDataException("更新包校验失败（sha256 不匹配），请稍后重试");
        }

        progress?.Report("下载完成，校验通过");
        return file;
    }

    /// <summary>
    /// 绿色版更新：解压到临时目录，写一个等待本进程退出后再覆盖的批处理，由它替换文件并重启。
    /// 增量包（含 patch.json）只覆盖包里的文件，data\ 与 core\ 原样保留；完整包按 /MIR 整体替换但不碰 data\。
    /// </summary>
    public static void InstallPortable(string zipPath, string version)
    {
        var dir = PackageDir(version);
        var extract = Path.Combine(dir, "new");
        if (Directory.Exists(extract)) Directory.Delete(extract, true);
        ZipFile.ExtractToDirectory(zipPath, extract);

        var dst = Paths.AppDir.TrimEnd(Path.DirectorySeparatorChar);
        var patch = File.Exists(Path.Combine(extract, "patch.json"));

        string robocopy;
        if (patch)
        {
            // /E 只补文件不删除；patch.json 只是清单，不复制到程序目录
            robocopy = $"robocopy \"{extract}\" \"{dst}\" /E /XF patch.json /R:2 /W:2 /NFL /NDL /NJH /NJS >nul";
        }
        else
        {
            // 包里通常带一层 Kite-win-x64，取 Kite.exe 所在目录为准
            var exe = Directory.GetFiles(extract, "Kite.exe", SearchOption.AllDirectories).FirstOrDefault()
                      ?? throw new FileNotFoundException("更新包里没有找到 Kite.exe");
            var src = Path.GetDirectoryName(exe)!;

            // /XD data 用目录名而不是绝对路径：绝对路径只对删除生效，会把包里的 data 也复制进用户配置
            robocopy = $"robocopy \"{src}\" \"{dst}\" /MIR /XD data /R:2 /W:2 /NFL /NDL /NJH /NJS >nul";
        }

        var cmdPath = Path.Combine(Path.GetTempPath(), "kite-apply-update.cmd");
        var lines = new[]
        {
            "@echo off",
            "chcp 65001 >nul 2>&1",
            ":wait",
            "tasklist /FI \"IMAGENAME eq Kite.exe\" 2>nul | find /I \"Kite.exe\" >nul",
            "if not errorlevel 1 (",
            "  ping -n 2 127.0.0.1 >nul",
            "  goto wait",
            ")",
            robocopy,
            $"start \"\" \"{Path.Combine(dst, "Kite.exe")}\"",
            $"rmdir /S /Q \"{dir}\"",
            "(goto) 2>nul & del \"%~f0\""
        };

        // cmd 用系统 OEM 代码页，避免中文路径乱码
        File.WriteAllText(cmdPath, string.Join("\r\n", lines) + "\r\n",
            Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage));

        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{cmdPath}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        });
    }

    /// <summary>安装版更新：静默运行安装包（会弹 UAC），由安装程序关闭并替换当前进程</summary>
    public static void InstallSetup(string setupPath)
    {
        Process.Start(new ProcessStartInfo(setupPath)
        {
            UseShellExecute = true,
            Arguments = "/SILENT /CLOSEAPPLICATIONS /SUPPRESSMSGBOXES /NORESTART"
        });
    }

    private static string PackageDir(string version) =>
        Path.Combine(Path.GetTempPath(), "kite-update-" + version);

    /// <summary>进度文案：百分比、已下载/总量、实时速度与剩余时间</summary>
    private static string DescribeProgress(long done, long total, TimeSpan elapsed)
    {
        var speed = elapsed.TotalSeconds > 0.2 ? done / elapsed.TotalSeconds : 0;
        var speedText = speed >= 1024 * 1024 ? $"{speed / 1024 / 1024:F1} MB/s"
            : speed >= 1024 ? $"{speed / 1024:F0} KB/s"
            : $"{speed:F0} B/s";

        if (total <= 0) return $"正在下载更新（已下载 {FormatSize(done)}，{speedText}）…";

        var remain = speed > 1 ? TimeSpan.FromSeconds((total - done) / speed) : TimeSpan.Zero;
        var eta = remain == TimeSpan.Zero ? ""
            : remain.TotalMinutes >= 1 ? $"，剩余约 {remain.TotalMinutes:F0} 分钟"
            : $"，剩余约 {remain.TotalSeconds:F0} 秒";

        return $"正在下载更新（{done * 100 / total}%，{FormatSize(done)} / {FormatSize(total)}，{speedText}{eta}）";
    }

    private static string FormatSize(long bytes)
    {
        double v = bytes;
        if (v < 1024) return $"{v:F0} B";
        v /= 1024;
        if (v < 1024) return $"{v:F0} KB";
        v /= 1024;
        return v < 1024 ? $"{v:F1} MB" : $"{v / 1024:F2} GB";
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch { /* 删不掉就留着，下次覆盖 */ }
    }
}
