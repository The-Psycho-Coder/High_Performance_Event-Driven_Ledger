using Microsoft.Data.SqlClient;
using Ledger.Core.Events;

namespace Ledger.Worker.Data;

/// <summary>
/// Data access layer for SQL Server operations.
/// Uses raw SQL for maximum performance and control.
/// </summary>
public interface ILedgerDbContext
{
    Task SaveTransactionAsync(TransactionCreatedEvent transactionEvent);
    Task<bool> TransactionExistsAsync(string transactionId);
}

public class LedgerDbContext : ILedgerDbContext
{
    private readonly string _connectionString;
    private readonly ILogger<LedgerDbContext> _logger;

    public LedgerDbContext(IConfiguration configuration, ILogger<LedgerDbContext> logger)
    {
        _connectionString = configuration.GetConnectionString("DefaultConnection") 
            ?? throw new InvalidOperationException("DefaultConnection string is required");
        _logger = logger;
    }

    public async Task SaveTransactionAsync(TransactionCreatedEvent transactionEvent)
    {
        using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        // Use a transaction to ensure atomicity
        using var sqlTransaction = connection.BeginTransaction();
        try
        {
            // Idempotent insert - only insert if transaction doesn't exist
            var sql = @"
                IF NOT EXISTS (SELECT 1 FROM Ledger WHERE TransactionId = @TransactionId)
                BEGIN
                    INSERT INTO Ledger (TransactionId, FromAccount, ToAccount, Amount, Date)
                    VALUES (@TransactionId, @FromAccount, @ToAccount, @Amount, @Date)
                END";

            using var command = new SqlCommand(sql, connection, sqlTransaction);
            command.Parameters.AddWithValue("@TransactionId", transactionEvent.Id);
            command.Parameters.AddWithValue("@FromAccount", transactionEvent.FromAccount);
            command.Parameters.AddWithValue("@ToAccount", transactionEvent.ToAccount);
            command.Parameters.AddWithValue("@Amount", transactionEvent.Amount);
            command.Parameters.AddWithValue("@Date", transactionEvent.Timestamp);

            var rowsAffected = await command.ExecuteNonQueryAsync();

            if (rowsAffected > 0)
            {
                _logger.LogInformation(
                    "Transaction {TransactionId} saved to SQL Server",
                    transactionEvent.Id);
            }
            else
            {
                _logger.LogInformation(
                    "Transaction {TransactionId} already exists in SQL Server (idempotent)",
                    transactionEvent.Id);
            }

            await sqlTransaction.CommitAsync();
        }
        catch (Exception ex)
        {
            await sqlTransaction.RollbackAsync();
            _logger.LogError(ex, "Error saving transaction {TransactionId} to SQL Server", transactionEvent.Id);
            throw;
        }
    }

    public async Task<bool> TransactionExistsAsync(string transactionId)
    {
        using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        var sql = "SELECT COUNT(1) FROM Ledger WHERE TransactionId = @TransactionId";
        using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@TransactionId", transactionId);

        var count = (int)await command.ExecuteScalarAsync();
        return count > 0;
    }
}

