using Grpc.Core;
using Ledger.Core.Domain;
using Ledger.Engine.Grpc;
using Ledger.Persistence;

namespace Ledger.Engine.Services;

public sealed class LedgerService(ILedgerStore store, ILogger<LedgerService> logger)
    : LedgerPayment.LedgerPaymentBase
{
    public override async Task<TransactionResponse> SubmitTransaction(
        TransactionRequest request,
        ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(request.TransactionId)
            || string.IsNullOrWhiteSpace(request.FromAccount)
            || string.IsNullOrWhiteSpace(request.ToAccount)
            || request.TransactionId.Length > 120
            || request.FromAccount.Length > 100
            || request.ToAccount.Length > 100
            || !IsValidIdentifier(request.TransactionId)
            || !IsValidIdentifier(request.FromAccount)
            || !IsValidIdentifier(request.ToAccount)
            || string.Equals(request.FromAccount, request.ToAccount, StringComparison.OrdinalIgnoreCase)
            || request.Amount <= 0
            || request.Amount >= 100000000000000000d
            || double.IsNaN(request.Amount)
            || double.IsInfinity(request.Amount))
        {
            return Failure(request.TransactionId, "A transaction ID, two account IDs, and a positive amount are required.");
        }

        var amount = (decimal)request.Amount;
        if (decimal.Round(amount, 2) != amount)
        {
            return Failure(request.TransactionId, "Amount must have no more than two decimal places.");
        }

        var result = await store.TransferAsync(
            request.TransactionId.ToLowerInvariant(),
            request.FromAccount.ToLowerInvariant(),
            request.ToAccount.ToLowerInvariant(),
            amount,
            context.CancellationToken);

        var success = result.Status is TransferStatus.Accepted or TransferStatus.AlreadyProcessed;
        var message = result.Status switch
        {
            TransferStatus.Accepted => "Transfer committed; its event is queued for Kafka.",
            TransferStatus.AlreadyProcessed => "This transfer was already processed.",
            TransferStatus.IdempotencyConflict => "This transaction ID was already used for a different transfer.",
            TransferStatus.AccountNotFound => "Both accounts must exist before a transfer.",
            TransferStatus.InsufficientFunds => "The source account has insufficient funds.",
            TransferStatus.BalanceLimitExceeded => "The destination account balance would exceed the ledger limit.",
            _ => "The transfer could not be processed."
        };

        if (!success)
        {
            logger.LogWarning("Transaction {TransactionId} rejected: {Reason}", request.TransactionId, message);
        }

        return new TransactionResponse
        {
            Success = success,
            Message = message,
            TransactionId = request.TransactionId
        };
    }

    public override async Task<BalanceResponse> GetBalance(
        BalanceRequest request,
        ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(request.AccountId))
        {
            return new BalanceResponse { Success = false, AccountId = request.AccountId, Message = "Account ID is required." };
        }

        var balance = await store.GetBalanceAsync(request.AccountId, context.CancellationToken);
        return balance is null
            ? new BalanceResponse { Success = false, AccountId = request.AccountId, Message = "Account not found." }
            : new BalanceResponse
            {
                Success = true,
                AccountId = request.AccountId,
                Balance = (double)balance.Value,
                Message = "Balance retrieved successfully."
            };
    }

    private static TransactionResponse Failure(string transactionId, string message) =>
        new() { Success = false, Message = message, TransactionId = transactionId };

    private static bool IsValidIdentifier(string value) =>
        value.All(character =>
            char.IsAsciiLetterOrDigit(character)
            || character is '.' or '_' or ':' or '-');
}
