using System.Data;
using System.Reflection;
using Ledger.Core.Domain;
using Ledger.Core.Events;
using Microsoft.Data.SqlClient;

namespace Ledger.Persistence;

public sealed class SqlLedgerStore : ILedgerStore
{
    private const decimal MaximumBalance = 99999999999999999.99m;
    private readonly string _connectionString;

    public SqlLedgerStore(string connectionString)
    {
        _connectionString = connectionString;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var applicationConnection = new SqlConnectionStringBuilder(_connectionString);
        if (string.IsNullOrWhiteSpace(applicationConnection.InitialCatalog))
        {
            throw new InvalidOperationException("The SQL connection string must specify a database.");
        }

        var databaseName = applicationConnection.InitialCatalog.Replace("]", "]]");
        var masterConnection = new SqlConnectionStringBuilder(_connectionString)
        {
            InitialCatalog = "master"
        };

        await using (var connection = new SqlConnection(masterConnection.ConnectionString))
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = $"IF DB_ID(N'{databaseName.Replace("'", "''")}') IS NULL CREATE DATABASE [{databaseName}]";
            try
            {
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            catch (SqlException exception) when (exception.Number == 1801)
            {
                // Another application instance created the database concurrently.
            }
        }

        await using var database = new SqlConnection(_connectionString);
        await database.OpenAsync(cancellationToken);
        await using var schemaTransaction = (SqlTransaction)await database.BeginTransactionAsync(cancellationToken);
        await using var lockCommand = database.CreateCommand();
        lockCommand.Transaction = schemaTransaction;
        lockCommand.CommandText = "DECLARE @result INT; EXEC @result = sp_getapplock @Resource = N'LedgerSchema', @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 30000; IF @result < 0 THROW 51000, 'Could not acquire the ledger schema lock.', 1;";
        await lockCommand.ExecuteNonQueryAsync(cancellationToken);

        await using var schemaCommand = database.CreateCommand();
        schemaCommand.Transaction = schemaTransaction;
        schemaCommand.CommandText = await ReadSchemaAsync(cancellationToken);
        await schemaCommand.ExecuteNonQueryAsync(cancellationToken);
        await schemaTransaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AccountBalance>> GetAccountsAsync(CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT a.AccountId, a.Balance, COALESCE(p.Balance, a.Balance), a.CreatedAtUtc
            FROM dbo.Accounts AS a
            LEFT JOIN dbo.AccountBalanceProjections AS p ON p.AccountId = a.AccountId
            WHERE a.AccountId NOT LIKE N'system:%'
            ORDER BY a.AccountId;
            """;

        var accounts = new List<AccountBalance>();
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            accounts.Add(new AccountBalance(
                reader.GetString(0),
                reader.GetDecimal(1),
                reader.GetDecimal(2),
                DateTime.SpecifyKind(reader.GetDateTime(3), DateTimeKind.Utc)));
        }

        return accounts;
    }

    public async Task<decimal?> GetBalanceAsync(string accountId, CancellationToken cancellationToken = default)
    {
        accountId = accountId.Trim().ToLowerInvariant();
        if (accountId.StartsWith("system:", StringComparison.Ordinal))
        {
            return null;
        }

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = new SqlCommand(
            "SELECT Balance FROM dbo.Accounts WHERE AccountId = @AccountId;",
            connection);
        command.Parameters.Add("@AccountId", SqlDbType.NVarChar, 100).Value = accountId;
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is null ? null : (decimal)result;
    }

    public async Task<bool> CreateAccountAsync(string accountId, CancellationToken cancellationToken = default)
    {
        accountId = accountId.Trim().ToLowerInvariant();
        if (accountId.StartsWith("system:", StringComparison.Ordinal))
        {
            return false;
        }

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);
        await using var command = new SqlCommand(
            """
            IF EXISTS (SELECT 1 FROM dbo.Accounts WITH (UPDLOCK, HOLDLOCK) WHERE AccountId = @AccountId)
                SELECT 0;
            ELSE
            BEGIN
                INSERT dbo.Accounts (AccountId, Balance) VALUES (@AccountId, 0);
                INSERT dbo.AccountBalanceProjections (AccountId, Balance) VALUES (@AccountId, 0);
                SELECT 1;
            END;
            """,
            connection,
            transaction);
        command.Parameters.Add("@AccountId", SqlDbType.NVarChar, 100).Value = accountId;
        var created = (int)(await command.ExecuteScalarAsync(cancellationToken) ?? 0) == 1;
        await transaction.CommitAsync(cancellationToken);
        return created;
    }

    public async Task<IReadOnlyList<LedgerTransaction>> GetTransactionsAsync(
        int take,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT TOP (@Take) TransactionId, FromAccount, ToAccount, Amount, CreatedAtUtc
            FROM dbo.Transactions
            WHERE TransactionType = N'transfer'
            ORDER BY CreatedAtUtc DESC, TransactionId DESC;
            """;

        var transactions = new List<LedgerTransaction>();
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@Take", SqlDbType.Int).Value = take;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            transactions.Add(ReadTransaction(reader));
        }

        return transactions;
    }

    public async Task<TransferResult> TransferAsync(
        string transactionId,
        string fromAccount,
        string toAccount,
        decimal amount,
        CancellationToken cancellationToken = default)
    {
        transactionId = transactionId.Trim().ToLowerInvariant();
        fromAccount = fromAccount.Trim().ToLowerInvariant();
        toAccount = toAccount.Trim().ToLowerInvariant();
        if (fromAccount == toAccount
            || fromAccount.StartsWith("system:", StringComparison.Ordinal)
            || toAccount.StartsWith("system:", StringComparison.Ordinal))
        {
            return new TransferResult(TransferStatus.AccountNotFound);
        }

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);

        await using (var duplicateCommand = new SqlCommand(
            """
            SELECT TransactionId, FromAccount, ToAccount, Amount, CreatedAtUtc
            FROM dbo.Transactions WITH (UPDLOCK, HOLDLOCK)
            WHERE TransactionId = @TransactionId;
            """,
            connection,
            transaction))
        {
            duplicateCommand.Parameters.Add("@TransactionId", SqlDbType.NVarChar, 120).Value = transactionId;
            await using var reader = await duplicateCommand.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                var existing = ReadTransaction(reader);
                await reader.CloseAsync();
                await transaction.CommitAsync(cancellationToken);
                var sameRequest = existing.FromAccount == fromAccount
                    && existing.ToAccount == toAccount
                    && existing.Amount == amount;
                return new TransferResult(
                    sameRequest ? TransferStatus.AlreadyProcessed : TransferStatus.IdempotencyConflict,
                    existing);
            }
        }

        var balances = new Dictionary<string, decimal>(StringComparer.Ordinal);
        await using (var accountCommand = new SqlCommand(
            """
            SELECT AccountId, Balance
            FROM dbo.Accounts WITH (UPDLOCK, HOLDLOCK)
            WHERE AccountId = @AccountId;
            """,
            connection,
            transaction))
        {
            var accountIdParameter = accountCommand.Parameters.Add("@AccountId", SqlDbType.NVarChar, 100);
            foreach (var accountId in new[] { fromAccount, toAccount }.OrderBy(id => id, StringComparer.Ordinal))
            {
                accountIdParameter.Value = accountId;
                await using var reader = await accountCommand.ExecuteReaderAsync(cancellationToken);
                if (await reader.ReadAsync(cancellationToken))
                {
                    balances.Add(reader.GetString(0), reader.GetDecimal(1));
                }
            }
        }

        if (!balances.ContainsKey(fromAccount) || !balances.ContainsKey(toAccount))
        {
            return new TransferResult(TransferStatus.AccountNotFound);
        }

        if (balances[fromAccount] < amount)
        {
            return new TransferResult(TransferStatus.InsufficientFunds);
        }

        if (balances[toAccount] > MaximumBalance - amount)
        {
            return new TransferResult(TransferStatus.BalanceLimitExceeded);
        }

        var createdAtUtc = DateTime.UtcNow;
        var ledgerTransaction = new LedgerTransaction(
            transactionId,
            fromAccount,
            toAccount,
            amount,
            createdAtUtc);
        var eventPayload = System.Text.Json.JsonSerializer.Serialize(new TransactionCreatedEvent
        {
            Id = transactionId,
            FromAccount = fromAccount,
            ToAccount = toAccount,
            Amount = amount,
            Timestamp = createdAtUtc
        });

        await using (var updateCommand = new SqlCommand(
            """
            UPDATE dbo.Accounts SET Balance = Balance - @Amount WHERE AccountId = @FromAccount;
            UPDATE dbo.Accounts SET Balance = Balance + @Amount WHERE AccountId = @ToAccount;

            INSERT dbo.Transactions (TransactionId, FromAccount, ToAccount, Amount, CreatedAtUtc)
            VALUES (@TransactionId, @FromAccount, @ToAccount, @Amount, @CreatedAtUtc);

            INSERT dbo.LedgerEntries (TransactionId, AccountId, Direction, Amount, CreatedAtUtc)
            VALUES
                (@TransactionId, @FromAccount, 'D', @Amount, @CreatedAtUtc),
                (@TransactionId, @ToAccount, 'C', @Amount, @CreatedAtUtc);

            INSERT dbo.OutboxMessages (EventId, Payload, OccurredAtUtc)
            VALUES (@TransactionId, @Payload, @CreatedAtUtc);
            """,
            connection,
            transaction))
        {
            updateCommand.Parameters.Add("@TransactionId", SqlDbType.NVarChar, 120).Value = transactionId;
            updateCommand.Parameters.Add("@FromAccount", SqlDbType.NVarChar, 100).Value = fromAccount;
            updateCommand.Parameters.Add("@ToAccount", SqlDbType.NVarChar, 100).Value = toAccount;
            AddMoneyParameter(updateCommand, "@Amount", amount);
            updateCommand.Parameters.Add("@CreatedAtUtc", SqlDbType.DateTime2).Value = createdAtUtc;
            updateCommand.Parameters.Add("@Payload", SqlDbType.NVarChar, -1).Value = eventPayload;
            await updateCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return new TransferResult(TransferStatus.Accepted, ledgerTransaction);
    }

    public async Task<IReadOnlyList<OutboxMessage>> ClaimOutboxMessagesAsync(
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            ;WITH pending AS
            (
                SELECT TOP (@BatchSize) EventId, Payload, ClaimedUntilUtc, Attempts
                FROM dbo.OutboxMessages WITH (UPDLOCK, READPAST, ROWLOCK)
                WHERE PublishedAtUtc IS NULL
                  AND (ClaimedUntilUtc IS NULL OR ClaimedUntilUtc < SYSUTCDATETIME())
                ORDER BY OccurredAtUtc, EventId
            )
            UPDATE pending
            SET ClaimedUntilUtc = DATEADD(SECOND, 30, SYSUTCDATETIME()),
                Attempts = Attempts + 1
            OUTPUT inserted.EventId, inserted.Payload;
            """;

        var messages = new List<OutboxMessage>();
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection, transaction);
        command.Parameters.Add("@BatchSize", SqlDbType.Int).Value = batchSize;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                messages.Add(new OutboxMessage(reader.GetString(0), reader.GetString(1)));
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return messages;
    }

    public async Task MarkOutboxPublishedAsync(string eventId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE dbo.OutboxMessages
            SET PublishedAtUtc = SYSUTCDATETIME(), ClaimedUntilUtc = NULL, LastError = NULL
            WHERE EventId = @EventId;
            """;
        await ExecuteOutboxUpdateAsync(sql, eventId, null, cancellationToken);
    }

    public async Task ReleaseOutboxClaimAsync(
        string eventId,
        string error,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE dbo.OutboxMessages
            SET ClaimedUntilUtc = NULL, LastError = @Error
            WHERE EventId = @EventId AND PublishedAtUtc IS NULL;
            """;
        await ExecuteOutboxUpdateAsync(sql, eventId, error, cancellationToken);
    }

    public async Task ApplyEventAsync(
        TransactionCreatedEvent transactionEvent,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);

        await using (var existsCommand = new SqlCommand(
            "SELECT 1 FROM dbo.ProcessedEvents WITH (UPDLOCK, HOLDLOCK) WHERE EventId = @EventId;",
            connection,
            transaction))
        {
            existsCommand.Parameters.Add("@EventId", SqlDbType.NVarChar, 120).Value = transactionEvent.Id;
            if (await existsCommand.ExecuteScalarAsync(cancellationToken) is not null)
            {
                await transaction.CommitAsync(cancellationToken);
                return;
            }
        }

        await using (var projectionCommand = new SqlCommand(
            """
            UPDATE dbo.AccountBalanceProjections
            SET Balance = Balance - @Amount, UpdatedAtUtc = @Timestamp
            WHERE AccountId = @FromAccount;

            IF @@ROWCOUNT <> 1 THROW 51001, 'The source account projection is missing.', 1;

            UPDATE dbo.AccountBalanceProjections
            SET Balance = Balance + @Amount, UpdatedAtUtc = @Timestamp
            WHERE AccountId = @ToAccount;

            IF @@ROWCOUNT <> 1 THROW 51002, 'The destination account projection is missing.', 1;

            INSERT dbo.ProcessedEvents (EventId, ProcessedAtUtc)
            VALUES (@EventId, SYSUTCDATETIME());
            """,
            connection,
            transaction))
        {
            projectionCommand.Parameters.Add("@EventId", SqlDbType.NVarChar, 120).Value = transactionEvent.Id;
            projectionCommand.Parameters.Add("@FromAccount", SqlDbType.NVarChar, 100).Value = transactionEvent.FromAccount;
            projectionCommand.Parameters.Add("@ToAccount", SqlDbType.NVarChar, 100).Value = transactionEvent.ToAccount;
            projectionCommand.Parameters.Add("@Timestamp", SqlDbType.DateTime2).Value = transactionEvent.Timestamp;
            AddMoneyParameter(projectionCommand, "@Amount", transactionEvent.Amount);
            await projectionCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<(int PendingOutbox, int ProjectionLag)> GetPipelineStatusAsync(
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT
                (SELECT COUNT(*) FROM dbo.OutboxMessages WHERE PublishedAtUtc IS NULL),
                (SELECT COUNT(*) FROM dbo.Transactions AS t
                 WHERE t.TransactionType = N'transfer'
                   AND NOT EXISTS (SELECT 1 FROM dbo.ProcessedEvents AS e WHERE e.EventId = t.TransactionId));
            """;
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new InvalidOperationException("The ledger pipeline status query returned no result.");
        }

        return (reader.GetInt32(0), reader.GetInt32(1));
    }

    private async Task ExecuteOutboxUpdateAsync(
        string sql,
        string eventId,
        string? error,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@EventId", SqlDbType.NVarChar, 120).Value = eventId;
        if (error is not null)
        {
            command.Parameters.Add("@Error", SqlDbType.NVarChar, 1000).Value = error;
        }

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<SqlConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static LedgerTransaction ReadTransaction(SqlDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetDecimal(3),
            DateTime.SpecifyKind(reader.GetDateTime(4), DateTimeKind.Utc));

    private static void AddMoneyParameter(SqlCommand command, string name, decimal amount)
    {
        var parameter = command.Parameters.Add(name, SqlDbType.Decimal);
        parameter.Precision = 19;
        parameter.Scale = 2;
        parameter.Value = amount;
    }

    private static async Task<string> ReadSchemaAsync(CancellationToken cancellationToken)
    {
        var assembly = Assembly.GetExecutingAssembly();
        await using var stream = assembly.GetManifestResourceStream("Ledger.Persistence.Scripts.schema.sql")
            ?? throw new InvalidOperationException("The embedded ledger schema could not be loaded.");
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(cancellationToken);
    }
}
