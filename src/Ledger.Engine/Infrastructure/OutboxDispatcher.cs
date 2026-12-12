using Ledger.Persistence;

namespace Ledger.Engine.Infrastructure;

public sealed class OutboxDispatcher(
    ILedgerStore ledgerStore,
    ITransactionEventProducer producer,
    ILogger<OutboxDispatcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Transactional outbox dispatcher started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            IReadOnlyList<Ledger.Core.Domain.OutboxMessage> messages;
            try
            {
                messages = await ledgerStore.ClaimOutboxMessagesAsync(50, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Could not read the transactional outbox; retrying.");
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                continue;
            }

            if (messages.Count == 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), stoppingToken);
                continue;
            }

            foreach (var message in messages)
            {
                try
                {
                    await producer.PublishAsync(message.EventId, message.Payload, stoppingToken);
                    await ledgerStore.MarkOutboxPublishedAsync(message.EventId, stoppingToken);
                    logger.LogDebug("Published transaction event {EventId}.", message.EventId);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    logger.LogError(exception, "Could not publish outbox event {EventId}; it will be retried.", message.EventId);
                    try
                    {
                        await ledgerStore.ReleaseOutboxClaimAsync(
                            message.EventId,
                            exception.Message.Length > 1000 ? exception.Message[..1000] : exception.Message,
                            stoppingToken);
                    }
                    catch (Exception releaseException)
                    {
                        logger.LogError(releaseException, "Could not release outbox claim {EventId}; its lease will expire.", message.EventId);
                    }

                    await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                    break;
                }
            }
        }
    }
}
