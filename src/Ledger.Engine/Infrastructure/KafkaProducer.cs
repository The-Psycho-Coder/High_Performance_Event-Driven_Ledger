using Confluent.Kafka;
using Ledger.Core.Events;
using System.Text.Json;

namespace Ledger.Engine.Infrastructure;

/// <summary>
/// Kafka producer for publishing transaction events.
/// </summary>
public interface IKafkaProducer
{
    Task PublishTransactionAsync(TransactionCreatedEvent transactionEvent);
}

public class KafkaProducer : IKafkaProducer, IDisposable
{
    private readonly IProducer<Null, string> _producer;
    private readonly string _topic;
    private readonly ILogger<KafkaProducer> _logger;

    public KafkaProducer(IConfiguration configuration, ILogger<KafkaProducer> logger)
    {
        _logger = logger;
        _topic = configuration["Kafka:Topic"] ?? "transactions-topic";

        var config = new ProducerConfig
        {
            BootstrapServers = configuration["Kafka:BootstrapServers"] ?? "localhost:9092",
            Acks = Acks.Leader,  // Wait for leader acknowledgment for better durability
            RetryBackoffMs = 100,
            MessageSendMaxRetries = 3
        };

        _producer = new ProducerBuilder<Null, string>(config).Build();
    }

    public async Task PublishTransactionAsync(TransactionCreatedEvent transactionEvent)
    {
        try
        {
            var message = new Message<Null, string>
            {
                Value = JsonSerializer.Serialize(transactionEvent, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                })
            };

            var deliveryResult = await _producer.ProduceAsync(_topic, message);
            
            _logger.LogInformation(
                "Transaction {TransactionId} published to Kafka. Partition: {Partition}, Offset: {Offset}",
                transactionEvent.Id,
                deliveryResult.Partition,
                deliveryResult.Offset);
        }
        catch (ProduceException<Null, string> ex)
        {
            _logger.LogError(ex, "Failed to publish transaction {TransactionId} to Kafka", transactionEvent.Id);
            throw;
        }
    }

    public void Dispose()
    {
        _producer?.Dispose();
    }
}

