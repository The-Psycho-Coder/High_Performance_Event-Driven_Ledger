using Grpc.Core;
using Ledger.Core.Enums;
using Ledger.Core.Events;
using Ledger.Core.Exceptions;
using Ledger.Engine.Grpc;
using Ledger.Engine.Infrastructure;

namespace Ledger.Engine.Services;

/// <summary>
/// gRPC service implementation for the ledger payment system.
/// This is the hot path - optimized for speed with Redis and Kafka.
/// </summary>
public class LedgerService : LedgerPayment.LedgerPaymentBase
{
    private readonly IRedisRepository _redisRepository;
    private readonly IKafkaProducer _kafkaProducer;
    private readonly ILogger<LedgerService> _logger;

    public LedgerService(
        IRedisRepository redisRepository,
        IKafkaProducer kafkaProducer,
        ILogger<LedgerService> logger)
    {
        _redisRepository = redisRepository;
        _kafkaProducer = kafkaProducer;
        _logger = logger;
    }

    public override async Task<TransactionResponse> SubmitTransaction(
        TransactionRequest request,
        ServerCallContext context)
    {
        _logger.LogInformation(
            "Processing transaction {TransactionId}: {Amount} from {FromAccount} to {ToAccount}",
            request.TransactionId,
            request.Amount,
            request.FromAccount,
            request.ToAccount);

        // Validate request
        if (string.IsNullOrWhiteSpace(request.TransactionId))
        {
            return new TransactionResponse
            {
                Success = false,
                Message = "Transaction ID is required",
                TransactionId = request.TransactionId
            };
        }

        if (string.IsNullOrWhiteSpace(request.FromAccount) || string.IsNullOrWhiteSpace(request.ToAccount))
        {
            return new TransactionResponse
            {
                Success = false,
                Message = "Both from_account and to_account are required",
                TransactionId = request.TransactionId
            };
        }

        if (request.Amount <= 0)
        {
            return new TransactionResponse
            {
                Success = false,
                Message = "Amount must be greater than zero",
                TransactionId = request.TransactionId
            };
        }

        if (request.FromAccount == request.ToAccount)
        {
            return new TransactionResponse
            {
                Success = false,
                Message = "Source and destination accounts cannot be the same",
                TransactionId = request.TransactionId
            };
        }

        try
        {
            // 1. Execute atomic transfer in Redis (the hot path)
            var result = await _redisRepository.ExecuteTransferAsync(
                request.TransactionId,
                request.FromAccount,
                request.ToAccount,
                (decimal)request.Amount);

            // 2. Handle different result codes
            if (result == TransactionResult.DuplicateTransaction)
            {
                _logger.LogWarning("Duplicate transaction detected: {TransactionId}", request.TransactionId);
                return new TransactionResponse
                {
                    Success = true,  // Idempotent - already processed, so it's "successful"
                    Message = "Transaction already processed (idempotent)",
                    TransactionId = request.TransactionId
                };
            }

            if (result == TransactionResult.InsufficientFunds)
            {
                _logger.LogWarning(
                    "Insufficient funds for transaction {TransactionId} from account {FromAccount}",
                    request.TransactionId,
                    request.FromAccount);
                return new TransactionResponse
                {
                    Success = false,
                    Message = "Insufficient funds",
                    TransactionId = request.TransactionId
                };
            }

            if (result != TransactionResult.Success)
            {
                _logger.LogWarning("Unexpected result code {Result} for transaction {TransactionId}", result, request.TransactionId);
                return new TransactionResponse
                {
                    Success = false,
                    Message = $"Transaction failed with code: {result}",
                    TransactionId = request.TransactionId
                };
            }

            // 3. Publish to Kafka (Write-Ahead Log for eventual consistency)
            // We only publish IF Redis succeeded. This ensures Kafka has the source of truth.
            var transactionEvent = new TransactionCreatedEvent
            {
                Id = request.TransactionId,
                FromAccount = request.FromAccount,
                ToAccount = request.ToAccount,
                Amount = (decimal)request.Amount,
                Timestamp = DateTime.UtcNow
            };

            await _kafkaProducer.PublishTransactionAsync(transactionEvent);

            _logger.LogInformation(
                "Transaction {TransactionId} processed successfully in {ElapsedMs}ms",
                request.TransactionId,
                context.Deadline);

            // 4. Return success to client (total time: ~5-10ms)
            return new TransactionResponse
            {
                Success = true,
                Message = "Transaction accepted",
                TransactionId = request.TransactionId
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing transaction {TransactionId}", request.TransactionId);
            return new TransactionResponse
            {
                Success = false,
                Message = $"Internal error: {ex.Message}",
                TransactionId = request.TransactionId
            };
        }
    }

    public override async Task<BalanceResponse> GetBalance(
        BalanceRequest request,
        ServerCallContext context)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(request.AccountId))
            {
                return new BalanceResponse
                {
                    Success = false,
                    AccountId = request.AccountId,
                    Balance = 0,
                    Message = "Account ID is required"
                };
            }

            var balance = await _redisRepository.GetBalanceAsync(request.AccountId);

            return new BalanceResponse
            {
                Success = true,
                AccountId = request.AccountId,
                Balance = (double)balance,
                Message = "Balance retrieved successfully"
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting balance for account {AccountId}", request.AccountId);
            return new BalanceResponse
            {
                Success = false,
                AccountId = request.AccountId,
                Balance = 0,
                Message = $"Error: {ex.Message}"
            };
        }
    }
}

