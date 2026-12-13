using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EventScheduler;

/// <summary>请求记录与结果报告共用的脱敏规则。先在完整值上识别敏感信息，再由调用方截断展示内容。</summary>
internal static class ExecutionRedaction
{
    // 同一进程可能承载多个宿主，规则只能跟随当前请求或尝试，不能覆盖全局静态表。
    private static readonly AsyncLocal<string[]?> Extra = new();
    private sealed class Restore(string[]? previous) : IDisposable
    {
        /// <inheritdoc/>
        public void Dispose() => Extra.Value = previous;
    }

    /// <summary>为当前执行或管理请求附加宿主提供的字段名。</summary>
    /// <param name="names">需完全隐藏的额外字段。</param><returns>还原原始规则的句柄。</returns>
    internal static IDisposable Enter(string[] names)
    {
        var restore = new Restore(Extra.Value);
        Extra.Value = names.Select(Normalize).Where(s => s.Length > 0).ToArray();
        return restore;
    }
    private static string Normalize(string name) => string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>只返回通用任务参数的脱敏副本。旧记录无法解析时直接隐藏。</summary>
    /// <param name="raw">任务原始 JSON。</param><returns>可供管理端查看的 JSON 或空。</returns>
    internal static string? Parameters(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try { using var doc = JsonDocument.Parse(raw); return Json(doc.RootElement); }
        catch (JsonException) { return null; }
    }

    // 分隔符和大小写都不影响识别，覆盖 X-API-Key、access_token、clientSecret 等命名。
    private static readonly string[] SensitiveNames =
    [
        "password", "passwd", "passphrase", "pwd", "secret", "token", "authorization", "cookie",
        "apikey", "accesskey", "privatekey", "sessionid", "sessionkey", "signature", "credential",
        "identitycard", "idcard", "idnumber", "bankcard", "cardnumber", "creditcard", "securitycode",
        "verificationcode", "手机号", "电话", "验证码", "身份证", "银行卡", "密码", "密钥", "令牌", "邮箱"
    ];

    // 避免在自由文本、路径或非标准字段中直接记录常见凭据和个人信息。
    private static readonly Regex PrivateValue = new(
        @"\b(?:bearer|basic)\s+[^\s,;]+|\beyJ[\w-]+\.[\w-]+\.[\w-]+|[\w.+-]+@[\w.-]+\.\w+|\b(?:\+?86[- ]?)?1[3-9]\d{9}\b|\b\d{17}[\dX]\b|\b\d{16,19}\b",
        RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Assignment = new(
        @"(?<name>[\p{L}\d_.\-\[\]]+)\s*[""']?\s*[:=]",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    /// <summary>按字段名识别凭证、签名、认证信息及常见个人信息。</summary>
    /// <param name="name">已解码的键名或路径段。</param><returns>是否必须完全遮盖字段值。</returns>
    internal static bool Sensitive(string name)
    {
        var key = Normalize(name);
        if (Extra.Value?.Any(key.Contains) == true) return true;
        return key is "auth" or "xauth" or "key" or "sig" or "sign" or "session" or "jwt" or "pin" or "otp"
            or "cvv" or "cvv2" or "ssn" or "cardno" or "idno" or "pass" or "phone" or "mobile" or "email"
            or "nonce" or "xsrf" or "csrf" or "xamzcredential" or "xauthkey"
            || key.EndsWith("email", StringComparison.Ordinal) || key.EndsWith("phone", StringComparison.Ordinal)
            || key.EndsWith("mobile", StringComparison.Ordinal) || SensitiveNames.Any(key.Contains);
    }

    /// <summary>遮盖未知结构字符串中的常见凭证。无法确定键值边界时隐藏整段，避免泄露多词密钥。</summary>
    /// <param name="value">待写入执行记录的文本。</param><returns>脱敏后的可展示文本。</returns>
    internal static string Text(string value)
    {
        foreach (Match match in Assignment.Matches(value))
            if (Sensitive(match.Groups["name"].Value)) return "***";
        return PrivateValue.Replace(value, "***");
    }

    /// <summary>保留 JSON 结构与数字精度，敏感字段连同其子树一并替换。</summary>
    /// <param name="root">原始 JSON，业务判定仍读取此原始值。</param><returns>格式化的脱敏 JSON 文本。</returns>
    internal static string Json(JsonElement root)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            Write(writer, root);
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    // 数字原样透传，避免把长整型业务标识转换成浮点数。
    private static void Write(Utf8JsonWriter writer, JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            foreach (var field in element.EnumerateObject())
            {
                writer.WritePropertyName(field.Name);
                if (Sensitive(field.Name)) writer.WriteStringValue("***");
                else Write(writer, field.Value);
            }
            writer.WriteEndObject();
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (var item in element.EnumerateArray()) Write(writer, item);
            writer.WriteEndArray();
        }
        else if (element.ValueKind == JsonValueKind.String) writer.WriteStringValue(Text(element.GetString()!));
        else element.WriteTo(writer);
    }
}
