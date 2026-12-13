using System.Collections.ObjectModel;
using System.Net;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace EventScheduler;

/// <summary>从内置处理器最终构造的请求生成只读副本，既不修改发出的内容，也不依赖可变任务配置。</summary>
internal static class HttpRequestCapture
{
    // 有界请求副本按尝试持久化，防止长地址、请求头或正文在重试时无限放大。
    private const int UrlLimit = 4096, HeaderLimit = 8192, BodyLimit = 16384;
    private const string Hidden = "***";

    /// <summary>在发送前完成脱敏，即使连接失败、超时或取消也能查看已准备好的请求。</summary>
    /// <param name="request">变量与执行标识均已展开的 HTTP 消息。</param><param name="journal">本次尝试的报告。</param>
    /// <param name="ct">执行取消令牌。</param><returns>内存中的请求内容读取和记录任务。</returns>
    internal static async Task RecordAsync(HttpRequestMessage request, JobJournal journal, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        var url = Address(uri);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var remaining = HeaderLimit;
        var headersTruncated = false;
        void Add(string name, string value)
        {
            if (remaining <= name.Length || headers.Count >= 64) { headersTruncated = true; return; }
            remaining -= name.Length;
            var safe = ExecutionRedaction.Sensitive(name) ? Hidden : RedactValue(value);
            if (safe.Length > remaining) headersTruncated = true;
            headers[name] = Limit(safe, remaining);
            remaining -= headers[name].Length;
        }

        // Host 与内容长度由传输层按 URI 和 UTF-8 字节数计算。读取计算值，不自行覆盖发送头。
        Add("Host", request.Headers.Host ?? uri.Authority);
        if (request.Content is { } content)
        {
            _ = content.Headers.ContentLength;
            foreach (var header in content.Headers.NonValidated) Add(header.Key, header.Value.ToString());
        }
        foreach (var header in request.Headers.NonValidated) Add(header.Key, header.Value.ToString());

        string? body = null;
        var media = request.Content?.Headers.ContentType?.MediaType;
        if (request.Content is not null)
        {
            // HttpJobOptions 只创建已缓冲的 StringContent，读取副本不会耗尽发送流。
            var raw = await request.Content.ReadAsStringAsync(ct);
            body = RedactBody(raw, media);
        }
        journal.RecordHttpRequest(new(request.Method.Method, Limit(url, UrlLimit),
            new ReadOnlyDictionary<string, string>(headers), body is null ? null : Limit(body, BodyLimit),
            media, url.Length > UrlLimit, headersTruncated, body?.Length > BodyLimit));
    }

    /// <summary>请求现场与任务导出共用路径和查询参数脱敏，不丢失重复参数。</summary>
    /// <param name="uri">已通过白名单校验的请求地址。</param><returns>脱敏后的绝对地址。</returns>
    internal static string Address(Uri uri)
    {
        var segments = uri.AbsolutePath.Split('/');
        var hideNext = false;
        for (int i = 0; i < segments.Length; i++)
        {
            if (segments[i].Length == 0) continue;
            var name = WebUtility.UrlDecode(segments[i]);
            if (hideNext) { segments[i] = Hidden; hideNext = false; continue; }
            segments[i] = RedactValue(segments[i]);
            hideNext = ExecutionRedaction.Sensitive(name);
        }
        return uri.GetLeftPart(UriPartial.Authority) + string.Join('/', segments)
            + (uri.Query.Length > 0 ? "?" + Pairs(uri.Query[1..]) : "");
    }

    // 只用解码后的名称判定敏感性，不用字典重组，保留原始顺序、空值和转义形式。
    private static string Pairs(string input)
    {
        var pairs = input.Split('&');
        for (var i = 0; i < pairs.Length; i++)
        {
            var pair = pairs[i];
            var separator = pair.IndexOf('=');
            if (separator < 0) { pairs[i] = RedactValue(pair); continue; }
            var name = WebUtility.UrlDecode(pair[..separator]);
            var value = pair[(separator + 1)..];
            pairs[i] = pair[..(separator + 1)] + (ExecutionRedaction.Sensitive(name) ? Hidden : RedactValue(value));
        }
        return string.Join('&', pairs);
    }

    private static string RedactValue(string value)
    {
        var decoded = WebUtility.UrlDecode(value);
        return ExecutionRedaction.Text(decoded) == decoded ? value : Hidden;
    }

    // 无法可靠解析结构化内容时不得退回原始正文，脱敏失败也不应导致业务重试。
    private static string RedactBody(string raw, string? media)
    {
        try
        {
            var start = raw.AsSpan().TrimStart();
            if (media == "application/x-www-form-urlencoded") return Pairs(raw);
            if (media == "application/json" || media == "text/plain" && !start.IsEmpty && start[0] is '{' or '[')
            {
                using var json = JsonDocument.Parse(raw);
                return ExecutionRedaction.Json(json.RootElement);
            }
            if (media == "application/xml" || media == "text/plain" && start.StartsWith("<"))
                return RedactXml(raw);
            return media == "text/plain" ? ExecutionRedaction.Text(raw) : Hidden;
        }
        catch (Exception ex) when (ex is JsonException or XmlException or InvalidOperationException or ArgumentException)
        {
            return "（正文无法安全解析，已隐藏）";
        }
    }

    private static string RedactXml(string raw)
    {
        // 禁止外部实体、DTD 和无限嵌套，注释和处理指令不进入展示副本。
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            IgnoreComments = true, IgnoreProcessingInstructions = true };
        using var reader = XmlReader.Create(new StringReader(raw), settings);
        var document = XDocument.Load(reader);
        foreach (var node in document.Descendants().ToArray())
        {
            if (node.Ancestors().Take(65).Count() > 64) return Hidden;
            if (ExecutionRedaction.Sensitive(node.Name.LocalName))
            {
                node.RemoveAttributes();
                node.Value = Hidden;
                continue;
            }
            foreach (var field in node.Attributes().Where(a => !a.IsNamespaceDeclaration))
                field.Value = ExecutionRedaction.Sensitive(field.Name.LocalName) ? Hidden : ExecutionRedaction.Text(field.Value);
            foreach (var text in node.Nodes().OfType<XText>()) text.Value = ExecutionRedaction.Text(text.Value);
        }
        return document.ToString();
    }

    private static string Limit(string value, int max) => value.Length <= max ? value :
        value[..(char.IsHighSurrogate(value[max - 1]) ? max - 1 : max)];
}
