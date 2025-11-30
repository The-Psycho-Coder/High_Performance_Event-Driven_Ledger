namespace Ledger.Core.Events;

/// <summary>
/// Event published to Kafka when a transaction is successfully processed in Redis.
/// This event is consumed by the reconciliation worker to persist to SQL Server.
/// </summary>
public class TransactionCreatedEvent
{
    public string Id { get; set; } = string.Empty;
    public string FromAccount { get; set; } = string.Empty;
    public string ToAccount { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateTime Timestamp { get; set; }
}

