using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace JobOrbit;

/// <summary>只为内置 HTTP 处理器保护可重试、可重放的输入。管理端仅使用 HttpRequestReport 的脱敏副本。</summary>
internal sealed class HttpExecutionPayload(IDataProtectionProvider provider)
{
    // 原版 HTTP 参数必须是 JSON 对象。用带版本的 JSON 字符串区分新密文，兼容仍在等待重试的旧记录。
    private const string Prefix = "\"es-http-v1:";

    // 保护用途参与密钥派生，更名后必须与已落库的 HTTP 重试快照保持一致。
    private IDataProtector For(Guid executionId) =>
        provider.CreateProtector("EventScheduler.HttpJob.Snapshot.v1", executionId.ToString("N"));

    /// <summary>在第一次提交执行记录前加密请求模板，避免明文参数与脱敏请求同时出现在历史文档。</summary>
    /// <param name="id">新执行的标识，隔离不同执行的密文。</param><param name="definition">任务输入快照。</param>
    /// <returns>带受保护请求模板的快照。</returns>
    internal JobDefinition Protect(Guid id, JobDefinition definition) =>
        definition.HandlerKey == "http" && definition.PayloadJson is { } payload
            ? definition with { PayloadJson = Prefix + For(id).Protect(payload) + "\"" }
            : definition;

    /// <summary>仅工作线程与重放命令恢复原始输入。旧版未加密的快照仍按原配置执行。</summary>
    /// <param name="execution">持久化的历史或待执行记录。</param><returns>用于业务调用的原始参数。</returns>
    internal string? Read(ExecutionRecord execution)
    {
        var payload = execution.Snapshot.PayloadJson;
        if (execution.Snapshot.HandlerKey != "http" || payload is null ||
            !payload.StartsWith(Prefix, StringComparison.Ordinal)) return payload;
        try { return For(execution.Id).Unprotect(payload[Prefix.Length..^1]); }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            throw new SchedulerValidationException("无法解密 HTTP 执行快照，请检查宿主的数据保护密钥。");
        }
    }
}
