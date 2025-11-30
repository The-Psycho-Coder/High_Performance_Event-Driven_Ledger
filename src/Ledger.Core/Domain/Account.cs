namespace Ledger.Core.Domain;

/// <summary>
/// Represents an account in the ledger system.
/// Account balances are stored in Redis for fast access.
/// </summary>
public class Account
{
    public string AccountId { get; set; } = string.Empty;
    public decimal Balance { get; set; }
    public DateTime LastUpdated { get; set; }
}

