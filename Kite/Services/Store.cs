using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using Kite.Models;

namespace Kite.Services;

/// <summary>本地状态读写：settings.json / subscriptions.json / rules.json</summary>
public class Store
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public AppSettings Settings { get; private set; } = new();
    public List<Subscription> Subscriptions { get; private set; } = new();
    public RulesState Rules { get; private set; } = new();

    public void Load()
    {
        Settings = LoadJson<AppSettings>(Paths.SettingsFile) ?? new AppSettings();
        Subscriptions = LoadJson<List<Subscription>>(Paths.SubscriptionsFile) ?? new List<Subscription>();
        Rules = LoadJson<RulesState>(Paths.RulesFile) ?? new RulesState();

        if (string.IsNullOrWhiteSpace(Settings.Secret))
        {
            Settings.Secret = GenerateSecret();
            SaveSettings();
        }

        // 首次运行（或老版本升级）时写入默认测试站点；用户删空后不再自动补回
        if (Settings.TestSites == null)
        {
            Settings.TestSites = TestSiteDefaults.Create();
            SaveSettings();
        }

        Rules.SiteRules ??= new List<SiteRule>();
    }

    public void SaveSettings() => SaveJson(Paths.SettingsFile, Settings);

    public void SaveSubscriptions() => SaveJson(Paths.SubscriptionsFile, Subscriptions);

    public void SaveRules() => SaveJson(Paths.RulesFile, Rules);

    public void SaveAll()
    {
        SaveSettings();
        SaveSubscriptions();
        SaveRules();
    }

    public static string GenerateSecret()
    {
        var bytes = new byte[16];
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static T? LoadJson<T>(string path) where T : class
    {
        try
        {
            if (!File.Exists(path)) return null;
            var text = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text)) return null;
            return JsonSerializer.Deserialize<T>(text, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static void SaveJson<T>(string path, T value)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, JsonSerializer.Serialize(value, JsonOptions));
        }
        catch
        {
            // 写失败不影响运行，下一次保存会重试
        }
    }
}
