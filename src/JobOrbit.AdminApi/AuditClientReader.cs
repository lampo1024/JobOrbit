using Microsoft.AspNetCore.Http;

namespace JobOrbit.AdminApi;

/// <summary>为 AdminSecurity 和内置身份端点提取审计来源。客户端声明仅作排查线索，不参与授权。</summary>
internal static class AuditClientReader
{
    /// <summary>使用宿主已解析的连接地址和固定名称白名单，避免保存原始请求头或设备唯一标识。</summary>
    /// <param name="http">当前管理请求，可信代理转发须由宿主中间件事先处理。</param>
    /// <returns>规范化 IP、浏览器、操作系统与设备类别。</returns>
    internal static AuditClient Read(HttpContext http)
    {
        // 客户端可以直接提交转发头。这里只读连接信息，避免用未经宿主校验的地址覆盖实际来源。
        var ip = http.Connection.RemoteIpAddress;
        if (ip?.IsIPv4MappedToIPv6 == true) ip = ip.MapToIPv4();
        var value = http.Request.Headers.UserAgent.FirstOrDefault() ?? "";
        var ua = value.Length > 512 ? value[..512] : value;
        bool Has(string token) => ua.Contains(token, StringComparison.OrdinalIgnoreCase);
        var browser = Browser(ua);
        var ipad = Has("iPad") || Has("Macintosh") && Has("Mobile/");
        var os = ipad ? "iPadOS" : Has("iPhone") || Has("iPod") ? "iOS" :
            Has("Windows") ? "Windows" : Has("Android") ? "Android" : Has("CrOS") ? "ChromeOS" :
            Has("Macintosh") || Has("Mac OS X") ? "macOS" : Has("Linux") ? "Linux" : "未知系统";
        var device = Has("bot/") || Has("crawler") ? "自动化程序" :
            browser is "curl" or "Postman" or "PowerShell" or "HTTPie" or "Wget" ? "接口客户端" :
            ipad || Has("Tablet") || os == "Android" && !Has("Mobile") ? "平板" :
            os == "iOS" || Has("Mobile") || Has("Windows Phone") ? "手机" :
            os != "未知系统" ? "电脑" : "未知设备";
        return new(ip?.ToString(), browser, os, device);
    }

    // 兼容 UA 往往同时带有多个标志。优先识别各厂商的独立标志，仅保留数字主版本。
    private static readonly (string Token, string Name)[] Browsers =
    [
        ("MicroMessenger/", "微信"), ("EdgiOS/", "Edge"), ("EdgA/", "Edge"), ("Edg/", "Edge"), ("Edge/", "Edge"),
        ("OPR/", "Opera"), ("Opera/", "Opera"), ("SamsungBrowser/", "三星浏览器"), ("UCBrowser/", "UC 浏览器"),
        ("QQBrowser/", "QQ 浏览器"), ("FxiOS/", "Firefox"), ("Firefox/", "Firefox"), ("CriOS/", "Chrome"),
        ("Chromium/", "Chromium"), ("Chrome/", "Chrome"), ("MSIE ", "IE")
    ];

    private static string Browser(string ua)
    {
        foreach (var (token, name) in Browsers)
            if (VersionLabel(ua, token, name) is { } browser) return browser;
        if (ua.Contains("Safari/", StringComparison.OrdinalIgnoreCase))
            return VersionLabel(ua, "Version/", "Safari") ?? "Safari";
        if (ua.Contains("PowerShell/", StringComparison.OrdinalIgnoreCase)) return "PowerShell";
        if (ua.StartsWith("curl/", StringComparison.OrdinalIgnoreCase)) return "curl";
        if (ua.StartsWith("PostmanRuntime/", StringComparison.OrdinalIgnoreCase)) return "Postman";
        if (ua.StartsWith("HTTPie/", StringComparison.OrdinalIgnoreCase)) return "HTTPie";
        if (ua.StartsWith("Wget/", StringComparison.OrdinalIgnoreCase)) return "Wget";
        return "未知浏览器";
    }

    private static string? VersionLabel(string ua, string token, string name)
    {
        var index = ua.IndexOf(token, StringComparison.OrdinalIgnoreCase);
        if (index < 0) return null;
        var start = index + token.Length;
        var end = start;
        while (end < ua.Length && end - start < 4 && char.IsAsciiDigit(ua[end])) end++;
        return end == start ? name : name + " " + ua[start..end];
    }
}
