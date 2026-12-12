using Ledger.Engine.Infrastructure;
using Ledger.Engine.Services;
using Ledger.Persistence;
using Microsoft.AspNetCore.Server.Kestrel.Core;

var builder = WebApplication.CreateBuilder(args);
var httpPort = builder.Configuration.GetValue("Ports:Http", 5000);
var grpcPort = builder.Configuration.GetValue("Ports:Grpc", 5001);
builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenAnyIP(httpPort, endpoint => endpoint.Protocols = HttpProtocols.Http1);
    options.ListenAnyIP(grpcPort, endpoint => endpoint.Protocols = HttpProtocols.Http2);
});

builder.Services.AddGrpc(options =>
{
    options.EnableDetailedErrors = builder.Environment.IsDevelopment();
    options.MaxReceiveMessageSize = 4 * 1024 * 1024;
    options.MaxSendMessageSize = 4 * 1024 * 1024;
});

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is required.");
builder.Services.AddSingleton<ILedgerStore>(_ => new SqlLedgerStore(connectionString));
builder.Services.AddSingleton<ITransactionEventProducer, KafkaTransactionProducer>();
builder.Services.AddHostedService<OutboxDispatcher>();

var app = builder.Build();
await app.Services.GetRequiredService<ILedgerStore>().InitializeAsync();

app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGrpcService<LedgerService>();

app.MapGet("/health", async (ILedgerStore store, CancellationToken cancellationToken) =>
{
    var status = await store.GetPipelineStatusAsync(cancellationToken);
    return Results.Ok(new
    {
        status = "healthy",
        pendingOutbox = status.PendingOutbox,
        projectionLag = status.ProjectionLag
    });
});

app.MapGet("/api/overview", async (ILedgerStore store, CancellationToken cancellationToken) =>
{
    var accounts = await store.GetAccountsAsync(cancellationToken);
    var transactions = await store.GetTransactionsAsync(50, cancellationToken);
    var pipeline = await store.GetPipelineStatusAsync(cancellationToken);
    return Results.Ok(new
    {
        accounts,
        transactions,
        pipeline = new { pendingOutbox = pipeline.PendingOutbox, projectionLag = pipeline.ProjectionLag }
    });
});

app.MapPost("/api/accounts", async (
    CreateAccountRequest request,
    ILedgerStore store,
    CancellationToken cancellationToken) =>
{
    var accountId = request.AccountId?.Trim();
    if (!IsValidIdentifier(accountId, 100))
    {
        return Results.BadRequest(new { message = "Account IDs must be 1-100 ASCII letters, numbers, or . _ : - characters." });
    }
    if (accountId!.StartsWith("system:", StringComparison.OrdinalIgnoreCase))
    {
        return Results.BadRequest(new { message = "Account IDs beginning with 'system:' are reserved." });
    }

    accountId = accountId.ToLowerInvariant();
    var created = await store.CreateAccountAsync(accountId, cancellationToken);
    return created
        ? Results.Created($"/api/accounts/{Uri.EscapeDataString(accountId!)}", new { accountId })
        : Results.Conflict(new { message = "An account with that ID already exists." });
});

app.MapPost("/api/transfers", async (
    TransferRequest request,
    ILedgerStore store,
    CancellationToken cancellationToken) =>
{
    var transactionId = request.TransactionId?.Trim();
    var fromAccount = request.FromAccount?.Trim().ToLowerInvariant();
    var toAccount = request.ToAccount?.Trim().ToLowerInvariant();
    if (!IsValidIdentifier(transactionId, 120)
        || !IsValidIdentifier(fromAccount, 100)
        || !IsValidIdentifier(toAccount, 100))
    {
        return Results.BadRequest(new { message = "Transaction and account IDs must use letters, numbers, or . _ : - characters." });
    }

    if (fromAccount == toAccount)
    {
        return Results.BadRequest(new { message = "Source and destination accounts must be different." });
    }

    if (request.Amount <= 0 || decimal.Round(request.Amount, 2) != request.Amount)
    {
        return Results.BadRequest(new { message = "Amount must be positive and have no more than two decimal places." });
    }

    var result = await store.TransferAsync(
        transactionId!.ToLowerInvariant(),
        fromAccount!,
        toAccount!,
        request.Amount,
        cancellationToken);

    return result.Status switch
    {
        Ledger.Core.Domain.TransferStatus.Accepted =>
            Results.Ok(new { success = true, message = "Transfer committed; its event is queued for Kafka.", transaction = result.Transaction }),
        Ledger.Core.Domain.TransferStatus.AlreadyProcessed =>
            Results.Ok(new { success = true, message = "This transfer was already processed.", transaction = result.Transaction }),
        Ledger.Core.Domain.TransferStatus.IdempotencyConflict =>
            Results.Conflict(new { success = false, message = "This transaction ID was already used for a different transfer." }),
        Ledger.Core.Domain.TransferStatus.AccountNotFound =>
            Results.NotFound(new { success = false, message = "Both accounts must exist before a transfer." }),
        Ledger.Core.Domain.TransferStatus.InsufficientFunds =>
            Results.Conflict(new { success = false, message = "The source account has insufficient funds." }),
        Ledger.Core.Domain.TransferStatus.BalanceLimitExceeded =>
            Results.Conflict(new { success = false, message = "The destination account balance would exceed the ledger limit." }),
        _ => throw new InvalidOperationException($"Unexpected transfer result: {result.Status}.")
    };
});

app.Logger.LogInformation("Ledger Engine starting. Kafka topic: {Topic}", builder.Configuration["Kafka:Topic"] ?? "ledger.transactions");
await app.RunAsync();

static bool IsValidIdentifier(string? value, int maxLength) =>
    !string.IsNullOrWhiteSpace(value)
    && value.Length <= maxLength
    && value.All(character =>
        char.IsAsciiLetterOrDigit(character)
        || character is '.' or '_' or ':' or '-');

internal sealed record CreateAccountRequest(string? AccountId);
internal sealed record TransferRequest(string? TransactionId, string? FromAccount, string? ToAccount, decimal Amount);
