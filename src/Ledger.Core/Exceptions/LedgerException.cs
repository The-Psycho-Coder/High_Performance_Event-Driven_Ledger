namespace Ledger.Core.Exceptions;

public class LedgerException : Exception
{
    public LedgerException(string message) : base(message) { }
    public LedgerException(string message, Exception innerException) : base(message, innerException) { }
}

public class InsufficientFundsException : LedgerException
{
    public InsufficientFundsException(string accountId, decimal requested, decimal available)
        : base($"Insufficient funds in account {accountId}. Requested: {requested}, Available: {available}")
    {
        AccountId = accountId;
        RequestedAmount = requested;
        AvailableAmount = available;
    }

    public string AccountId { get; }
    public decimal RequestedAmount { get; }
    public decimal AvailableAmount { get; }
}

public class DuplicateTransactionException : LedgerException
{
    public DuplicateTransactionException(string transactionId)
        : base($"Transaction {transactionId} has already been processed (idempotency check)")
    {
        TransactionId = transactionId;
    }

    public string TransactionId { get; }
}

