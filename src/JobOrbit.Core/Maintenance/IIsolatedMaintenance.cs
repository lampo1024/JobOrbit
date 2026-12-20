namespace JobOrbit;

/// <summary>存储可用独立连接完成清理，在提交前自行复核所有权。其他存储继续由调度邮箱串行访问。</summary>
internal interface IIsolatedMaintenance : IHistoryMaintenance
{
    /// <summary>读取当前调度所有权世代，用于限定一次清理操作。</summary>
    long? MaintenanceEpoch { get; }
}
