using MySqlConnector;

namespace JobOrbit.Persistence.MySql;

/// <summary>与执行记录共用所有权和事务，启动时仅从索引取最近一条未完成事件。</summary>
public sealed partial class MySqlSchedulerStore : IEventDeliveryStore
{
    /// <inheritdoc/>
    Task<EventEnvelope?> IEventDeliveryStore.ReadEventAsync(Guid? id, CancellationToken ct) =>
        ReadOwnedAsync(async () => (await ReadAsync<EventEnvelope>(id.HasValue
            ? "SELECT document FROM es_event_receipts WHERE id=@id"
            : "SELECT document FROM es_event_receipts WHERE next_ticks IS NOT NULL ORDER BY next_ticks,id LIMIT 1",
            cmd => { if (id.HasValue) cmd.Parameters.AddWithValue("@id", id.Value.ToString("N")); }, ct)).SingleOrDefault(), ct);
}
