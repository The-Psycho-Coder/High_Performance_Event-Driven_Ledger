namespace Ledger.Core.Domain;

public sealed record AccountBalance(
    string AccountId,
    decimal Balance,
    decimal ProjectedBalance,
    DateTime CreatedAtUtc);

public sealed record LedgerTransaction(
    string TransactionId,
    string FromAccount,
    string ToAccount,
    decimal Amount,
    DateTime CreatedAtUtc);

public enum TransferStatus
{
    Accepted,
    AlreadyProcessed,
    IdempotencyConflict,
    AccountNotFound,
    InsufficientFunds,
    BalanceLimitExceeded
}

public sealed record TransferResult(TransferStatus Status, LedgerTransaction? Transaction = null);

public sealed record OutboxMessage(string EventId, string Payload);
