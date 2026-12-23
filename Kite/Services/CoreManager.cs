using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Kite.Services;

/// <summary>mihomo 内核进程的生命周期管理：启动、停止、热重载、日志与流量订阅</summary>
public class CoreManager : IDisposable
{
    private readonly Store _store;
    private readonly ConfigBuilder _builder;
    private readonly object _lock = new();

    private Process? _proc;
    private StreamWriter? _logWriter;
    private MihomoStream? _traffic;

    public MihomoApi Api { get; } = new();

    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _proc is { HasExited: false };
            }
        }
    }

    public event Action<string>? LogReceived;
    public event Action<bool>? RunningChanged;
    public event Action<long, long>? TrafficUpdated;

    public CoreManager(Store store, ConfigBuilder builder)
    {
        _store = store;
        _builder = builder;
    }

    public async Task<(bool Ok, string Message)> StartAsync()
    {
        if (IsRunning) return (true, "内核已在运行");

        var corePath = CoreProvisioner.EnsureCore();
        if (corePath == null)
            return (false, "未找到 mihomo 内核。请把 mihomo.exe 放到程序目录的 core 文件夹，或到“设置”页点击“下载内核”。");

        CoreProvisioner.EnsureGeoFiles();

        try
        {
            _builder.WriteConfig();
        }
        catch (Exception ex)
        {
            return (false, "写入配置失败：" + ex.Message);
        }

        Api.Configure(_store.Settings.ExternalController, _store.Settings.Secret);

        var psi = new ProcessStartInfo(corePath)
        {
            Arguments = $"-d \"{Paths.WorkDir}\" -f \"{Paths.ConfigFile}\"",
            WorkingDirectory = Paths.WorkDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        Process p;
        try
        {
            p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.OutputDataReceived += (_, e) => { if (e.Data != null) Emit(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) Emit(e.Data); };
            p.Exited += (_, _) =>
            {
                Emit("[内核进程已退出]");
                RunningChanged?.Invoke(false);
            };

            if (!p.Start()) return (false, "内核启动失败");
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
        }
        catch (Exception ex)
        {
            return (false, "启动内核失败：" + ex.Message);
        }

        lock (_lock)
        {
            _proc = p;
        }

        Emit($"[内核启动] {corePath}");
        RunningChanged?.Invoke(true);

        for (var i = 0; i < 60; i++)
        {
            if (p.HasExited) return (false, "内核启动后立即退出，请到“日志”页查看错误原因");
            if (await Api.PingAsync().ConfigureAwait(false))
            {
                StartTrafficStream();
                return (true, "内核已启动");
            }
            await Task.Delay(250).ConfigureAwait(false);
        }

        return (false, "内核已启动但控制接口没有响应，请检查 external-controller 端口是否被占用");
    }

    public async Task StopAsync()
    {
        Process? p;
        lock (_lock)
        {
            p = _proc;
            _proc = null;
        }

        _traffic?.Stop();
        _traffic = null;

        if (p == null) return;

        // TUN 模式下先让内核自己撤掉虚拟网卡和路由，避免强杀后残留导致断网
        if (_store.Settings.EnableTun && !p.HasExited)
        {
            try
            {
                _builder.WriteConfig(false);
                await Api.ReloadConfigAsync(Paths.ConfigFile).ConfigureAwait(false);
                await Task.Delay(800).ConfigureAwait(false);
            }
            catch
            {
                // 撤不掉就继续走强杀
            }
        }

        try
        {
            if (!p.HasExited) p.Kill(true);
        }
        catch
        {
            // 进程可能已经自己退出
        }

        try
        {
            p.WaitForExit(3000);
        }
        catch
        {
            // ignore
        }

        Emit("[内核已停止]");
        RunningChanged?.Invoke(false);
    }

    /// <summary>重新生成配置并让内核热加载；热加载失败时退回重启</summary>
    public async Task<(bool Ok, string Message)> ReloadAsync()
    {
        try
        {
            _builder.WriteConfig();
        }
        catch (Exception ex)
        {
            return (false, "写入配置失败：" + ex.Message);
        }

        if (!IsRunning) return (true, "配置已保存（内核未运行，启动后生效）");

        Api.Configure(_store.Settings.ExternalController, _store.Settings.Secret);

        if (await Api.ReloadConfigAsync(Paths.ConfigFile).ConfigureAwait(false))
            return (true, "配置已生效");

        await StopAsync().ConfigureAwait(false);
        return await StartAsync().ConfigureAwait(false);
    }

    /// <summary>按指定开关重写配置并热加载（暂停/恢复 TUN 时使用）</summary>
    public async Task<bool> ReloadWithTunAsync(bool tunEnabled)
    {
        try
        {
            _builder.WriteConfig(tunEnabled);
        }
        catch
        {
            return false;
        }

        if (!IsRunning) return true;

        Api.Configure(_store.Settings.ExternalController, _store.Settings.Secret);
        return await Api.ReloadConfigAsync(Paths.ConfigFile).ConfigureAwait(false);
    }

    /// <summary>清理全部已建立的代理链路</summary>
    public async Task CloseAllConnectionsAsync()
    {
        if (!IsRunning) return;
        await Api.CloseAllConnectionsAsync().ConfigureAwait(false);
    }

    private void StartTrafficStream()
    {
        _traffic?.Stop();
        _traffic = new MihomoStream();
        _traffic.Start(Api.WebSocketBase + "/traffic", Api.Secret, message =>
        {
            try
            {
                using var doc = JsonDocument.Parse(message);
                var up = doc.RootElement.TryGetProperty("up", out var u) ? u.GetInt64() : 0;
                var down = doc.RootElement.TryGetProperty("down", out var d) ? d.GetInt64() : 0;
                TrafficUpdated?.Invoke(up, down);
            }
            catch
            {
                // 忽略非流量消息
            }
        });
    }

    private void Emit(string line)
    {
        try
        {
            _logWriter ??= new StreamWriter(Paths.CoreLogFile, true) { AutoFlush = true };
            _logWriter.WriteLine($"{DateTime.Now:HH:mm:ss} {line}");
        }
        catch
        {
            // 日志写盘失败不影响运行
        }

        try
        {
            LogReceived?.Invoke(line);
        }
        catch
        {
            // 界面回调异常不影响内核
        }
    }

    public void Dispose()
    {
        try { _traffic?.Dispose(); } catch { }
        try { StopAsync().GetAwaiter().GetResult(); } catch { }
        try { _logWriter?.Dispose(); } catch { }
        _logWriter = null;
    }
}
