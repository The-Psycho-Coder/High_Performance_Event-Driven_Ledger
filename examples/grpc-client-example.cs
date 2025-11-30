using Grpc.Net.Client;
using Ledger.Engine.Grpc;

// Example gRPC client for testing the ledger system
// This demonstrates how to interact with the Ledger.Engine service

var channel = GrpcChannel.ForAddress("http://localhost:5000");
var client = new LedgerPayment.LedgerPaymentClient(channel);

// Example 1: Submit a transaction
var transactionRequest = new TransactionRequest
{
    TransactionId = Guid.NewGuid().ToString(),
    FromAccount = "alice",
    ToAccount = "bob",
    Amount = 100.50
};

var response = await client.SubmitTransactionAsync(transactionRequest);
Console.WriteLine($"Transaction Result: Success={response.Success}, Message={response.Message}");

// Example 2: Check account balance
var balanceRequest = new BalanceRequest
{
    AccountId = "alice"
};

var balanceResponse = await client.GetBalanceAsync(balanceRequest);
Console.WriteLine($"Account {balanceResponse.AccountId} Balance: {balanceResponse.Balance}");

// Example 3: Test idempotency (submit same transaction twice)
var txId = Guid.NewGuid().ToString();
var firstRequest = new TransactionRequest
{
    TransactionId = txId,
    FromAccount = "alice",
    ToAccount = "bob",
    Amount = 50.00
};

var firstResponse = await client.SubmitTransactionAsync(firstRequest);
Console.WriteLine($"First submission: {firstResponse.Message}");

// Submit the same transaction again
var secondRequest = new TransactionRequest
{
    TransactionId = txId,  // Same transaction ID
    FromAccount = "alice",
    ToAccount = "bob",
    Amount = 50.00
};

var secondResponse = await client.SubmitTransactionAsync(secondRequest);
Console.WriteLine($"Second submission (idempotent): {secondResponse.Message}");

await channel.ShutdownAsync();

