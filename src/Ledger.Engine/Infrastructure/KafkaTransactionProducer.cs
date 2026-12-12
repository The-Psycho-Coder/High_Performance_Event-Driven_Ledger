using Confluent.Kafka;

namespace Ledger.Engine.Infrastructure;

public interface ITransactionEventProducer
{
    Task PublishAsync(string eventId, string payload, CancellationToken cancellationToken);
}

public sealed class KafkaTransactionProducer : ITransactionEventProducer, IDisposable
{
    private readonly IProducer<string, string> _producer;
    private readonly string _topic;

    public KafkaTransactionProducer(IConfiguration configuration)
    {
        _topic = configuration["Kafka:Topic"] ?? "ledger.transactions";
        _producer = new ProducerBuilder<string, string>(new ProducerConfig
        {
            BootstrapServers = configuration["Kafka:BootstrapServers"] ?? "localhost:9092",
            Acks = Acks.All,
            EnableIdempotence = true,
            ClientId = "ledger-engine"
        }).Build();
    }

    public async Task PublishAsync(string eventId, string payload, CancellationToken cancellationToken)
    {
        var result = await _producer.ProduceAsync(
            _topic,
            new Message<string, string> { Key = eventId, Value = payload },
            cancellationToken);

        if (result.Status == PersistenceStatus.NotPersisted)
        {
            throw new InvalidOperationException($"Kafka did not persist event {eventId}.");
        }
    }

    public void Dispose()
    {
        _producer.Flush(TimeSpan.FromSeconds(5));
        _producer.Dispose();
    }
}
