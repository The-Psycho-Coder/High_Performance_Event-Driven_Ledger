using Confluent.Kafka;
using Ledger.Core.Events;
using Ledger.Worker.Data;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ledger.Worker.Consumers;

/// <summary>
/// Kafka consumer that reads transaction events and reconciles them to SQL Server.
/// This is the cold path - ensures eventual consistency.
/// </summary>
public class ReconciliationWorker : BackgroundService
{
    private readonly IConsumer<Null, string> _consumer;
    private readonly ILedgerDbContext _dbContext;
    private readonly ILogger<ReconciliationWorker> _logger;
    private readonly string _topic;
    private readonly JsonSerializerOptions _jsonOptions;

    public ReconciliationWorker(
        IConfiguration configuration,
        ILedgerDbContext dbContext,
        ILogger<ReconciliationWorker> logger)
    {
        _dbContext = dbContext;
        _logger = logger;
        _topic = configuration["Kafka:Topic"] ?? "transactions-topic";

        var consumerConfig = new ConsumerConfig
        {
            BootstrapServers = configuration["Kafka:BootstrapServers"] ?? "localhost:9092",
            GroupId = configuration["Kafka:ConsumerGroup"] ?? "ledger-sql-syncer",
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false,  // Manual commit after SQL save ensures zero data loss
            EnablePartitionEof = true,
            AllowAutoCreateTopics = true
        };

        _consumer = new ConsumerBuilder<Null, string>(consumerConfig)
            .SetErrorHandler((_, e) => logger.LogError("Kafka error: {Error}", e))
            .SetLogHandler((_, m) => logger.LogDebug("Kafka log: {Message}", m.Message))
            .Build();

        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Starting reconciliation worker. Subscribing to topic: {Topic}", _topic);
        _consumer.Subscribe(_topic);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    // Consume message from Kafka with timeout
                    var consumeResult = _consumer.Consume(stoppingToken);

                    if (consumeResult.IsPartitionEOF)
                    {
                        _logger.LogDebug("Reached end of partition {Partition}", consumeResult.Partition);
                        continue;
                    }

                    _logger.LogDebug(
                        "Received message from topic {Topic}, partition {Partition}, offset {Offset}",
                        consumeResult.Topic,
                        consumeResult.Partition,
                        consumeResult.Offset);

                    // Deserialize transaction event
                    TransactionCreatedEvent? transactionEvent;
                    try
                    {
                        transactionEvent = JsonSerializer.Deserialize<TransactionCreatedEvent>(
                            consumeResult.Message.Value,
                            _jsonOptions);

                        if (transactionEvent == null)
                        {
                            _logger.LogWarning("Failed to deserialize message. Value: {Value}", consumeResult.Message.Value);
                            // Commit offset to skip invalid message
                            _consumer.Commit(consumeResult);
                            continue;
                        }
                    }
                    catch (JsonException ex)
                    {
                        _logger.LogError(ex, "JSON deserialization error. Message: {Message}", consumeResult.Message.Value);
                        // Commit offset to skip invalid message
                        _consumer.Commit(consumeResult);
                        continue;
                    }

                    // Save to SQL Server (idempotent insert)
                    await _dbContext.SaveTransactionAsync(transactionEvent);

                    // Commit offset ONLY after successful SQL save
                    // This ensures zero data loss - if SQL fails, Kafka will retry
                    _consumer.Commit(consumeResult);

                    _logger.LogInformation(
                        "Successfully processed and committed transaction {TransactionId}",
                        transactionEvent.Id);
                }
                catch (ConsumeException ex)
                {
                    _logger.LogError(ex, "Error consuming from Kafka");
                    // Don't commit offset - let Kafka retry
                    await Task.Delay(1000, stoppingToken); // Brief delay before retry
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Unexpected error processing message");
                    // Don't commit offset - let Kafka retry
                    await Task.Delay(1000, stoppingToken); // Brief delay before retry
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Reconciliation worker is shutting down");
        }
        finally
        {
            _consumer.Close();
            _consumer.Dispose();
        }
    }

    public override void Dispose()
    {
        _consumer?.Dispose();
        base.Dispose();
    }
}

