using System.Collections.Generic;
using Kite.Models;

namespace Kite.Services;

/// <summary>常用公开规则集，一键添加</summary>
public static class RulePresets
{
    private const string Loyal = "https://raw.githubusercontent.com/Loyalsoldier/clash-rules/release/";
    private const string Meta = "https://github.com/MetaCubeX/meta-rules-dat/raw/sing/geo/";
    private const string Acl = "https://raw.githubusercontent.com/ACL4SSR/ACL4SSR/master/Clash/Providers/";

    public static List<RuleProvider> All { get; } = new()
    {
        new RuleProvider { Name = "广告拦截", Url = Loyal + "reject.txt", Behavior = "domain", Format = "text", Policy = "REJECT" },
        new RuleProvider { Name = "中国域名", Url = Loyal + "cn.txt", Behavior = "domain", Format = "text", Policy = "DIRECT" },
        new RuleProvider { Name = "国外域名", Url = Loyal + "proxy.txt", Behavior = "domain", Format = "text", Policy = "PROXY" },
        new RuleProvider { Name = "GFW域名", Url = Loyal + "gfw.txt", Behavior = "domain", Format = "text", Policy = "PROXY" },
        new RuleProvider { Name = "私有地址", Url = Loyal + "private.txt", Behavior = "domain", Format = "text", Policy = "DIRECT" },
        new RuleProvider { Name = "中国IP", Url = Loyal + "cncidr.txt", Behavior = "ipcidr", Format = "text", Policy = "DIRECT", NoResolve = true },
        new RuleProvider { Name = "TelegramIP", Url = Loyal + "telegramcidr.txt", Behavior = "ipcidr", Format = "text", Policy = "PROXY", NoResolve = true },
        new RuleProvider { Name = "OpenAI", Url = Loyal + "openai.txt", Behavior = "domain", Format = "text", Policy = "PROXY" },
        new RuleProvider { Name = "Google", Url = Loyal + "google.txt", Behavior = "domain", Format = "text", Policy = "PROXY" },
        new RuleProvider { Name = "Apple", Url = Loyal + "apple.txt", Behavior = "domain", Format = "text", Policy = "DIRECT" },
        new RuleProvider { Name = "Microsoft", Url = Loyal + "microsoft.txt", Behavior = "domain", Format = "text", Policy = "DIRECT" },

        new RuleProvider { Name = "MC-中国域名", Url = Meta + "geosite/cn.mrs", Behavior = "domain", Format = "mrs", Policy = "DIRECT" },
        new RuleProvider { Name = "MC-中国IP", Url = Meta + "geoip/cn.mrs", Behavior = "ipcidr", Format = "mrs", Policy = "DIRECT", NoResolve = true },
        new RuleProvider { Name = "MC-广告", Url = Meta + "geosite/category-ads-all.mrs", Behavior = "domain", Format = "mrs", Policy = "REJECT" },

        new RuleProvider { Name = "ACL-广告", Url = Acl + "BanAD.list", Behavior = "classical", Format = "text", Policy = "REJECT" },
        new RuleProvider { Name = "ACL-中国媒体", Url = Acl + "ChinaMedia.list", Behavior = "classical", Format = "text", Policy = "DIRECT" },
        new RuleProvider { Name = "ACL-国外媒体", Url = Acl + "ProxyMedia.list", Behavior = "classical", Format = "text", Policy = "PROXY" }
    };
}
