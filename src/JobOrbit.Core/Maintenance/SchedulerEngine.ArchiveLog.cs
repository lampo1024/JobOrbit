namespace JobOrbit;

/// <summary>归档审计和节点工作日志共享一份摘要。只写开始和结算，批次明细通过实时进度推送。</summary>
public sealed partial class SchedulerEngine
{
    // 使用固定名称，避免在摘要中意外写入请求参数、订单号、连接信息和错误堆栈。
    private static string ArchiveCategory(HistoryCategory category) => category switch
    {
        HistoryCategory.Success => "成功", HistoryCategory.Failure => "失败",
        HistoryCategory.Other => "取消或跳过", HistoryCategory.DeadLetter => "已解决死信",
        HistoryCategory.ArchiveCopies => "过期冷数据", HistoryCategory.Logs => "执行日志",
        HistoryCategory.Alerts => "告警", HistoryCategory.Audit => "操作审计", HistoryCategory.OperationLogs => "操作日志",
        HistoryCategory.EventReceipts => "已受理事件", HistoryCategory.WorkflowRuns => "成功工作流",
        HistoryCategory.SpaceSamples => "空间采样", _ => "终态执行"
    };

    // 表名只由已验证的分类决定。日志保留原始分类和保留期，避免事后从中文文案反推数字。
    private string MaintenanceSource(HistoryCategory category)
    {
        var name = category switch
        {
            HistoryCategory.ArchiveCopies => "archive",
            HistoryCategory.Alerts or HistoryCategory.Audit or HistoryCategory.SpaceSamples => "management",
            HistoryCategory.OperationLogs => "operation_logs",
            HistoryCategory.WorkflowRuns => "workflows",
            HistoryCategory.EventReceipts => "event_receipts",
            _ => "executions"
        };
        return _store is MemorySchedulerStore ? name : "es_" + name;
    }

    private OperationDetails OperationSummary(string stage, bool automatic, DateTimeOffset start, long? elapsed,
        int batches, IReadOnlyList<MaintenanceItem> items) =>
        new(stage, automatic, start, elapsed, batches, items.Select(x => new OperationEffect(
            MaintenanceSource(x.Category), x.Archive ? MaintenanceSource(HistoryCategory.ArchiveCopies) : null,
            x.Category, x.Days, elapsed.HasValue ? x.Count : null)).ToArray());

    private string DescribeArchive(IReadOnlyList<MaintenanceItem> items, bool automatic, bool started)
    {
        var table = _store is MemorySchedulerStore ? "executions → archive" : "es_executions → es_archive";
        var parts = new List<string>();
        var hot = items.Where(x => x.Archive).ToArray();
        if (hot.Length != 0)
        {
            var values = string.Join("、", hot.Select(x => started
                ? $"{ArchiveCategory(x.Category)}保留 {x.Days} 天" : $"{ArchiveCategory(x.Category)} {x.Count} 条"));
            parts.Add(started ? $"{table}（{values}）" : $"{table} 已归档 {hot.Sum(x => x.Count)} 条（{values}）");
        }
        if (items.FirstOrDefault(x => x.Category == HistoryCategory.ArchiveCopies) is { } cold)
        {
            var name = _store is MemorySchedulerStore ? "archive" : "es_archive";
            parts.Add(started ? $"{name} 归档后保留 {cold.Days} 天" : $"{name} 已清理 {cold.Count} 条");
        }
        foreach (var x in items.Where(x => !x.Archive && x.Category != HistoryCategory.ArchiveCopies))
        {
            var action = started ? $"保留 {x.Days} 天" : $"已清理 {x.Count} 条";
            parts.Add($"{MaintenanceSource(x.Category)} {ArchiveCategory(x.Category)}{action}");
        }
        return (automatic ? "自动" : "手动") + " · " + string.Join(" · ", parts);
    }
}
