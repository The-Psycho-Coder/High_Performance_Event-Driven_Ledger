namespace Ledger.Core.Events;

/// <summary>
/// Event published from the transactional outbox after a transfer commits.
/// The projector applies it to the eventual-consistency balance read model.
/// </summary>
public class TransactionCreatedEvent
{
    public string Id { get; set; } = string.Empty;
    public string FromAccount { get; set; } = string.Empty;
    public string ToAccount { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateTime Timestamp { get; set; }
}

