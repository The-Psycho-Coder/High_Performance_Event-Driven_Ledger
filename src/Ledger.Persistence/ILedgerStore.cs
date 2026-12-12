using Ledger.Core.Domain;
using Ledger.Core.Events;

namespace Ledger.Persistence;

public interface ILedgerStore
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AccountBalance>> GetAccountsAsync(CancellationToken cancellationToken = default);
    Task<decimal?> GetBalanceAsync(string accountId, CancellationToken cancellationToken = default);
    Task<bool> CreateAccountAsync(string accountId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LedgerTransaction>> GetTransactionsAsync(int take, CancellationToken cancellationToken = default);
    Task<TransferResult> TransferAsync(
        string transactionId,
        string fromAccount,
        string toAccount,
        decimal amount,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<OutboxMessage>> ClaimOutboxMessagesAsync(
        int batchSize,
        CancellationToken cancellationToken = default);
    Task MarkOutboxPublishedAsync(string eventId, CancellationToken cancellationToken = default);
    Task ReleaseOutboxClaimAsync(string eventId, string error, CancellationToken cancellationToken = default);
    Task ApplyEventAsync(TransactionCreatedEvent transactionEvent, CancellationToken cancellationToken = default);
    Task<(int PendingOutbox, int ProjectionLag)> GetPipelineStatusAsync(CancellationToken cancellationToken = default);
}
