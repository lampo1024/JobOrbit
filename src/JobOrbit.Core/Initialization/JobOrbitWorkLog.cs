using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace JobOrbit;

/// <summary>一次启动动作。序号表示实际发生顺序，耗时只统计当前操作，不包括等待管理员的时间。</summary>
public sealed record StartupLogEntry(int Sequence, DateTimeOffset AtUtc, string Stage, string Level,
    string Message, long? DurationMs);

/// <summary>单次宿主启动的工作日志快照。重试共享同一启动标识，避免把重试误算为重启。</summary>
public sealed record StartupLogRun(Guid Id, DateTimeOffset StartedAtUtc, string State, int Omitted, StartupLogEntry[] Entries);

/// <summary>
/// SchedulerBuilder 和 SchedulerEngine 共用的启动工作日志。先收集容器构建前的扫描结果，再接入宿主日志。
/// 归档不使用调度库，连接或迁移失败时仍可排查上次启动。
/// </summary>
public sealed class JobOrbitWorkLog
{
    private const int RunLimit = 10;
    // 大规模批量注册时保留起点和最近的恢复阶段，同时限制单次快照及管理接口响应大小。
    private const int EntryLimit = 512;
    // 文件用于管理员线下排障，保留常用中文字符，控制字符仍由 JSON 编码器转义。
    private static readonly JsonSerializerOptions ArchiveOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All),
        WriteIndented = true
    };
    private readonly List<StartupLogEntry> _entries = [];
    private readonly Guid _id = Guid.NewGuid();
    private readonly DateTimeOffset _started = DateTimeOffset.UtcNow;
    private readonly object _gate = new();
    private int _omitted;
    private string _state = "starting";
    private ILogger? _logger;
    internal string? DirectoryPath { get; set; }

    /// <summary>读取当前宿主的记录副本，供 Worker 和管理面板查询，不要求数据库已打开。</summary>
    /// <returns>本次启动的时间线和归档状态。</returns>
    public StartupLogRun Current()
    {
        lock (_gate) return new(_id, _started, _state, _omitted, [.. _entries]);
    }

    /// <summary>接入宿主配置的日志提供程序，补发构建容器前收集的记录，保留原始时间。</summary>
    /// <param name="logger">当前调度器的结构化日志出口。</param>
    internal void Connect(ILogger logger)
    {
        lock (_gate)
        {
            if (_logger != null) return;
            _logger = logger;
            foreach (var item in _entries) Publish(item);
        }
    }

    /// <summary>写入受控的启动摘要。调用方只传标识、类型、计数和固定描述，不传任务参数、连接串或异常原文。</summary>
    /// <param name="stage">动作分类。</param><param name="message">不含凭据的说明。</param>
    /// <param name="start">本动作开始时的单调时钟读数。</param><param name="level">记录级别。</param>
    internal void Write(string stage, string message, long? start = null, LogLevel level = LogLevel.Information)
    {
        lock (_gate)
        {
            if (_entries.Count == EntryLimit)
            {
                _entries.RemoveAt(EntryLimit / 2);
                _omitted++;
            }
            var safe = message.Length > 360 ? message[..360] + "…" : message;
            var row = new StartupLogEntry(_entries.Count + _omitted + 1, DateTimeOffset.UtcNow, stage, level.ToString(),
                safe.ReplaceLineEndings(" "), start.HasValue ? (long)Stopwatch.GetElapsedTime(start.Value).TotalMilliseconds : null);
            _entries.Add(row);
            Publish(row);
        }
    }

    // 注册阶段容器尚未构建，不能为写日志临时 BuildServiceProvider，否则会重复创建调度器和业务单例。
    private void Publish(StartupLogEntry row)
    {
        _logger?.Log(Enum.Parse<LogLevel>(row.Level), new EventId(1300, "JobOrbitStartup"),
            "JobOrbit 启动 {StartupId} #{Sequence} {AtUtc:O} [{Stage}] {Message} 耗时(ms)={DurationMs}",
            _id, row.Sequence, row.AtUtc, row.Stage, row.Message, row.DurationMs);
    }

    /// <summary>读取当前启动和之前的本地归档。只读取宿主选定的文件，不接受来自浏览器的文件路径。</summary>
    /// <returns>按启动时间从新到旧排列的至多十次启动。</returns>
    public StartupLogRun[] Recent()
    {
        var current = Current();
        if (DirectoryPath == null) return [current];
        try
        {
            var file = Path.Combine(DirectoryPath, "joborbit-startup.json");
            if (!File.Exists(file)) return [current];
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (input.Length > 16 * 1024 * 1024) throw new InvalidDataException();
            var saved = JsonSerializer.Deserialize<StartupLogRun[]>(input) ?? [];
            return [current, .. saved.Where(run => run is { Entries: not null } && run.Id != _id).Take(RunLimit - 1)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            _logger?.LogWarning("JobOrbit 启动日志历史不可用 ({ErrorType})，仅展示本次启动。", ex.GetType().Name);
            return [current];
        }
    }

    /// <summary>在启动成功、失败或等待重试时替换整份快照。日志目录不可写不能阻止调度器接单。</summary>
    /// <param name="state">本次启动状态。</param>
    internal void Checkpoint(string state)
    {
        lock (_gate) _state = state;
        if (DirectoryPath == null) return;
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            var file = Path.Combine(DirectoryPath, "joborbit-startup.json");
            var temp = file + "." + _id.ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                    JsonSerializer.Serialize(output, Recent(), ArchiveOptions);
                File.Move(temp, file, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            Write("归档", $"启动日志写入失败（{ex.GetType().Name}），请检查工作日志目录。", level: LogLevel.Warning);
        }
    }
}
