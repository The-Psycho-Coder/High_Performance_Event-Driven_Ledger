using System.Text.Json;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Ledger.Core.Events;
using Ledger.Persistence;

namespace Ledger.Worker.Consumers;

public sealed class ReconciliationWorker : BackgroundService
{
    private readonly IConsumer<string, string> _consumer;
    private readonly ILedgerStore _ledgerStore;
    private readonly ILogger<ReconciliationWorker> _logger;
    private readonly string _bootstrapServers;
    private readonly string _topic;

    public ReconciliationWorker(
        IConfiguration configuration,
        ILedgerStore ledgerStore,
        ILogger<ReconciliationWorker> logger)
    {
        _ledgerStore = ledgerStore;
        _logger = logger;
        _bootstrapServers = configuration["Kafka:BootstrapServers"] ?? "localhost:9092";
        _topic = configuration["Kafka:Topic"] ?? "ledger.transactions";

        _consumer = new ConsumerBuilder<string, string>(new ConsumerConfig
        {
            BootstrapServers = _bootstrapServers,
            GroupId = configuration["Kafka:ConsumerGroup"] ?? "ledger-balance-projections",
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false,
            EnableAutoOffsetStore = false,
            AllowAutoCreateTopics = true
        })
            .SetErrorHandler((_, error) => logger.LogError("Kafka consumer error: {Error}", error))
            .Build();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await EnsureTopicExistsAsync(stoppingToken);
        _consumer.Subscribe(_topic);
        _logger.LogInformation("Projector subscribed to Kafka topic {Topic}.", _topic);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                ConsumeResult<string, string>? result;
                try
                {
                    result = _consumer.Consume(stoppingToken);
                }
                catch (ConsumeException exception)
                {
                    _logger.LogError(exception, "Could not consume a Kafka message.");
                    await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                    continue;
                }

                if (result is null || result.IsPartitionEOF)
                {
                    continue;
                }

                await ProcessAndCommitAsync(result, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _logger.LogInformation("Projector is shutting down.");
        }
        finally
        {
            _consumer.Close();
            _consumer.Dispose();
        }
    }

    private async Task EnsureTopicExistsAsync(CancellationToken stoppingToken)
    {
        using var adminClient = new AdminClientBuilder(new AdminClientConfig
        {
            BootstrapServers = _bootstrapServers
        }).Build();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await adminClient.CreateTopicsAsync(new[]
                {
                    new TopicSpecification
                    {
                        Name = _topic,
                        NumPartitions = 3,
                        ReplicationFactor = 1
                    }
                });
                _logger.LogInformation("Created Kafka topic {Topic}.", _topic);
                return;
            }
            catch (CreateTopicsException exception) when (
                exception.Results.All(result => result.Error.Code == ErrorCode.TopicAlreadyExists))
            {
                return;
            }
            catch (KafkaException exception)
            {
                _logger.LogError(exception, "Could not ensure Kafka topic {Topic}; retrying.", _topic);
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
        }
    }

    private async Task ProcessAndCommitAsync(
        ConsumeResult<string, string> result,
        CancellationToken stoppingToken)
    {
        TransactionCreatedEvent transactionEvent;
        try
        {
            transactionEvent = JsonSerializer.Deserialize<TransactionCreatedEvent>(
                result.Message.Value,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new JsonException("The transaction event payload was empty.");
        }
        catch (JsonException exception)
        {
            _logger.LogError(
                exception,
                "Skipping malformed event at {TopicPartitionOffset}.",
                result.TopicPartitionOffset);
            _consumer.Commit(result);
            return;
        }

        if (string.IsNullOrWhiteSpace(transactionEvent.Id)
            || string.IsNullOrWhiteSpace(transactionEvent.FromAccount)
            || string.IsNullOrWhiteSpace(transactionEvent.ToAccount)
            || transactionEvent.FromAccount == transactionEvent.ToAccount
            || transactionEvent.Amount <= 0
            || decimal.Round(transactionEvent.Amount, 2) != transactionEvent.Amount)
        {
            _logger.LogError("Skipping invalid transaction event at {TopicPartitionOffset}.", result.TopicPartitionOffset);
            _consumer.Commit(result);
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _ledgerStore.ApplyEventAsync(transactionEvent, stoppingToken);
                _consumer.Commit(result);
                _logger.LogDebug("Applied event {EventId} to the balance projection.", transactionEvent.Id);
                return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                _logger.LogError(
                    exception,
                    "Could not apply event {EventId}; the same offset will be retried.",
                    transactionEvent.Id);
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
        }
    }
}
