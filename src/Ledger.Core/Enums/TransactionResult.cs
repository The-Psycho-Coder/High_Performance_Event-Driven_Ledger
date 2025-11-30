namespace Ledger.Core.Enums;

/// <summary>
/// Result codes returned by the Redis Lua script.
/// </summary>
public enum TransactionResult
{
    Success = 0,
    DuplicateTransaction = -1,
    InsufficientFunds = -2,
    InvalidAmount = -3
}

