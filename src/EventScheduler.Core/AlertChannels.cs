using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace EventScheduler;

/// <summary>由宿主绑定的通知目标。敏感地址与签名不会通过面板下发。</summary>
public sealed class AlertChannel
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "Webhook";
    public string Address { get; set; } = "";
    public string? Secret { get; set; }
    public string? Username { get; set; }
    public string? Sender { get; set; }
    public string? Recipient { get; set; }
    public int Port { get; set; } = 587;
    public string? JobKey { get; set; }
    // 仅用于本地路由匹配，负责人不会作为收件地址或请求目标。
    public string? Owner { get; set; }
    public bool Enabled { get; set; } = true;
    // 宿主停用是最高优先级，面板只能暂停和恢复已获准使用的渠道。
    internal volatile bool Suspended;
    public bool Available => Enabled && !Suspended;
    internal Guid ChannelId => new(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("scheduler-channel:" + Name)).AsSpan(0, 16));

    /// <summary>配置时限制目标格式，避免向不支持的地址误发通知。</summary>
    internal void Validate()
    {
        if (Owner != null && (string.IsNullOrWhiteSpace(Owner) || Owner.Length > 100 || Owner != Owner.Trim()))
            throw new ArgumentException("请检查渠道绑定的任务负责人。");
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 80 || Kind is not ("Webhook" or "WeCom" or "DingTalk" or "Feishu" or "Email"))
            throw new ArgumentException("请检查通知渠道名称和类型。");
        if (Kind == "Email")
        {
            if (string.IsNullOrWhiteSpace(Address) || Port is < 1 or > 65535 || !System.Net.Mail.MailAddress.TryCreate(Sender, out _) ||
                !System.Net.Mail.MailAddress.TryCreate(Recipient, out _)) throw new ArgumentException("请检查邮件通知配置。");
        }
        else if (!Uri.TryCreate(Address, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") || url.UserInfo.Length > 0)
            throw new ArgumentException("请检查通知渠道地址。");
    }

    /// <summary>将同一告警转换为渠道协议，独立检查 HTTP 状态和机器人返回码。</summary>
    /// <param name="client">不跟随重定向的发送器。</param><param name="alert">脱敏事件。</param>
    /// <param name="ct">超时或停止令牌。</param><returns>发送完成任务。</returns>
    internal async Task SendAsync(HttpClient client, SchedulerAlert alert, CancellationToken ct)
    {
        var text = $"EventScheduler · {alert.JobKey} · {alert.Reason} · {alert.AtUtc:O} · {alert.ExecutionId}";
        if (Kind == "Email")
        {
            using var smtp = new System.Net.Mail.SmtpClient(Address, Port) { EnableSsl = true };
            if (Username != null) smtp.Credentials = new System.Net.NetworkCredential(Username, Secret);
            using var msg = new System.Net.Mail.MailMessage(Sender!, Recipient!, "EventScheduler " + alert.Reason, text);
            await smtp.SendMailAsync(msg, ct);
            return;
        }
        var target = Address;
        if (Kind == "DingTalk" && !string.IsNullOrEmpty(Secret))
        {
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes(timestamp + "\n" + Secret));
            target += (Address.Contains('?') ? "&" : "?") + "timestamp=" + timestamp + "&sign=" + Uri.EscapeDataString(Convert.ToBase64String(hash));
        }
        object body = Kind switch
        {
            "WeCom" or "DingTalk" => new { msgtype = "text", text = new { content = text } },
            "Feishu" => new { msg_type = "text", content = new { text } },
            _ => alert
        };
        using var message = new HttpRequestMessage(HttpMethod.Post, target) { Content = JsonContent.Create(body) };
        using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        if (Kind == "Webhook") return;
        await response.Content.LoadIntoBufferAsync(16384, ct);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        if (!result.TryGetProperty(Kind == "Feishu" ? "code" : "errcode", out var code) || code.GetInt32() != 0)
            throw new InvalidOperationException("通知服务未确认接收。");
    }
}

/// <summary>宿主自行注册的扩展通道，每个通道独立限时并隔离失败。</summary>
public interface ISchedulerAlertSink
{
    /// <summary>发送已脱敏的告警。</summary>
    /// <param name="alert">任务、执行标识及原因。</param><param name="ct">取消令牌。</param><returns>发送完成任务。</returns>
    Task SendAsync(SchedulerAlert alert, CancellationToken ct);
}
